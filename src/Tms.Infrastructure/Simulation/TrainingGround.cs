using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure.Simulation;

/// <summary>
/// Probni terminali za vežbe. Svaki je poseban skup službi sa svojim skladištem u memoriji i simuliranim priključcima, bez ijednog
/// pozadinskog posla, pa sa pravim skladištem, opremom i drugim sistemima nema nijednu zajedničku vezu.
/// </summary>
public sealed class TrainingGround : ITrainingGround, IDisposable
{
    private readonly IConfiguration _config; private readonly IntegrationModes _modes; private readonly TimeProvider _clock; private readonly ILoggerFactory _logs; private readonly ConcurrentDictionary<int, TrainingSession> _sessions = new();
    public TrainingGround(IConfiguration config, IntegrationModes modes, TimeProvider clock, ILoggerFactory logs) { _config = config; _modes = modes; _clock = clock; _logs = logs; }

    /// <summary>AI model ne dira opremu ni podatke, pa jedini sme da bude pravi.</summary>
    public string? Refusal() => _modes.Ports.Any(p => p.Key != "Assistant" && p.Value == IntegrationMode.Production) ? "Vežbe rade samo na servisu koji je ceo u simulaciji. Ovaj servis je povezan sa pravom opremom ili sistemima, pa za obuku instalirajte poseban." : null;

    public TrainingSession Open(int userId, string person, string language)
    {
        if (Refusal() is { } reason) throw TmsException.Conflict(reason);
        var settings = new Dictionary<string, string?> { ["Integration:Mode"] = "Simulation", ["Persistence:Provider"] = "Memory" };
        foreach (var port in InfrastructureRegistration.PortNames) settings[$"Integration:{port}"] = "Simulation";
        // Prenose se samo poslovna podešavanja; adrese, ključevi i fajlovi pravog servisa ovde ne postoje.
        foreach (var section in new[] { "Tms", "Printing" }) foreach (var x in _config.GetSection(section).AsEnumerable()) if (x.Value is not null) settings[x.Key] = x.Value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddSingleton(_logs).AddSingleton(typeof(ILogger<>), typeof(Logger<>)).AddOptions().AddSingleton<IConfiguration>(config).AddTmsApplication().AddTmsInfrastructure(config).AddSingleton(_clock);
        var provider = services.BuildServiceProvider();
        try
        {
            using var scope = provider.CreateScope(); var sp = scope.ServiceProvider; var store = sp.GetRequiredService<ITmsStore>(); var english = language == "en";
            SeedData.Run(sp, english ? "en" : "sr"); SimulationBootstrap.Sync(sp, false); provider.GetRequiredService<SimulatedPlant>().Settings.FlowLitersPerSecond = 200m;
            sp.GetRequiredService<TerminalService>().Save(new TerminalSettings { Name = english ? "Training terminal" : "Terminal za vežbe", Currency = "EUR", DocumentLanguage = english ? "en" : "sr" });
            var role = store.Add(new Role { Name = english ? "Trainee" : "Polaznik", Permissions = TrainingService.Rights.ToList() }); var names = person.Split(' ', 2);
            var user = store.Add(new User { Username = "vezba", FirstName = names[0], LastName = names.Length > 1 ? names[1] : "", RoleId = role.Id, PasswordChangedUtc = _clock.GetUtcNow().UtcDateTime });
            return new Session(provider) { UserId = userId, Person = person, Language = english ? "en" : "sr", TraineeId = user.Id, LastUsedUtc = _clock.GetUtcNow().UtcDateTime };
        }
        catch { provider.Dispose(); throw; }
    }
    public void Keep(TrainingSession session) => _sessions[session.RunId] = session;
    public TrainingSession? Find(int runId) => _sessions.GetValueOrDefault(runId);
    public IReadOnlyList<TrainingSession> All() => _sessions.Values.ToList();
    public void Close(int runId) { if (_sessions.TryRemove(runId, out var s)) s.Dispose(); }
    public void Dispose() { foreach (var id in _sessions.Keys.ToList()) Close(id); }

    public async Task AdvanceAsync(TrainingSession session, decimal seconds, CancellationToken ct = default)
    {
        foreach (var ticket in session.Services.GetRequiredService<SimulatedPlant>().Advance(seconds)) await RunAsync(e => e.OnMeterTicketAsync(ticket, ct));
        await RunAsync(e => e.OnTickAsync(ct));
        async Task RunAsync(Func<IFieldEvents, Task> operation)
        {
            using var scope = session.Services.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); await store.BeginAsync(ct);
            try { await operation(scope.ServiceProvider.GetRequiredService<IFieldEvents>()); await store.CommitAsync(ct); } catch { await store.RollbackAsync(CancellationToken.None); throw; }
        }
    }

    private sealed class Session : TrainingSession
    {
        private readonly ServiceProvider _provider; private readonly SimulatedPlant _plant;
        public Session(ServiceProvider provider) { _provider = provider; _plant = provider.GetRequiredService<SimulatedPlant>(); }
        public override IServiceProvider Services => _provider;
        public override IReadOnlyList<TrainingFlow> Flows() => _plant.Runs.Select(r => new TrainingFlow(r.Key, r.Value.Authorization.Reference, r.Value.Loaded, r.Value.Target(_plant.Settings))).ToList();
        public override void Fail(int armId, string fault, bool invalidMeasurement) { if (_plant.Runs.TryGetValue(armId, out var run)) { run.Fault = fault; run.MeasurementInvalid = invalidMeasurement; } }
        public override void Dispose() => _provider.Dispose();
    }
}
