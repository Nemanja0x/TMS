using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure.OpcUa;

namespace Tms.Infrastructure.Devices;

/// <summary>Uređaj je razumeo pitanje i odbio ga.</summary>
public sealed class ModbusRefusal : DeviceException
{
    public int Code { get; }
    public ModbusRefusal(int code, int address) : base(code switch
    {
        1 => "Uređaj ne podržava ovu vrstu čitanja ili upisa.", 2 => $"Adresa {address} ne postoji u uređaju.", 3 => "Uređaj ne prihvata traženu vrednost ili broj registara.", 4 => "Uređaj javlja unutrašnji kvar.",
        5 or 6 => "Uređaj je zauzet.", 10 or 11 => "Pretvarač ne dobija odgovor od uređaja iza sebe; proverite adresu jedinice i vezu.", _ => $"Uređaj je odbio zahtev (šifra {code})."
    }) => Code = code;
    public override bool Answered => true;
}

/// <summary>Modbus TCP po javnom opisu protokola (Modbus Application Protocol V1.1b): čitanje i upis registara i izlaza.</summary>
public sealed class ModbusClient
{
    public const int MaxRead = 125, MaxWrite = 123;
    private readonly DeviceConnection _connection; private readonly byte _unit; private readonly int _timeoutMs; private static int _transaction;
    public ModbusClient(DeviceConnection connection, int unit, int timeoutMs) { _connection = connection; _unit = (byte)unit; _timeoutMs = timeoutMs; }

    public Task<ushort[]> ReadAsync(RegisterArea area, int address, int count, CancellationToken ct) => _connection.TalkAsync(_timeoutMs, true, async (stream, token) =>
    {
        var bits = area is RegisterArea.Coil or RegisterArea.Discrete; var pdu = new byte[5];
        pdu[0] = area switch { RegisterArea.Coil => 1, RegisterArea.Discrete => 2, RegisterArea.Holding => 3, _ => 4 };
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), (ushort)address); BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), (ushort)count);
        var answer = await SendAsync(stream, pdu, address, token); var size = bits ? (count + 7) / 8 : count * 2;
        if (answer.Length != size + 2 || answer[1] != size) throw new DeviceException("Uređaj je vratio odgovor pogrešne dužine.");
        var words = new ushort[count]; for (var i = 0; i < count; i++) words[i] = bits ? (ushort)(answer[2 + i / 8] >> i % 8 & 1) : BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(2 + i * 2));
        return words;
    }, ct);

    public Task WriteCoilAsync(int address, bool on, CancellationToken ct) => WriteAsync(new byte[] { 5, (byte)(address >> 8), (byte)address, on ? (byte)0xFF : (byte)0, 0 }, address, ct);
    public Task WriteRegistersAsync(int address, ushort[] words, CancellationToken ct)
    {
        if (words.Length == 1) return WriteAsync(new byte[] { 6, (byte)(address >> 8), (byte)address, (byte)(words[0] >> 8), (byte)words[0] }, address, ct);
        var pdu = new byte[6 + words.Length * 2]; pdu[0] = 16; BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), (ushort)address); BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), (ushort)words.Length); pdu[5] = (byte)(words.Length * 2);
        for (var i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6 + i * 2), words[i]);
        return WriteAsync(pdu, address, ct);
    }
    private Task WriteAsync(byte[] pdu, int address, CancellationToken ct) => _connection.TalkAsync(_timeoutMs, false, async (stream, token) =>
    {
        // Uređaj potvrđuje upis tako što vrati adresu i vrednost (ili broj registara) koje je primio.
        var answer = await SendAsync(stream, pdu, address, token);
        if (answer.Length != 5 || !answer.AsSpan(1).SequenceEqual(pdu.AsSpan(1, 4))) throw new DeviceException("Uređaj nije potvrdio upis."); return true;
    }, ct);

    private async Task<byte[]> SendAsync(NetworkStream stream, byte[] pdu, int address, CancellationToken ct)
    {
        var id = (ushort)Interlocked.Increment(ref _transaction); var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, id); BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1)); frame[6] = _unit; pdu.CopyTo(frame, 7);
        await stream.WriteAsync(frame, ct);
        var head = new byte[7]; await stream.ReadExactlyAsync(head, ct); var length = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16BigEndian(head) != id || BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2)) != 0 || head[6] != _unit || length is < 3 or > 254) throw new DeviceException("Na ovoj adresi ne odgovara Modbus TCP uređaj ili odgovor nije za ovaj upit.");
        var answer = new byte[length - 1]; await stream.ReadExactlyAsync(answer, ct);
        if (answer[0] == (pdu[0] | 0x80)) throw new ModbusRefusal(answer[1], address);
        return answer[0] == pdu[0] ? answer : throw new DeviceException("Uređaj je odgovorio na drugo pitanje.");
    }
}

/// <summary>Bilo koji uređaj sa Modbus TCP priključkom: gde je koji signal kaže spisak tačaka.</summary>
public sealed class ModbusDriver : IDeviceDriver
{
    private readonly Equipment _e; private readonly ModbusClient _client; private readonly string _kind; private uint _pulses;
    public ModbusDriver(Equipment e, DeviceConnection connection) { _e = e; _client = new(connection, e.UnitId, e.TimeoutMs); _kind = DeviceHub.Kind(e.Target); }
    private SignalDef Def(string signal) => SignalCatalog.ByKey[$"{_kind}.{signal}"];

    public async Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct)
    {
        var wanted = _e.Points.Where(p => p.Type != PointType.Pulse && (signals is null ? !Def(p.Signal).FromTms || p.Signal == "TicketAck" : signals.Contains(p.Signal))).OrderBy(p => p.Area).ThenBy(p => p.Address).ToList();
        var result = new Dictionary<string, DeviceSample>(StringComparer.Ordinal);
        for (var i = 0; i < wanted.Count;)
        {
            // Susedni registri idu u jedno čitanje; preko rupe se ne prelazi, jer mnogi uređaji odbijaju blok u kome jedna adresa ne postoji.
            int from = wanted[i].Address, end = from + RegisterCodec.Words(wanted[i]), n = i + 1;
            for (; n < wanted.Count && wanted[n].Area == wanted[i].Area && wanted[n].Address <= end && Math.Max(end, wanted[n].Address + RegisterCodec.Words(wanted[n])) - from <= 120; n++) end = Math.Max(end, wanted[n].Address + RegisterCodec.Words(wanted[n]));
            var group = wanted.GetRange(i, n - i); i = n;
            try { var words = await _client.ReadAsync(group[0].Area, from, end - from, ct); foreach (var p in group) Put(result, p, words.AsSpan(p.Address - from, RegisterCodec.Words(p)).ToArray()); }
            catch (ModbusRefusal) when (group.Count > 1) { foreach (var p in group) await OneAsync(result, p, ct); }
            catch (ModbusRefusal ex) { result[group[0].Signal] = new(null, ex.Message); }
        }
        if (signals is null || signals.Contains("OpenSeq")) if (_e.Points.Any(p => p.Signal == "OpenSeq" && p.Type == PointType.Pulse)) result["OpenSeq"] = new(_pulses);
        if (_kind == DeviceKind.Arm && !_e.Points.Any(p => p.Signal == "Connected")) result["Connected"] = new(true);
        // Mnogi merači nivoa ne mere gustinu: tada važi gustina robe iz šifarnika, i to se vidi na ekranu uređaja.
        if (_kind == DeviceKind.Tank && !_e.Points.Any(p => p.Signal == "Density") && context.Density15 is { } d) result["Density"] = new(d);
        return result;
    }
    private async Task OneAsync(Dictionary<string, DeviceSample> result, EquipmentPoint p, CancellationToken ct)
    {
        try { Put(result, p, await _client.ReadAsync(p.Area, p.Address, RegisterCodec.Words(p), ct)); } catch (ModbusRefusal ex) { result[p.Signal] = new(null, ex.Message); }
    }

    private void Put(Dictionary<string, DeviceSample> result, EquipmentPoint p, ushort[] words)
    {
        // Više tačaka istog signala postoji samo kod izlaza (crveno i zeleno svetlo); pri čitanju važi prva.
        if (result.ContainsKey(p.Signal)) return;
        object raw = RegisterCodec.Decode(p, words); var hex = RegisterCodec.Hex(words); var number = RegisterCodec.Number(p, raw);
        DeviceSample Bad() => new(null, "Vrednost nije broj.", hex);
        result[p.Signal] = Def(p.Signal).Type switch
        {
            SignalType.String => new(Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "", null, hex),
            SignalType.Bool => raw is bool b ? new(b, null, hex) : number is { } n ? new(p.Match is { } m ? n == m : n != 0, null, hex) : Bad(),
            SignalType.DateTime => number is { } t and > 0 and < 4_294_967_296m ? new(DateTime.UnixEpoch.AddSeconds((double)t), null, hex) : Bad(),
            SignalType.UInt32 => number is { } u and >= 0 and <= uint.MaxValue ? new((uint)u, null, hex) : raw is bool bu ? new(bu ? 1u : 0u, null, hex) : Bad(),
            SignalType.Int32 => number is { } s and >= int.MinValue and <= int.MaxValue ? new((int)s, null, hex) : raw is bool bi ? new(bi ? p.Match ?? 1 : 0, null, hex) : Bad(),
            _ => number is { } v ? new(v, null, hex) : Bad()
        };
    }

    public async Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, DeviceContext context, CancellationToken ct)
    {
        foreach (var (signal, value) in values)
        {
            var points = _e.Points.Where(p => p.Signal == signal).ToList(); if (points.Count == 0) throw new DeviceException($"Za signal {signal} nije zadata adresa u uređaju.");
            // Prvo se izlazi gase, pa pale: crveno i zeleno nikad ne svetle zajedno.
            foreach (var p in points.OrderBy(p => p.Match is { } m && Convert.ToInt32(value, CultureInfo.InvariantCulture) == m))
            {
                if (p.Type == PointType.Pulse) { await SwitchAsync(p, true, ct); try { await Task.Delay(500, ct); } finally { await SwitchAsync(p, false, CancellationToken.None); } _pulses++; }
                else if (p.Type == PointType.Bool) await SwitchAsync(p, p.Match is { } m ? Convert.ToInt32(value, CultureInfo.InvariantCulture) == m : Convert.ToBoolean(value, CultureInfo.InvariantCulture), ct);
                else try { await _client.WriteRegistersAsync(p.Address, RegisterCodec.Encode(p, value), ct); } catch (DomainException ex) { throw new DeviceException(ex.Message, ex); }
            }
        }
    }
    private Task SwitchAsync(EquipmentPoint p, bool on, CancellationToken ct) => p.Area == RegisterArea.Coil ? _client.WriteCoilAsync(p.Address, on, ct) : _client.WriteRegistersAsync(p.Address, new[] { (ushort)(on ? 1 : 0) }, ct);
}
