using System.Globalization;
using System.Text;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure.OpcUa;

namespace Tms.Infrastructure.Devices;

/// <summary>
/// Računar protoka AccuLoad III preko Modbus TCP, po uputstvu proizvođača MN06131L (statusi, količine i „Extended Services“ 0x0400).
/// Servisu se prikazuje istim signalima kao ruka iza sistema automatike: komanda sa rednim brojem, stanje i merni listić.
///
/// Redosled: dozvoli recept, odobri transakciju, zadaj količinu. Kada je količina utočena, drajver zatvara transakciju, listić čeka
/// dok ga servis ne proknjiži, pa se tek onda briše oznaka da je transakcija gotova. Blokade (uzemljenje, prepunjavanje, pumpa)
/// ostaju u računaru protoka i automatici; drajver ih ne zaobilazi i ne daje komandu START.
/// </summary>
public sealed class AccuLoadDriver : IDeviceDriver
{
    private const int SystemFlags = 4096, TransactionFlags = 4160, Packet = 0, Submit = 4096, Pi = 2106, Averages = 4354, Volumes = 4480, AlarmText = 4096;
    private const ushort Service = 0x0400;
    private const ushort Authorize = 0, Recipes = 2, SetBatch = 3, EndBatch = 4, EndTransaction = 5, ClearDone = 9;

    private readonly ModbusClient _client; private readonly Dictionary<string, object> _command = new(StringComparer.Ordinal);
    private WordOrder? _order, _order64; private uint _commandSeq, _ackSeq, _ticketSeq, _ticketAck; private int _ackResult;
    private string? _reference; private decimal _preset, _density; private DateTime? _authorized, _started, _ended; private bool _aborted, _pending, _lost, _orphan;
    private Dictionary<string, DeviceSample>? _ticket;
    public AccuLoadDriver(Equipment e, DeviceConnection connection) => _client = new(connection, e.UnitId, e.TimeoutMs);

    private readonly record struct Flags(bool Program, bool Authorized, bool InProgress, bool BatchDone, bool Done, bool Alarm, bool Flowing) { public bool Free => !Authorized && !InProgress && !Done && !Flowing; }

    private async Task<Flags> FlagsAsync(CancellationToken ct)
    {
        var s = await _client.ReadAsync(RegisterArea.Discrete, SystemFlags, 2, ct); var t = await _client.ReadAsync(RegisterArea.Discrete, TransactionFlags, 16, ct);
        return new(s[0] + s[1] > 0, t[0] == 1, t[2] == 1, t[3] == 1, t[4] == 1, t[8] == 1, t[12] == 1);
    }

    /// <summary>Uređaj na stalnoj adresi drži broj pi: po njemu se vidi kojim redom šalje bajtove, pa se to ne podešava ručno.</summary>
    private async Task OrderAsync(CancellationToken ct)
    {
        if (_order is not null) return; var w = await _client.ReadAsync(RegisterArea.Holding, Pi, 6, ct);
        WordOrder? Find(PointType type, ushort[] words) => Enum.GetValues<WordOrder>().Select(o => (WordOrder?)o).FirstOrDefault(o => RegisterCodec.Number(new EquipmentPoint { Type = type, Order = o!.Value }, RegisterCodec.Decode(new EquipmentPoint { Type = type, Order = o.Value }, words)) is { } v && Math.Abs(v - 3.14159265m) < 0.00001m);
        _order64 = Find(PointType.Float64, w[2..6]) ?? throw Unknown(); _order = Find(PointType.Float32, w[..2]) ?? throw Unknown();
        static DeviceException Unknown() => new("Uređaj se ne predstavlja kao AccuLoad III: na adresi 2106 nema probnog broja. Proverite adresu ruke i da li je izabran Modbus.");
    }
    private decimal? Single(ushort[] w, int at) => RegisterCodec.Number(new EquipmentPoint(), RegisterCodec.Decode(new EquipmentPoint { Type = PointType.Float32, Order = _order!.Value }, w.AsSpan(at, 2)));
    private decimal? Double(ushort[] w, int at) => RegisterCodec.Number(new EquipmentPoint(), RegisterCodec.Decode(new EquipmentPoint { Type = PointType.Float64, Order = _order64!.Value }, w.AsSpan(at, 4)));

    public async Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct)
    {
        // Potvrda komande i listić koji čeka su u pamćenju drajvera; za njih se uređaj ne pita ponovo.
        if (signals is not null && signals.All(s => s is "CmdSeq" or "AckSeq" or "AckResult")) return Memory();
        await OrderAsync(ct); var f = await FlagsAsync(ct);
        if (operate && await TidyAsync(f, ct)) f = await FlagsAsync(ct);
        var volumes = await _client.ReadAsync(RegisterArea.Input, Volumes, 24, ct); var averages = await _client.ReadAsync(RegisterArea.Input, Averages, 12, ct);
        decimal? gross = Double(volumes, 4), net = Double(volumes, 8), mass = Double(volumes, 16), temperature = Single(averages, 0), density = Single(averages, 2);
        if (f.InProgress || f.Flowing) _started ??= DateTime.UtcNow;
        // Posle ponovnog pokretanja servisa oznaka odobrenja se uzima iz baze: na ruci može biti samo ono koje je servis otvorio.
        if (_reference is null && !f.Free && context.OpenReference is { } open) { _reference = open; _authorized = context.OpenSinceUtc; }
        if (!_pending && operate)
        {
            if (f.Done) Ticket(gross, net, mass, temperature, density, f.Alarm ? await AlarmAsync(ct) : null);
            // Odobrenje je nestalo bez završene transakcije: posle prekida pre točenja to je očekivano, inače se količina ne zna.
            else if (_reference is not null && f.Free && _authorized is { } at && DateTime.UtcNow - at > TimeSpan.FromSeconds(3)) { _lost = true; Ticket(0, 0, 0, temperature, density, _aborted ? null : "Računar protoka više nema ovu transakciju; količinu pročitajte na njemu i unesite je ručno."); }
        }
        var state = _pending ? ArmState.TicketReady : f.Program ? ArmState.Fault : f.InProgress || f.Flowing ? ArmState.Loading : f.Authorized ? ArmState.Authorized : f.Alarm || f.Done ? ArmState.Fault : ArmState.Idle;
        var result = Memory(); result["Connected"] = new(true); result["State"] = new(state); result["Reference"] = new(_reference ?? ""); result["Preset"] = new(_preset > 0 ? _preset : Single(averages, 10) ?? 0);
        result["Loaded"] = state is ArmState.Loading or ArmState.TicketReady ? net is { } n ? new(n) : new(null, "Vrednost nije broj.") : new(0m);
        if (_ticket is not null) foreach (var (k, v) in _ticket) result[k] = v;
        return result;
    }
    private Dictionary<string, DeviceSample> Memory() => new(StringComparer.Ordinal) { ["CmdSeq"] = new(_commandSeq), ["AckSeq"] = new(_ackSeq), ["AckResult"] = new(_ackResult), ["TicketSeq"] = new(_ticketSeq), ["TicketAck"] = new(_ticketAck) };
    private async Task<string?> AlarmAsync(CancellationToken ct) => RegisterCodec.Decode(new EquipmentPoint { Type = PointType.Text, Length = 8 }, await _client.ReadAsync(RegisterArea.Input, AlarmText, 8, ct)) is string { Length: > 0 } text ? $"Računar protoka: {text}" : "Računar protoka javlja alarm.";

    private void Ticket(decimal? gross, decimal? net, decimal? mass, decimal? temperature, decimal? density, string? fault)
    {
        var valid = gross is >= 0 && net is >= 0 && temperature is not null && !(_lost && !_aborted); _ended = DateTime.UtcNow;
        // Uređaj koji ne računa masu vraća nulu; tada se računa iz zapremine i gustine iz odobrenja.
        var rho = density is > 0 ? density.Value : _density; var kilograms = mass is > 0 ? mass.Value : Math.Round((net ?? 0) * rho / 1000m, 1);
        _ticketSeq = Math.Max(unchecked(_ticketSeq + 1), (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()); _pending = true;
        _ticket = new(StringComparer.Ordinal)
        {
            ["TicketReference"] = new(_reference ?? ""), ["TicketGross"] = new(gross ?? 0), ["TicketNet"] = new(net ?? 0), ["TicketMass"] = new(kilograms), ["TicketDensity"] = new(rho), ["TicketTemperature"] = new(temperature ?? 0),
            ["TicketStarted"] = new(_started ?? _authorized ?? _ended.Value), ["TicketEnded"] = new(_ended.Value), ["TicketCompleted"] = new(!_aborted && !_lost), ["TicketValid"] = new(valid), ["TicketFault"] = new(fault ?? "")
        };
    }

    /// <summary>Zatvara ono što je ostalo otvoreno: utočenu količinu i odobrenje za koje se ne zna da li je stiglo celo.</summary>
    private async Task<bool> TidyAsync(Flags f, CancellationToken ct)
    {
        if (_orphan) { if (f.Free) { _orphan = false; return false; } if (!f.Done) await SendAsync(f.InProgress && !f.BatchDone ? EndBatch : EndTransaction, Array.Empty<ushort>(), ct); return true; }
        if (!f.BatchDone || f.Done || f.Flowing || !(f.Authorized || f.InProgress) || _reference is null) return false;
        await SendAsync(EndTransaction, Array.Empty<ushort>(), ct); return true;
    }

    public async Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, DeviceContext context, CancellationToken ct)
    {
        foreach (var (signal, value) in values)
            switch (signal)
            {
                case "CmdSeq": _commandSeq = Convert.ToUInt32(value, CultureInfo.InvariantCulture); _ackResult = await ExecuteAsync(ct); _ackSeq = _commandSeq; break;
                case "TicketAck":
                    var seq = Convert.ToUInt32(value, CultureInfo.InvariantCulture); if (!_pending || seq != _ticketSeq) break;
                    if (!_lost) await SendAsync(ClearDone, Array.Empty<ushort>(), ct);
                    _ticketAck = seq; _pending = _lost = _aborted = false; _reference = null; _started = _ended = _authorized = null; _preset = 0; break;
                default: _command[signal] = value; break;
            }
    }
    private T Given<T>(string signal) => _command.TryGetValue(signal, out var v) ? (T)Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture) : default!;

    private async Task<int> ExecuteAsync(CancellationToken ct)
    {
        await OrderAsync(ct); var f = await FlagsAsync(ct);
        if (Given<int>("CmdCode") == ArmCommand.Abort)
        {
            if (_pending || f.Done || f.Free) return ArmCommand.NothingToAbort;
            _aborted = true; await SendAsync(f.InProgress || f.Flowing ? EndBatch : EndTransaction, Array.Empty<ushort>(), ct); return ArmCommand.Accepted;
        }
        if (Given<int>("CmdCode") != ArmCommand.Authorize) return ArmCommand.InvalidData;
        int recipe = Given<int>("CmdRecipe"); var preset = Given<decimal>("CmdPreset");
        // Uređaj nema polje za smer; istovar se vodi na njegovom ekranu i zato se ovuda ne odobrava.
        if (Given<int>("CmdDirection") != 0 || recipe is < 1 or > 50 || preset <= 0) return ArmCommand.InvalidData;
        if (_pending || _orphan || !f.Free || f.Program || f.Alarm) return ArmCommand.Busy;
        ulong mask = 1UL << recipe - 1;
        await SendAsync(Recipes, Words((uint)mask).Concat(Words((uint)(mask >> 32))).ToArray(), ct);
        try
        {
            await SendAsync(Authorize, new ushort[] { 1, 0xFFFF, 0xFFFF }, ct);
            await SendAsync(SetBatch, RegisterCodec.Encode(new EquipmentPoint { Signal = "CmdPreset", Type = PointType.Float32, Order = _order!.Value }, preset).Concat(Words(0)).ToArray(), ct);
        }
        // Odobreno je bez količine ili se ne zna dokle se stiglo: transakcija se zatvara odmah, a ako veze nema, čim se vrati.
        catch { _orphan = true; try { await SendAsync(EndTransaction, Array.Empty<ushort>(), CancellationToken.None); _orphan = false; } catch (DeviceException) { } throw; }
        _reference = Given<string>("CmdReference"); _preset = preset; _density = Given<decimal>("CmdDensity"); _authorized = DateTime.UtcNow; _started = null; _aborted = _lost = false; _ticket = null;
        return ArmCommand.Accepted;
    }
    private ushort[] Words(uint value) => RegisterCodec.Encode(new EquipmentPoint { Signal = "Recipes", Type = PointType.UInt32, Order = _order!.Value }, value);

    /// <summary>Komanda: paket u registre od 1, dužina u registar 0, pa nalog za izvršenje; odgovor je u ulaznim registrima.</summary>
    private async Task SendAsync(ushort variation, ushort[] data, CancellationToken ct)
    {
        var packet = new[] { Service, variation }.Concat(data).ToArray();
        await _client.WriteRegistersAsync(Packet + 1, packet, ct); await _client.WriteRegistersAsync(Packet, new[] { (ushort)(packet.Length * 2) }, ct); await _client.WriteCoilAsync(Submit, true, ct);
        for (var i = 0; i < 10; i++)
        {
            var r = await _client.ReadAsync(RegisterArea.Input, 0, 4, ct);
            if ((r[1] & 0x8FFF) == (0x8000 | Service) && r[3] == variation) { if (r[2] < 0x8000) return; throw new DeviceException($"AccuLoad je odbio komandu: {Reason(r[2])} (0x{r[2]:X4})."); }
            if ((r[1] & 0x3000) != 0) throw new DeviceException("AccuLoad nema uključeno upravljanje preko komunikacije."); await Task.Delay(50, ct);
        }
        throw new DeviceException("AccuLoad nije odgovorio na komandu.");
    }
    private static string Reason(ushort code) => code switch
    {
        0x800a => "u režimu je podešavanja", 0x800b => "ventil je već otvoren", 0x800c => "vrednost nije dozvoljena", 0x800d => "protok je u toku", 0x800f or 0x8010 => "nije podešen za daljinsko upravljanje", 0x8011 => "transakcija je već u toku",
        0x8012 => "alarm je aktivan", 0x8013 => "memorija transakcija je puna", 0x8014 => "komanda je van redosleda", 0x8016 => "već je odobreno", 0x801b => "nema transakcije u toku", _ => "razlog je u uputstvu uređaja"
    };
}
