using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;
using Microsoft.EntityFrameworkCore;
using Tms.Infrastructure.Persistence;
using Tms.Infrastructure.Persistence.Postgres;
using Tms.Infrastructure.Devices;
using Tms.Infrastructure.OpcUa;
using Tms.Infrastructure.Production;
using Tms.Infrastructure.Simulation;

namespace Tms.Infrastructure;

public enum IntegrationMode { Simulation, Production }

/// <summary>Koji port radi u kom režimu. Podrazumevani režim važi za sve, a svaki port se može posebno prebaciti.</summary>
public class IntegrationModes : IPortModes
{
    public bool Live(string port) => Ports.TryGetValue(port, out var mode) && mode == IntegrationMode.Production;
    public Dictionary<string, IntegrationMode> Ports { get; } = new();
    public bool AnySimulated => Ports.Values.Any(m => m == IntegrationMode.Simulation);
}

public static class InfrastructureRegistration
{
    public static readonly string[] PortNames = { "PresetController", "TankGauging", "Erp", "FieldDevices", "Printer", "RailScale", "Webhook", "Email", "Excise", "DeliveryNotes", "Assistant" };

    public static IServiceCollection AddTmsInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<TmsOptions>(config.GetSection("Tms"));
        // Niz iz podešavanja se inače dodaje na podrazumevani, pa bi dva koloseka postala četiri.
        services.PostConfigure<TmsOptions>(o => { if (config.GetSection("Tms:RailTrackPlaces").Get<int[]>() is { Length: > 0 } places) o.RailTrackPlaces = places; });
        services.Configure<SecurityOptions>(config.GetSection("Security"));
        services.Configure<KioskOptions>(config.GetSection("Kiosk"));
        services.AddScoped<KioskService>();
        // Skladište: "Memory" (podrazumevano, za simulaciju i razvoj) ili "Postgres".
        if (string.Equals(config["Persistence:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase))
        {
            var connection = config.GetConnectionString("Tms");
            if (string.IsNullOrWhiteSpace(connection)) throw new InvalidOperationException("Za Persistence:Provider = Postgres mora se zadati ConnectionStrings:Tms.");
            services.AddDbContext<TmsDbContext>(o => o.UseNpgsql(connection).UseSnakeCaseNamingConvention());
            services.AddScoped<ITmsStore, EfStore>();
            services.AddSingleton<IStoreBootstrap, EfBootstrap>();
        }
        else
        {
            var snapshot = config["Persistence:SnapshotFile"];
            services.AddSingleton(new InMemoryStore(string.IsNullOrWhiteSpace(snapshot) ? null : snapshot));
            services.AddSingleton<ITmsStore>(sp => sp.GetRequiredService<InMemoryStore>());
            services.AddSingleton<IStoreBootstrap>(sp => sp.GetRequiredService<InMemoryStore>());
        }
        services.AddSingleton<IOperationGate, OperationGate>();

        var defaultMode = Enum.Parse<IntegrationMode>(config["Integration:Mode"] ?? "Simulation", true);
        var modes = new IntegrationModes();
        foreach (var port in PortNames)
            modes.Ports[port] = config[$"Integration:{port}"] is { Length: > 0 } v ? Enum.Parse<IntegrationMode>(v, true) : defaultMode;
        services.AddSingleton(modes).AddSingleton<IPortModes>(modes);
        services.AddSingleton<DeviceHub>().AddSingleton<IDeviceGateway>(sp => sp.GetRequiredService<DeviceHub>());
        services.AddSingleton<SimulatedPlant>(); services.AddSingleton<ITrainingGround>(sp => new TrainingGround(config, modes, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>()));

        Add<IPresetController, SimulatedPresetController, OpcUaPresetController>("PresetController");
        Add<ITankGauging, SimulatedTankGauging, OpcUaTankGauging>("TankGauging");
        Add<IErpGateway, SimulatedErpGateway, SapErpGateway>("Erp");
        Add<IFieldDevices, SimulatedFieldDevices, OpcUaFieldDevices>("FieldDevices");
        Add<IDocumentPrinter, SimulatedDocumentPrinter, NetworkDocumentPrinter>("Printer");
        Add<IExciseGateway, SimulatedExciseGateway, NationalExciseGateway>("Excise");
        Add<IDeliveryNoteGateway, SimulatedDeliveryNotes, EOtpremnicaGateway>("DeliveryNotes"); if (modes.Ports["DeliveryNotes"] == IntegrationMode.Simulation) services.AddSingleton(sp => (sp.GetRequiredService<IDeliveryNoteGateway>() as IDeliveryNoteTrial)!);
        services.Configure<DeliveryNoteOptions>(config.GetSection("DeliveryNotes")); services.AddSingleton<IEmcsGateway, NationalEmcsGateway>().AddSingleton<DeliveryNotePump>(); Work<DeliveryNoteLoop>();
        Add<IWebhookSender, SimulatedWebhookSender, HttpWebhookSender>("Webhook");
        Add<IEmailSender, SimulatedEmailSender, SmtpEmailSender>("Email");
        services.Configure<PrintingOptions>(config.GetSection("Printing")); services.Configure<WebhookOptions>(config.GetSection("Webhooks")); services.Configure<EmailOptions>(config.GetSection("Email"));
        Add<IAssistantModel, SimulatedAssistantModel, AnthropicAssistantModel>("Assistant");
        services.Configure<AssistantOptions>(config.GetSection("Assistant")); services.AddSingleton<AssistantPump>(); Work<AssistantLoop>();
        services.AddSingleton<OutboundPump>();
        Work<OutboundLoop>();
        Add<IRailScale, SimulatedRailScale, OpcUaRailScale>("RailScale");
        if (modes.Ports["RailScale"] == IntegrationMode.Simulation) services.AddSingleton<ISimulationHooks, SimulatedArrivals>(); else services.AddSingleton<ISimulationHooks, NoSimulationHooks>();
        // Priključci na sistem automatike dele jednu OPC UA vezu. Ona se pravi samo ako je bar jedan od njih u produkciji.
        if (OpcUaPlant.AutomationPorts.Any(port => modes.Ports[port] == IntegrationMode.Production))
        {
            var opcUa = config.GetSection("Integration:OpcUa").Get<OpcUaOptions>() ?? new OpcUaOptions();
            services.AddSingleton(opcUa);
            services.AddSingleton<SignalMap>();
            services.TryAddSingleton<IOpcUaLink>(sp => new PlantLink(opcUa.EndpointUrl.Trim().Length == 0 ? null : ActivatorUtilities.CreateInstance<WorkstationOpcUaLink>(sp), sp.GetRequiredService<DeviceHub>()));
            services.AddSingleton<FieldOperations>();
            services.AddSingleton<OpcUaPlant>();
            services.AddSingleton(new ActiveWork(typeof(OpcUaPlant)));
        }
        Work<FieldLoopService>();
        // Rad bez prekida: uloga servera, veza sa centrom i spisak za rad bez sistema.
        services.Configure<AvailabilityOptions>(config.GetSection("Availability")); services.Configure<CenterOptions>(config.GetSection("Center"));
        if (config.GetValue("Availability:Standby", false))
        {
            if (!string.Equals(config["Persistence:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Rezervni server (Availability:Standby) traži PostgreSQL.");
            services.TryAddSingleton<INodeLease>(new PostgresNodeLease(config.GetConnectionString("Tms")!));
        }
        services.TryAddSingleton<INodeExit, ProcessExit>(); services.AddSingleton<NodeHost>().AddHostedService(sp => sp.GetRequiredService<NodeHost>());
        services.TryAddSingleton<ICenterClient, HttpCenterClient>(); services.AddSingleton<CenterPump>();
        if (!string.IsNullOrWhiteSpace(config["Center:Url"])) Work<CenterLoop>();
        services.AddSingleton<OutageLoop>(); if (!string.IsNullOrWhiteSpace(config["Availability:OutageFolder"])) services.AddSingleton(new ActiveWork(typeof(OutageLoop)));
        return services;

        void Work<T>() where T : class, IHostedService { services.AddSingleton<T>(); services.AddSingleton(new ActiveWork(typeof(T))); }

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
    private readonly IntegrationModes _modes; private readonly ILogger<FieldLoopService> _log; private readonly IStoreBootstrap _bootstrap;
    public FieldLoopService(IServiceScopeFactory scopes, IOperationGate gate, SimulatedPlant plant, IntegrationModes modes, ILogger<FieldLoopService> log, IStoreBootstrap bootstrap)
    { _scopes = scopes; _gate = gate; _plant = plant; _modes = modes; _log = log; _bootstrap = bootstrap; }

    /// <summary>Jedna poslovna operacija u svom opsegu i svojoj transakciji.</summary>
    private async Task RunAsync(Func<IFieldEvents, Task> operation, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITmsStore>();
        await store.BeginAsync(ct);
        try { await operation(scope.ServiceProvider.GetRequiredService<IFieldEvents>()); await store.CommitAsync(ct); }
        catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }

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
                    if (_modes.Ports["PresetController"] == IntegrationMode.Simulation)
                        foreach (var ticket in _plant.Advance(1m))
                        {
                            // Svaki merni listić je zasebna operacija: greška u jednom ne poništava ostale.
                            try { await RunAsync(e => e.OnMeterTicketAsync(ticket, stoppingToken), stoppingToken); }
                            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Greška pri obradi mernog listića {Reference}", ticket.Reference); }
                        }
                    await RunAsync(e => e.OnTickAsync(stoppingToken), stoppingToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log.LogError(ex, "Greška u taktu servisa"); }
            }
        }
        catch (OperationCanceledException) { }
        _bootstrap.Flush();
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
        // Simulirani računari protoka ne pamte stanje preko ponovnog pokretanja: odobrenja koja su ostala otvorena
        // zatvaraju se, a nalog se vraća u stanje iz kog se točenje može ponoviti.
        foreach (var auth in store.Set<MeterAuthorization>().Where(a => a.Open).ToList())
        {
            auth.Open = false;
            if (store.Find<Shipment>(auth.ShipmentId) is not { } shipment) continue;
            foreach (var seg in shipment.Segments.Where(x => x.Status == SegmentStatus.Active)) seg.Status = seg.LoadedQuantity > 0 ? SegmentStatus.Partial : SegmentStatus.Pending;
            if (shipment.Status == ShipmentStatus.InProgress) shipment.Status = shipment.Segments.Any(x => x.LoadedQuantity > 0) ? ShipmentStatus.PartiallyLoaded : ShipmentStatus.Created;
            foreach (var entry in store.Set<QueueEntry>().Where(e => e.ShipmentId == shipment.Id && e.Status == QueueStatus.Loading).ToList()) entry.Status = QueueStatus.AtBay;
            store.Add(new LogEntry { AtUtc = DateTime.UtcNow, Category = LogCategory.System, ShipmentId = shipment.Id, Message = $"Servis je ponovo pokrenut tokom točenja {auth.Reference}; odobrenje je zatvoreno bez mernog listića." });
        }
        if (!freshSeed) return;
        // Namerne razlike između izmerenog i knjiženog stanja, da poravnanje ima šta da pokaže.
        foreach (var (name, delta) in new[] { ("T1", -350m), ("T2", -1190m), ("T6", 120m) })
            if (store.Set<Tank>().FirstOrDefault(t => t.Name == name) is { } t) plant.TankVolumes[t.Id] += delta;
    }
}
