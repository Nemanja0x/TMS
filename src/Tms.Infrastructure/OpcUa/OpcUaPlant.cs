using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Tms.Application;
using Tms.Domain;
using Tms.Infrastructure.Devices;

namespace Tms.Infrastructure.OpcUa;

/// <summary>
/// Poslovna operacija koju je izazvao uređaj (merni listić, očitana kartica): ulazi kroz istu kapiju kao zahtevi korisnika,
/// u svom opsegu i svojoj transakciji.
/// </summary>
public class FieldOperations
{
    private readonly IServiceScopeFactory _scopes; private readonly IOperationGate _gate;
    public FieldOperations(IServiceScopeFactory scopes, IOperationGate gate) { _scopes = scopes; _gate = gate; }

    public async Task RunAsync(Func<IServiceProvider, Task> operation, CancellationToken ct = default)
    {
        using var entered = await _gate.EnterAsync(ct);
        using var scope = _scopes.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITmsStore>();
        // U dnevniku se vidi da je radnju pokrenula automatika, a ne operater.
        scope.ServiceProvider.GetRequiredService<IOperatorContext>().Name = "automatika";
        await store.BeginAsync(ct);
        try { await operation(scope.ServiceProvider); await store.CommitAsync(CancellationToken.None); }
        // Odbijena radnja može da nosi zapis koji treba sačuvati (npr. odbijen ulaz na rampi).
        catch (TmsException ex) when (ex.KeepChanges) { await store.CommitAsync(CancellationToken.None); throw; }
        catch { await store.RollbackAsync(CancellationToken.None); throw; }
    }
}

/// <param name="Problem">Zašto se podacima iz automatike trenutno ne može verovati; prazno kada je sve u redu.</param>
public record OpcUaStatusInfo(bool Enabled, string State, string Endpoint, DateTime? SinceUtc, string? Problem, bool DataAlive, IReadOnlyList<string> Ports);

/// <summary>
/// Postrojenje viđeno kroz OPC UA: drži vezu, zna koji uređaji postoje i gde su njihovi signali, prima merne listiće
/// i očitavanja kartica i predaje ih servisu. Adapteri priključaka (OpcUaPresetController i ostali) su tanak sloj nad ovim.
/// </summary>
public sealed class OpcUaPlant : IHostedService
{
    public record ArmDevice(int Id, string Name, DeviceRef Device);
    private sealed record Reader(CardReader Kind, int? BayId, string Label, DeviceRef Device);

    public static readonly DeviceRef Plant = new(DeviceKind.Plant, ""), Lpr = new(DeviceKind.Lpr, ""), Scale = new(DeviceKind.Scale, "");
    public static readonly string[] AutomationPorts = { "PresetController", "TankGauging", "FieldDevices", "RailScale" };

    private readonly IOpcUaLink _link; private readonly SignalMap _map; private readonly OpcUaOptions _options; private readonly IntegrationModes _modes;
    private readonly FieldOperations _operations; private readonly DeviceHub _devices; private readonly ILogger<OpcUaPlant> _log;
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _commandLocks = new();
    /// <summary>Čvorovi čija promena nešto pokreće: listić na ruci ili očitavanje na čitaču.</summary>
    private volatile Dictionary<string, Action<SignalValue>> _triggers = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<ArmDevice> _arms = Array.Empty<ArmDevice>();
    /// <summary>Poslednji redni broj očitavanja po čitaču; prvi posle povezivanja je polazno stanje, ne događaj.</summary>
    private readonly ConcurrentDictionary<string, uint> _readerSeq = new(StringComparer.Ordinal);
    /// <summary>Poslednji listić koji je proknjižen po ruci (redni broj i oznaka), da se isti ne knjiži dvaput ako potvrda nije stigla do automatike.</summary>
    private readonly ConcurrentDictionary<int, (uint Seq, string Reference)> _booked = new();
    private long _heartbeatAt; private string? _heartbeatNode; private bool _connectedOnce, _noted;
    private Task? _worker, _sweeper;
    /// <summary>Na koliko se ponavlja preuzimanje listića koji nisu potvrđeni.</summary>
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(5);

    public OpcUaPlant(IOpcUaLink link, SignalMap map, OpcUaOptions options, IntegrationModes modes, FieldOperations operations, DeviceHub devices, ILogger<OpcUaPlant> log)
    { _devices = devices; _link = link; _map = map; _options = options; _modes = modes; _operations = operations; _log = log; }

    private bool Production(string port) => _modes.Ports.TryGetValue(port, out var mode) && mode == IntegrationMode.Production;
    public IReadOnlyList<ArmDevice> Arms => _arms;
    public OpcUaOptions Options => _options;

    public OpcUaStatusInfo Status
    {
        get
        {
            var s = _link.Status; var problem = Problem();
            return new OpcUaStatusInfo(true, s.State.ToString(), s.Endpoint, s.SinceUtc, problem, problem is null, AutomationPorts.Where(Production).ToList());
        }
    }

    // ---------- Pokretanje ----------
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _link.Changed += OnChanged;
        _link.StateChanged += OnState;
        _devices.LinkChanged += OnDevice;
        await RefreshAsync(cancellationToken);
        _worker = Task.Run(WorkAsync);
        _sweeper = Task.Run(SweepAsync);
        await _link.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        _work.Writer.TryComplete();
        await _link.StopAsync();
        foreach (var task in new[] { _worker, _sweeper }) if (task is not null) try { await task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken); } catch { }
    }

    /// <summary>Učitava uređaje iz master podataka i prijavljuje njihove signale na praćenje. Zove se pri pokretanju i povremeno, da nova ruka ili ostrvo uđu bez ponovnog pokretanja.</summary>
    public Task RefreshAsync(CancellationToken ct = default) => _operations.RunAsync(sp => { Refresh(sp.GetRequiredService<ITmsStore>()); return Task.CompletedTask; }, ct);

    private void Refresh(ITmsStore store)
    {
        LoadDevices(store);
        var watch = new List<string>(); var triggers = new Dictionary<string, Action<SignalValue>>(StringComparer.Ordinal);
        if (_options.HeartbeatTimeoutSeconds > 0 && HasAutomation) watch.Add(_heartbeatNode = _map.NodeId(Plant, "Heartbeat"));
        var arms = store.Set<Arm>().OrderBy(a => a.Id).ToList().Select(a => new ArmDevice(a.Id, a.Name, new DeviceRef(DeviceKind.Arm, a.Name))).ToList();
        if (Production("PresetController"))
            foreach (var arm in arms)
            {
                watch.AddRange(new[] { "Connected", "State", "Reference", "Preset", "Loaded", "TicketSeq", "TicketAck" }.Select(s => _map.NodeId(arm.Device, s)));
                var captured = arm;
                triggers[_map.NodeId(arm.Device, "TicketSeq")] = _ => Enqueue(() => TicketAsync(captured));
            }
        if (Production("FieldDevices"))
        {
            var readers = store.Set<Bay>().OrderBy(b => b.Id).ToList().Select(b => new Reader(CardReader.Island, b.Id, $"ostrvo {b.Name}", new DeviceRef(DeviceKind.Bay, b.Name)))
                .Concat(new[] { CardReader.EntryBarrier, CardReader.DocumentDesk, CardReader.ExitGate }.Select(g => new Reader(g, null, g.ToString(), new DeviceRef(DeviceKind.Gate, g.ToString()))));
            foreach (var reader in readers)
            {
                var node = _map.NodeId(reader.Device, "CardSeq"); var captured = reader;
                watch.Add(node);
                triggers[node] = value => OnReaderSeq(node, value, () => CardAsync(captured));
            }
            var plate = _map.NodeId(Lpr, "Seq");
            watch.Add(plate);
            triggers[plate] = value => OnReaderSeq(plate, value, PlateAsync);
        }
        _arms = arms; _triggers = triggers;
        _link.Watch(watch);
    }

    private bool HasAutomation => _link is not PlantLink link || link.HasAutomation;
    /// <summary>Uređaji povezani neposredno, samo za priključke koji rade sa stvarnom opremom.</summary>
    private void LoadDevices(ITmsStore store)
    {
        var all = store.Set<Equipment>().OrderBy(e => e.Id).ToList();
        if (all.Count == 0 && !HasAutomation) throw new InvalidOperationException("Priključci na automatiku su u produkciji, a nije zadat ni Integration:OpcUa:EndpointUrl ni jedan uređaj na strani Uređaji.");
        var open = store.Set<MeterAuthorization>().Where(a => a.Open).ToList();
        _devices.Load(all.Where(e => e.Active && Production(EquipmentService.PortOf(e.Target))).Select(e => (e, EquipmentService.TargetName(store, e))).Where(x => x.Item2 is not null).Select(x =>
        {
            var authorization = x.e.Target == EquipmentTarget.Arm ? open.FirstOrDefault(a => a.ArmId == x.e.TargetId) : null;
            var density = x.e.Target == EquipmentTarget.Tank ? store.Find<Material>(store.Find<Tank>(x.e.TargetId)?.MaterialId)?.Density15 : null;
            return (x.e, new DeviceContext(x.Item2!, density, authorization?.Reference, authorization?.StartedUtc));
        }).ToList());
    }

    // ---------- Pristup signalima za adaptere ----------
    public SignalValue? Cached(DeviceRef device, string signal) => _link.Cached(_map.NodeId(device, signal));

    public async Task<IReadOnlyList<SignalValue>> ReadAsync(DeviceRef device, CancellationToken ct, params string[] signals)
    {
        if (_devices.Blocked(device) is { } blocked) throw Unavailable(blocked);
        try { return await _link.ReadAsync(signals.Select(s => _map.NodeId(device, s)).ToList(), ct); }
        catch (OpcUaLinkException ex) { throw Unavailable(ex.Message); }
    }

    public async Task WriteAsync(DeviceRef device, CancellationToken ct, params (string Signal, object Value)[] values)
    {
        var writes = values.Select(v => new KeyValuePair<string, object>(_map.NodeId(device, v.Signal), Scaled(device, v.Signal, v.Value))).ToList();
        if (_devices.Blocked(device) is { } blocked) throw Unavailable(blocked);
        try { await _link.WriteAsync(writes, ct); }
        catch (OpcUaLinkException ex) { throw Unavailable(ex.Message); }
    }

    /// <summary>Broj iz signala, u jedinici servisa. Vrednost koja nije broj je neupotrebljiva isto kao i loš kvalitet.</summary>
    public decimal Number(DeviceRef device, string signal, SignalValue value)
    {
        if (!value.Good) throw Unavailable($"Signal {device} {signal} nije upotrebljiv ({value.StatusText}).");
        try
        {
            var number = Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
            if (double.IsNaN(number) || double.IsInfinity(number)) throw new FormatException();
            return (decimal)number * _map.Scale(device, signal);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentNullException)
        { throw Unavailable($"Signal {device} {signal} nema brojnu vrednost ('{value.Value}')."); }
    }

    private object Scaled(DeviceRef device, string signal, object value)
    {
        var scale = _map.Scale(device, signal);
        return scale == 1m || value is string or bool or DateTime ? value : Convert.ToDecimal(value, CultureInfo.InvariantCulture) / scale;
    }

    public static TmsException Unavailable(string message) => new(message, 503);

    /// <summary>Zašto se podacima iz automatike trenutno ne može verovati; null kada može.</summary>
    public string? Problem()
    {
        var status = _link.Status;
        if (status.State != LinkState.Connected) return $"Nema veze sa sistemom automatike. {status.LastError}".Trim();
        if (_options.HeartbeatTimeoutSeconds <= 0 || _heartbeatNode is null) return null;
        var beat = _link.Cached(_heartbeatNode);
        if (beat is not { Good: true }) return $"Brojač Plant.Heartbeat nije dostupan ({beat?.StatusText ?? "nema vrednosti"}); podaci iz automatike nisu potvrđeno živi.";
        var at = Interlocked.Read(ref _heartbeatAt);
        if (at == 0) return null;   // prva vrednost brojača je upravo stigla; njena obrada je u toku
        var age = (Environment.TickCount64 - at) / 1000;
        return age > _options.HeartbeatTimeoutSeconds ? $"Automatika ne osvežava podatke već {age} s (brojač Plant.Heartbeat stoji)." : null;
    }

    /// <summary>
    /// Isto pitanje za jedan uređaj. Uređaj povezan neposredno ne zavisi od veze sa automatikom; da li se javlja pokazuje samo čitanje.
    /// </summary>
    public string? Problem(DeviceRef device) => _devices.Has(device) ? _devices.Blocked(device) : HasAutomation ? Problem() : "Uređaj nije opisan na strani Uređaji, a sistem automatike nije podešen.";
    private bool Ready(DeviceRef device) => _devices.Has(device) ? _devices.Ready(device) : HasAutomation && _link.Status.State == LinkState.Connected;
    public void EnsureAlive(DeviceRef device) { if (Problem(device) is { } problem) throw Unavailable(problem); }

    // ---------- Komande računaru protoka ----------
    /// <summary>
    /// Šalje komandu ruci i čeka da je automatika potvrdi: upis podataka, pa redni broj komande, pa čekanje da automatika
    /// vrati isti redni broj sa ishodom. Vraća ishod (ArmCommand.Accepted ili razlog odbijanja).
    /// </summary>
    public async Task<int> CommandAsync(ArmDevice arm, int code, CancellationToken ct, params (string Signal, object Value)[] data)
    {
        var gate = _commandLocks.GetOrAdd(arm.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var before = await ReadAsync(arm.Device, ct, "CmdSeq", "AckSeq");
            var seq = unchecked(Math.Max(Unsigned(before[0]), Unsigned(before[1])) + 1);
            if (seq == 0) seq = 1;
            await WriteAsync(arm.Device, ct, data.Append(("CmdCode", code)).ToArray());
            // Redni broj ide poslednji: tek njegova promena kaže automatici da je komanda cela.
            await WriteAsync(arm.Device, ct, ("CmdSeq", seq));
            var deadline = Environment.TickCount64 + Math.Max(500, _options.CommandTimeoutMs);
            while (Environment.TickCount64 < deadline)
            {
                var ack = await ReadAsync(arm.Device, ct, "AckSeq", "AckResult");
                if (ack[0].Good && ack[1].Good && Unsigned(ack[0]) == seq) return Convert.ToInt32(ack[1].Value, CultureInfo.InvariantCulture);
                await Task.Delay(100, ct);
            }
            if (code == ArmCommand.Authorize)
            {
                // Odobrenje koje nije potvrđeno ne sme da ostane da "visi": automatici se šalje prekid, pa i ako ga je u međuvremenu
                // prihvatila, točenje neće početi bez znanja servisa.
                try { await WriteAsync(arm.Device, CancellationToken.None, ("CmdCode", ArmCommand.Abort)); await WriteAsync(arm.Device, CancellationToken.None, ("CmdSeq", unchecked(seq + 1))); }
                catch (TmsException) { }
            }
            throw new TmsException($"Automatika nije potvrdila komandu za {arm.Name} za {Math.Max(500, _options.CommandTimeoutMs) / 1000.0:0.#} s.", 504);
        }
        finally { gate.Release(); }
    }

    private static uint Unsigned(SignalValue value)
    {
        try { return value.Good ? Convert.ToUInt32(value.Value, CultureInfo.InvariantCulture) : 0; }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { return 0; }
    }

    // ---------- Događaji iz automatike ----------
    private void OnChanged(string nodeId, SignalValue value)
    {
        if (nodeId == _heartbeatNode && value.Good) Interlocked.Exchange(ref _heartbeatAt, Environment.TickCount64);
        if (_triggers.TryGetValue(nodeId, out var trigger)) trigger(value);
    }

    private void OnState(LinkState state)
    {
        // Očitavanja kartica dok veze nije bilo nisu događaji: vozilo je možda odavno otišlo.
        if (state == LinkState.Disconnected) _readerSeq.Clear();
        // Svaka promena stanja veze ide u dnevnik operatera; ponovljeni pokušaji povezivanja ne.
        if (state == LinkState.Connected)
        {
            _connectedOnce = true;
            Enqueue(() => NoteAsync("Veza sa sistemom automatike je uspostavljena."));
            // Točenja završena dok veze nije bilo ostavila su listiće na rukama: preuzimaju se odmah po povezivanju.
            if (Production("PresetController")) foreach (var arm in _arms) { var captured = arm; Enqueue(() => TicketAsync(captured)); }
        }
        else Enqueue(() => NoteAsync("Veza sa sistemom automatike je prekinuta."));
        _noted = true;
    }

    private void OnDevice(DeviceRef device, string name, bool online, string? error)
    {
        if (!online) foreach (var node in _readerSeq.Keys.Where(n => n.StartsWith(DeviceHub.Prefix, StringComparison.Ordinal))) if (_map.NodeId(device, "CardSeq") == node) _readerSeq.TryRemove(node, out _);
        Enqueue(() => NoteAsync(online ? $"Uređaj {name} je na vezi." : $"Uređaj {name} se ne javlja. {error}".Trim()));
    }

    private void OnReaderSeq(string node, SignalValue value, Func<Task> read)
    {
        if (!value.Good) return;
        var seq = Unsigned(value);
        var known = _readerSeq.TryGetValue(node, out var last);
        _readerSeq[node] = seq;
        if (known && seq != last) Enqueue(read);
    }

    private void Enqueue(Func<Task> work) => _work.Writer.TryWrite(work);

    private async Task WorkAsync()
    {
        await foreach (var work in _work.Reader.ReadAllAsync())
        {
            try { await work(); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex) { _log.LogError(ex, "Greška u obradi događaja iz automatike"); }
        }
    }

    /// <summary>Povremeno: listići koji još nisu potvrđeni (obrada nije uspela ili je veza pukla) i novi uređaji iz master podataka.</summary>
    private async Task SweepAsync()
    {
        var round = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(RetryInterval, _stop.Token);
                if (++round % 12 == 0 | _devices.TakeDirty()) try { await RefreshAsync(_stop.Token); } catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogError(ex, "Uređaji iz master podataka nisu učitani"); }
                // Servis koji se posle pokretanja nije povezao to jednom upiše u dnevnik operatera, sa razlogom.
                if (round == 2 && !_connectedOnce && !_noted) { _noted = true; var error = _link.Status.LastError; Enqueue(() => NoteAsync($"Veza sa sistemom automatike nije uspostavljena. {error}".Trim())); }
                if (!Production("PresetController")) continue;
                foreach (var arm in _arms.Where(a => Ready(a.Device)))
                    if (Cached(arm.Device, "TicketSeq") is { Good: true } seq && Unsigned(seq) != 0 && Unsigned(seq) != Unsigned(Cached(arm.Device, "TicketAck") ?? default))
                    { var captured = arm; Enqueue(() => TicketAsync(captured)); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private Task NoteAsync(string message) => _operations.RunAsync(sp =>
    {
        sp.GetRequiredService<Journal>().Write(LogCategory.System, message);
        return Task.CompletedTask;
    }, _stop.Token);

    /// <summary>Preuzima merni listić sa ruke, predaje ga servisu i tek posle uspešnog knjiženja potvrđuje automatici.</summary>
    private async Task TicketAsync(ArmDevice arm)
    {
        if (!Ready(arm.Device)) return;
        // Redni broj se čita i na početku i na kraju: ako se između promenio, automatika upravo upisuje nov listić.
        var v = await ReadAsync(arm.Device, _stop.Token, "TicketSeq", "TicketAck", "TicketReference", "TicketGross", "TicketNet", "TicketMass", "TicketDensity", "TicketTemperature",
            "TicketStarted", "TicketEnded", "TicketCompleted", "TicketValid", "TicketFault", "TicketSeq");
        var seq = Unsigned(v[0]);
        if (!v[0].Good || seq == 0 || seq == Unsigned(v[1])) return;
        if (seq != Unsigned(v[13])) return;   // sledeći krug će ga zateći celog
        if (v.Skip(2).Take(10).Any(x => !x.Good)) { _log.LogWarning("Merni listić {Seq} na ruci {Arm} još nije čitljiv; pokušaj se ponavlja.", seq, arm.Name); return; }
        var reference = Convert.ToString(v[2].Value, CultureInfo.InvariantCulture) ?? "";
        if (!_booked.TryGetValue(arm.Id, out var booked) || booked != (seq, reference))
        {
            var fault = v[12].Good ? Convert.ToString(v[12].Value, CultureInfo.InvariantCulture) : null;
            var ticket = new MeterTicket(reference, arm.Id, Number(arm.Device, "TicketGross", v[3]), Number(arm.Device, "TicketNet", v[4]), Number(arm.Device, "TicketMass", v[5]),
                Number(arm.Device, "TicketDensity", v[6]), Number(arm.Device, "TicketTemperature", v[7]), Time(v[8]), Time(v[9]),
                Convert.ToBoolean(v[10].Value, CultureInfo.InvariantCulture), Convert.ToBoolean(v[11].Value, CultureInfo.InvariantCulture), string.IsNullOrWhiteSpace(fault) ? null : fault);
            await _operations.RunAsync(sp => sp.GetRequiredService<IFieldEvents>().OnMeterTicketAsync(ticket, _stop.Token), _stop.Token);
            _booked[arm.Id] = (seq, reference);
        }
        await WriteAsync(arm.Device, _stop.Token, ("TicketAck", seq));
    }

    private static DateTime Time(SignalValue value) => value.Value is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : DateTime.UtcNow;

    private async Task CardAsync(Reader reader)
    {
        var v = await ReadAsync(reader.Device, _stop.Token, "Card");
        var tag = v[0].Good ? Convert.ToString(v[0].Value, CultureInfo.InvariantCulture)?.Trim() : null;
        if (string.IsNullOrEmpty(tag)) { _log.LogWarning("Čitač {Reader} je javio očitavanje bez broja kartice ({Status}).", reader.Label, v[0].StatusText); return; }
        await EventAsync($"Čitač {reader.Label}, kartica {tag}", sp => sp.GetRequiredService<FieldEventService>().OnCardReadAsync(reader.Kind, tag, reader.BayId, _stop.Token));
    }

    private async Task PlateAsync()
    {
        var v = await ReadAsync(Lpr, _stop.Token, "Plate");
        var plate = v[0].Good ? Convert.ToString(v[0].Value, CultureInfo.InvariantCulture)?.Trim() : null;
        if (string.IsNullOrEmpty(plate)) return;
        await EventAsync($"Kamera na ulazu, registracija {plate}", sp => sp.GetRequiredService<FieldEventService>().OnPlateReadAsync(plate, _stop.Token));
    }

    /// <summary>Očitavanje koje servis odbije (nepoznata kartica, vozilo nije pozvano) nije greška servisa: ostaje zapis u dnevniku uređaja.</summary>
    private async Task EventAsync(string what, Func<IServiceProvider, Task> handle)
    {
        try { await _operations.RunAsync(handle, _stop.Token); }
        catch (TmsException ex) when (ex.KeepChanges) { /* servis je razlog već upisao u dnevnik */ }
        catch (TmsException ex)
        {
            await _operations.RunAsync(sp => { sp.GetRequiredService<Journal>().Write(LogCategory.Device, $"{what}: {ex.Message}"); return Task.CompletedTask; }, _stop.Token);
        }
    }
}
