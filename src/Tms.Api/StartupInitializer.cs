using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;

namespace Tms.Api;

/// <summary>
/// Priprema skladišta pre nego što servis počne da prima zahteve: migracije baze, početni podaci, prvi administrator i
/// usklađivanje simulacije sa stanjem skladišta.
///
/// Radi u fazi „pokretanje počinje": pre pozadinskih poslova i pre otvaranja HTTP-a, ali posle javljanja Windows-u da je servis
/// krenuo. Zato baza sme da kasni. Posle ponovnog pokretanja mašine servis često krene pre PostgreSQL-a; da se priprema radi
/// pre javljanja Windows-u, takvo pokretanje bi propalo i servis bi ostao zaustavljen, jer Windows neuspelo pokretanje ne ponavlja.
/// Dok baza nije dostupna pokušaj se ponavlja; ako se ne javi ni posle zadatog vremena, servis se gasi sa greškom, a Windows ga
/// tada pokreće ponovo po oporavku koji podešava Install-TmsService.ps1.
/// </summary>
public sealed class StartupInitializer : IHostedLifecycleService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private readonly IServiceProvider _services; private readonly IConfiguration _config; private readonly IntegrationModes _modes; private readonly ILogger<StartupInitializer> _log;
    public StartupInitializer(IServiceProvider services, IConfiguration config, IntegrationModes modes, ILogger<StartupInitializer> log)
    { _services = services; _config = config; _modes = modes; _log = log; }

    public async Task StartingAsync(CancellationToken ct)
    {
        await InitializeStoreAsync(ct);
        using var scope = _services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITmsStore>();
        await store.BeginAsync(ct);
        var fresh = !store.Set<Company>().Any() && _config.GetValue("Seed:Demo", true);
        if (fresh)
        {
            var language = _config["Seed:Language"] == "sr" ? "sr" : "en";
            SeedData.Run(scope.ServiceProvider, language); DemoTerminal.Run(scope.ServiceProvider, language);
        }
        if (_modes.AnySimulated) SimulationBootstrap.Sync(scope.ServiceProvider, fresh);
        var generated = scope.ServiceProvider.GetRequiredService<UserService>().EnsureInitialSetup(_config["Security:InitialAdminPassword"]);
        await store.CommitAsync(ct);
        if (generated is not null)
            _log.LogWarning("Kreiran je početni korisnik 'admin' sa lozinkom: {Password}  (prikazuje se samo sada; promenite je posle prve prijave)", generated);
    }

    /// <summary>Migracije baze. Nedostupna baza se čeka najviše Persistence:StartupWaitSeconds sekundi (podrazumevano 120); svaka druga greška prekida pokretanje odmah.</summary>
    private Task InitializeStoreAsync(CancellationToken ct) =>
        StoreStartup.InitializeAsync(_services.GetRequiredService<IStoreBootstrap>(), TimeSpan.FromSeconds(_config.GetValue("Persistence:StartupWaitSeconds", 120)), RetryDelay, _log, ct);

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
}
