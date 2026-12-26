using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LibUA.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tms.Infrastructure.OpcUa;

namespace Tms.PlantEmulator;

/// <summary>Koji uređaji postoje u probnom postrojenju. Nazivi su isti kao u master podacima servisa.</summary>
public class PlantLayout
{
    public record TankSpec(string Name, double CapacityL, double VolumeL, double Density15);
    /// <param name="Tank">Rezervoar iz kog ruka toči (ili u koji prima), da se nivo pomera kao na pravom postrojenju; može i bez njega.</param>
    public record ArmSpec(string Name, string? Tank);
    public List<ArmSpec> Arms { get; set; } = new();
    public List<TankSpec> Tanks { get; set; } = new();
    public List<string> Bays { get; set; } = new();
    public List<string> Gates { get; set; } = new() { "EntryBarrier", "DocumentDesk", "ExitGate" };
}

/// <summary>
/// Probno postrojenje iza OPC UA servera: čvorovi iz spiska signala servisa i ponašanje automatike
/// (prijem komande i potvrda, točenje, merni listić koji čeka potvrdu, brojač koji pokazuje da je automatika živa).
/// </summary>
public sealed class EmulatedPlant : LibUA.Server.Application, IDisposable
{
    private sealed class ArmRun
    {
        public uint SeenCmd; public long AckDueAt; public uint PendingSeq; public int PendingResult; public bool HasPending;
        public bool Stop; public DateTime Started; public double Density = 835; public int Direction; public string? Tank;
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, (SignalDef Def, DataValue Value)> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ArmRun> _arms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlantLayout.TankSpec> _tanks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _volumes = new(StringComparer.Ordinal);
    private readonly SignalMap _map = new(new OpcUaOptions());
    private readonly X509Certificate2 _certificate; private readonly RSA _key;
    private readonly ILogger _log;
    private LibUA.Server.Master? _server; private Timer? _timer; private long _lastTick, _lastBeat;
    private (string User, string Password)? _login;

    // ---------- Ponašanje koje test ili operater probe može da menja ----------
    /// <summary>Brzina točenja, litara u sekundi.</summary>
    public double FlowLitersPerSecond { get; set; } = 500;
    public double TemperatureC { get; set; } = 18.5;
    /// <summary>Koliko automatika čeka pre nego što odgovori na komandu (ms).</summary>
    public int AckDelayMs { get; set; }
    /// <summary>Brojač Plant.Heartbeat stoji: automatika je "zamrznuta", iako server odgovara.</summary>
    public bool Frozen { get; set; }
    public int Port { get; private set; }
    public byte[] CertificateDer => _certificate.Export(X509ContentType.Cert);

    public override X509Certificate2 ApplicationCertificate => _certificate;
    public override RSA ApplicationPrivateKey => _key;

    public EmulatedPlant(PlantLayout layout, ILogger? log = null)
    {
        _log = log ?? NullLogger.Instance;
        _key = RSA.Create(2048);
        var request = new CertificateRequest("CN=TMS probni OPC UA server", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddUri(new Uri("urn:tms:probni-opc-ua-server")); request.CertificateExtensions.Add(names.Build());
        _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        Add(OpcUaPlant.Plant); Add(OpcUaPlant.Lpr); Add(OpcUaPlant.Scale);
        foreach (var gate in layout.Gates) Add(new DeviceRef(DeviceKind.Gate, gate));
        foreach (var bay in layout.Bays) { var d = new DeviceRef(DeviceKind.Bay, bay); Add(d); Put(d, "LightEntry", LightValue.Red); Put(d, "LightExit", LightValue.Red); }
        foreach (var tank in layout.Tanks) { Add(new DeviceRef(DeviceKind.Tank, tank.Name)); _tanks[tank.Name] = tank; _volumes[tank.Name] = tank.VolumeL; }
        foreach (var arm in layout.Arms) { var d = new DeviceRef(DeviceKind.Arm, arm.Name); Add(d); Put(d, "Connected", true); _arms[arm.Name] = new ArmRun { Tank = arm.Tank }; }
        Put(OpcUaPlant.Scale, "Stable", true);
        PublishTanks();
    }

    // ---------- Čvorovi ----------
    private static string Key(DeviceRef device, string signal) => device.Name.Length == 0 ? $"{device.Kind}.{signal}" : $"{device.Kind}.{device.Name}.{signal}";

    private void Add(DeviceRef device)
    {
        foreach (var signal in SignalCatalog.Of(device.Kind))
        {
            var key = Key(device, signal.Name);
            var id = new NodeId(2, key);
            var access = signal.FromTms ? AccessLevel.CurrentRead | AccessLevel.CurrentWrite : AccessLevel.CurrentRead;
            var type = signal.Type switch { SignalType.Bool => 1u, SignalType.Int32 => 6u, SignalType.UInt32 => 7u, SignalType.Double => 11u, SignalType.String => 12u, _ => 13u };
            var node = new NodeVariable(id, new QualifiedName(2, key), new LocalizedText(key), new LocalizedText(signal.Description), 0, 0, access, access, 0, false, new NodeId(0, type));
            AddressSpaceTable[new NodeId(UAConst.ObjectsFolder)].References.Add(new ReferenceNode(new NodeId(UAConst.Organizes), id, false));
            node.References.Add(new ReferenceNode(new NodeId(UAConst.Organizes), new NodeId(UAConst.ObjectsFolder), true));
            AddressSpaceTable.TryAdd(id, node);
            object initial = signal.Type switch { SignalType.Bool => false, SignalType.Int32 => 0, SignalType.UInt32 => 0u, SignalType.Double => 0d, SignalType.String => "", _ => DateTime.UnixEpoch };
            _values[key] = (signal, new DataValue(initial, StatusCode.Good, DateTime.UtcNow, DateTime.UtcNow));
        }
    }

    /// <summary>Postavlja vrednost signala i javlja promenu onima koji ga prate.</summary>
    public void Put(DeviceRef device, string signal, object value, StatusCode status = StatusCode.Good)
    {
        lock (_sync)
        {
            var key = Key(device, signal);
            if (!_values.TryGetValue(key, out var slot)) throw new ArgumentException($"Signal {key} ne postoji u probnom postrojenju.");
            var now = DateTime.UtcNow;
            var data = new DataValue(value, status, now, now);
            _values[key] = (slot.Def, data);
            MonitorNotifyDataChange(new NodeId(2, key), data);
        }
    }

    /// <summary>Menja samo kvalitet signala (npr. neispravan merač), vrednost ostaje.</summary>
    public void SetQuality(DeviceRef device, string signal, StatusCode status) { lock (_sync) Put(device, signal, _values[Key(device, signal)].Value.Value, status); }

    public object? Get(DeviceRef device, string signal) { lock (_sync) return _values[Key(device, signal)].Value.Value; }
    private T Get<T>(DeviceRef device, string signal) => (T)Get(device, signal)!;

    protected override DataValue HandleReadRequestInternal(NodeId id)
    {
        if (id.NamespaceIndex == 2 && id.StringIdentifier is { } key)
            lock (_sync) if (_values.TryGetValue(key, out var slot)) return new DataValue(slot.Value.Value, (StatusCode)(slot.Value.StatusCode ?? 0), slot.Value.SourceTimestamp, DateTime.UtcNow);
        return base.HandleReadRequestInternal(id);
    }

    public override uint[] HandleWriteRequest(object session, WriteValue[] writeValues)
    {
        var results = new uint[writeValues.Length];
        lock (_sync)
            for (var i = 0; i < writeValues.Length; i++)
            {
                var write = writeValues[i];
                if (write.NodeId.NamespaceIndex != 2 || write.NodeId.StringIdentifier is not { } key || !_values.TryGetValue(key, out var slot)) { results[i] = (uint)StatusCode.BadNodeIdUnknown; continue; }
                if (!slot.Def.FromTms) { results[i] = (uint)StatusCode.BadNotWritable; continue; }
                // Kao pravi server: vrednost mora biti tačno u tipu čvora.
                var expected = slot.Def.Type switch { SignalType.Bool => typeof(bool), SignalType.Int32 => typeof(int), SignalType.UInt32 => typeof(uint), SignalType.Double => typeof(double), SignalType.String => typeof(string), _ => typeof(DateTime) };
                if (write.Value?.Value?.GetType() != expected) { results[i] = (uint)StatusCode.BadTypeMismatch; continue; }
                var now = DateTime.UtcNow; var data = new DataValue(write.Value.Value, StatusCode.Good, now, now);
                _values[key] = (slot.Def, data);
                MonitorNotifyDataChange(write.NodeId, data);
                results[i] = (uint)StatusCode.Good;
            }
        return results;
    }

    // ---------- Server ----------
    /// <summary>Od klijenata se traži korisničko ime i lozinka (inače je prijava anonimna).</summary>
    public void RequireLogin(string user, string password) => _login = (user, password);

    public override bool SessionValidateClientUser(object session, object userIdentityToken) => _login is not { } login
        ? true
        : userIdentityToken is UserIdentityUsernameToken token && token.Username == login.User && System.Text.Encoding.UTF8.GetString(token.PasswordHash) == login.Password;

    private ApplicationDescription Description(string endpointUrl) =>
        new("urn:tms:probni-opc-ua-server", "urn:tms:probni-opc-ua-server", new LocalizedText("TMS probni OPC UA server"), ApplicationType.Server, null, null, new[] { endpointUrl });

    public override ApplicationDescription GetApplicationDescription(string endpointUrlHint) => Description(endpointUrlHint);

    public override IList<EndpointDescription> GetEndpointDescriptions(string endpointUrlHint)
    {
        static string Uri(SecurityPolicy policy) => Types.SLSecurityPolicyUris[(int)policy];
        var users = new[]
        {
            new UserTokenPolicy("0", UserTokenType.Anonymous, null, null, Uri(SecurityPolicy.None)),
            new UserTokenPolicy("1", UserTokenType.UserName, null, null, Uri(SecurityPolicy.Basic256Sha256)),
        };
        return new[]
        {
            new EndpointDescription(endpointUrlHint, Description(endpointUrlHint), CertificateDer, MessageSecurityMode.None, Uri(SecurityPolicy.None), users, Types.TransportProfileBinary, 0),
            new EndpointDescription(endpointUrlHint, Description(endpointUrlHint), CertificateDer, MessageSecurityMode.SignAndEncrypt, Uri(SecurityPolicy.Basic256Sha256), users, Types.TransportProfileBinary, 3),
        };
    }

    /// <summary>Pokreće server i automatiku. Port 0 = slobodan port koji sistem dodeli.</summary>
    public void Start(int port)
    {
        if (port == 0)
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start(); port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        }
        Port = port;
        _lastTick = _lastBeat = Environment.TickCount64;
        _timer ??= new Timer(_ => { try { Tick(); } catch (Exception ex) { _log.LogError(ex, "Greška u taktu probnog postrojenja"); } }, null, 50, 50);
        Listen();
    }

    /// <summary>Server ponovo prima veze (posle <see cref="Unplug"/>).</summary>
    public void Listen()
    {
        if (_server is not null) return;
        _server = new LibUA.Server.Master(this, Port, 10, 30, 100, _log);
        _server.Start();
    }

    /// <summary>Prekida sve veze i prestaje da ih prima, kao izvučen kabl; automatika za to vreme radi dalje.</summary>
    public void Unplug() { _server?.Stop(); _server = null; }

    public void Dispose() { _timer?.Dispose(); _timer = null; Unplug(); }

    // ---------- Radnje spolja: vozač, vagon, kvarovi ----------
    public void PresentCard(DeviceRef reader, string tagSerial)
    {
        lock (_sync) { Put(reader, "Card", tagSerial); Put(reader, "CardSeq", Get<uint>(reader, "CardSeq") + 1); }
    }

    public void ReadPlate(string registration)
    {
        lock (_sync) { Put(OpcUaPlant.Lpr, "Plate", registration); Put(OpcUaPlant.Lpr, "Seq", Get<uint>(OpcUaPlant.Lpr, "Seq") + 1); }
    }

    public void SetScale(double kg, bool stable) { lock (_sync) { Put(OpcUaPlant.Scale, "Weight", kg); Put(OpcUaPlant.Scale, "Stable", stable); } }

    /// <summary>Veza automatike sa računarom protoka na ruci.</summary>
    public void SetArmOnline(string arm, bool online) => Put(new DeviceRef(DeviceKind.Arm, arm), "Connected", online);

    public int StateOf(string arm) => Get<int>(new DeviceRef(DeviceKind.Arm, arm), "State");

    // ---------- Automatika ----------
    private void Tick()
    {
        lock (_sync)
        {
            var now = Environment.TickCount64;
            var seconds = (now - _lastTick) / 1000.0; _lastTick = now;
            if (!Frozen && now - _lastBeat >= 500) { _lastBeat = now; Put(OpcUaPlant.Plant, "Heartbeat", Get<uint>(OpcUaPlant.Plant, "Heartbeat") + 1); }
            if (Frozen) return;
            var moved = false;
            foreach (var (name, run) in _arms)
            {
                var arm = new DeviceRef(DeviceKind.Arm, name);
                Command(arm, run, now);
                var state = Get<int>(arm, "State");
                if (state == ArmState.Authorized && !run.Stop) { Put(arm, "State", state = ArmState.Loading); }
                if (state is ArmState.Loading or ArmState.Authorized)
                {
                    var preset = Get<double>(arm, "Preset"); var loaded = Get<double>(arm, "Loaded");
                    var step = run.Stop ? 0 : Math.Min(preset - loaded, FlowLitersPerSecond * seconds);
                    if (step > 0)
                    {
                        loaded += step; Put(arm, "Loaded", Math.Round(loaded, 1)); moved = true;
                        if (run.Tank is not null && _volumes.ContainsKey(run.Tank)) _volumes[run.Tank] += run.Direction == 0 ? -step : step;
                    }
                    if (run.Stop || loaded >= preset) Finish(arm, run, loaded, !run.Stop);
                }
                else if (state == ArmState.TicketReady && Get<uint>(arm, "TicketAck") == Get<uint>(arm, "TicketSeq"))
                {
                    // Servis je potvrdio da je listić proknjižen: ruka je slobodna za sledeće odobrenje.
                    Put(arm, "Reference", ""); Put(arm, "Preset", 0d); Put(arm, "Loaded", 0d); Put(arm, "State", ArmState.Idle);
                }
            }
            if (moved) PublishTanks();
        }
    }

    private void Command(DeviceRef arm, ArmRun run, long now)
    {
        var seq = Get<uint>(arm, "CmdSeq");
        if (seq != run.SeenCmd)
        {
            run.SeenCmd = seq;
            var state = Get<int>(arm, "State"); var code = Get<int>(arm, "CmdCode");
            int result;
            if (code == ArmCommand.Authorize)
            {
                var preset = Get<double>(arm, "CmdPreset"); var reference = Get<string>(arm, "CmdReference");
                if (!Get<bool>(arm, "Connected")) result = ArmCommand.ControllerOffline;
                else if (state != ArmState.Idle) result = ArmCommand.Busy;
                else if (preset <= 0 || string.IsNullOrWhiteSpace(reference)) result = ArmCommand.InvalidData;
                else
                {
                    result = ArmCommand.Accepted;
                    run.Stop = false; run.Started = DateTime.UtcNow; run.Density = Get<double>(arm, "CmdDensity"); run.Direction = Get<int>(arm, "CmdDirection");
                    Put(arm, "Reference", reference); Put(arm, "Preset", preset); Put(arm, "Loaded", 0d); Put(arm, "State", ArmState.Authorized);
                }
            }
            else if (code == ArmCommand.Abort)
            {
                if (state is ArmState.Authorized or ArmState.Loading) { run.Stop = true; result = ArmCommand.Accepted; }
                else result = ArmCommand.NothingToAbort;
            }
            else result = ArmCommand.InvalidData;
            run.PendingSeq = seq; run.PendingResult = result; run.HasPending = true; run.AckDueAt = now + AckDelayMs;
        }
        if (run.HasPending && now >= run.AckDueAt)
        {
            run.HasPending = false;
            // Ishod pa redni broj: servis čeka redni broj, a kada ga vidi ishod je već tu.
            Put(arm, "AckResult", run.PendingResult); Put(arm, "AckSeq", run.PendingSeq);
        }
    }

    private void Finish(DeviceRef arm, ArmRun run, double loaded, bool completed)
    {
        var net = Math.Round(loaded, 0);
        Put(arm, "TicketReference", Get<string>(arm, "Reference"));
        Put(arm, "TicketNet", net);
        Put(arm, "TicketGross", Math.Round(net * (1 + 0.00085 * (TemperatureC - 15)), 0));
        Put(arm, "TicketMass", Math.Round(net * run.Density / 1000, 0));
        Put(arm, "TicketDensity", run.Density);
        Put(arm, "TicketTemperature", TemperatureC);
        Put(arm, "TicketStarted", run.Started); Put(arm, "TicketEnded", DateTime.UtcNow);
        Put(arm, "TicketCompleted", completed); Put(arm, "TicketValid", true); Put(arm, "TicketFault", "");
        // Redni broj poslednji: tek tada je listić ceo.
        Put(arm, "TicketSeq", Get<uint>(arm, "TicketSeq") + 1);
        Put(arm, "State", ArmState.TicketReady);
        run.Stop = false;
    }

    private void PublishTanks()
    {
        foreach (var (name, tank) in _tanks)
        {
            var device = new DeviceRef(DeviceKind.Tank, name); var volume = Math.Round(_volumes[name], 0);
            // Kvalitet koji je test pokvario ostaje pokvaren dok ga test ne vrati.
            var status = (StatusCode)(_values[Key(device, "Volume")].Value.StatusCode ?? 0);
            Put(device, "Volume", volume, status);
            Put(device, "Level", tank.CapacityL <= 0 ? 0d : Math.Round(volume / tank.CapacityL * 12000, 0), (StatusCode)(_values[Key(device, "Level")].Value.StatusCode ?? 0));
            Put(device, "Temperature", TemperatureC, (StatusCode)(_values[Key(device, "Temperature")].Value.StatusCode ?? 0));
            Put(device, "Density", tank.Density15, (StatusCode)(_values[Key(device, "Density")].Value.StatusCode ?? 0));
        }
    }

    public double TankVolume(string tank) { lock (_sync) return _volumes[tank]; }
    public void SetTankVolume(string tank, double liters) { lock (_sync) { _volumes[tank] = liters; PublishTanks(); } }
}

public static class PlantLayouts
{
    /// <summary>Raspored probnog postrojenja iz master podataka servisa: isti nazivi, knjiženo stanje kao početna zapremina rezervoara.</summary>
    public static PlantLayout FromStore(Tms.Application.ITmsStore store, Tms.Application.StockService stock)
    {
        var tanks = store.Set<Tms.Domain.Tank>().OrderBy(t => t.Id).ToList();
        return new PlantLayout
        {
            Arms = store.Set<Tms.Domain.Arm>().OrderBy(a => a.Id).ToList().Select(a => new PlantLayout.ArmSpec(a.Name, tanks.FirstOrDefault(t => t.Id == a.Tanks.FirstOrDefault()?.TankId)?.Name)).ToList(),
            Tanks = tanks.Select(t => new PlantLayout.TankSpec(t.Name, (double)t.CapacityL, (double)stock.Booked(t.Id), (double)(store.Find<Tms.Domain.Material>(t.MaterialId)?.Density15 ?? 800m))).ToList(),
            Bays = store.Set<Tms.Domain.Bay>().OrderBy(b => b.Id).ToList().Select(b => b.Name).ToList(),
        };
    }
}
