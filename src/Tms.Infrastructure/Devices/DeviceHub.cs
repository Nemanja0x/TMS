using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure.OpcUa;

namespace Tms.Infrastructure.Devices;

/// <summary>
/// Uređaji povezani neposredno: drži drajvere, stalno ih čita i daje vrednosti u istom obliku kao sistem automatike. Kvar jednog
/// uređaja obara samo njegove signale. Pokreće ga <see cref="OpcUaPlant"/>, samo za priključke koji rade sa stvarnom opremom.
/// </summary>
public sealed class DeviceHub : IDeviceGateway, IDisposable
{
    public const string Prefix = "dev:"; private const uint Broken = 0x808C0000, NoLink = 0x80050000, Unmapped = 0x80340000;
    private sealed class Runner
    {
        public required Equipment Equipment; public required DeviceContext Context; public required IDeviceDriver Driver; public required string Wiring;
        public readonly SemaphoreSlim One = new(1, 1); public readonly ConcurrentDictionary<string, SignalValue> Cache = new(StringComparer.Ordinal); public readonly CancellationTokenSource Stop = new();
        public volatile bool Online, Suspended; public volatile string? Error; public DateTime? Since, Last; public int Failures; public bool? Told;
        public bool Operate => Equipment.VerifiedUtc is not null && !Suspended;
    }
    private readonly ConcurrentDictionary<int, Runner> _runners = new(); private volatile Dictionary<DeviceRef, Runner> _targets = new();
    private readonly DeviceConnections _connections = new(); private readonly ILogger<DeviceHub> _log; private int _dirty;
    public DeviceHub(ILogger<DeviceHub> log) => _log = log;

    /// <summary>Promena vrednosti signala praćenog uređaja.</summary>
    public event Action<string, SignalValue>? Changed;
    /// <summary>Uređaj se javio ili je prestao da se javlja; kratak prekid se ne javlja.</summary>
    public event Action<DeviceRef, string, bool, string?>? LinkChanged;

    public static string Kind(EquipmentTarget t) => t switch { EquipmentTarget.Tank => DeviceKind.Tank, EquipmentTarget.Scale => DeviceKind.Scale, EquipmentTarget.Arm => DeviceKind.Arm, EquipmentTarget.Bay => DeviceKind.Bay, _ => DeviceKind.Gate };
    private static readonly HashSet<string> Optional = new(StringComparer.Ordinal) { "Tank.Density", "Arm.Connected", "Arm.TicketFault" };
    public IReadOnlyList<DeviceSignal> Signals(EquipmentTarget target, DeviceProtocol protocol) => SignalCatalog.Of(Kind(target))
        .Select(s => new DeviceSignal(s.Name, s.FromTms, target is not (EquipmentTarget.Bay or EquipmentTarget.Gate) && !Optional.Contains(s.Key), s.Type.ToString(), s.Description)).ToList();

    private IDeviceDriver Create(Equipment e) { var c = _connections.Get(e.Host, e.Port); return e.Protocol switch { DeviceProtocol.AccuLoad => new AccuLoadDriver(e, c), DeviceProtocol.MtSics => new SicsScaleDriver(e, c), DeviceProtocol.ToledoContinuous => new ToledoScaleDriver(e, c), DeviceProtocol.VeederRoot => new VeederRootDriver(e, c), _ => new ModbusDriver(e, c) }; }
    private static string Wiring(Equipment e) => JsonSerializer.Serialize(new { e.Protocol, e.Target, e.TargetId, e.Host, e.Port, e.UnitId, e.Units, e.PollMs, e.TimeoutMs, e.Points });

    // ---------- Praćenje ----------
    /// <summary>Učitava uređaje. Onaj čija se veza nije promenila radi dalje, da mu se ne izgubi započeto točenje.</summary>
    public void Load(IReadOnlyList<(Equipment Equipment, DeviceContext Context)> devices)
    {
        foreach (var id in _runners.Keys.Except(devices.Select(d => d.Equipment.Id)).ToList()) Remove(id);
        foreach (var (e, context) in devices)
        {
            var wiring = Wiring(e);
            if (_runners.TryGetValue(e.Id, out var old)) { if (old.Wiring == wiring) { old.Equipment = e; old.Context = context; old.Suspended = false; continue; } Remove(e.Id); }
            var r = new Runner { Equipment = e, Context = context, Driver = Create(e), Wiring = wiring }; _runners[e.Id] = r; _ = Task.Run(() => LoopAsync(r));
        }
        _targets = _runners.Values.ToDictionary(r => new DeviceRef(Kind(r.Equipment.Target), r.Context.TargetName)); _connections.Keep(devices.Select(d => (d.Equipment.Host, d.Equipment.Port)));
    }
    private void Remove(int id) { if (_runners.TryRemove(id, out var r)) r.Stop.Cancel(); }
    void IDeviceGateway.Changed(int id) { if (_runners.TryGetValue(id, out var r)) r.Suspended = true; Interlocked.Exchange(ref _dirty, 1); }
    /// <summary>Da li je od poslednjeg pitanja neki opis uređaja izmenjen.</summary>
    public bool TakeDirty() => Interlocked.Exchange(ref _dirty, 0) == 1;

    private async Task LoopAsync(Runner r)
    {
        var ct = r.Stop.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await ReadAsync(r, null, ct); } catch (DeviceException) { } catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Greška u čitanju uređaja {Name}", r.Equipment.Name); }
                await Task.Delay(r.Failures == 0 ? r.Equipment.PollMs : Math.Max(r.Equipment.PollMs, Math.Min(30_000, 1000 << Math.Min(5, r.Failures))), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<Dictionary<string, SignalValue>> ReadAsync(Runner r, IReadOnlyCollection<string>? signals, CancellationToken ct)
    {
        await r.One.WaitAsync(ct);
        try
        {
            var samples = await r.Driver.ReadAsync(signals, r.Context, r.Operate, ct); var now = DateTime.UtcNow; var values = new Dictionary<string, SignalValue>(StringComparer.Ordinal);
            r.Last = now; r.Error = null; if (!r.Online) { r.Online = true; r.Since = now; } r.Failures = 0;
            foreach (var (signal, s) in samples)
            {
                var v = s.Problem is null ? new SignalValue(s.Value, 0, now, now) : new SignalValue(null, Broken, now, now) { Note = s.Problem }; values[signal] = v;
                var known = r.Cache.TryGetValue(signal, out var last); r.Cache[signal] = v;
                if (!known || last.Status != v.Status || !Equals(last.Value, v.Value)) Changed?.Invoke($"{Prefix}{r.Equipment.Id}/{signal}", v);
            }
            Tell(r, true, null); return values;
        }
        catch (DeviceException ex)
        {
            r.Error = ex.Message; r.Failures++; if (r.Online || r.Since is null) { r.Online = false; r.Since = DateTime.UtcNow; } var now = DateTime.UtcNow;
            foreach (var signal in r.Cache.Keys) r.Cache[signal] = new SignalValue(null, NoLink, now, now) { Note = ex.Message };
            if (r.Failures >= 3) Tell(r, false, ex.Message); throw;
        }
        finally { r.One.Release(); }
    }
    private void Tell(Runner r, bool online, string? error) { if (r.Told == online) return; r.Told = online; LinkChanged?.Invoke(new DeviceRef(Kind(r.Equipment.Target), r.Context.TargetName), r.Equipment.Name, online, error); }

    // ---------- Pristup za ostatak servisa ----------
    /// <summary>Adresa signala kada je uređaj povezan neposredno; null kada ide preko sistema automatike.</summary>
    public string? NodeId(DeviceRef device, string signal)
    {
        if (!_targets.TryGetValue(device, out var r)) return null;
        // Ostrvo i rampa smeju biti mešoviti: svetla neposredno, a čitač kartica preko automatike.
        if (r.Equipment.Target is EquipmentTarget.Bay or EquipmentTarget.Gate && r.Equipment.Points.All(p => p.Signal != signal)) return null;
        return $"{Prefix}{r.Equipment.Id}/{signal}";
    }
    public bool Has(DeviceRef device) => _targets.ContainsKey(device);
    public bool Ready(DeviceRef device) => _targets.TryGetValue(device, out var r) && r.Operate && r.Online;
    /// <summary>Zašto se uređaj ne sme koristiti, bez obzira na to da li se trenutno javlja.</summary>
    public string? Blocked(DeviceRef device) => _targets.TryGetValue(device, out var r) && !r.Operate ? $"Uređaj {r.Equipment.Name} nije potvrđen: uporedite očitavanje sa pokazivačem na strani Uređaji." : null;
    private Runner? Of(string node, out string signal) { var at = node.IndexOf('/'); signal = node[(at + 1)..]; return _runners.GetValueOrDefault(int.Parse(node.AsSpan(Prefix.Length, at - Prefix.Length), CultureInfo.InvariantCulture)); }
    public SignalValue? Cached(string node) => Of(node, out var signal) is { } r && r.Cache.TryGetValue(signal, out var v) ? v : null;

    /// <summary>Čita sa uređaja u trenutku poziva. Signal naveden dvaput čita se i na kraju, da se primeti izmena tokom čitanja.</summary>
    public async Task<IReadOnlyList<SignalValue>> ReadAsync(IReadOnlyList<string> nodes, CancellationToken ct)
    {
        var result = new SignalValue[nodes.Count]; var now = DateTime.UtcNow; var missing = new SignalValue(null, Unmapped, now, now) { Note = "signal nije opisan" };
        foreach (var group in nodes.Select((n, i) => (Runner: Of(n, out var s), Signal: s, Index: i)).GroupBy(x => x.Runner))
        {
            if (group.Key is not { } r) { foreach (var x in group) result[x.Index] = missing; continue; }
            try
            {
                var first = await ReadAsync(r, group.Select(x => x.Signal).ToHashSet(), ct); var twice = group.GroupBy(x => x.Signal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(); var second = twice.Count == 0 ? first : await ReadAsync(r, twice, ct); var seen = new HashSet<string>();
                foreach (var x in group) result[x.Index] = (seen.Add(x.Signal) ? first : second).TryGetValue(x.Signal, out var v) ? v : missing;
            }
            catch (DeviceException ex) { throw new OpcUaLinkException(ex.Message, true); }
        }
        return result;
    }
    public async Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, CancellationToken ct)
    {
        foreach (var group in values.Select(v => (Runner: Of(v.Key, out var s), Value: KeyValuePair.Create(s, v.Value))).GroupBy(x => x.Runner))
        {
            if (group.Key is not { } r) throw new OpcUaLinkException("Uređaj više nije povezan."); if (!r.Operate) throw new OpcUaLinkException($"Uređaj {r.Equipment.Name} nije potvrđen; komanda nije poslata.");
            await r.One.WaitAsync(ct); try { await r.Driver.WriteAsync(group.Select(x => x.Value).ToList(), r.Context, ct); } catch (DeviceException ex) { throw new OpcUaLinkException(ex.Message, true); } finally { r.One.Release(); }
        }
    }

    // ---------- Ekran uređaja ----------
    public IReadOnlyList<DeviceState> States() => _runners.Values.OrderBy(r => r.Equipment.Id).Select(r => new DeviceState(r.Equipment.Id, r.Online, r.Error, r.Since, r.Last)).ToList();
    public async Task<DeviceSnapshot> ReadAsync(Equipment e, decimal? density15, CancellationToken ct = default)
    {
        var context = new DeviceContext("", density15);
        try
        {
            // Zaseban drajver samo čita, pa ne dira ono što radi drajver u pogonu; vezu sa uređajem dele.
            var samples = await Create(e).ReadAsync(null, context, false, ct);
            return new(true, null, DateTime.UtcNow, samples.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new DeviceValue(s.Key, Text(s.Value.Value), s.Value.Value is decimal d ? d : null, s.Value.Problem, s.Value.Raw)).ToList());
        }
        catch (DeviceException ex) { return new(false, ex.Message, DateTime.UtcNow, new()); }
        finally { _connections.Keep(_runners.Values.Select(x => (x.Equipment.Host, x.Equipment.Port))); }
    }
    private static string? Text(object? v) => v switch { null => null, decimal d => Math.Round(d, 3).ToString("0.###", CultureInfo.InvariantCulture), DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), bool b => b ? "da" : "ne", _ => Convert.ToString(v, CultureInfo.InvariantCulture) };
    public void StopAll() { foreach (var id in _runners.Keys.ToList()) Remove(id); _targets = new(); }
    public void Dispose() { StopAll(); _connections.Dispose(); }
}

/// <summary>
/// Jedna veza ka postrojenju za ostatak servisa: signal uređaja koji je povezan neposredno ide njemu, a svaki drugi sistemu automatike.
/// Sistema automatike ne mora ni da bude.
/// </summary>
public sealed class PlantLink : IOpcUaLink
{
    private readonly IOpcUaLink? _opcUa; private readonly DeviceHub _devices; private readonly object _one = new(); private volatile HashSet<string> _watched = new(StringComparer.Ordinal); private readonly DateTime _since = DateTime.UtcNow;
    public PlantLink(IOpcUaLink? opcUa, DeviceHub devices)
    {
        _opcUa = opcUa; _devices = devices;
        if (opcUa is not null) { opcUa.Changed += Raise; opcUa.StateChanged += s => { lock (_one) StateChanged?.Invoke(s); }; }
        devices.Changed += (node, v) => { if (_watched.Contains(node)) Raise(node, v); };
    }
    public bool HasAutomation => _opcUa is not null;
    public event Action<LinkState>? StateChanged; public event Action<string, SignalValue>? Changed;
    private void Raise(string node, SignalValue v) { lock (_one) Changed?.Invoke(node, v); }
    private static bool Direct(string node) => node.StartsWith(DeviceHub.Prefix, StringComparison.Ordinal);
    public LinkStatus Status => _opcUa?.Status ?? new(LinkState.Connected, "", _since, null);

    public async Task<IReadOnlyList<SignalValue>> ReadAsync(IReadOnlyList<string> nodes, CancellationToken ct = default)
    {
        var direct = nodes.Where(Direct).ToList(); if (direct.Count == nodes.Count) return await _devices.ReadAsync(nodes, ct);
        var rest = _opcUa is null ? throw NoAutomation() : await _opcUa.ReadAsync(nodes.Where(n => !Direct(n)).ToList(), ct); if (direct.Count == 0) return rest;
        var own = await _devices.ReadAsync(direct, ct); int a = 0, b = 0; return nodes.Select(n => Direct(n) ? own[a++] : rest[b++]).ToList();
    }
    public async Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, CancellationToken ct = default)
    {
        var direct = values.Where(v => Direct(v.Key)).ToList(); var rest = values.Where(v => !Direct(v.Key)).ToList(); if (rest.Count > 0 && _opcUa is null) throw NoAutomation();
        if (direct.Count > 0) await _devices.WriteAsync(direct, ct); if (rest.Count > 0) await _opcUa!.WriteAsync(rest, ct);
    }
    private static OpcUaLinkException NoAutomation() => new("Uređaj nije opisan na strani Uređaji, a sistem automatike nije podešen.", true);
    public void Watch(IEnumerable<string> nodes) { var all = nodes.ToList(); _watched = all.Where(Direct).ToHashSet(StringComparer.Ordinal); _opcUa?.Watch(all.Where(n => !Direct(n))); }
    public SignalValue? Cached(string node) => Direct(node) ? _devices.Cached(node) : _opcUa?.Cached(node);
    public Task StartAsync(CancellationToken ct = default) => _opcUa?.StartAsync(ct) ?? Task.CompletedTask;
    public async Task StopAsync() { _devices.StopAll(); if (_opcUa is not null) await _opcUa.StopAsync(); }
}
