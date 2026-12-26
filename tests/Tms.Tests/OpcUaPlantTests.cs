using LibUA.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.OpcUa;
using Tms.Infrastructure.Simulation;
using Tms.PlantEmulator;
using Xunit;
using static Tms.Tests.Check;
using static Tms.Tests.OpcUaSupport;

namespace Tms.Tests;

/// <summary>
/// Servis sa priključcima na automatiku u produkcionom režimu, nad probnim OPC UA serverom: isti servisi i isti početni podaci
/// kao u ostalim testovima tokova, samo što računari protoka, rezervoari, rampe, semafori, čitači i vaga idu preko OPC UA.
/// </summary>
public sealed class OpcUaStack : IAsyncDisposable
{
    public required ServiceProvider Services { get; init; }
    public required EmulatedPlant Plant { get; init; }
    public OpcUaPlant OpcUa => Services.GetRequiredService<OpcUaPlant>();
    public ITmsStore Store => Services.GetRequiredService<ITmsStore>();

    public static async Task<OpcUaStack> StartAsync(Action<Dictionary<string, string?>>? settings = null, Action<IServiceCollection>? services = null, Action<EmulatedPlant>? plantSetup = null, bool connect = true)
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); probe.Start(); var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var values = new Dictionary<string, string?>
        {
            ["Integration:Mode"] = "Simulation",
            ["Integration:PresetController"] = "Production", ["Integration:TankGauging"] = "Production", ["Integration:FieldDevices"] = "Production", ["Integration:RailScale"] = "Production",
            ["Integration:OpcUa:EndpointUrl"] = $"opc.tcp://localhost:{port}", ["Integration:OpcUa:RequestTimeoutMs"] = "2000", ["Integration:OpcUa:CommandTimeoutMs"] = "2000",
            ["Integration:OpcUa:ReconnectMaxSeconds"] = "1", ["Integration:OpcUa:PublishingIntervalMs"] = "100", ["Integration:OpcUa:HeartbeatTimeoutSeconds"] = "3",
        };
        settings?.Invoke(values);
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var collection = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config);
        services?.Invoke(collection);
        var sp = collection.BuildServiceProvider();
        await sp.GetRequiredService<IStoreBootstrap>().InitializeAsync();
        var store = sp.GetRequiredService<ITmsStore>();
        await store.BeginAsync(); SeedData.Run(sp); await store.CommitAsync();

        // Probno postrojenje ima iste uređaje kao master podaci servisa.
        var layout = PlantLayouts.FromStore(store, sp.GetRequiredService<StockService>());
        var plant = new EmulatedPlant(layout) { FlowLitersPerSecond = 40_000 };
        plantSetup?.Invoke(plant);
        plant.Start(port);
        var stack = new OpcUaStack { Services = sp, Plant = plant };
        stack.OpcUa.RetryInterval = TimeSpan.FromMilliseconds(500);
        await stack.OpcUa.StartAsync(default);
        if (connect) await Until(() => stack.OpcUa.Problem() is null, $"veza sa probnim postrojenjem ({stack.OpcUa.Problem()})");
        return stack;
    }

    /// <summary>Poslovna radnja kao iz API-ja: kroz kapiju, u svom opsegu i transakciji.</summary>
    public async Task<T> Run<T>(Func<IServiceProvider, Task<T>> operation)
    {
        T result = default!;
        await Services.GetRequiredService<FieldOperations>().RunAsync(async sp => result = await operation(sp));
        return result;
    }
    public Task Run(Func<IServiceProvider, Task> operation) => Run<bool>(async sp => { await operation(sp); return true; });

    /// <summary>
    /// Čeka stanje u skladištu koje nastaje obradom događaja iz automatike, pa i kraj te obrade. Memorijsko skladište pokazuje
    /// izmene čim nastanu, usred operacije; prolazak kroz kapiju posle toga znači da je operacija koja ih je napravila završena.
    /// </summary>
    public async Task UntilStore(Func<bool> condition, string what, int seconds = 15)
    {
        await OpcUaSupport.Until(condition, what, seconds);
        await Run(_ => Task.CompletedTask);
    }

    public DeviceRef Arm(int armId) => new(DeviceKind.Arm, Store.Get<Arm>(armId).Name);
    public DeviceRef Bay(int bayId) => new(DeviceKind.Bay, Store.Get<Bay>(bayId).Name);
    public List<string> Log(LogCategory category) => Store.Set<LogEntry>().Where(l => l.Category == category).OrderBy(l => l.Id).ToList().Select(l => l.Message).ToList();

    public async ValueTask DisposeAsync()
    {
        await OpcUa.StopAsync(default);
        Plant.Dispose();
        await Services.DisposeAsync();
    }
}

public class OpcUaPlantTests
{
    private static readonly DeviceRef Entry = new(DeviceKind.Gate, "EntryBarrier");

    /// <summary>Nalog U-000001 (NI 123-AA) dovodi do ostrva: prijava u čekaonici, kamera na ulazu, kartica na ostrvu. Sve što ide ka uređajima ide preko OPC UA.</summary>
    private static async Task<QueueEntry> ToBay(OpcUaStack stack)
    {
        var shipmentId = await stack.Run(sp => Task.FromResult(sp.GetRequiredService<QueueService>().CheckIn("TAG-1001").Single().ShipmentId));
        var entry = await stack.Run(sp => sp.GetRequiredService<QueueService>().ConfirmAsync(shipmentId, "1234"));
        Eq(QueueStatus.Called, entry.Status);
        stack.Plant.ReadPlate("NI 123-AA");
        await stack.UntilStore(() => stack.Store.Get<QueueEntry>(entry.Id).Status == QueueStatus.Entered, "ulazak posle očitane registracije");
        stack.Plant.PresentCard(stack.Bay(entry.BayId!.Value), "TAG-1001");
        await stack.UntilStore(() => stack.Store.Get<QueueEntry>(entry.Id).Status == QueueStatus.AtBay, "vozilo identifikovano na ostrvu");
        return stack.Store.Get<QueueEntry>(entry.Id);
    }

    [Fact(DisplayName = "OPC UA: utovar autocisterne od čekaonice do proknjiženih listića, sa svim uređajima preko OPC UA")]
    public async Task UtovarPrekoOpcUa()
    {
        await using var stack = await OpcUaStack.StartAsync();
        var entry = await ToBay(stack);
        var bay = stack.Bay(entry.BayId!.Value);
        // Poziv je upalio zeleno na ulazu ostrva, kamera je otvorila rampu, a kartica na ostrvu vratila crveno.
        Eq(1u, stack.Plant.Get(Entry, "OpenSeq"), "rampa je otvorena jednom:");
        Eq(LightValue.Red, stack.Plant.Get(bay, "LightEntry"), "semafor na ulazu ostrva posle identifikacije:");
        True(stack.Log(LogCategory.Workflow).Any(m => m.Contains("Ulazna rampa otvorena za vozilo NI 123-AA")), "ulaz nije u dnevniku");

        var first = await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null));
        var arm = stack.Arm(first.ArmId);
        // Odobrenje je stiglo do automatike sa podacima naloga.
        Eq(first.Reference, stack.Plant.Get(arm, "CmdReference")); Eq((double)first.PresetQuantity, stack.Plant.Get(arm, "CmdPreset"));
        // Dok ruka toči, zauzeta je i servis to vidi.
        var live = await stack.Services.GetRequiredService<IPresetController>().GetLiveStatusAsync();
        True(live.Count <= 1 && (live.Count == 0 || live[0].Reference == first.Reference), "stanje ruku ne odgovara odobrenju");

        foreach (var compartment in new[] { 2, 3 }) await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, compartment, null));
        await stack.UntilStore(() => stack.Store.Get<Shipment>(entry.ShipmentId).Status == ShipmentStatus.Loaded, "nalog utovaren");

        var shipment = stack.Store.Get<Shipment>(entry.ShipmentId);
        True(shipment.Originals().All(s => s.LoadedQuantity == s.OrderedQuantity), "natočene količine nisu jednake naručenim: " + string.Join(", ", shipment.Originals().Select(s => $"{s.LoadedQuantity}/{s.OrderedQuantity}")));
        var transactions = stack.Store.Set<Transaction>().Where(t => t.ShipmentId == shipment.Id).ToList();
        True(transactions.Count >= 3 && transactions.All(t => t.MeasurementValid && t.TemperatureC == 18.5m), "transakcije nisu proknjižene iz listića");
        True(!stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "ostalo je otvoreno odobrenje");
        // Automatika je dobila potvrdu za svaki listić i ruke su slobodne.
        await Until(() => stack.OpcUa.Arms.All(a => stack.Plant.StateOf(a.Name) == ArmState.Idle), "ruke slobodne posle potvrde listića");
        True((uint)stack.Plant.Get(arm, "TicketAck")! == (uint)stack.Plant.Get(arm, "TicketSeq")! && (uint)stack.Plant.Get(arm, "TicketSeq")! >= 1, "listić nije potvrđen automatici");
        Eq(0, (await stack.Services.GetRequiredService<IPresetController>().GetLiveStatusAsync()).Count, "ruke u radu posle utovara:");
        // Točenje se vidi i na rezervoaru iz kog ruka vuče.
        True(stack.Plant.TankVolume("T1") < (double)stack.Services.GetRequiredService<StockService>().Booked(stack.Store.Set<Tank>().ToList().First(t => t.Name == "T1").Id) + 20_000, "rezervoar se nije pomerio");
        True(stack.Log(LogCategory.System).Contains("Veza sa sistemom automatike je uspostavljena."), "uspostavljanje veze nije u dnevniku");
    }

    [Fact(DisplayName = "OPC UA: zauzeta ruka, računar protoka bez veze i prekid točenja")]
    public async Task OdbijanjaIPrekid()
    {
        await using var stack = await OpcUaStack.StartAsync(plantSetup: p => p.FlowLitersPerSecond = 200);
        var entry = await ToBay(stack);
        var controller = stack.Services.GetRequiredService<IPresetController>();
        var first = await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null));
        var arm = stack.OpcUa.Arms.First(a => a.Id == first.ArmId);
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.Loading, "točenje u toku");
        await Until(() => controller.GetLiveStatusAsync().Result.Any(l => l.ArmId == arm.Id && l.Running && l.LoadedQuantity > 0 && l.PresetQuantity == first.PresetQuantity), "servis vidi točenje i količinu");

        // Ista ruka ne prima drugo odobrenje dok toči.
        var busy = await Assert.ThrowsAsync<TmsException>(() => controller.AuthorizeAsync(new LoadAuthorization("DRUGO-1", arm.Id, arm.Name, 1, TransactionDirection.Dispatch, 1000, 1000, 835, Array.Empty<TankShare>())));
        Eq(409, busy.StatusCode); Assert.Contains("zauzet", busy.Message);

        // Druga ruka čiji računar protoka nije na vezi sa automatikom.
        var other = stack.OpcUa.Arms.First(a => a.Id != arm.Id);
        stack.Plant.SetArmOnline(other.Name, false);
        var offline = await Assert.ThrowsAsync<TmsException>(() => controller.AuthorizeAsync(new LoadAuthorization("DRUGO-2", other.Id, other.Name, 1, TransactionDirection.Dispatch, 1000, 1000, 835, Array.Empty<TankShare>())));
        Eq(503, offline.StatusCode); Assert.Contains("nije na vezi", offline.Message);
        Eq(ArmState.Idle, stack.Plant.StateOf(other.Name));
        // Prekid na ruci na kojoj se ne toči.
        stack.Plant.SetArmOnline(other.Name, true);
        var nothing = await Assert.ThrowsAsync<TmsException>(() => controller.AbortAsync(other.Id, "proba"));
        Assert.Contains("nema točenja", nothing.Message);

        // Prekid točenja: listić stiže kao prekinut, sa onim što je do tada natočeno.
        await stack.Run(sp => sp.GetRequiredService<LoadingService>().AbortAsync(arm.Id, "proba prekida"));
        await stack.UntilStore(() => !stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "listić prekinutog točenja proknjižen");
        var segment = stack.Store.Get<Shipment>(entry.ShipmentId).Segments.First(s => s.Number == first.SegmentNumber);
        True(segment.LoadedQuantity > 0 && segment.LoadedQuantity < segment.OrderedQuantity, $"prekinuto točenje: natočeno {segment.LoadedQuantity} od {segment.OrderedQuantity}");
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.Idle, "ruka slobodna posle prekida");
    }

    [Fact(DisplayName = "OPC UA: automatika koja ne potvrdi odobrenje na vreme - utovar nije odobren, a zakasnelo točenje se prekida i ostaje u dnevniku")]
    public async Task OdobrenjeBezPotvrde()
    {
        await using var stack = await OpcUaStack.StartAsync(plantSetup: p => p.FlowLitersPerSecond = 100);
        var entry = await ToBay(stack);
        stack.Plant.AckDelayMs = 4000;   // duže od CommandTimeoutMs (2 s)
        var late = await Assert.ThrowsAsync<TmsException>(() => stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null)));
        Eq(504, late.StatusCode); Assert.Contains("nije potvrdila", late.Message);
        // U servisu nema ni odobrenja ni izmene naloga.
        True(!stack.Store.Set<MeterAuthorization>().Any(), "ostalo je odobrenje koje automatika nije potvrdila");
        Eq(ShipmentStatus.Created, stack.Store.Get<Shipment>(entry.ShipmentId).Status);
        // Automatika je komandu ipak primila i počela; servis joj je poslao prekid, pa se ruka sama oslobađa.
        stack.Plant.AckDelayMs = 0;
        await Until(() => stack.OpcUa.Arms.All(a => stack.Plant.StateOf(a.Name) == ArmState.Idle), "ruka slobodna posle prekida zakasnelog odobrenja");
        // Ono što je za to vreme isteklo nije prećutano: listić bez odobrenja je u dnevniku uređaja.
        await stack.UntilStore(() => stack.Log(LogCategory.Device).Any(m => m.Contains("merni listić bez otvorenog odobrenja")), "zapis o listiću bez odobrenja");
        // Posle toga utovar radi redovno.
        stack.Plant.FlowLitersPerSecond = 40_000;
        await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null));
        await stack.UntilStore(() => !stack.Store.Set<MeterAuthorization>().Any(a => a.Open) && stack.Store.Set<Transaction>().Any(), "redovan utovar posle toga");
    }

    [Fact(DisplayName = "OPC UA: točenje završeno dok veze nije bilo - listić se preuzima po povratku veze, tačno jednom")]
    public async Task ListicPoslePrekidaVeze()
    {
        await using var stack = await OpcUaStack.StartAsync(plantSetup: p => p.FlowLitersPerSecond = 4000);
        var entry = await ToBay(stack);
        var auth = await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null));
        var arm = stack.Arm(auth.ArmId);
        stack.Plant.Unplug();
        await Until(() => stack.OpcUa.Status.State == "Disconnected", "servis vidi prekid veze");
        // Automatika završava točenje sama; listić čeka na ruci.
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.TicketReady, "točenje završeno dok veze nema");
        True(stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "odobrenje je zatvoreno bez listića");
        // Dok veze nema, servis ne tvrdi ništa o rukama, a novo odobrenje odbija sa razlogom.
        Eq(0, (await stack.Services.GetRequiredService<IPresetController>().GetLiveStatusAsync()).Count);
        var down = await Assert.ThrowsAsync<TmsException>(() => stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 2, null)));
        Eq(503, down.StatusCode); Assert.Contains("Nema veze sa sistemom automatike", down.Message);

        stack.Plant.Listen();
        await stack.UntilStore(() => !stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "listić preuzet po povratku veze");
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.Idle, "ruka slobodna");
        await Task.Delay(1500);   // nekoliko krugova ponovnog preuzimanja: listić ne sme da se proknjiži još jednom
        Eq(1, stack.Store.Set<Transaction>().Count(t => t.ShipmentId == entry.ShipmentId && !t.Reversed), "broj transakcija za jedan listić:");
        var log = stack.Log(LogCategory.System);
        True(log.Contains("Veza sa sistemom automatike je prekinuta.") && log.Count(m => m == "Veza sa sistemom automatike je uspostavljena.") == 2, "prekid i povratak veze nisu u dnevniku: " + string.Join(" | ", log));
        True(!stack.Log(LogCategory.Device).Any(m => m.Contains("bez otvorenog odobrenja")), "listić je predat servisu dvaput");
    }

    private sealed class FlakyEvents : IFieldEvents
    {
        private readonly FieldEventService _inner; private readonly int[] _failures;
        public FlakyEvents(FieldEventService inner, int[] failures) { _inner = inner; _failures = failures; }
        public Task OnMeterTicketAsync(MeterTicket ticket, CancellationToken ct = default) =>
            _failures[0]-- > 0 ? throw new InvalidOperationException("baza trenutno nije dostupna") : _inner.OnMeterTicketAsync(ticket, ct);
        public Task OnTickAsync(CancellationToken ct = default) => _inner.OnTickAsync(ct);
    }

    [Fact(DisplayName = "OPC UA: listić čije knjiženje ne uspe ostaje na ruci i preuzima se ponovo; potvrda ide tek posle knjiženja")]
    public async Task ListicSePonavlja()
    {
        var failures = new[] { 2 };
        await using var stack = await OpcUaStack.StartAsync(services: s => s.AddScoped<IFieldEvents>(sp => new FlakyEvents(sp.GetRequiredService<FieldEventService>(), failures)));
        var entry = await ToBay(stack);
        var auth = await stack.Run(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null));
        var arm = stack.Arm(auth.ArmId);
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.TicketReady, "listić spreman");
        await Until(() => failures[0] < 2, "prvi pokušaj knjiženja");
        True((uint)stack.Plant.Get(arm, "TicketAck")! == 0 && stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "listić je potvrđen iako nije proknjižen");
        await stack.UntilStore(() => !stack.Store.Set<MeterAuthorization>().Any(a => a.Open), "listić proknjižen u ponovljenom pokušaju");
        await Until(() => stack.Plant.StateOf(arm.Name) == ArmState.Idle, "ruka slobodna");
        Eq(1, stack.Store.Set<Transaction>().Count(t => t.ShipmentId == entry.ShipmentId));
    }

    [Fact(DisplayName = "OPC UA: merenje rezervoara - vrednosti, neispravan merač, faktor jedinice, zamrznuta automatika")]
    public async Task MerenjeRezervoara()
    {
        await using var stack = await OpcUaStack.StartAsync(settings: s => s["Integration:OpcUa:Scales:Tank.Temperature"] = "2");
        var gauging = stack.Services.GetRequiredService<ITankGauging>();
        var t1 = stack.Store.Set<Tank>().ToList().First(t => t.Name == "T1"); var t6 = stack.Store.Set<Tank>().ToList().First(t => t.Name == "T6");
        stack.Plant.SetTankVolume("T1", 2_500_000);
        var reading = await gauging.ReadAsync(t1);
        Eq(2_500_000m, reading.VolumeL); Eq(6000m, reading.LevelMm); Eq(37m, reading.TemperatureC, "temperatura sa faktorom 2:"); True(reading.Density15 > 700, "gustina");
        // Ekran Zalihe čita sve rezervoare preko istog priključka.
        var overview = await stack.Run(sp => sp.GetRequiredService<StockService>().OverviewAsync());
        Eq(2_500_000m, overview.First(o => o.TankId == t1.Id).MeasuredL!.Value);

        // Neispravan merač jednog rezervoara: greška kaže koji rezervoar i koji signal; drugi rezervoari se čitaju.
        stack.Plant.SetQuality(new DeviceRef(DeviceKind.Tank, "T1"), "Level", StatusCode.BadSensorFailure);
        var bad = await Assert.ThrowsAsync<TmsException>(() => gauging.ReadAsync(t1));
        Eq(503, bad.StatusCode); True(bad.Message.Contains("T1") && bad.Message.Contains("Level") && bad.Message.Contains("BadSensorFailure"), bad.Message);
        True((await gauging.ReadAsync(t6)).VolumeL > 0, "drugi rezervoar se ne čita");
        // Pregled zaliha ne pada zbog jednog merača: taj rezervoar ostaje sa knjiženim stanjem i razlogom, ostali sa merenjem.
        var partial = await stack.Run(sp => sp.GetRequiredService<StockService>().OverviewAsync());
        var broken = partial.First(o => o.TankId == t1.Id);
        True(broken is { MeasuredL: null, DifferenceL: null, LevelMm: null } && broken.BookedL > 0 && broken.MeasurementError!.Contains("BadSensorFailure"), $"rezervoar sa neispravnim meračem u pregledu: {broken}");
        True(partial.Where(o => o.TankId != t1.Id).All(o => o.MeasuredL is not null && o.MeasurementError is null), "ostali rezervoari su ostali bez merenja");
        stack.Plant.SetQuality(new DeviceRef(DeviceKind.Tank, "T1"), "Level", StatusCode.Good);

        // Server odgovara, ali automatika stoji: podaci nisu živi i po njima se ne meri.
        stack.Plant.Frozen = true;
        await Until(() => stack.OpcUa.Problem() is not null, "servis vidi da automatika stoji", seconds: 10);
        var frozen = await Assert.ThrowsAsync<TmsException>(() => gauging.ReadAsync(t1));
        True(frozen.Message.Contains("T1") && frozen.Message.Contains("Plant.Heartbeat"), frozen.Message);
        True(!stack.OpcUa.Status.DataAlive && stack.OpcUa.Status.State == "Connected", "stanje ne razlikuje vezu od živih podataka");
        var none = await stack.Run(sp => sp.GetRequiredService<StockService>().OverviewAsync());
        True(none.Count > 10 && none.All(o => o.MeasuredL is null && o.MeasurementError is { Length: > 0 }) && none.Any(o => o.BookedL > 0), "pregled zaliha bez živih podataka");
        stack.Plant.Frozen = false;
        await Until(() => stack.OpcUa.Problem() is null, "automatika ponovo živa");
        Eq(2_500_000m, (await gauging.ReadAsync(t1)).VolumeL);
    }

    [Fact(DisplayName = "OPC UA: železnička vaga - mirno očitavanje, nemirna vaga, vaga bez signala")]
    public async Task Vaga()
    {
        await using var stack = await OpcUaStack.StartAsync();
        var scale = stack.Services.GetRequiredService<IRailScale>(); var wagon = new TransportUnit { RegistrationNumber = "proba" };
        stack.Plant.SetScale(78_420, stable: true);
        Eq(78_420m, await scale.ReadAsync(wagon));
        stack.Plant.SetScale(78_900, stable: false);
        var moving = await Assert.ThrowsAsync<TmsException>(() => scale.ReadAsync(wagon));
        Eq(409, moving.StatusCode); Assert.Contains("nije mirna", moving.Message);
        stack.Plant.SetScale(78_900, stable: true);
        stack.Plant.SetQuality(OpcUaPlant.Scale, "Weight", StatusCode.BadNoCommunication);
        var silent = await Assert.ThrowsAsync<TmsException>(() => scale.ReadAsync(wagon));
        Eq(503, silent.StatusCode); True(silent.Message.Contains("BadNoCommunication") && silent.Message.Contains("ručno"), silent.Message);
    }

    [Fact(DisplayName = "OPC UA: očitavanja koja servis odbije ostaju u dnevniku uređaja; stara očitavanja se ne ponavljaju posle povezivanja")]
    public async Task OdbijenaOcitavanja()
    {
        // Pre nego što se servis poveže, na čitaču već stoji kartica od ranije: to nije događaj.
        await using var stack = await OpcUaStack.StartAsync(plantSetup: p => p.PresentCard(Entry, "TAG-1001"));
        await Task.Delay(800);
        True(!stack.Log(LogCategory.Device).Any(), "staro očitavanje je obrađeno kao novo: " + string.Join(" | ", stack.Log(LogCategory.Device)));

        stack.Plant.PresentCard(Entry, "NEMA-TAKVE");
        await stack.UntilStore(() => stack.Log(LogCategory.Device).Any(m => m.Contains("NEMA-TAKVE") && m.Contains("Kartica nije dodeljena nijednom vozilu")), "nepoznata kartica u dnevniku");
        // Vozilo koje nije pozvano: servis sam upisuje razlog; rampa ostaje spuštena.
        stack.Plant.PresentCard(Entry, "TAG-1001");
        await stack.UntilStore(() => stack.Log(LogCategory.Device).Any(m => m.Contains("NI 123-AA nije predviđeno za ulaz")), "nepozvano vozilo u dnevniku");
        stack.Plant.ReadPlate("XX 000-XX");
        await stack.UntilStore(() => stack.Log(LogCategory.Device).Any(m => m.Contains("Kamera na ulazu") && m.Contains("XX 000-XX")), "nepoznata registracija u dnevniku");
        Eq(0u, stack.Plant.Get(Entry, "OpenSeq"), "rampa je otvorena bez razloga:");
        True(stack.Store.Set<LogEntry>().Where(l => l.Category == LogCategory.Device).ToList().All(l => l.Operator == "automatika"), "zapis ne kaže da ga je izazvala automatika");
    }

    [Fact(DisplayName = "OPC UA: priključci u simulaciji ne prave vezu; mešovit režim radi; bez adrese servera servis se ne pokreće")]
    public async Task Rezimi()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
        using (var simulated = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider())
        {
            True(simulated.GetService<OpcUaPlant>() is null && simulated.GetService<IOpcUaLink>() is null, "u simulaciji je napravljena OPC UA veza");
            True(simulated.GetRequiredService<ITankGauging>() is SimulatedTankGauging, "simulacija rezervoara");
        }
        // Samo rezervoari preko OPC UA, sve ostalo simulirano: tako se priključci prebacuju jedan po jedan.
        await using (var mixed = await OpcUaStack.StartAsync(settings: s => { s["Integration:PresetController"] = "Simulation"; s["Integration:FieldDevices"] = "Simulation"; s["Integration:RailScale"] = "Simulation"; }))
        {
            True(mixed.Services.GetRequiredService<IPresetController>() is SimulatedPresetController && mixed.Services.GetRequiredService<ITankGauging>() is OpcUaTankGauging, "mešovit režim");
            True(mixed.OpcUa.Status.Ports.SequenceEqual(new[] { "TankGauging" }), "priključci na OPC UA: " + string.Join(",", mixed.OpcUa.Status.Ports));
            mixed.Plant.SetTankVolume("T6", 1_234_000);
            Eq(1_234_000m, (await mixed.Services.GetRequiredService<ITankGauging>().ReadAsync(mixed.Store.Set<Tank>().ToList().First(t => t.Name == "T6"))).VolumeL);
        }
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => OpcUaStack.StartAsync(settings: s => s["Integration:OpcUa:EndpointUrl"] = "", connect: false));
        Assert.Contains("Integration:OpcUa:EndpointUrl", missing.Message);
    }
}
