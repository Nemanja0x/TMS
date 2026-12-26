using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Infrastructure;
using Tms.PlantEmulator;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>
/// Ceo servis (kako se pokreće na serveru) sa priključcima na automatiku u produkciji, nad probnim OPC UA serverom:
/// veza se podiže sa servisom, stanje veze je vidljivo preko API-ja, a ekran zaliha preživljava prekid.
/// </summary>
public class OpcUaApiTests
{
    private const string Key = "kljuc-za-test-automatike";

    private static PlantLayout DemoLayout()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation" }).Build();
        using var sp = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).BuildServiceProvider();
        sp.GetRequiredService<IStoreBootstrap>().InitializeAsync().GetAwaiter().GetResult();
        SeedData.Run(sp);
        return PlantLayouts.FromStore(sp.GetRequiredService<ITmsStore>(), sp.GetRequiredService<StockService>());
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Eq(HttpStatusCode.OK, response.StatusCode, $"{path}:");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task<JsonElement> UntilStatus(HttpClient client, Func<JsonElement, bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20); JsonElement last = default;
        while (DateTime.UtcNow < deadline)
        {
            last = await Get(client, "/api/integration/automation");
            if (condition(last)) return last;
            await Task.Delay(150);
        }
        Assert.Fail($"Nije se desilo za 20 s: {what}; poslednje stanje: {last}");
        return last;
    }

    [Fact(DisplayName = "OPC UA preko HTTP-a: servis se podiže sa vezom ka automatici, stanje veze se vidi, a zalihe ostaju vidljive i bez merenja")]
    public async Task ServisSaAutomatikom()
    {
        using var plant = new EmulatedPlant(DemoLayout()); plant.Start(0);
        using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Seed:Demo", "true").UseSetting("Integration:Mode", "Simulation")
            .UseSetting("Integration:PresetController", "Production").UseSetting("Integration:TankGauging", "Production").UseSetting("Integration:FieldDevices", "Production").UseSetting("Integration:RailScale", "Production")
            .UseSetting("Integration:OpcUa:EndpointUrl", $"opc.tcp://localhost:{plant.Port}").UseSetting("Integration:OpcUa:RequestTimeoutMs", "2000").UseSetting("Integration:OpcUa:ReconnectMaxSeconds", "1")
            .UseSetting("Integration:OpcUa:PublishingIntervalMs", "100").UseSetting("Integration:OpcUa:HeartbeatTimeoutSeconds", "3")
            .UseSetting("Security:InitialAdminPassword", "Probna-Lozinka-Testa-2026")
            .UseSetting("Security:ApiKeys:0:Name", "proba").UseSetting("Security:ApiKeys:0:Key", Key).UseSetting("Security:ApiKeys:0:Permissions:0", "devices"));
        var client = service.CreateClient(); client.DefaultRequestHeaders.Add("X-Api-Key", Key);

        var system = await Get(client, "/api/system");
        Eq("Production", system.GetProperty("ports").GetProperty("TankGauging").GetString()); Eq("Simulation", system.GetProperty("ports").GetProperty("Erp").GetString());
        var up = await UntilStatus(client, s => s.GetProperty("state").GetString() == "Connected" && s.GetProperty("dataAlive").GetBoolean(), "veza sa automatikom");
        True(up.GetProperty("enabled").GetBoolean() && up.GetProperty("ports").GetArrayLength() == 4 && up.GetProperty("problem").ValueKind == JsonValueKind.Null, $"stanje veze: {up}");

        // Zalihe: izmereno stiže iz automatike.
        plant.SetTankVolume("T6", 777_000);
        var tanks = await Get(client, "/api/stock/tanks");
        var t6 = tanks.EnumerateArray().First(t => t.GetProperty("name").GetString() == "T6");
        Eq(777_000m, t6.GetProperty("measuredL").GetDecimal()); True(t6.GetProperty("measurementError").ValueKind == JsonValueKind.Null, "merenje ima grešku bez razloga");

        // Prekid veze: stanje to kaže sa razlogom, a pregled zaliha i dalje vraća knjiženo stanje.
        plant.Unplug();
        var down = await UntilStatus(client, s => s.GetProperty("state").GetString() == "Disconnected", "servis vidi prekid");
        True(!down.GetProperty("dataAlive").GetBoolean() && down.GetProperty("problem").GetString()!.Contains("Nema veze sa sistemom automatike"), $"stanje bez veze: {down}");
        var without = await Get(client, "/api/stock/tanks");
        True(without.EnumerateArray().All(t => t.GetProperty("measuredL").ValueKind == JsonValueKind.Null && t.GetProperty("measurementError").GetString()!.Contains("Nema veze"))
            && without.EnumerateArray().Any(t => t.GetProperty("bookedL").GetDecimal() > 0), "pregled zaliha bez veze");

        plant.Listen();
        await UntilStatus(client, s => s.GetProperty("state").GetString() == "Connected" && s.GetProperty("dataAlive").GetBoolean(), "povratak veze");
        Eq(777_000m, (await Get(client, "/api/stock/tanks")).EnumerateArray().First(t => t.GetProperty("name").GetString() == "T6").GetProperty("measuredL").GetDecimal());
    }

    [Fact(DisplayName = "OPC UA preko HTTP-a: dok su svi priključci u simulaciji, veze ka automatici nema ni u planu")]
    public async Task BezAutomatike()
    {
        using var service = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("Persistence:Provider", "Memory").UseSetting("Persistence:SnapshotFile", "").UseSetting("Integration:Mode", "Simulation")
            .UseSetting("Security:InitialAdminPassword", "Probna-Lozinka-Testa-2026")
            .UseSetting("Security:ApiKeys:0:Name", "proba").UseSetting("Security:ApiKeys:0:Key", Key).UseSetting("Security:ApiKeys:0:Permissions:0", "devices"));
        var client = service.CreateClient(); client.DefaultRequestHeaders.Add("X-Api-Key", Key);
        var status = await Get(client, "/api/integration/automation");
        True(!status.GetProperty("enabled").GetBoolean() && status.GetProperty("state").GetString() == "Disabled", $"stanje: {status}");
    }
}
