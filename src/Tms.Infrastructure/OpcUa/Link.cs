using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Workstation.ServiceModel.Ua;
using Workstation.ServiceModel.Ua.Channels;

namespace Tms.Infrastructure.OpcUa;

// =====================================================================================
// VEZA sa OPC UA serverom: povezivanje, oporavak posle prekida, čitanje, upis i praćenje promena.
//
// Ostatak servisa vidi samo IOpcUaLink i adrese čvorova kao tekst. Biblioteka kojom se protokol govori
// (Workstation.UaClient, licenca MIT) koristi se samo u ovom fajlu, pa se može zameniti bez izmene adaptera.
// =====================================================================================

public enum LinkState { Disconnected, Connected }

/// <summary>Vrednost signala sa kvalitetom i vremenima, onako kako ju je dao server.</summary>
public readonly record struct SignalValue(object? Value, uint Status, DateTime SourceUtc, DateTime ServerUtc)
{
    /// <summary>Kvalitet "dobar". Neizvesna vrednost se ne računa u dobre: po njoj se ne knjiži i ne odobrava.</summary>
    public bool Good => (Status & 0xC0000000) == 0;
    /// <summary>Objašnjenje uređaja koji je povezan neposredno, rečima.</summary>
    public string? Note { get; init; }
    public string StatusText => Note?.TrimEnd('.') ?? OpcUaStatus.Describe(Status);
}

public record LinkStatus(LinkState State, string Endpoint, DateTime? SinceUtc, string? LastError);

public class OpcUaLinkException : Exception
{
    public bool NotConnected { get; }
    public OpcUaLinkException(string message, bool notConnected = false) : base(message) => NotConnected = notConnected;
}

public interface IOpcUaLink
{
    LinkStatus Status { get; }
    /// <summary>Promena stanja veze. Poziva se redom, sa iste niti kao i <see cref="Changed"/>.</summary>
    event Action<LinkState>? StateChanged;
    /// <summary>Promena vrednosti praćenog čvora. Pozivi stižu jedan po jedan; rukovalac ne sme dugo da traje.</summary>
    event Action<string, SignalValue>? Changed;
    /// <summary>Čita trenutne vrednosti sa servera. Baca <see cref="OpcUaLinkException"/> ako veze nema ili server ne odgovori na vreme.</summary>
    Task<IReadOnlyList<SignalValue>> ReadAsync(IReadOnlyList<string> nodeIds, CancellationToken ct = default);
    /// <summary>Upisuje vrednosti, svaku u tipu koji čvor ima na serveru. Baca <see cref="OpcUaLinkException"/> ako server odbije bilo koju.</summary>
    Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, CancellationToken ct = default);
    /// <summary>Dodaje čvorove u praćenje. Praćenje se samo obnavlja posle svakog ponovnog povezivanja.</summary>
    void Watch(IEnumerable<string> nodeIds);
    /// <summary>Poslednja vrednost praćenog čvora; null dok veze nema ili vrednost još nije stigla.</summary>
    SignalValue? Cached(string nodeId);
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
}

public static class OpcUaStatus
{
    private static readonly Dictionary<uint, string> Names = new()
    {
        [0x80020000] = "BadInternalError", [0x80050000] = "BadCommunicationError", [0x800A0000] = "BadTimeout", [0x80130000] = "BadSecurityChecksFailed",
        [0x801F0000] = "BadUserAccessDenied", [0x80200000] = "BadIdentityTokenInvalid", [0x80210000] = "BadIdentityTokenRejected", [0x80310000] = "BadNoCommunication",
        [0x80320000] = "BadWaitingForInitialData", [0x80330000] = "BadNodeIdInvalid", [0x80340000] = "BadNodeIdUnknown", [0x80350000] = "BadAttributeIdInvalid",
        [0x803A0000] = "BadNotReadable", [0x803B0000] = "BadNotWritable", [0x803C0000] = "BadOutOfRange", [0x80740000] = "BadTypeMismatch",
        [0x808A0000] = "BadNotConnected", [0x808B0000] = "BadDeviceFailure", [0x808C0000] = "BadSensorFailure", [0x808D0000] = "BadOutOfService",
        [0x40000000] = "Uncertain", [0x408F0000] = "UncertainNoCommunicationLastUsableValue", [0x40900000] = "UncertainLastUsableValue", [0x40930000] = "UncertainSensorNotAccurate",
    };
    public static string Describe(uint status) => status == 0 ? "Good" : Names.TryGetValue(status & 0xFFFF0000, out var name) ? name : $"0x{status:X8}";
}

/// <summary>Veza preko biblioteke Workstation.UaClient.</summary>
public sealed class WorkstationOpcUaLink : IOpcUaLink
{
    private sealed class Session
    {
        public required ClientSessionChannel Channel { get; init; }
        public TaskCompletionSource Lost { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public uint SubscriptionId;
        /// <summary>Adresa čvora po oznaci koju server vraća uz promenu.</summary>
        public List<string> Handles { get; } = new();
        public HashSet<string> Monitored { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, uint> Types { get; } = new(StringComparer.Ordinal);
        public IDisposable? Feed;
    }

    private readonly OpcUaOptions _options; private readonly ILogger _log; private readonly ILoggerFactory? _loggers;
    private readonly ConcurrentDictionary<string, SignalValue> _cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _watched = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _poke = new(0);
    private readonly Channel<Action> _dispatch = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private volatile Session? _session; private volatile LinkStatus _status;
    private Task? _supervisor, _dispatcher; private string? _lastLogged;

    public WorkstationOpcUaLink(OpcUaOptions options, ILoggerFactory loggers)
    {
        _options = options; _loggers = loggers; _log = loggers.CreateLogger("Tms.OpcUa");
        _status = new LinkStatus(LinkState.Disconnected, options.EndpointUrl, null, "Povezivanje još nije pokušano.");
    }

    public LinkStatus Status => _status;
    public event Action<LinkState>? StateChanged;
    public event Action<string, SignalValue>? Changed;

    private TimeSpan RequestTimeout => TimeSpan.FromMilliseconds(Math.Max(500, _options.RequestTimeoutMs));

    public Task StartAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_options.EndpointUrl)) throw new InvalidOperationException("Nije zadata adresa OPC UA servera (Integration:OpcUa:EndpointUrl).");
        SecurityPolicyUri();   // neispravno podešavanje treba da se vidi pri pokretanju, ne pri prvom pokušaju povezivanja
        _dispatcher ??= Task.Run(DispatchAsync);
        _supervisor ??= Task.Run(() => SuperviseAsync(_stop.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _stop.Cancel();
        if (_supervisor is not null) try { await _supervisor.WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* gašenje ne čeka vezu koja ne odgovara */ }
        _dispatch.Writer.TryComplete();
        if (_dispatcher is not null) try { await _dispatcher.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    }

    // ---------- Praćenje ----------
    public void Watch(IEnumerable<string> nodeIds)
    {
        var added = false;
        lock (_watched) foreach (var id in nodeIds) added |= _watched.Add(id);
        if (added) _poke.Release();
    }

    /// <remarks>Dok veze nema ne vraća ništa: vrednost od pre prekida ne sme da se čita kao trenutno stanje.</remarks>
    public SignalValue? Cached(string nodeId) => _session is not null && _cache.TryGetValue(nodeId, out var value) ? value : null;

    // ---------- Čitanje i upis ----------
    public async Task<IReadOnlyList<SignalValue>> ReadAsync(IReadOnlyList<string> nodeIds, CancellationToken ct = default)
    {
        if (nodeIds.Count == 0) return Array.Empty<SignalValue>();
        var session = Connected();
        var request = new ReadRequest
        {
            TimestampsToReturn = TimestampsToReturn.Both,
            NodesToRead = nodeIds.Select(id => new ReadValueId { NodeId = Parse(id), AttributeId = AttributeIds.Value }).ToArray()
        };
        var response = await CallAsync(session, c => c.ReadAsync(request, ct), ct);
        var results = response.Results ?? Array.Empty<DataValue?>();
        if (results.Length != nodeIds.Count) throw new OpcUaLinkException($"Server je na čitanje {nodeIds.Count} čvorova vratio {results.Length} vrednosti.");
        return results.Select(ToSignal).ToArray();
    }

    public async Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, CancellationToken ct = default)
    {
        if (values.Count == 0) return;
        var session = Connected();
        await LearnTypesAsync(session, values.Select(v => v.Key).ToList(), ct);
        var request = new WriteRequest
        {
            NodesToWrite = values.Select(v => new WriteValue { NodeId = Parse(v.Key), AttributeId = AttributeIds.Value, Value = new DataValue(Coerce(v.Key, v.Value, session.Types[v.Key])) }).ToArray()
        };
        var response = await CallAsync(session, c => c.WriteAsync(request, ct), ct);
        var results = response.Results ?? Array.Empty<StatusCode>();
        for (var i = 0; i < values.Count; i++)
        {
            var status = i < results.Length ? (uint)results[i] : 0x80020000u;
            if ((status & 0xC0000000) != 0) throw new OpcUaLinkException($"Server je odbio upis u {values[i].Key}: {OpcUaStatus.Describe(status)}.");
        }
    }

    /// <summary>Tip čvora se pita jednom po vezi: server odbija upis vrednosti koja nije u tipu čvora.</summary>
    private async Task LearnTypesAsync(Session session, List<string> nodeIds, CancellationToken ct)
    {
        var unknown = nodeIds.Where(id => !session.Types.ContainsKey(id)).Distinct().ToList();
        if (unknown.Count == 0) return;
        var request = new ReadRequest { NodesToRead = unknown.Select(id => new ReadValueId { NodeId = Parse(id), AttributeId = AttributeIds.DataType }).ToArray() };
        var response = await CallAsync(session, c => c.ReadAsync(request, ct), ct);
        for (var i = 0; i < unknown.Count; i++)
        {
            var result = response.Results?[i];
            if (result is null || StatusCode.IsBad(result.StatusCode)) throw new OpcUaLinkException($"Čvor {unknown[i]} nije dostupan za upis: {OpcUaStatus.Describe(result?.StatusCode ?? 0x80340000u)}.");
            if (result.Value is not NodeId { NamespaceIndex: 0, IdType: IdType.Numeric } type || (uint)type.Identifier is < 1 or > 13)
                throw new OpcUaLinkException($"Čvor {unknown[i]} ima tip {result.Value} u koji servis ne ume da upiše; podržani su osnovni tipovi (logički, celi i realni brojevi, tekst, vreme).");
            session.Types[unknown[i]] = (uint)type.Identifier;
        }
    }

    private static object Coerce(string nodeId, object value, uint type)
    {
        try
        {
            var inv = CultureInfo.InvariantCulture;
            return type switch
            {
                1 => Convert.ToBoolean(value, inv), 2 => Convert.ToSByte(value, inv), 3 => Convert.ToByte(value, inv), 4 => Convert.ToInt16(value, inv), 5 => Convert.ToUInt16(value, inv),
                6 => Convert.ToInt32(value, inv), 7 => Convert.ToUInt32(value, inv), 8 => Convert.ToInt64(value, inv), 9 => Convert.ToUInt64(value, inv),
                10 => Convert.ToSingle(value, inv), 11 => Convert.ToDouble(value, inv), 12 => Convert.ToString(value, inv) ?? "",
                _ => value is DateTime time ? time.ToUniversalTime() : Convert.ToDateTime(value, inv)
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new OpcUaLinkException($"Vrednost '{Convert.ToString(value, CultureInfo.InvariantCulture)}' ne može u čvor {nodeId} (tip {type}): {ex.Message}");
        }
    }

    private Session Connected() => _session ?? throw new OpcUaLinkException($"Nema veze sa sistemom automatike ({_options.EndpointUrl}).", notConnected: true);

    private async Task<T> CallAsync<T>(Session session, Func<ClientSessionChannel, Task<T>> call, CancellationToken ct)
    {
        try { return await call(session.Channel).WaitAsync(RequestTimeout, ct); }
        catch (TimeoutException)
        {
            // Server koji ne odgovara je za servis isto što i prekinuta veza: sesija se napušta i pravi nova.
            session.Lost.TrySetResult();
            throw new OpcUaLinkException($"Sistem automatike nije odgovorio za {RequestTimeout.TotalSeconds:0.#} s.", notConnected: true);
        }
        catch (ServiceResultException ex)
        {
            session.Lost.TrySetResult();
            throw new OpcUaLinkException($"Greška u vezi sa sistemom automatike: {ex.Message}", notConnected: true);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            session.Lost.TrySetResult();
            throw new OpcUaLinkException($"Veza sa sistemom automatike je prekinuta: {ex.Message}", notConnected: true);
        }
    }

    private static NodeId Parse(string nodeId) =>
        NodeId.TryParse(nodeId, out var parsed) ? parsed : throw new OpcUaLinkException($"Adresa čvora '{nodeId}' nije ispravna; očekuje se oblik ns=2;s=Naziv ili ns=2;i=1234.");

    private static SignalValue ToSignal(DataValue? value) =>
        value is null ? new SignalValue(null, 0x80020000u, default, default) : new SignalValue(value.Value, value.StatusCode, value.SourceTimestamp, value.ServerTimestamp);

    // ---------- Povezivanje i oporavak ----------
    private string SecurityPolicyUri() => _options.SecurityPolicy.Trim().ToLowerInvariant() switch
    {
        "" or "none" => SecurityPolicyUris.None,
        "basic256sha256" => SecurityPolicyUris.Basic256Sha256,
        _ => throw new InvalidOperationException($"Integration:OpcUa:SecurityPolicy = '{_options.SecurityPolicy}' nije podržano; moguće vrednosti su None i Basic256Sha256.")
    };

    private ClientSessionChannel Open()
    {
        var policy = SecurityPolicyUri();
        var description = new ApplicationDescription
        {
            ApplicationName = "Tank Management Service", ApplicationUri = $"urn:{System.Net.Dns.GetHostName()}:TMS", ApplicationType = ApplicationType.Client
        };
        // Sertifikat servisa je potreban samo za zaštićen kanal; pravi se sam pri prvom povezivanju i ostaje u folderu.
        var store = policy == SecurityPolicyUris.None ? null
            : new DirectoryStore(Path.GetFullPath(_options.CertificateFolder, AppContext.BaseDirectory), acceptAllRemoteCertificates: _options.TrustAnyServerCertificate, createLocalCertificateIfNotExist: true);
        IUserIdentity identity = string.IsNullOrEmpty(_options.Username) ? new AnonymousIdentity() : new UserNameIdentity(_options.Username, _options.Password);
        return new ClientSessionChannel(description, store, identity, _options.EndpointUrl, policy, _loggers,
            new ClientSessionChannelOptions { TimeoutHint = (uint)RequestTimeout.TotalMilliseconds });
    }

    private async Task SuperviseAsync(CancellationToken stop)
    {
        var pause = TimeSpan.FromSeconds(1);
        while (!stop.IsCancellationRequested)
        {
            Session? session = null;
            try
            {
                var channel = Open();
                session = new Session { Channel = channel };
                var lost = session.Lost;
                channel.Faulted += (_, _) => lost.TrySetResult();
                channel.Closed += (_, _) => lost.TrySetResult();
                // Povezivanje obuhvata razmenu sa serverom u više koraka, pa mu se daje više vremena nego jednom čitanju.
                await channel.OpenAsync(stop).WaitAsync(RequestTimeout * 3, stop);
                await SubscribeAsync(session, stop);
                _session = session;
                SetState(LinkState.Connected, null);
                pause = TimeSpan.FromSeconds(1);
                await KeepAsync(session, stop);
                if (!stop.IsCancellationRequested) Report("Veza sa sistemom automatike je prekinuta.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { Report($"Povezivanje sa sistemom automatike nije uspelo: {Describe(ex)}"); }
            finally
            {
                _session = null;
                // Prvo prestaje prijem promena, pa se brišu vrednosti: promena koja stigne u poslednjem trenutku ne sme da ostane kao važeća.
                session?.Feed?.Dispose();
                _cache.Clear();
                if (session is not null)
                {
                    try { if (stop.IsCancellationRequested) await session.Channel.CloseAsync().WaitAsync(TimeSpan.FromSeconds(2)); else await session.Channel.AbortAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch { /* kanal koji je već pao ne mora lepo da se zatvori */ }
                }
                if (_status.State == LinkState.Connected) SetState(LinkState.Disconnected, _status.LastError);
            }
            try { await Task.Delay(pause, stop); } catch (OperationCanceledException) { }
            pause = TimeSpan.FromSeconds(Math.Min(Math.Max(1, _options.ReconnectMaxSeconds), pause.TotalSeconds * 2));
        }
    }

    /// <summary>Drži sesiju dok traje: dodaje nove čvorove u praćenje i povremeno proverava da li server odgovara.</summary>
    private async Task KeepAsync(Session session, CancellationToken stop)
    {
        var probe = new ReadRequest { NodesToRead = new[] { new ReadValueId { NodeId = NodeId.Parse(VariableIds.Server_ServerStatus_State), AttributeId = AttributeIds.Value } } };
        var every = TimeSpan.FromMilliseconds(Math.Clamp(_options.RequestTimeoutMs, 1000, 5000));
        var misses = 0;
        while (!session.Lost.Task.IsCompleted && !stop.IsCancellationRequested)
        {
            var poked = _poke.WaitAsync(every, stop);
            await Task.WhenAny(session.Lost.Task, poked);
            if (session.Lost.Task.IsCompleted) return;
            if (poked.IsCanceled) return;
            if (poked is { IsCompletedSuccessfully: true, Result: true }) { await SubscribeAsync(session, stop); continue; }
            try { await session.Channel.ReadAsync(probe, stop).WaitAsync(RequestTimeout, stop); misses = 0; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            // Kabl izvučen iz mreže ne javlja prekid: veza se proglašava mrtvom kada server dva puta zaredom ne odgovori.
            catch (Exception) { if (++misses >= 2) return; }
        }
    }

    /// <summary>Pravi pretplatu (prvi put u sesiji) i dodaje u nju čvorove koji još nisu praćeni; zatim čita njihove trenutne vrednosti.</summary>
    private async Task SubscribeAsync(Session session, CancellationToken stop)
    {
        List<string> missing;
        lock (_watched) missing = _watched.Where(id => !session.Monitored.Contains(id)).ToList();
        if (session.Feed is null)
        {
            var interval = Math.Max(100, _options.PublishingIntervalMs);
            var created = await session.Channel.CreateSubscriptionAsync(new CreateSubscriptionRequest
            {
                RequestedPublishingInterval = interval, RequestedMaxKeepAliveCount = 10, RequestedLifetimeCount = 60, PublishingEnabled = true
            }, stop).WaitAsync(RequestTimeout, stop);
            session.SubscriptionId = created.SubscriptionId;
            session.Feed = session.Channel.Subscribe(new Observer(response => OnPublish(session, response), () => session.Lost.TrySetResult()));
        }
        foreach (var batch in missing.Chunk(500))
        {
            int first;
            lock (session.Handles) { first = session.Handles.Count; session.Handles.AddRange(batch); }
            var request = new CreateMonitoredItemsRequest
            {
                SubscriptionId = session.SubscriptionId, TimestampsToReturn = TimestampsToReturn.Both,
                ItemsToCreate = batch.Select((id, n) => new MonitoredItemCreateRequest
                {
                    ItemToMonitor = new ReadValueId { NodeId = Parse(id), AttributeId = AttributeIds.Value }, MonitoringMode = MonitoringMode.Reporting,
                    RequestedParameters = new MonitoringParameters { ClientHandle = (uint)(first + n), QueueSize = 10, DiscardOldest = true, SamplingInterval = Math.Max(100, _options.PublishingIntervalMs) }
                }).ToArray()
            };
            var response = await session.Channel.CreateMonitoredItemsAsync(request, stop).WaitAsync(RequestTimeout, stop);
            for (var i = 0; i < batch.Length; i++)
            {
                session.Monitored.Add(batch[i]);
                var status = (uint)(response.Results?[i]?.StatusCode ?? 0x80020000u);
                // Čvor koga nema na serveru (pogrešna adresa u mapi) ne obara vezu: vidi se kao signal lošeg kvaliteta i u dnevniku.
                if ((status & 0x80000000) != 0) { Store(batch[i], new SignalValue(null, status, default, default)); _log.LogWarning("Čvor {NodeId} se ne može pratiti: {Status}", batch[i], OpcUaStatus.Describe(status)); }
            }
            // Server ne mora da pošalje trenutnu vrednost dok se ona ne promeni, pa se početno stanje čita odmah.
            var readable = batch.Where(id => !_cache.ContainsKey(id)).ToArray();
            if (readable.Length == 0) continue;
            var now = await session.Channel.ReadAsync(new ReadRequest
            {
                TimestampsToReturn = TimestampsToReturn.Both,
                NodesToRead = readable.Select(id => new ReadValueId { NodeId = Parse(id), AttributeId = AttributeIds.Value }).ToArray()
            }, stop).WaitAsync(RequestTimeout, stop);
            for (var i = 0; i < readable.Length; i++) Store(readable[i], ToSignal(now.Results?[i]));
        }
    }

    private void OnPublish(Session session, PublishResponse response)
    {
        if (response.SubscriptionId != session.SubscriptionId) return;
        foreach (var notification in response.NotificationMessage?.NotificationData?.OfType<DataChangeNotification>() ?? Enumerable.Empty<DataChangeNotification>())
            foreach (var item in notification.MonitoredItems ?? Array.Empty<MonitoredItemNotification?>())
            {
                if (item is null) continue;
                string? nodeId;
                lock (session.Handles) nodeId = item.ClientHandle < session.Handles.Count ? session.Handles[(int)item.ClientHandle] : null;
                // Promena iz sesije koja je u međuvremenu napuštena se ne prima.
                if (nodeId is not null && !session.Lost.Task.IsCompleted) Store(nodeId, ToSignal(item.Value));
            }
    }

    private void Store(string nodeId, SignalValue value)
    {
        _cache[nodeId] = value;
        _dispatch.Writer.TryWrite(() => Changed?.Invoke(nodeId, value));
    }

    private void SetState(LinkState state, string? error)
    {
        _status = new LinkStatus(state, _options.EndpointUrl, state == LinkState.Connected ? DateTime.UtcNow : null, error);
        if (state == LinkState.Connected) { _lastLogged = null; _log.LogInformation("Povezan sa sistemom automatike: {Endpoint}", _options.EndpointUrl); }
        _dispatch.Writer.TryWrite(() => StateChanged?.Invoke(state));
    }

    /// <summary>Isti razlog se u dnevnik upisuje jednom, ne pri svakom pokušaju povezivanja.</summary>
    private void Report(string message)
    {
        var connected = _status.State == LinkState.Connected;
        _status = _status with { LastError = message };
        if (connected) SetState(LinkState.Disconnected, message);
        if (_lastLogged == message) return;
        _lastLogged = message;
        _log.LogWarning("{Message} ({Endpoint})", message, _options.EndpointUrl);
    }

    private static string Describe(Exception ex) => ex switch
    {
        TimeoutException => "server nije odgovorio na vreme.",
        ServiceResultException s => $"{OpcUaStatus.Describe(s.StatusCode)}: {s.Message}",
        AggregateException a => Describe(a.GetBaseException()),
        _ => ex.Message
    };

    private async Task DispatchAsync()
    {
        await foreach (var action in _dispatch.Reader.ReadAllAsync())
        {
            try { action(); }
            catch (Exception ex) { _log.LogError(ex, "Greška u obradi promene signala"); }
        }
    }

    private sealed class Observer : IObserver<PublishResponse>
    {
        private readonly Action<PublishResponse> _next; private readonly Action _ended;
        public Observer(Action<PublishResponse> next, Action ended) { _next = next; _ended = ended; }
        public void OnNext(PublishResponse value) => _next(value);
        public void OnError(Exception error) => _ended();
        public void OnCompleted() => _ended();
    }
}
