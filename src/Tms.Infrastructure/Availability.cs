using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>Priprema skladišta (migracije, početni podaci); radi je samo server koji preuzima posao.</summary>
public interface IActivation { Task RunAsync(CancellationToken ct); }
/// <summary>Pozadinski posao koji sme da radi samo na aktivnom serveru.</summary>
public record ActiveWork(Type Type);
/// <summary>Gasi proces tako da ga sistem ponovo pokrene; pokrenut ponovo, server čeka kao rezervni.</summary>
public interface INodeExit { void Exit(string reason); }
public class ProcessExit : INodeExit { public void Exit(string reason) => Environment.Exit(3); }

/// <summary>
/// Odlučuje kada ovaj server radi. Sam: priprema skladište i pokreće poslove pri pokretanju. U paru: čeka zakup posla u bazi,
/// pa tek onda priprema skladište i pokreće poslove. Ko izgubi zakup gasi se ceo, da ne ostane napola u poslu.
/// </summary>
public sealed class NodeHost : IHostedLifecycleService
{
    private readonly IServiceProvider _services; private readonly NodeState _state; private readonly AvailabilityOptions _options; private readonly INodeLease? _lease; private readonly INodeExit _exit; private readonly ILogger<NodeHost> _log;
    private readonly List<IHostedService> _running = new(); private readonly CancellationTokenSource _stop = new(); private Task? _loop, _activation; private volatile bool _handover; private readonly Stopwatch _renewed = new();
    public static readonly string Version = typeof(NodeHost).Assembly.GetName().Version?.ToString(3) ?? "0";
    public NodeHost(IServiceProvider services, NodeState state, IOptions<AvailabilityOptions> options, INodeExit exit, ILogger<NodeHost> log)
    { _services = services; _state = state; _options = options.Value; _exit = exit; _log = log; _lease = _options.Standby ? services.GetRequiredService<INodeLease>() : null; if (!string.IsNullOrWhiteSpace(_options.Name)) _state.Name = _options.Name.Trim(); if (_lease is not null) _state.Set(NodeRole.Standby); }
    private TimeSpan Lease => TimeSpan.FromSeconds(Math.Clamp(_options.LeaseSeconds, 5, 300));
    /// <summary>Koliko često se server javlja; zakup traje pet javljanja.</summary>
    public TimeSpan Step { get; set; } = TimeSpan.Zero;
    private TimeSpan Pace => Step > TimeSpan.Zero ? Step : Lease / 5;

    public async Task StartingAsync(CancellationToken ct) { if (_lease is null && _services.GetService<IActivation>() is { } a) await a.RunAsync(ct); }
    public async Task StartAsync(CancellationToken ct) { if (_lease is null) await StartWorkAsync(ct); else _loop = Task.Run(LoopAsync, CancellationToken.None); }
    private async Task StartWorkAsync(CancellationToken ct) { foreach (var w in _services.GetServices<ActiveWork>()) { var service = (IHostedService)_services.GetRequiredService(w.Type); await service.StartAsync(ct); _running.Add(service); } }
    // Zaustavljanje mogu tražiti dva pozivaoca u isto vreme (gašenje procesa i predaja posla); oba čekaju isto zaustavljanje.
    private readonly object _stopLock = new(); private Task? _stopping;
    private Task StopWorkAsync(CancellationToken ct) { lock (_stopLock) return _stopping ??= StopAllAsync(ct); }
    private async Task StopAllAsync(CancellationToken ct) { for (var i = _running.Count - 1; i >= 0; i--) try { await _running[i].StopAsync(ct); } catch (Exception ex) { _log.LogWarning(ex, "Posao nije uredno zaustavljen"); } _running.Clear(); }

    /// <summary>Planirana predaja posla rezervnom serveru.</summary>
    public async Task HandoverAsync(CancellationToken ct)
    {
        if (_lease is null) throw TmsException.Conflict("Nema rezervnog servera: uključite ga u podešavanjima."); if (_state.Role != NodeRole.Active) throw NodeState.Refused();
        var info = await _lease.ReadAsync(ct); if (!info.Peers.Any(p => p.Name != _state.Name && info.NowUtc - p.SeenUtc < Lease)) throw TmsException.Conflict("Rezervni server se ne javlja, pa nema ko da preuzme posao.");
        _handover = true;
    }
    public async Task<NodeStatus> StatusAsync(CancellationToken ct) => new(_state.Name, _state.Role, _state.SinceUtc, _lease is not null, _lease is null ? null : await _lease.ReadAsync(ct));

    private async Task LoopAsync()
    {
        var prepared = false; var ct = _stop.Token; var limit = TimeSpan.FromSeconds(Math.Max(1, Lease.TotalSeconds / 4));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Zahtev ka bazi ne sme da traje duže od dela zakupa; inače server koji je ostao bez mreže ne bi znao da je posao izgubio.
                using var step = CancellationTokenSource.CreateLinkedTokenSource(ct); step.CancelAfter(limit);
                if (!prepared) { await _lease!.PrepareAsync(step.Token); prepared = true; }
                await _lease!.SeenAsync(_state.Name, Version, step.Token);
                if (_state.Role == NodeRole.Standby)
                {
                    if (await _lease.TryAcquireAsync(_state.Name, Lease, step.Token) is { } epoch)
                    {
                        _renewed.Restart(); _state.Set(NodeRole.Starting, epoch); _log.LogWarning("Server {Name} preuzima posao (smena {Epoch}).", _state.Name, epoch);
                        _activation = Task.Run(async () => { if (_services.GetService<IActivation>() is { } a) await a.RunAsync(ct); await StartWorkAsync(ct); }, ct);
                    }
                }
                else if (await _lease.RenewAsync(_state.Epoch, step.Token)) _renewed.Restart();
                else { await LeaveAsync("posao je preuzeo drugi server"); return; }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _log.LogWarning("Zakup posla: baza se ne javlja ({Error}).", ex.Message); }
            if (ct.IsCancellationRequested) return;
            if (_state.Role == NodeRole.Starting && _activation is { IsCompleted: true } done)
            {
                if (done.IsFaulted) { _log.LogError(done.Exception, "Preuzimanje posla nije uspelo"); await YieldAsync(); await LeaveAsync("preuzimanje nije uspelo"); return; }
                _state.Set(NodeRole.Active, _state.Epoch); _log.LogWarning("Server {Name} radi.", _state.Name);
            }
            // Zakup traje pet javljanja; posle tri i po bez uspeha server staje sam, pre nego što ga drugi preuzme.
            if (_state.Role != NodeRole.Standby && _renewed.Elapsed > Lease * 0.7) { await LeaveAsync("zakup nije produžen na vreme"); return; }
            if (_handover && _state.Role == NodeRole.Active)
            {
                _log.LogWarning("Posao se predaje rezervnom serveru."); var epoch = _state.Epoch; _state.Set(NodeRole.Stopping, epoch);
                await StopWorkAsync(ct);
                // Kapija se uzima da tekuća operacija završi; nove se već odbijaju.
                using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10))) try { (await _services.GetRequiredService<IOperationGate>().EnterAsync(wait.Token)).Dispose(); } catch (OperationCanceledException) { }
                await YieldAsync(); _exit.Exit("predaja posla"); return;
            }
            try { await Task.Delay(Pace, ct); } catch (OperationCanceledException) { }
        }
    }
    private async Task YieldAsync() { try { using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await _lease!.YieldAsync(_state.Name, _state.Epoch, limit.Token); } catch (Exception ex) { _log.LogWarning("Zakup nije vraćen: {Error}", ex.Message); } }
    private async Task LeaveAsync(string reason)
    {
        _log.LogError("Server {Name} prestaje da radi: {Reason}.", _state.Name, reason); _state.Set(NodeRole.Stopping, _state.Epoch);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3)); await Task.WhenAny(StopWorkAsync(limit.Token), Task.Delay(3000)); _exit.Exit(reason);
    }
    public async Task StopAsync(CancellationToken ct)
    {
        _stop.Cancel(); if (_loop is not null) try { await _loop.WaitAsync(TimeSpan.FromSeconds(5), ct); } catch { }
        if (_activation is not null) try { await _activation.WaitAsync(TimeSpan.FromSeconds(5), ct); } catch { }
        await StopWorkAsync(ct);
        // Uredno gašenje odmah oslobađa posao, da rezervni ne čeka istek zakupa.
        if (_lease is not null && _state.Role is NodeRole.Active or NodeRole.Starting && _lease is not null) { _state.Set(NodeRole.Stopping, _state.Epoch); await YieldAsync(); }
    }
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Zakup u PostgreSQL-u. Tabele su van migracija, jer moraju postojati pre nego što se odluči ko migracije izvršava.
/// Broj smene je u posebnoj tabeli: svaka poslovna transakcija ga zaključa za čitanje (EfStore.BeginAsync), pa preuzimanje
/// sačeka da se transakcija starog servera završi, a njegova sledeća bude odbijena.
/// </summary>
public sealed class PostgresNodeLease : INodeLease
{
    private readonly string _connection; public PostgresNodeLease(string connection) => _connection = new NpgsqlConnectionStringBuilder(connection) { ApplicationName = "TMS zakup", Timeout = 5, CommandTimeout = 5 }.ConnectionString;
    private async Task<T> Do<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken ct)
    { await using var c = new NpgsqlConnection(_connection); await c.OpenAsync(ct); await using var t = await c.BeginTransactionAsync(ct); var r = await work(c, t); await t.CommitAsync(ct); return r; }
    private static NpgsqlCommand Sql(NpgsqlConnection c, NpgsqlTransaction t, string sql, params object[] values)
    { var command = new NpgsqlCommand(sql, c, t); foreach (var v in values) command.Parameters.Add(new NpgsqlParameter { Value = v }); return command; }

    public Task PrepareAsync(CancellationToken ct) => Do(async (c, t) => await Sql(c, t, """
        SELECT pg_advisory_xact_lock(7462001);
        CREATE TABLE IF NOT EXISTS tms_node (id int PRIMARY KEY, holder text, renewed timestamptz NOT NULL, yielded_by text, yielded timestamptz);
        CREATE TABLE IF NOT EXISTS tms_node_epoch (id int PRIMARY KEY, epoch bigint NOT NULL);
        CREATE TABLE IF NOT EXISTS tms_node_peer (name text PRIMARY KEY, seen timestamptz NOT NULL, version text NOT NULL);
        CREATE TABLE IF NOT EXISTS tms_node_switch (id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, at timestamptz NOT NULL, from_node text, to_node text NOT NULL, planned boolean NOT NULL, gap_seconds double precision NOT NULL);
        INSERT INTO tms_node (id, renewed) VALUES (1, '2000-01-01') ON CONFLICT DO NOTHING;
        INSERT INTO tms_node_epoch (id, epoch) VALUES (1, 0) ON CONFLICT DO NOTHING;
        """).ExecuteNonQueryAsync(ct), ct);

    public Task<long?> TryAcquireAsync(string me, TimeSpan ttl, CancellationToken ct) => Do<long?>(async (c, t) =>
    {
        string? from; double gap; bool planned, first;
        await using (var read = await Sql(c, t, "SELECT holder, EXTRACT(EPOCH FROM clock_timestamp() - renewed)::float8, yielded_by, EXTRACT(EPOCH FROM clock_timestamp() - yielded)::float8 FROM tms_node WHERE id = 1 FOR UPDATE").ExecuteReaderAsync(ct))
        {
            await read.ReadAsync(ct); from = read.IsDBNull(0) ? null : read.GetString(0); gap = read.GetDouble(1); var by = read.IsDBNull(2) ? null : read.GetString(2); var since = read.IsDBNull(3) ? double.MaxValue : read.GetDouble(3);
            first = from is null && by is null; planned = by is not null;
            if (from is not null && from != me && gap < ttl.TotalSeconds) return null;
            if (by == me && since < 60) return null;
            if (planned) { from = by; gap = since; }
        }
        await Sql(c, t, "UPDATE tms_node SET holder = $1, renewed = clock_timestamp(), yielded_by = NULL, yielded = NULL WHERE id = 1", me).ExecuteNonQueryAsync(ct);
        var epoch = (long)(await Sql(c, t, "UPDATE tms_node_epoch SET epoch = epoch + 1 WHERE id = 1 RETURNING epoch").ExecuteScalarAsync(ct))!;
        if (!first && from != me) await Sql(c, t, "INSERT INTO tms_node_switch (at, from_node, to_node, planned, gap_seconds) VALUES (clock_timestamp(), $1, $2, $3, $4)", from!, me, planned, Math.Round(gap, 1)).ExecuteNonQueryAsync(ct);
        return epoch;
    }, ct);
    // Red se prvo zaključa posebnom naredbom: bez toga bi izmena koja je čekala na preuzimanje gledala stari broj smene i dirala zakup novog servera.
    private static Task Lock(NpgsqlConnection c, NpgsqlTransaction t, CancellationToken ct) => Sql(c, t, "SELECT id FROM tms_node WHERE id = 1 FOR UPDATE").ExecuteNonQueryAsync(ct);
    public Task<bool> RenewAsync(long epoch, CancellationToken ct) => Do(async (c, t) => { await Lock(c, t, ct); return await Sql(c, t, "UPDATE tms_node SET renewed = clock_timestamp() WHERE id = 1 AND holder IS NOT NULL AND (SELECT epoch FROM tms_node_epoch WHERE id = 1) = $1", epoch).ExecuteNonQueryAsync(ct) == 1; }, ct);
    public Task YieldAsync(string me, long epoch, CancellationToken ct) => Do(async (c, t) => { await Lock(c, t, ct); return await Sql(c, t, "UPDATE tms_node SET holder = NULL, yielded_by = $1, yielded = clock_timestamp() WHERE id = 1 AND (SELECT epoch FROM tms_node_epoch WHERE id = 1) = $2", me, epoch).ExecuteNonQueryAsync(ct); }, ct);
    public Task SeenAsync(string me, string version, CancellationToken ct) => Do(async (c, t) => await Sql(c, t, "INSERT INTO tms_node_peer (name, seen, version) VALUES ($1, clock_timestamp(), $2) ON CONFLICT (name) DO UPDATE SET seen = clock_timestamp(), version = $2", me, version).ExecuteNonQueryAsync(ct), ct);
    public Task<NodeInfo> ReadAsync(CancellationToken ct) => Do(async (c, t) =>
    {
        string? holder; long epoch; DateTime renewed, now; var peers = new List<NodePeer>(); var switches = new List<NodeSwitch>();
        await using (var r = await Sql(c, t, "SELECT n.holder, e.epoch, n.renewed, clock_timestamp() FROM tms_node n JOIN tms_node_epoch e ON e.id = n.id WHERE n.id = 1").ExecuteReaderAsync(ct)) { await r.ReadAsync(ct); holder = r.IsDBNull(0) ? null : r.GetString(0); epoch = r.GetInt64(1); renewed = r.GetDateTime(2); now = r.GetDateTime(3); }
        await using (var r = await Sql(c, t, "SELECT name, seen, version FROM tms_node_peer WHERE seen > clock_timestamp() - interval '30 days' ORDER BY name").ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) peers.Add(new(r.GetString(0), r.GetDateTime(1), r.GetString(2)));
        await using (var r = await Sql(c, t, "SELECT at, from_node, to_node, planned, gap_seconds FROM tms_node_switch ORDER BY id DESC LIMIT 50").ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) switches.Add(new(r.GetDateTime(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetDouble(4)));
        return new NodeInfo(holder, epoch, renewed, now, peers, switches);
    }, ct);
}

// ---------- Veza terminala sa centrom ----------
public sealed class HttpCenterClient : ICenterClient
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(20) }; private readonly CenterOptions _options;
    public HttpCenterClient(IOptions<CenterOptions> options) => _options = options.Value;
    public async Task<CenterReply> ExchangeAsync(CenterRequest request, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(_options.Url.TrimEnd('/') + "/api/center/sync", UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !(_options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp)) throw new TmsException("Adresa centra mora počinjati sa https://.");
        using var message = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(request, options: CenterOutbox.Json) }; message.Headers.Add("X-Api-Key", _options.Key); message.Headers.Add("X-Tms-Client", "node"); message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(message, ct); if (!response.IsSuccessStatusCode) throw new TmsException($"Centar je odgovorio sa {(int)response.StatusCode}.");
        return await response.Content.ReadFromJsonAsync<CenterReply>(CenterOutbox.Json, ct) ?? throw new TmsException("Centar nije poslao odgovor.");
    }
}
/// <summary>Jedno javljanje centru: podaci se uzmu pod kapijom, pošalju bez nje, pa se pod kapijom upiše ishod. Svaki nalog iz centra je zasebna operacija.</summary>
public sealed class CenterPump
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly ICenterClient _client; private readonly CenterLinkState _link; private readonly TimeProvider _clock;
    public CenterPump(IServiceScopeFactory scopes, IOperationGate gate, ICenterClient client, CenterLinkState link, TimeProvider clock) { _scopes = scopes; _gate = gate; _client = client; _link = link; _clock = clock; }
    private async Task<T> Do<T>(Func<CenterNodeService, Task<T>> work, CancellationToken ct)
    {
        using var _ = await _gate.EnterAsync(ct); using var scope = _scopes.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); scope.ServiceProvider.GetRequiredService<IOperatorContext>().Name = "centar"; await store.BeginAsync(ct);
        try { var r = await work(scope.ServiceProvider.GetRequiredService<CenterNodeService>()); await store.CommitAsync(CancellationToken.None); return r; } catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }
    public async Task<bool> RunOnceAsync(CancellationToken ct = default)
    {
        var request = await Do(n => Task.FromResult(n.Build()), ct); CenterReply reply;
        try { reply = await _client.ExchangeAsync(request, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { _link.LastError = ex is OperationCanceledException ? "Centar nije odgovorio na vreme." : ex.Message; _link.Failures++; return false; }
        await Do(n => { n.Confirm(reply); return Task.FromResult(0); }, ct);
        foreach (var order in reply.Orders)
            try { await Do(async n => { await n.ImportAsync(order, ct); return 0; }, ct); }
            catch (TmsException ex) { await Do(n => { n.Refuse(order, string.Join(" ", new[] { ex.Message }.Concat(ex.Details ?? Array.Empty<string>()))); return Task.FromResult(0); }, ct); }
        _link.LastOkUtc = _clock.GetUtcNow().UtcDateTime; _link.LastError = null; _link.Failures = 0; return true;
    }
}
public sealed class CenterLoop : BackgroundService
{
    private readonly CenterPump _pump; private readonly CenterOptions _options; private readonly CenterLinkState _link; private readonly ILogger<CenterLoop> _log;
    public CenterLoop(CenterPump pump, IOptions<CenterOptions> options, CenterLinkState link, ILogger<CenterLoop> log) { _pump = pump; _options = options.Value; _link = link; _log = log; }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await _pump.RunOnceAsync(ct); } catch (Exception ex) when (!ct.IsCancellationRequested) { _link.LastError = ex.Message; _link.Failures++; _log.LogError(ex, "Greška pri javljanju centru"); }
                // Bez veze se pokušava sve ređe, najviše na pet minuta.
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, Math.Max(5, _options.IntervalSeconds) * Math.Pow(2, Math.Min(_link.Failures, 5)))), ct);
            }
        }
        catch (OperationCanceledException) { }
    }
}

/// <summary>Povremeno upisuje spisak za rad bez sistema u zadati folder. Poslednji ispravan fajl ostaje i kada servis stane.</summary>
public sealed class OutageLoop : BackgroundService
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate; private readonly AvailabilityOptions _options; private readonly PrintingOptions _printing; private readonly ILogger<OutageLoop> _log;
    public OutageLoop(IServiceScopeFactory scopes, IOperationGate gate, IOptions<AvailabilityOptions> options, IOptions<PrintingOptions> printing, ILogger<OutageLoop> log) { _scopes = scopes; _gate = gate; _options = options.Value; _printing = printing.Value; _log = log; }
    public async Task WriteAsync(CancellationToken ct)
    {
        (string Title, string Html) list; using (await _gate.EnterAsync(ct)) { using var scope = _scopes.CreateScope(); var store = scope.ServiceProvider.GetRequiredService<ITmsStore>(); await store.BeginAsync(ct); try { list = scope.ServiceProvider.GetRequiredService<ContinuityService>().OutageList(); } finally { await store.RollbackAsync(CancellationToken.None); } }
        System.IO.Directory.CreateDirectory(_options.OutageFolder); var path = Path.Combine(_options.OutageFolder, "tms-rad-bez-sistema.pdf"); var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, new PdfRenderer(_printing).Render(list.Title, list.Html), ct); File.Move(temporary, path, true);
    }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { while (!ct.IsCancellationRequested) { try { await WriteAsync(ct); } catch (Exception ex) when (!ct.IsCancellationRequested) { _log.LogError(ex, "Spisak za rad bez sistema nije upisan"); } await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(_options.OutageMinutes, 1, 1440)), ct); } } catch (OperationCanceledException) { }
    }
}
