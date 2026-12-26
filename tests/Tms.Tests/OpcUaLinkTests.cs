using LibUA.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Tms.Infrastructure.OpcUa;
using Tms.PlantEmulator;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Zajedničko za testove nad probnim OPC UA serverom: čekanje na uslov i malo postrojenje.</summary>
public static class OpcUaSupport
{
    public static readonly DeviceRef Arm1 = new(DeviceKind.Arm, "FKIC A1L-1"), TankT1 = new(DeviceKind.Tank, "T1"), BayA1L = new(DeviceKind.Bay, "A1L");

    public static PlantLayout SmallLayout() => new()
    {
        Arms = { new("FKIC A1L-1", "T1"), new("FKIC A1L-2", "T1") },
        Tanks = { new("T1", 5_000_000, 3_000_000, 835), new("T6", 5_000_000, 2_000_000, 745) },
        Bays = { "A1L" },
    };

    /// <summary>Čeka da uslov postane tačan; mreža i takt probnog postrojenja nisu trenutni.</summary>
    public static async Task Until(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline) { if (condition()) return; await Task.Delay(40); }
        Assert.Fail($"Nije se desilo za {seconds} s: {what}");
    }

    public static OpcUaOptions Options(EmulatedPlant plant) => new()
    {
        EndpointUrl = $"opc.tcp://localhost:{plant.Port}", RequestTimeoutMs = 2000, CommandTimeoutMs = 2000, ReconnectMaxSeconds = 1, PublishingIntervalMs = 100, HeartbeatTimeoutSeconds = 3
    };

    public static async Task<WorkstationOpcUaLink> Connect(OpcUaOptions options, bool wait = true)
    {
        var link = new WorkstationOpcUaLink(options, NullLoggerFactory.Instance);
        await link.StartAsync();
        if (wait) await Until(() => link.Status.State == LinkState.Connected, $"povezivanje ({link.Status.LastError})");
        return link;
    }
}

/// <summary>
/// OPC UA veza nad probnim serverom, pravim protokolom preko mreže. Server je napisan drugom bibliotekom od klijenta,
/// pa ovi testovi proveravaju i da se dve nezavisne implementacije protokola razumeju.
/// </summary>
public class OpcUaLinkTests
{
    private static string Node(DeviceRef device, string signal) => new SignalMap(new OpcUaOptions()).NodeId(device, signal);

    [Fact(DisplayName = "OPC UA veza: čitanje sa kvalitetom, upis u tipu čvora, odbijen upis, praćenje promena")]
    public async Task CitanjeUpisPracenje()
    {
        using var plant = new EmulatedPlant(OpcUaSupport.SmallLayout()); plant.Start(0);
        var link = await OpcUaSupport.Connect(OpcUaSupport.Options(plant));
        try
        {
            // Čitanje: tipovi, kvalitet, vreme; čvor koga nema se vidi kao loš kvalitet, ne kao pad čitanja.
            plant.SetQuality(OpcUaSupport.TankT1, "Temperature", StatusCode.BadSensorFailure);
            var read = await link.ReadAsync(new[] { Node(OpcUaSupport.TankT1, "Volume"), Node(OpcUaSupport.Arm1, "Connected"), Node(OpcUaSupport.TankT1, "Temperature"), "ns=2;s=Nema.Takvog" });
            True(read[0] is { Good: true, Value: 3_000_000d } && read[0].ServerUtc > DateTime.UtcNow.AddMinutes(-1), $"zapremina: {read[0]}");
            True(read[1] is { Good: true, Value: true }, $"veza ruke: {read[1]}");
            True(!read[2].Good && read[2].StatusText == "BadSensorFailure", $"neispravan merač: {read[2].StatusText}");
            True(!read[3].Good && read[3].StatusText == "BadNodeIdUnknown", $"nepostojeći čvor: {read[3].StatusText}");

            // Upis: servis radi sa decimal i int, a čvorovi su Double, Int32, UInt32 i String; veza prevodi u tip čvora.
            await link.WriteAsync(new KeyValuePair<string, object>[]
            {
                new(Node(OpcUaSupport.Arm1, "CmdPreset"), 8000.5m), new(Node(OpcUaSupport.Arm1, "CmdRecipe"), 12L), new(Node(OpcUaSupport.Arm1, "TicketAck"), 7),
                new(Node(OpcUaSupport.Arm1, "CmdReference"), "U-000001-1-abc123"),
            });
            True(plant.Get(OpcUaSupport.Arm1, "CmdPreset") is 8000.5d && plant.Get(OpcUaSupport.Arm1, "CmdRecipe") is 12 && plant.Get(OpcUaSupport.Arm1, "TicketAck") is 7u
                && plant.Get(OpcUaSupport.Arm1, "CmdReference") is "U-000001-1-abc123", "upisane vrednosti nisu stigle u tipu čvora");
            // Odbijen upis je greška sa razlogom servera, ne tihi neuspeh.
            var readOnly = await Assert.ThrowsAsync<OpcUaLinkException>(() => link.WriteAsync(new KeyValuePair<string, object>[] { new(Node(OpcUaSupport.Arm1, "State"), 2) }));
            Assert.Contains("BadNotWritable", readOnly.Message);
            var missing = await Assert.ThrowsAsync<OpcUaLinkException>(() => link.WriteAsync(new KeyValuePair<string, object>[] { new("ns=2;s=Nema.Takvog", 1) }));
            Assert.Contains("BadNodeIdUnknown", missing.Message);
            var tooBig = await Assert.ThrowsAsync<OpcUaLinkException>(() => link.WriteAsync(new KeyValuePair<string, object>[] { new(Node(OpcUaSupport.Arm1, "CmdRecipe"), 5_000_000_000L) }));
            Assert.Contains("ne može u čvor", tooBig.Message);
            await Assert.ThrowsAsync<OpcUaLinkException>(() => link.ReadAsync(new[] { "ovo nije adresa" }));

            // Praćenje: trenutna vrednost je poznata odmah, a promene stižu same. (Vaga je signal koji probna automatika sama ne menja.)
            var weight = Node(OpcUaPlant.Scale, "Weight");
            var seen = new List<object?>();
            link.Changed += (id, value) => { if (id == weight) lock (seen) seen.Add(value.Value); };
            plant.SetScale(41_000, stable: true);
            link.Watch(new[] { weight, "ns=2;s=Nema.Takvog" });
            await OpcUaSupport.Until(() => link.Cached(weight) is { Good: true, Value: 41_000d }, "početna vrednost praćenog čvora");
            True(link.Cached("ns=2;s=Nema.Takvog") is { Good: false }, "čvor koga nema nije označen kao neupotrebljiv");
            plant.SetScale(41_250, stable: true);
            await OpcUaSupport.Until(() => link.Cached(weight) is { Value: 41_250d }, "promena praćenog čvora");
            plant.SetQuality(OpcUaPlant.Scale, "Weight", StatusCode.BadDeviceFailure);
            await OpcUaSupport.Until(() => link.Cached(weight) is { Good: false }, "promena kvaliteta praćenog čvora");
            lock (seen) True(seen.Contains(41_000d) && seen.Contains(41_250d), $"rukovalac promene nije dobio vrednosti: {string.Join(",", seen)}");
        }
        finally { await link.StopAsync(); }
    }

    [Fact(DisplayName = "OPC UA veza: posle prekida se sama vraća, praćenje se obnavlja, a stare vrednosti ne važe dok veze nema")]
    public async Task PrekidIPovratak()
    {
        using var plant = new EmulatedPlant(OpcUaSupport.SmallLayout()); plant.Start(0);
        var link = await OpcUaSupport.Connect(OpcUaSupport.Options(plant));
        try
        {
            var states = new List<LinkState>(); link.StateChanged += s => { lock (states) states.Add(s); };
            var volume = Node(OpcUaSupport.TankT1, "Volume");
            link.Watch(new[] { volume });
            await OpcUaSupport.Until(() => link.Cached(volume) is { Good: true }, "početna vrednost");

            plant.Unplug();
            await OpcUaSupport.Until(() => link.Status.State == LinkState.Disconnected, "otkrivanje prekida");
            True(link.Cached(volume) is null, "vrednost od pre prekida se i dalje nudi kao važeća");
            var down = await Assert.ThrowsAsync<OpcUaLinkException>(() => link.ReadAsync(new[] { volume }));
            True(down.NotConnected && link.Status.LastError is { Length: > 0 }, "prekid nema razlog");

            // Dok veze nema, postrojenje radi dalje.
            plant.SetTankVolume("T1", 2_990_000);
            plant.Listen();
            await OpcUaSupport.Until(() => link.Status.State == LinkState.Connected, "ponovno povezivanje");
            await OpcUaSupport.Until(() => link.Cached(volume) is { Good: true, Value: 2_990_000d }, "stanje posle povratka veze");
            plant.SetTankVolume("T1", 2_980_000);
            await OpcUaSupport.Until(() => link.Cached(volume) is { Value: 2_980_000d }, "promena posle povratka veze (praćenje je obnovljeno)");
            lock (states) True(states.SequenceEqual(new[] { LinkState.Disconnected, LinkState.Connected }), $"promene stanja: {string.Join(",", states)}");
        }
        finally { await link.StopAsync(); }
    }

    [Fact(DisplayName = "OPC UA veza: server koji nije pokrenut ne ruši servis; veza se uspostavi kada se pojavi")]
    public async Task ServerSePojaviKasnije()
    {
        using var plant = new EmulatedPlant(OpcUaSupport.SmallLayout()); plant.Start(0); plant.Unplug();
        var link = await OpcUaSupport.Connect(OpcUaSupport.Options(plant), wait: false);
        try
        {
            await Task.Delay(1500);
            True(link.Status is { State: LinkState.Disconnected, LastError.Length: > 0 }, "neuspelo povezivanje nema razlog");
            plant.Listen();
            await OpcUaSupport.Until(() => link.Status.State == LinkState.Connected, "povezivanje kada se server pojavi");
        }
        finally { await link.StopAsync(); }
    }

    [Fact(DisplayName = "OPC UA veza: šifrovan kanal sa korisnikom; pogrešna lozinka i nepoznat sertifikat servera se odbijaju")]
    public async Task SifrovanKanal()
    {
        using var plant = new EmulatedPlant(OpcUaSupport.SmallLayout()); plant.RequireLogin("tms", "Lozinka-Automatike-1"); plant.Start(0);
        var folder = Path.Combine(Path.GetTempPath(), "tms-pki-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            OpcUaOptions Secure(string password, bool trustAny) { var o = OpcUaSupport.Options(plant); o.SecurityPolicy = "Basic256Sha256"; o.Username = "tms"; o.Password = password; o.CertificateFolder = folder; o.TrustAnyServerCertificate = trustAny; return o; }

            // Sertifikat servera nije među onima kojima se veruje: veze nema.
            var untrusted = await OpcUaSupport.Connect(Secure("Lozinka-Automatike-1", trustAny: false), wait: false);
            await Task.Delay(2500);
            True(untrusted.Status.State == LinkState.Disconnected, "servis se povezao sa serverom čiji sertifikat ne poznaje");
            await untrusted.StopAsync();

            // Sertifikat servera se stavi u folder trusted (kako piše u uputstvu): veza se uspostavlja, kanal je šifrovan.
            Directory.CreateDirectory(Path.Combine(folder, "trusted"));
            File.WriteAllBytes(Path.Combine(folder, "trusted", "probni-server.der"), plant.CertificateDer);
            var link = await OpcUaSupport.Connect(Secure("Lozinka-Automatike-1", trustAny: false));
            var read = await link.ReadAsync(new[] { Node(OpcUaSupport.TankT1, "Volume") });
            True(read[0] is { Good: true, Value: 3_000_000d }, "čitanje preko šifrovanog kanala");
            True(Directory.EnumerateFiles(Path.Combine(folder, "own", "certs")).Any(), "sertifikat servisa nije napravljen");
            await link.StopAsync();

            var wrong = await OpcUaSupport.Connect(Secure("pogresna", trustAny: false), wait: false);
            await Task.Delay(2500);
            True(wrong.Status is { State: LinkState.Disconnected, LastError.Length: > 0 }, "pogrešna lozinka je prošla");
            await wrong.StopAsync();
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact(DisplayName = "OPC UA veza: neispravna podešavanja se vide pri pokretanju")]
    public async Task NeispravnaPodesavanja()
    {
        var noAddress = await Assert.ThrowsAsync<InvalidOperationException>(() => new WorkstationOpcUaLink(new OpcUaOptions(), NullLoggerFactory.Instance).StartAsync());
        Assert.Contains("EndpointUrl", noAddress.Message);
        var policy = await Assert.ThrowsAsync<InvalidOperationException>(() => new WorkstationOpcUaLink(new OpcUaOptions { EndpointUrl = "opc.tcp://localhost:1", SecurityPolicy = "Jaka" }, NullLoggerFactory.Instance).StartAsync());
        Assert.Contains("Basic256Sha256", policy.Message);
    }

    [Fact(DisplayName = "mapa signala: obrazac sa oznakom uređaja, oznaka iz podešavanja, puna adresa za izuzetak, faktor jedinice")]
    public void MapaSignala()
    {
        var map = new SignalMap(new OpcUaOptions
        {
            Nodes = { ["Arm.State"] = "ns=3;s=\"DB_TMS\".\"Arm\"[{tag}].\"State\"" },
            Tags = { ["Arm/FKIC A1L-1"] = "1", ["Tank/T1"] = "TK-101" },
            Overrides = { ["Arm/FKIC A1L-2/State"] = "ns=4;i=5001" },
            Scales = { ["Tank.Level"] = 1000m },
        });
        Eq("ns=3;s=\"DB_TMS\".\"Arm\"[1].\"State\"", map.NodeId(OpcUaSupport.Arm1, "State"));
        Eq("ns=2;s=Arm.1.Loaded", map.NodeId(OpcUaSupport.Arm1, "Loaded"), "signal bez obrasca, uređaj sa oznakom:");
        Eq("ns=4;i=5001", map.NodeId(new DeviceRef(DeviceKind.Arm, "FKIC A1L-2"), "State"));
        Eq("ns=3;s=\"DB_TMS\".\"Arm\"[FKIC A2-1].\"State\"", map.NodeId(new DeviceRef(DeviceKind.Arm, "FKIC A2-1"), "State"), "uređaj bez oznake koristi svoj naziv:");
        Eq("ns=2;s=Tank.TK-101.Level", map.NodeId(OpcUaSupport.TankT1, "Level"));
        Eq("ns=2;s=Scale.Weight", map.NodeId(OpcUaPlant.Scale, "Weight"), "uređaj kog ima jedan:");
        Eq(1000m, map.Scale(OpcUaSupport.TankT1, "Level")); Eq(1m, map.Scale(OpcUaSupport.TankT1, "Volume"));
        Assert.Throws<ArgumentException>(() => map.NodeId(OpcUaSupport.Arm1, "NemaTakvogSignala"));
        // Svaki signal iz spiska ima adresu i opis; spisak je ono što se šalje inženjerima automatike.
        True(SignalCatalog.All.All(s => s.Description.Length > 5) && SignalCatalog.All.Select(s => s.Key).Distinct().Count() == SignalCatalog.All.Count, "spisak signala ima rupe ili duplikate");
    }
}
