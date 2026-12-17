using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Production;
using Tms.Infrastructure.Simulation;

namespace Tms.Infrastructure;

public enum IntegrationMode { Simulation, Production }

/// <summary>Koji port radi u kom režimu. Podrazumevani režim važi za sve, a svaki port se može posebno prebaciti.</summary>
public class IntegrationModes
{
    public Dictionary<string, IntegrationMode> Ports { get; } = new();
    public bool AnySimulated => Ports.Values.Any(m => m == IntegrationMode.Simulation);
}

public static class InfrastructureRegistration
{
    public static readonly string[] PortNames = { "PresetController", "TankGauging", "Erp", "FieldDevices", "Printer", "RailScale" };

    public static IServiceCollection AddTmsInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<TmsOptions>(config.GetSection("Tms"));
        var snapshot = config["Persistence:SnapshotFile"];
        services.AddSingleton(new InMemoryStore(string.IsNullOrWhiteSpace(snapshot) ? null : snapshot));
        services.AddSingleton<ITmsStore>(sp => sp.GetRequiredService<InMemoryStore>());
        services.AddSingleton<IOperationGate, OperationGate>();

        var defaultMode = Enum.Parse<IntegrationMode>(config["Integration:Mode"] ?? "Simulation", true);
        var modes = new IntegrationModes();
        foreach (var port in PortNames)
            modes.Ports[port] = config[$"Integration:{port}"] is { Length: > 0 } v ? Enum.Parse<IntegrationMode>(v, true) : defaultMode;
        services.AddSingleton(modes);
        services.AddSingleton<SimulatedPlant>();

        Add<IPresetController, SimulatedPresetController, OpcUaPresetController>("PresetController");
        Add<ITankGauging, SimulatedTankGauging, OpcUaTankGauging>("TankGauging");
        Add<IErpGateway, SimulatedErpGateway, SapErpGateway>("Erp");
        Add<IFieldDevices, SimulatedFieldDevices, OpcUaFieldDevices>("FieldDevices");
        Add<IDocumentPrinter, SimulatedDocumentPrinter, NetworkDocumentPrinter>("Printer");
        Add<IRailScale, SimulatedRailScale, OpcUaRailScale>("RailScale");
        if (modes.Ports["RailScale"] == IntegrationMode.Simulation) services.AddSingleton<ISimulationHooks, SimulatedArrivals>(); else services.AddSingleton<ISimulationHooks, NoSimulationHooks>();
        services.AddHostedService<FieldLoopService>();
        return services;

        void Add<TPort, TSim, TProd>(string port) where TPort : class where TSim : class, TPort where TProd : class, TPort
        {
            if (modes.Ports[port] == IntegrationMode.Simulation) services.AddSingleton<TPort, TSim>();
            else services.AddSingleton<TPort, TProd>();
        }
    }
}

/// <summary>Takt servisa: pomera simulaciju (ako je uključena) i pokreće periodične provere reda čekanja.</summary>
public class FieldLoopService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly SimulatedPlant _plant;
    private readonly IntegrationModes _modes; private readonly ILogger<FieldLoopService> _log; private readonly InMemoryStore _store;
    public FieldLoopService(IServiceScopeFactory scopes, IOperationGate gate, SimulatedPlant plant, IntegrationModes modes, ILogger<FieldLoopService> log, InMemoryStore store)
    { _scopes = scopes; _gate = gate; _plant = plant; _modes = modes; _log = log; _store = store; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var _ = await _gate.EnterAsync(stoppingToken);
                    using var scope = _scopes.CreateScope();
                    var events = scope.ServiceProvider.GetRequiredService<IFieldEvents>();
                    if (_modes.Ports["PresetController"] == IntegrationMode.Simulation)
                        foreach (var ticket in _plant.Advance(1m)) await events.OnMeterTicketAsync(ticket, stoppingToken);
                    await events.OnTickAsync(stoppingToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log.LogError(ex, "Greška u taktu servisa"); }
            }
        }
        catch (OperationCanceledException) { }
        _store.Flush();
    }
}

/// <summary>Usklađuje simulirano postrojenje sa knjigovodstvenim stanjem pri pokretanju.</summary>
public static class SimulationBootstrap
{
    public static void Sync(IServiceProvider sp, bool freshSeed)
    {
        var store = sp.GetRequiredService<ITmsStore>(); var plant = sp.GetRequiredService<SimulatedPlant>();
        var stock = sp.GetRequiredService<StockService>();
        foreach (var tank in store.Set<Tank>().ToList())
        {
            plant.TankVolumes[tank.Id] = stock.Booked(tank.Id) - stock.Unassigned(tank.Id);
            plant.TankDensities[tank.Id] = store.Find<Material>(tank.MaterialId)?.Density15 ?? 0;
        }
        if (!freshSeed) return;
        // Dve namerne razlike između izmerenog i knjiženog stanja, da poravnanje ima šta da pokaže.
        foreach (var (name, delta) in new[] { ("T1", -350m), ("T6", 120m) })
            if (store.Set<Tank>().FirstOrDefault(t => t.Name == name) is { } t) plant.TankVolumes[t.Id] += delta;
    }
}
