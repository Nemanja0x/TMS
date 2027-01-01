using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Tms.PlantEmulator;

// Simulatori uređaja koji se povezuju neposredno. Svaki govori svoj protokol preko TCP-a, napisan po istom javnom opisu kao drajver,
// ali bez zajedničkog koda sa njim: greška u drajveru se zato ne poklapa sama sa greškom u simulatoru.

/// <summary>TCP server koji svakoj vezi daje svoju petlju; zna da „izvuče kabl“.</summary>
public abstract class EmulatedDevice : IDisposable
{
    private TcpListener? _listener; private readonly ConcurrentDictionary<TcpClient, bool> _clients = new(); private CancellationTokenSource _stop = new();
    public int Port { get; private set; }
    /// <summary>Koliko je veza do sada otvoreno.</summary>
    public int Connections { get; private set; }
    /// <summary>Uređaj prima veze, ali ne odgovara.</summary>
    public volatile bool Silent;
    public void Start(int port = 0)
    {
        _stop = new(); _listener = new TcpListener(IPAddress.Loopback, port); _listener.Start(); Port = ((IPEndPoint)_listener.LocalEndpoint).Port; var listener = _listener; var ct = _stop.Token;
        _ = Task.Run(async () => { try { while (true) { var c = await listener.AcceptTcpClientAsync(ct); Connections++; _clients[c] = true; _ = Task.Run(() => ServeAsync(c, ct)); } } catch (Exception) { } });
    }
    public void Unplug() { _stop.Cancel(); _listener?.Stop(); Hang(); }
    /// <summary>Zatvara postojeće veze, a nove prima.</summary>
    public void Hang() { foreach (var c in _clients.Keys) { c.Dispose(); _clients.TryRemove(c, out _); } }
    public void Plug() => Start(Port);
    private async Task ServeAsync(TcpClient client, CancellationToken ct) { try { await TalkAsync(client.GetStream(), ct); } catch (Exception) { } finally { _clients.TryRemove(client, out _); client.Dispose(); } }
    protected abstract Task TalkAsync(NetworkStream stream, CancellationToken ct);
    public void Dispose() => Unplug();
}

/// <summary>Modbus TCP uređaj sa registrima koje test zada. Adresa koja nije zadata ne postoji, kao i kod pravog uređaja.</summary>
public class EmulatedModbus : EmulatedDevice
{
    public readonly object Gate = new(); public readonly SortedDictionary<int, ushort> Holding = new(), Input = new(); public readonly SortedDictionary<int, bool> Coils = new(), Discrete = new();
    public byte Unit { get; init; } = 1; public readonly List<string> Writes = new();
    public void Float(SortedDictionary<int, ushort> bank, int address, float value, bool swapped = false) { var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, value); lock (Gate) Put(bank, address, b, swapped); }
    public void Double(SortedDictionary<int, ushort> bank, int address, double value, bool swapped = false) { var b = new byte[8]; BinaryPrimitives.WriteDoubleBigEndian(b, value); lock (Gate) Put(bank, address, b, swapped); }
    private static void Put(SortedDictionary<int, ushort> bank, int address, byte[] b, bool swapped) { var n = b.Length / 2; for (var i = 0; i < n; i++) bank[address + i] = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan((swapped ? n - 1 - i : i) * 2)); }

    /// <summary>Pre svakog odgovora: uređaj koji nešto radi sam ovde osvežava svoje registre.</summary>
    protected virtual void Refresh() { }
    protected virtual void Written(int function, int address) { }
    protected override async Task TalkAsync(NetworkStream s, CancellationToken ct)
    {
        var head = new byte[7];
        while (true)
        {
            await s.ReadExactlyAsync(head, ct); var body = new byte[BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4)) - 1]; await s.ReadExactlyAsync(body, ct); if (Silent) continue;
            byte[] answer; if (head[6] != Unit) answer = new[] { (byte)(body[0] | 0x80), (byte)11 }; else lock (Gate) { Refresh(); answer = Answer(body); }
            var frame = new byte[7 + answer.Length]; head.CopyTo(frame, 0); BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(answer.Length + 1)); answer.CopyTo(frame, 7); await s.WriteAsync(frame, ct);
        }
    }
    private byte[] Answer(byte[] q)
    {
        byte f = q[0]; int a = q[1] << 8 | q[2], n = q[3] << 8 | q[4]; byte[] Refuse(byte code) => new[] { (byte)(f | 0x80), code };
        switch (f)
        {
            case 1 or 2:
                var bits = f == 1 ? Coils : Discrete; if (n is < 1 or > 2000) return Refuse(3); if (Enumerable.Range(a, n).Any(i => !bits.ContainsKey(i))) return Refuse(2);
                var packed = new byte[2 + (n + 7) / 8]; packed[0] = f; packed[1] = (byte)(packed.Length - 2); for (var i = 0; i < n; i++) if (bits[a + i]) packed[2 + i / 8] |= (byte)(1 << i % 8); return packed;
            case 3 or 4:
                var bank = f == 3 ? Holding : Input; if (n is < 1 or > 125) return Refuse(3); if (Enumerable.Range(a, n).Any(i => !bank.ContainsKey(i))) return Refuse(2);
                var words = new byte[2 + n * 2]; words[0] = f; words[1] = (byte)(n * 2); for (var i = 0; i < n; i++) BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(2 + i * 2), bank[a + i]); return words;
            case 5: if (n is not (0 or 0xFF00)) return Refuse(3); if (!Coils.ContainsKey(a)) return Refuse(2); Coils[a] = n != 0; Writes.Add($"C{a}={(n != 0 ? 1 : 0)}"); Written(5, a); return q[..5];
            case 6: if (!Holding.ContainsKey(a)) return Refuse(2); Holding[a] = (ushort)n; Writes.Add($"H{a}"); Written(6, a); return q[..5];
            case 16:
                if (n is < 1 or > 123 || q[5] != n * 2) return Refuse(3); if (Enumerable.Range(a, n).Any(i => !Holding.ContainsKey(i))) return Refuse(2);
                for (var i = 0; i < n; i++) Holding[a + i] = BinaryPrimitives.ReadUInt16BigEndian(q.AsSpan(6 + i * 2)); Writes.Add($"H{a}+{n}"); Written(16, a); return q[..5];
            default: return Refuse(1);
        }
    }
}

/// <summary>
/// AccuLoad III, jedna ruka: statusi, količine i upravljanje transakcijom kako ih opisuje MN06131L. START daje vozač na uređaju
/// (ovde: <see cref="AutoStart"/>), a ne veza.
/// </summary>
public sealed class EmulatedAccuLoad : EmulatedModbus
{
    private readonly bool _swapped; private DateTime _at = DateTime.UtcNow; private double _net, _preset; private bool _authorized, _running, _batchDone, _done; private uint _recipes;
    public double FlowLitersPerSecond { get; set; } = 40; public double TemperatureC { get; set; } = 18.5; public double Density { get; set; } = 745; public bool AutoStart { get; set; } = true; public bool Alarm { get; set; } public bool ProgramMode { get; set; }
    /// <summary>Uređaj odbija ovu vrstu komande (broj varijante).</summary>
    public int? RefuseVariation { get; set; }
    public int Transactions { get; private set; } public uint Recipes => _recipes; public bool Authorized => _authorized; public bool Done => _done;
    public EmulatedAccuLoad(bool swapped = false)
    {
        _swapped = swapped; for (var i = 0; i < 64; i++) { Holding[i] = 0; Input[i] = 0; } for (var i = 4096; i <= 4105; i++) Discrete[i] = false; for (var i = 4160; i <= 4179; i++) Discrete[i] = false; Coils[4096] = false;
        for (var i = 4096; i < 4416; i++) Input[i] = 0; for (var i = 4480; i < 4616; i++) Input[i] = 0; Float(Holding, 2106, MathF.PI, swapped); Double(Holding, 2108, Math.PI, swapped); Show();
    }
    protected override void Refresh()
    {
        var now = DateTime.UtcNow; var seconds = (now - _at).TotalSeconds; _at = now;
        if (_authorized && _preset > 0 && !_batchDone && !_running && AutoStart && !Alarm) { _running = true; seconds = 0; }
        if (_running) { _net = Math.Min(_preset, _net + seconds * FlowLitersPerSecond); if (_net >= _preset) { _running = false; _batchDone = true; } }
        Show();
    }
    private void Show()
    {
        Discrete[4096] = ProgramMode; Discrete[4160] = _authorized; Discrete[4161] = _running; Discrete[4162] = _authorized && _net > 0; Discrete[4163] = _batchDone; Discrete[4164] = _done; Discrete[4168] = Alarm; Discrete[4172] = _running;
        var gross = _net * (1 + 0.0012 * (TemperatureC - 15)); Double(Input, 4484, gross, _swapped); Double(Input, 4488, _net, _swapped); Double(Input, 4496, _net * Density / 1000, _swapped); Double(Input, 4500, _preset - _net, _swapped);
        Float(Input, 4354, (float)TemperatureC, _swapped); Float(Input, 4356, (float)Density, _swapped); Float(Input, 4364, (float)_preset, _swapped); Input[4864] = (ushort)Transactions;
        var text = Encoding.ASCII.GetBytes((Alarm ? "HIGH TEMP" : "").PadRight(16, '\0')); for (var i = 0; i < 8; i++) Input[4096 + i] = BinaryPrimitives.ReadUInt16BigEndian(text.AsSpan(i * 2));
    }
    protected override void Written(int function, int address)
    {
        if (function != 5 || address != 4096 || !Coils[4096]) return; Coils[4096] = false; int length = Holding[0], sub = Holding[2]; ushort code = 0;
        uint Long(int at) => _swapped ? (uint)(Holding[at + 1] << 16 | Holding[at]) : (uint)(Holding[at] << 16 | Holding[at + 1]);
        if (Holding[1] != 0x0400 || length < 4) code = 0x8002; else if (ProgramMode) code = 0x800a; else if (RefuseVariation == sub) code = 0x800f;
        else switch (sub)
        {
            case 0: if (length != 10) code = 0x8002; else if (_authorized || _done) code = 0x8016; else if (Alarm) code = 0x8012; else { _authorized = true; _net = _preset = 0; _batchDone = false; Transactions++; } break;
            case 2: if (length != 12) code = 0x8002; else if (_authorized) code = 0x8016; else _recipes = Long(3); break;
            case 3: if (length != 12) code = 0x8002; else if (!_authorized) code = 0x801b; else { var v = BitConverter.UInt32BitsToSingle(Long(3)); if (v <= 0) code = 0x800c; else { _preset = v; _batchDone = false; _at = DateTime.UtcNow; } } break;
            case 4: if (!_authorized) code = 0x801b; else { _running = false; _batchDone = true; } break;
            case 5: if (!_authorized) code = 0x801b; else if (_running) code = 0x800d; else { _authorized = false; if (_net > 0) _done = true; else { _batchDone = false; _preset = 0; } } break;
            case 9: _done = _batchDone = false; _net = _preset = 0; break;
            default: code = 0x8002; break;
        }
        Input[0] = 6; Input[1] = 0x8400; Input[2] = code; Input[3] = (ushort)sub; Show();
    }
}

/// <summary>Vaga: odgovara na MT-SICS ili neprekidno šalje Toledo zapis.</summary>
public sealed class EmulatedScale : EmulatedDevice
{
    private readonly bool _continuous, _checksum; public double WeightKg { get; set; } = 40_120; public bool Stable { get; set; } = true; public bool Overload { get; set; } public bool Net { get; set; }
    public EmulatedScale(bool continuous, bool checksum = true) { _continuous = continuous; _checksum = checksum; }
    protected override async Task TalkAsync(NetworkStream s, CancellationToken ct)
    {
        if (_continuous) while (true) { if (!Silent) await s.WriteAsync(Frame(), ct); await Task.Delay(40, ct); }
        var line = new StringBuilder(); var one = new byte[1];
        while (true)
        {
            await s.ReadExactlyAsync(one, ct); if (one[0] != '\n') { line.Append((char)one[0]); continue; }
            var command = line.ToString().Trim(); line.Clear(); if (Silent) continue;
            var answer = command != "SI" ? "ES" : Overload ? "S +" : $"S {(Stable ? 'S' : 'D')} {WeightKg.ToString("0.0", CultureInfo.InvariantCulture),10} kg"; await s.WriteAsync(Encoding.ASCII.GetBytes(answer + "\r\n"), ct);
        }
    }
    public byte[] Frame()
    {
        // A: bez decimala, podela 1; B: neto, znak, opseg, kretanje, kilogrami; C: osnovna jedinica. Bit 5 je uvek 1.
        var f = new List<byte> { 2, 0x20 | 0x08 | 2, (byte)(0x20 | 0x10 | (Net ? 1 : 0) | (WeightKg < 0 ? 2 : 0) | (Overload ? 4 : 0) | (Stable ? 0 : 8)), 0x20 }; f.AddRange(Encoding.ASCII.GetBytes($"{Math.Abs(WeightKg),6:0}")); f.AddRange(Encoding.ASCII.GetBytes("     0")); f.Add(13);
        if (_checksum) { var sum = 0; foreach (var b in f) sum += b; f.Add((byte)((128 - sum % 128) % 128)); } return f.ToArray();
    }
}

/// <summary>Konzola Veeder-Root TLS sa više rezervoara, izveštaj i201.</summary>
public sealed class EmulatedVeederRoot : EmulatedDevice
{
    public record Probe(float Volume, float Height, float Temperature, bool Fault = false);
    public ConcurrentDictionary<int, Probe> Tanks { get; } = new(); public bool BadChecksum { get; set; }
    protected override async Task TalkAsync(NetworkStream s, CancellationToken ct)
    {
        var q = new byte[7];
        while (true)
        {
            await s.ReadExactlyAsync(q, ct); if (Silent) continue; var text = Encoding.ASCII.GetString(q); string answer;
            if (!text.StartsWith("\u0001i201", StringComparison.Ordinal) || !int.TryParse(text.AsSpan(5), out var n)) answer = "\u00019999FF1B\u0003";
            else
            {
                var b = new StringBuilder(text).Append("2701011530"); string H(float v) => BitConverter.SingleToUInt32Bits(v).ToString("X8", CultureInfo.InvariantCulture);
                if (Tanks.TryGetValue(n, out var p)) b.Append($"{n:00}1{(p.Fault ? 4 : 0):X4}07").Append(H(p.Volume)).Append(H(p.Volume * 0.996f)).Append(H(1000)).Append(H(p.Height)).Append(H(0)).Append(H(p.Temperature)).Append(H(0));
                b.Append("&&"); var sum = 0; foreach (var c in b.ToString()) sum += c; answer = $"{b}{(BadChecksum ? 0 : (65536 - sum % 65536) % 65536):X4}\u0003";
            }
            await s.WriteAsync(Encoding.ASCII.GetBytes(answer), ct);
        }
    }
}
