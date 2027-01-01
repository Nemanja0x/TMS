using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure;
using Tms.Infrastructure.Persistence;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Rad bez prekida: uloga servera, prelazak na rezervni, naknadni unos i veza sa centrom (docs/plan-proizvoda.md, sedmi krug).</summary>
public class ContinuityTests
{
    /// <summary>Zakup u memoriji, sa istim pravilima kao nad bazom. Pad mreže jednog servera se zadaje sa <see cref="Down"/>.</summary>
    private sealed class FakeLease
    {
        private readonly object _lock = new(); public string? Holder; public long Epoch; public DateTime Renewed; public string? YieldedBy; public DateTime Yielded; public readonly HashSet<string> Down = new(); public readonly Dictionary<string, DateTime> Peers = new(); public readonly List<NodeSwitch> Switches = new();
        public INodeLease For(string name) => new View(this, name); public void Cut(string name) { lock (_lock) Down.Add(name); }
        private sealed class View : INodeLease
        {
            private readonly FakeLease _l; private readonly string _name; public View(FakeLease l, string name) { _l = l; _name = name; }
            private T Do<T>(Func<T> f) { lock (_l._lock) { if (_l.Down.Contains(_name)) throw new IOException("nema mreže"); return f(); } }
            public Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;
            public Task<long?> TryAcquireAsync(string me, TimeSpan ttl, CancellationToken ct) => Task.FromResult(Do<long?>(() =>
            {
                var now = DateTime.UtcNow; if (_l.Holder is not null && _l.Holder != me && now - _l.Renewed < ttl || _l.YieldedBy == me && now - _l.Yielded < TimeSpan.FromMinutes(1)) return null;
                if ((_l.YieldedBy ?? _l.Holder) is { } from && from != me) _l.Switches.Add(new(now, from, me, _l.YieldedBy is not null, 0));
                _l.Holder = me; _l.Renewed = now; _l.YieldedBy = null; return ++_l.Epoch;
            }));
            public Task<bool> RenewAsync(long epoch, CancellationToken ct) => Task.FromResult(Do(() => { if (_l.Epoch != epoch || _l.Holder is null) return false; _l.Renewed = DateTime.UtcNow; return true; }));
            public Task YieldAsync(string me, long epoch, CancellationToken ct) => Task.FromResult(Do(() => { if (_l.Epoch == epoch) { _l.Holder = null; _l.YieldedBy = me; _l.Yielded = DateTime.UtcNow; } return 0; }));
            public Task SeenAsync(string me, string version, CancellationToken ct) => Task.FromResult(Do(() => { _l.Peers[me] = DateTime.UtcNow; return 0; }));
            public Task<NodeInfo> ReadAsync(CancellationToken ct) => Task.FromResult(Do(() => new NodeInfo(_l.Holder, _l.Epoch, _l.Renewed, DateTime.UtcNow, _l.Peers.Select(p => new NodePeer(p.Key, p.Value, "1")).ToList(), _l.Switches.ToList())));
        }
    }
    private sealed class Work : IHostedService { public int Running; public Task StartAsync(CancellationToken ct) { Interlocked.Increment(ref Running); return Task.CompletedTask; } public Task StopAsync(CancellationToken ct) { Interlocked.Decrement(ref Running); return Task.CompletedTask; } }
    private sealed class Activation : IActivation { public int Count; public bool Fails; public Task RunAsync(CancellationToken ct) { Count++; return Fails ? throw new InvalidOperationException("baza je novija") : Task.CompletedTask; } }
    private sealed class Exit : INodeExit { public string? Reason; void INodeExit.Exit(string reason) => Reason = reason; }
    private sealed class Server : IAsyncDisposable
    {
        public readonly NodeState State = new(); public readonly Work Work = new(); public readonly Activation Activation = new(); public readonly Exit Exit = new(); public readonly NodeHost Host; private readonly ServiceProvider _sp;
        public Server(string name, FakeLease lease)
        {
            _sp = new ServiceCollection().AddSingleton(lease.For(name)).AddSingleton(Work).AddSingleton(new ActiveWork(typeof(Work))).AddSingleton<IActivation>(Activation).AddSingleton<IOperationGate, OperationGate>().BuildServiceProvider();
            Host = new NodeHost(_sp, State, Options.Create(new AvailabilityOptions { Standby = true, Name = name, LeaseSeconds = 5 }), Exit, NullLogger<NodeHost>.Instance) { Step = TimeSpan.FromMilliseconds(30) };
        }
        public async Task Start() { await Host.StartingAsync(default); await Host.StartAsync(default); }
        public async ValueTask DisposeAsync() { await Host.StopAsync(default); await _sp.DisposeAsync(); }
    }
    private static async Task Until(Func<bool> condition, string what, int seconds = 15) { var end = DateTime.UtcNow.AddSeconds(seconds); while (!condition()) { True(DateTime.UtcNow < end, what); await Task.Delay(20); } }

    [Fact(DisplayName = "rezervni server: radi samo jedan, a planirana predaja prebaci posao i ne vraća ga")]
    public async Task Predaja()
    {
        var lease = new FakeLease(); await using var a = new Server("A", lease); await using var b = new Server("B", lease); await a.Start(); Equal(NodeRole.Standby, b.State.Role);
        await Until(() => a.State.Role == NodeRole.Active, "A ne radi"); await ThrowsAsync<TmsException>(() => a.Host.HandoverAsync(default));           // rezervni se još ne javlja
        await b.Start(); await Until(() => lease.Peers.ContainsKey("B"), "B se ne javlja"); await Task.Delay(300); Equal((NodeRole.Standby, 0, 0), (b.State.Role, b.Work.Running, b.Activation.Count)); False(b.State.Serving); await ThrowsAsync<TmsException>(() => b.Host.HandoverAsync(default));
        await a.Host.HandoverAsync(default); await Until(() => b.State.Role == NodeRole.Active, "B nije preuzeo"); Equal((0, 1, 1), (a.Work.Running, b.Work.Running, b.Activation.Count)); NotNull(a.Exit.Reason); True(b.State.Epoch > a.State.Epoch);
        var s = Single((await b.Host.StatusAsync(default)).Info!.Switches); Equal(("A", "B", true), (s.From, s.To, s.Planned));
    }
    [Fact(DisplayName = "rezervni server: server bez veze sa bazom staje sam pre nego što ga drugi zameni")]
    public async Task Pad()
    {
        var lease = new FakeLease(); await using var a = new Server("A", lease); await using var b = new Server("B", lease); await a.Start(); await Until(() => a.State.Role == NodeRole.Active, "A ne radi"); await b.Start(); var both = false; lease.Cut("A");
        await Until(() => { both |= a.Work.Running > 0 && b.Work.Running > 0; return b.State.Role == NodeRole.Active; }, "B nije preuzeo"); False(both, "oba servera su radila u isto vreme"); NotNull(a.Exit.Reason); Equal(0, a.Work.Running);
    }
    [Fact(DisplayName = "server: dva uporedna gašenja zaustave poslove jednom i bez greške")]
    public async Task UporednoGasenje()
    {
        for (var i = 0; i < 50; i++) { var a = new Server("A", new FakeLease()); await a.Start(); await Until(() => a.State.Role == NodeRole.Active, "A ne radi"); await Task.WhenAll(Task.Run(() => a.Host.StopAsync(default)), Task.Run(() => a.Host.StopAsync(default))); Equal(0, a.Work.Running); }
    }
    [Fact(DisplayName = "rezervni server: ako preuzimanje ne uspe, posao se vraća, a server se gasi")]
    public async Task NeuspeloPreuzimanje()
    {
        var lease = new FakeLease(); await using var a = new Server("A", lease); a.Activation.Fails = true; await a.Start(); await Until(() => a.Exit.Reason is not null, "nije stao"); Null(lease.Holder); Equal(0, a.Work.Running);
    }

    [Fact(DisplayName = "naknadni unos: knjiži se u vreme sa papira, listić samo jednom, a propusti se beleže")]
    public async Task NaknadniUnos()
    {
        using var w = new TestWorld(); var c = w.Get<ContinuityService>(); var s = w.Store.Set<Shipment>().OrderBy(x => x.Id).First(x => x.Type == ShipmentType.TruckLoading && x.Status == ShipmentStatus.Created && x.DriverId != null);
        w.Get<CredentialService>().Save(new CredentialType { Name = "Obuka", Subject = CredentialSubject.Driver }); Contains(s.Number, c.OutageList().Html); Contains("Obuka", c.OutageList().Html);
        var lines = s.Loadable().Select(x => new LateLine(x.Number, w.Store.Set<Arm>().First(a => a.ProductId == x.ProductId).Id, x.OrderedQuantity - 150, null, null, 835, 15)).ToList(); var day = new DateTime(2026, 3, 9, 14, 0, 0);
        LateInput In(DateTime to, List<LateLine>? l = null) => new(s.Id, "P-1", "nestanak struje", day, to, l ?? lines); await ThrowsAsync<TmsException>(() => c.EnterAsync(In(day))); await ThrowsAsync<TmsException>(() => c.EnterAsync(In(new(2026, 3, 11)))); await ThrowsAsync<TmsException>(() => c.EnterAsync(In(day.AddHours(1), lines.Append(lines[0]).ToList()))); Equal(ShipmentStatus.Created, s.Status);
        var e = await c.EnterAsync(In(day.AddHours(1))); Equal(ShipmentStatus.Loaded, s.Status); Contains("nedostaje 'Obuka'", Single(e.Findings)); All(w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).ToList(), t => { Equal(day, t.StartedUtc); Equal(day.AddHours(1), t.EndedUtc); True(t.Manual); });
        await ThrowsAsync<TmsException>(() => c.EnterAsync(In(day.AddHours(1)))); DoesNotContain(s.Number, c.OutageList().Html);
    }

    private sealed class Wire : ICenterClient
    {
        public CenterService? Center; public bool Down, LoseReply;
        public Task<CenterReply> ExchangeAsync(CenterRequest r, CancellationToken ct = default)
        {
            if (Down) throw new HttpRequestException("nema veze"); var json = System.Text.Json.JsonSerializer.Serialize(r, CenterOutbox.Json); var reply = Center!.Receive("T-1", System.Text.Json.JsonSerializer.Deserialize<CenterRequest>(json, CenterOutbox.Json)!);
            if (LoseReply) { LoseReply = false; throw new IOException("veza je prekinuta"); } return Task.FromResult(reply);
        }
    }
    [Fact(DisplayName = "centar: bez veze terminal radi i skuplja poruke, a posle se ništa ne gubi ni ne duplira")]
    public async Task Centar()
    {
        var wire = new Wire(); using var center = new TestWorld(); using var w = new TestWorld(s => s.AddSingleton<ICenterClient>(wire), new() { ["Center:Url"] = "https://centar.example" }); wire.Center = center.Get<CenterService>(); var pump = w.Get<CenterPump>(); var s = w.Store.Set<Shipment>().First(x => x.Type == ShipmentType.TruckReceipt);
        wire.Down = true; w.Get<OutboundService>().Shipment(NotificationKind.ShipmentCompleted, s); False(await pump.RunOnceAsync()); var status = w.Get<CenterNodeService>().Status(); Equal((1, "nema veze"), (status.Waiting, status.LastError));
        // Centar je upisao, ali se odgovor izgubio: isto stiže još jednom i ne upisuje se ponovo.
        wire.Down = false; wire.LoseReply = true; False(await pump.RunOnceAsync()); var count = center.Store.Set<CenterLoad>().Count(); True(count > 0); True(await pump.RunOnceAsync()); Equal(count, center.Store.Set<CenterLoad>().Count()); Equal(0, w.Get<CenterNodeService>().Status().Waiting);
        var site = center.Store.Set<CenterSite>().Single(); Equal(("T-1", "T", w.Store.Set<Tank>().Count()), (site.Code, site.Name, site.Tanks.Count));
        // Nalog iz centra: ispravan se uvozi jednom, neispravan se vraća sa razlogom.
        var template = w.Store.Set<Shipment>().OrderBy(x => x.Id).First(x => x.Type == ShipmentType.TruckLoading && x.Status == ShipmentStatus.Created && x.DriverId != null); var seg = template.Originals().First(); string Code(int? id) => w.Store.Get<Company>(id!.Value).ExternalId!;
        ErpLoadingOrder Order(string number, string customer) => new(number, false, Code(template.CarrierId), w.Get<Tms.Application.Directory>().Registration(template), null, null, new() { new("C-" + number, customer, null, null, w.Store.Get<Product>(seg.ProductId!.Value).Code!, 1000, seg.CompartmentNo, false) });
        var c = center.Get<CenterService>(); Throws<TmsException>(() => c.Send("X", Order("N1", Code(seg.PartnerId)))); c.Send("T-1", Order("N1", "staro")); c.Send("T-1", Order("N1", Code(seg.PartnerId))); c.Send("T-1", Order("N2", "nepoznat"));
        wire.LoseReply = true; await pump.RunOnceAsync(); True(await pump.RunOnceAsync()); Single(w.Store.Set<Shipment>().Where(x => x.ExternalId == "N1")); wire.LoseReply = true; await pump.RunOnceAsync(); True(await pump.RunOnceAsync()); Single(w.Store.Set<Shipment>().Where(x => x.ExternalId == "N1"));
        var orders = center.Store.Set<CenterOrder>().OrderBy(o => o.ShipmentNumber).ToList(); Equal(new[] { CenterOrderStatus.Accepted, CenterOrderStatus.Refused }, orders.Select(o => o.Status)); Contains("nepoznat", orders[1].Result); True(w.Store.Set<CenterInbox>().All(i => i.Reported));
    }
}

/// <summary>Zakup i zaštita od dva aktivna servera nad pravim PostgreSQL-om.</summary>
public class PostgresNodeTests : IDisposable
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("TMS_TEST_POSTGRES"); private readonly string _name = $"tms_node_{Guid.NewGuid():N}"; private bool _created;
    private static void Execute(string sql) { using var c = new Npgsql.NpgsqlConnection($"{Server};Database=postgres;Pooling=false"); c.Open(); using var q = new Npgsql.NpgsqlCommand(sql, c); q.ExecuteNonQuery(); }
    public void Dispose() { if (_created) Execute($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)"); }

    [SkippableFact(DisplayName = "baza: zakup ima jedan server, a operacija iz prethodne smene se odbija")]
    public async Task Zakup()
    {
        Skip.If(string.IsNullOrWhiteSpace(Server), "Promenljiva TMS_TEST_POSTGRES nije zadata; testovi nad bazom se preskaču."); Execute($"CREATE DATABASE {_name}"); _created = true; var connection = $"{Server};Database={_name};Pooling=false"; var ct = CancellationToken.None; var ttl = TimeSpan.FromSeconds(2);
        INodeLease a = new PostgresNodeLease(connection), b = new PostgresNodeLease(connection); await Task.WhenAll(a.PrepareAsync(ct), b.PrepareAsync(ct)); var first = (await a.TryAcquireAsync("A", ttl, ct))!.Value; Null(await b.TryAcquireAsync("B", ttl, ct)); True(await a.RenewAsync(first, ct)); await b.SeenAsync("B", "1", ct);
        EfStoreFor(connection, first, out var oldStore); await oldStore.BeginAsync(ct);
        // Dok transakcija starog servera traje, preuzimanje čeka; posle nje stari više ne može da počne novu.
        await Task.Delay(2500); var takeover = b.TryAcquireAsync("B", ttl, ct); await Task.Delay(500); False(takeover.IsCompleted); await oldStore.CommitAsync(ct); var second = (await takeover)!.Value; True(second > first);
        await ThrowsAsync<TmsException>(() => oldStore.BeginAsync(ct)); False(await a.RenewAsync(first, ct)); await a.YieldAsync("A", first, ct); True(await b.RenewAsync(second, ct));
        await b.YieldAsync("B", second, ct); Null(await b.TryAcquireAsync("B", ttl, ct)); NotNull(await a.TryAcquireAsync("A", ttl, ct)); var info = await a.ReadAsync(ct); Equal(("A", 2), (info.Holder, info.Switches.Count)); True(info.Switches[0].Planned && !info.Switches[1].Planned);
    }
    private static void EfStoreFor(string connection, long epoch, out ITmsStore store)
    {
        var node = new NodeState(); node.Set(NodeRole.Active, epoch); var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Tms.Infrastructure.Persistence.Postgres.TmsDbContext>(); Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(options, connection);
        store = new Tms.Infrastructure.Persistence.Postgres.EfStore(new(options.Options), node);
    }
}
