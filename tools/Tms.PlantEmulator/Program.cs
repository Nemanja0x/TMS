// Probni OPC UA server: glumi sistem automatike terminala, da se servis može isprobati pravim protokolom bez opreme.
//
//   dotnet run --project tools/Tms.PlantEmulator -- --port 4840
//
//   dotnet run --project tools/Tms.PlantEmulator -- --devices      (uređaji koji se povezuju neposredno, docs/oprema.md)
//
// Uređaji (ruke, rezervoari, ostrva) su isti kao u demo podacima servisa; drugi raspored se zadaje fajlom (--layout raspored.json).
// Servis se na njega usmerava podešavanjima Integration:OpcUa:EndpointUrl i prebacivanjem priključaka u produkciju (docs/opc-ua.md).
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.OpcUa;
using Tms.PlantEmulator;

string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

if (args.Contains("--signals"))
{
    // Spisak signala za inženjere automatike: šta servis čita, šta upisuje i u kom tipu.
    Console.WriteLine("| Signal | Tip | Smer | Značenje |\n|---|---|---|---|");
    foreach (var s in SignalCatalog.All) Console.WriteLine($"| `{s.Key}` | {s.Type} | {(s.FromTms ? "servis upisuje" : "servis čita")} | {s.Description} |");
    return;
}

if (args.Contains("--devices"))
{
    // Uređaji koji se povezuju neposredno (docs/oprema.md), svaki na svom portu i samo na ovom računaru.
    var first = int.TryParse(Option("--port"), out var f) ? f : 5020; using var gauge = new EmulatedModbus(); gauge.Float(gauge.Holding, 100, 8450.5f); gauge.Float(gauge.Holding, 102, 17.25f); gauge.Float(gauge.Holding, 110, 2_345_678f);
    using var preset = new EmulatedAccuLoad(); using var asked = new EmulatedScale(false); using var sending = new EmulatedScale(true); using var tls = new EmulatedVeederRoot(); tls.Tanks[1] = new(1_000_000, 5000, 20.5f); tls.Tanks[2] = new(750_000, 3900, 19.5f);
    gauge.Start(first); preset.Start(first + 1); asked.Start(first + 2); sending.Start(first + 3); tls.Start(first + 4);
    Console.WriteLine($"Probni uređaji na 127.0.0.1:\n  {first}  merač nivoa, Modbus TCP: nivo Holding 100, temperatura 102, zapremina 110 (Float32, ABCD)\n  {first + 1}  računar protoka AccuLoad III, ruka 1\n  {first + 2}  vaga MT-SICS, 40120 kg\n  {first + 3}  vaga Toledo continuous, 40120 kg\n  {first + 4}  konzola Veeder-Root TLS, rezervoari 1 i 2\nCtrl+C za kraj.");
    await Task.Delay(Timeout.Infinite); return;
}

var port = int.TryParse(Option("--port"), out var p) ? p : 4840;
var layout = Option("--layout") is { } file ? JsonSerializer.Deserialize<PlantLayout>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })! : DemoLayout();
using var logs = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning).AddSimpleConsole(o => o.SingleLine = true));
using var plant = new EmulatedPlant(layout, logs.CreateLogger("OpcUa"));
if (double.TryParse(Option("--flow"), NumberStyles.Float, CultureInfo.InvariantCulture, out var flow)) plant.FlowLitersPerSecond = flow;
if (Option("--user") is { } user) plant.RequireLogin(user, Option("--password") ?? "");
plant.Start(port);

Console.WriteLine($"Probni OPC UA server radi na opc.tcp://localhost:{plant.Port}");
Console.WriteLine($"  uređaji: {layout.Arms.Count} ruku, {layout.Tanks.Count} rezervoara, {layout.Bays.Count} ostrva; brzina točenja {plant.FlowLitersPerSecond:0} L/s");
Console.WriteLine("  komande: kartica <ulaz|dokumenta|izlaz|ostrvo> <broj> | tablica <registracija> | vaga <kg> [nemirna] | ruka <naziv> <veza|bezveze>");
Console.WriteLine("           stoj | kreni (automatika prestaje/nastavlja da osvežava podatke) | kabl <izvuci|vrati> | stanje | kraj");

while (Console.ReadLine() is { } line)
{
    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (parts.Length == 0) continue;
    try
    {
        switch (parts[0].ToLowerInvariant())
        {
            case "kraj": return;
            case "kartica" when parts.Length >= 3:
                var reader = parts[1].ToLowerInvariant() switch
                {
                    "ulaz" => new DeviceRef(DeviceKind.Gate, "EntryBarrier"), "dokumenta" => new DeviceRef(DeviceKind.Gate, "DocumentDesk"), "izlaz" => new DeviceRef(DeviceKind.Gate, "ExitGate"),
                    _ => new DeviceRef(DeviceKind.Bay, layout.Bays.FirstOrDefault(b => b.Equals(parts[1], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"Nema ostrva {parts[1]}."))
                };
                plant.PresentCard(reader, parts[2]); Console.WriteLine($"  kartica {parts[2]} na čitaču {reader}"); break;
            case "tablica" when parts.Length >= 2: plant.ReadPlate(string.Join(' ', parts.Skip(1))); Console.WriteLine("  registracija očitana"); break;
            case "vaga" when parts.Length >= 2: plant.SetScale(double.Parse(parts[1], CultureInfo.InvariantCulture), parts.Length < 3 || parts[2] != "nemirna"); Console.WriteLine("  vaga postavljena"); break;
            case "ruka" when parts.Length >= 3:
                var name = string.Join(' ', parts.Skip(1).Take(parts.Length - 2));
                plant.SetArmOnline(name, parts[^1] == "veza"); Console.WriteLine($"  računar protoka {name}: {(parts[^1] == "veza" ? "na vezi" : "bez veze")}"); break;
            case "stoj": plant.Frozen = true; Console.WriteLine("  automatika stoji (brojač Plant.Heartbeat se ne menja)"); break;
            case "kreni": plant.Frozen = false; Console.WriteLine("  automatika radi"); break;
            case "kabl" when parts.Length >= 2:
                if (parts[1] == "izvuci") { plant.Unplug(); Console.WriteLine("  server ne prima veze; automatika radi dalje"); } else { plant.Listen(); Console.WriteLine("  server ponovo prima veze"); }
                break;
            case "stanje":
                foreach (var arm in layout.Arms.Where(a => plant.StateOf(a.Name) != ArmState.Idle))
                    Console.WriteLine($"  {arm.Name}: stanje {plant.StateOf(arm.Name)}, {plant.Get(new DeviceRef(DeviceKind.Arm, arm.Name), "Loaded")} / {plant.Get(new DeviceRef(DeviceKind.Arm, arm.Name), "Preset")} L15, {plant.Get(new DeviceRef(DeviceKind.Arm, arm.Name), "Reference")}");
                Console.WriteLine($"  ruke u radu: {layout.Arms.Count(a => plant.StateOf(a.Name) != ArmState.Idle)} od {layout.Arms.Count}; rampa na ulazu otvorena {plant.Get(new DeviceRef(DeviceKind.Gate, "EntryBarrier"), "OpenSeq")} puta");
                break;
            default: Console.WriteLine("  nepoznata komanda"); break;
        }
    }
    catch (Exception ex) { Console.WriteLine($"  greška: {ex.Message}"); }
}
// Bez ulaza sa tastature (pokrenut kao pozadinski proces) server radi dok se proces ne ugasi.
await Task.Delay(Timeout.Infinite);

// Raspored iz demo podataka servisa: iste ruke, rezervoari i ostrva, sa knjiženim stanjem kao početnom zapreminom.
static PlantLayout DemoLayout()
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
    using var sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
    sp.GetRequiredService<IStoreBootstrap>().InitializeAsync().GetAwaiter().GetResult();
    SeedData.Run(sp);
    return PlantLayouts.FromStore(sp.GetRequiredService<ITmsStore>(), sp.GetRequiredService<StockService>());
}

/// <summary>Program ostaje interni, da se u testovima ne sudara sa istoimenom klasom servisa.</summary>
internal partial class Program { }
