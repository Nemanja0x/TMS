using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Tms.Domain;

namespace Tms.Infrastructure.Devices;

/// <summary>Zajedničko za uređaje koji se samo čitaju.</summary>
public abstract class ReadOnlyDriver : IDeviceDriver
{
    protected readonly Equipment E; protected readonly DeviceConnection Connection;
    protected ReadOnlyDriver(Equipment e, DeviceConnection connection) { E = e; Connection = connection; }
    public abstract Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct);
    public Task WriteAsync(IReadOnlyList<KeyValuePair<string, object>> values, DeviceContext context, CancellationToken ct) => throw new DeviceException("U ovaj uređaj se ne upisuje.");

    protected static Dictionary<string, DeviceSample> Weight(decimal kg, bool stable, string raw) => new(StringComparer.Ordinal) { ["Weight"] = new(kg, null, raw), ["Stable"] = new(stable, null, raw) };
    protected static Dictionary<string, DeviceSample> NoWeight(string problem, string raw) => new(StringComparer.Ordinal) { ["Weight"] = new(null, problem, raw), ["Stable"] = new(false, null, raw) };
    protected static async Task<byte> ByteAsync(NetworkStream s, byte[] one, CancellationToken ct) { await s.ReadExactlyAsync(one, ct); return one[0]; }
    /// <summary>Baca ono što je ostalo od ranijeg odgovora.</summary>
    protected static async Task DrainAsync(NetworkStream s, CancellationToken ct) { var junk = new byte[1024]; while (s.DataAvailable) if (await s.ReadAsync(junk, ct) == 0) throw new EndOfStreamException(); }
}

/// <summary>Vage koje odgovaraju na upit, po protokolu MT-SICS (naredba SI: masa odmah, sa oznakom da li je mirna).</summary>
public sealed class SicsScaleDriver : ReadOnlyDriver
{
    public SicsScaleDriver(Equipment e, DeviceConnection connection) : base(e, connection) { }
    public override async Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct)
    {
        var line = await Connection.TalkAsync(E.TimeoutMs, true, async (s, token) =>
        {
            await DrainAsync(s, token); await s.WriteAsync("SI\r\n"u8.ToArray(), token); var text = new StringBuilder(); var one = new byte[1];
            while (text.Length < 80) { var c = await ByteAsync(s, one, token); if (c == '\n') return text.ToString().Trim('\r', ' '); text.Append((char)c); }
            throw new DeviceException("Na ovoj adresi ne odgovara vaga sa protokolom MT-SICS.");
        }, ct);
        return Parse(line);
    }
    public static Dictionary<string, DeviceSample> Parse(string line)
    {
        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 2 && p[0] is "S" or "SI") return NoWeight(p[1] switch { "+" => "Vaga je preopterećena.", "-" => "Vaga je ispod nule.", "I" => "Vaga trenutno ne može da meri.", _ => "Vaga je odbila upit." }, line);
        if (p.Length != 4 || p[0] != "S" || p[1] is not ("S" or "D") || !decimal.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return NoWeight("Odgovor vage nije prepoznat.", line);
        return p[3].ToLowerInvariant() switch { "kg" => Weight(value, p[1] == "S", line), "t" => Weight(value * 1000m, p[1] == "S", line), "g" => Weight(value / 1000m, p[1] == "S", line), "lb" => Weight(value * 0.45359237m, p[1] == "S", line), _ => NoWeight($"Jedinica {p[3]} nije podržana.", line) };
    }
}

/// <summary>Vage koje same neprekidno šalju masu (Toledo continuous, dug i kratak oblik).</summary>
public sealed class ToledoScaleDriver : ReadOnlyDriver
{
    public ToledoScaleDriver(Equipment e, DeviceConnection connection) : base(e, connection) { }
    public override Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct) => Connection.TalkAsync(E.TimeoutMs, true, async (s, token) =>
    {
        // Ono što je stiglo ranije je stara masa; čeka se prvi ceo zapis posle ovog trenutka.
        await DrainAsync(s, token); var one = new byte[1]; var bad = 0; byte c = 0;
        while (true)
        {
            while (c != 2) c = (byte)(await ByteAsync(s, one, token) & 0x7F);
            var frame = new List<byte> { 2 };
            do { c = (byte)(await ByteAsync(s, one, token) & 0x7F); frame.Add(c); } while (c != 13 && c != 2 && frame.Count < 20);
            if (c != 13 || frame.Count is not (11 or 17)) { if (++bad > 5) throw new DeviceException("Na ovoj adresi ne šalje vaga sa neprekidnim Toledo zapisom."); continue; }
            // Iza CR može da stoji kontrolni zbir, a može odmah novi zapis.
            c = (byte)(await ByteAsync(s, one, token) & 0x7F);
            if (c != Checksum(frame) && c != 2) { if (++bad > 5) throw new DeviceException("Kontrolni zbir vage se ne slaže; proverite podešavanje serijske veze na pretvaraču."); continue; }
            return Parse(frame);
        }
    }, ct);
    /// <summary>Dopuna do 128 zbira svih znakova od STX do CR.</summary>
    public static byte Checksum(IReadOnlyList<byte> frame) => (byte)(-frame.Sum(b => b) & 0x7F);
    public static Dictionary<string, DeviceSample> Parse(IReadOnlyList<byte> f)
    {
        int a = f[1], b = f[2], c = f[3]; var digits = Encoding.ASCII.GetString(f.Skip(4).Take(6).ToArray()); var raw = Convert.ToHexString(f.ToArray());
        if ((b & 4) != 0) return NoWeight("Masa je van opsega vage.", raw);
        if ((b & 1) != 0) return NoWeight("Vaga prikazuje neto masu; skinite taru, jer servis očekuje bruto.", raw);
        if ((c & 16) != 0) return NoWeight("Na vagi je uključen prošireni prikaz; isključite ga.", raw);
        if (!decimal.TryParse(digits.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var v)) return NoWeight("Odgovor vage nije prepoznat.", raw);
        v *= (a & 7) switch { 0 => 100m, 1 => 10m, 2 => 1m, 3 => 0.1m, 4 => 0.01m, 5 => 0.001m, 6 => 0.0001m, _ => 0.00001m }; if ((b & 2) != 0) v = -v;
        decimal? factor = (c & 7) switch { 0 => (b & 16) != 0 ? 1m : 0.45359237m, 1 => 0.001m, 2 => 1000m, _ => null };
        return factor is { } k ? Weight(v * k, (b & 8) == 0, raw) : NoWeight("Jedinica na vagi nije podržana; postavite kilograme.", raw);
    }
}

/// <summary>Konzole za merenje nivoa sa protokolom Veeder-Root TLS (izveštaj i201). Jedna konzola meri više rezervoara; broj rezervoara je adresa uređaja.</summary>
public sealed class VeederRootDriver : ReadOnlyDriver
{
    public VeederRootDriver(Equipment e, DeviceConnection connection) : base(e, connection) { }
    public override async Task<Dictionary<string, DeviceSample>> ReadAsync(IReadOnlyCollection<string>? signals, DeviceContext context, bool operate, CancellationToken ct)
    {
        var text = await Connection.TalkAsync(E.TimeoutMs, true, async (s, token) =>
        {
            await DrainAsync(s, token); await s.WriteAsync(Encoding.ASCII.GetBytes($"\u0001i201{E.UnitId:00}"), token); var answer = new StringBuilder(); var one = new byte[1];
            while (answer.Length < 2000) { var c = (char)(await ByteAsync(s, one, token) & 0x7F); if (c == 3) return answer.ToString(); if (c == 1) answer.Clear(); answer.Append(c); }
            throw new DeviceException("Na ovoj adresi ne odgovara konzola Veeder-Root TLS.");
        }, ct);
        return Parse(text, E.UnitId, E.Units, context.Density15);
    }
    public static string Checksum(string upToData) => (-upToData.Sum(c => c) & 0xFFFF).ToString("X4", CultureInfo.InvariantCulture);
    public static Dictionary<string, DeviceSample> Parse(string t, int tank, DeviceUnits units, decimal? density)
    {
        if (t.Contains("9999FF1B", StringComparison.Ordinal)) throw new DeviceException("Konzola ne prepoznaje upit i201.");
        var head = $"\u0001i201{tank:00}"; var mark = t.IndexOf("&&", StringComparison.Ordinal);
        if (!t.StartsWith(head, StringComparison.Ordinal) || mark < 0 || t.Length < mark + 6) throw new DeviceException("Konzola je vratila odgovor koji nije prepoznat.");
        if (!string.Equals(t.Substring(mark + 2, 4), Checksum(t[..(mark + 2)]), StringComparison.OrdinalIgnoreCase)) throw new DeviceException("Kontrolni zbir konzole se ne slaže.");
        // Iza zaglavlja: 10 cifara vremena, broj rezervoara, oznaka robe, 4 znaka stanja, broj polja, polja po 8 znakova.
        var body = t[(head.Length + 10)..mark]; if (body.Length < 9) throw new DeviceException($"Konzola nema rezervoar broj {tank}.");
        var state = int.Parse(body.AsSpan(3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture); var count = int.Parse(body.AsSpan(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (count < 6 || body.Length < 9 + count * 8) throw new DeviceException("Konzola je vratila nepotpun izveštaj.");
        decimal? F(int i) { var v = BinaryPrimitives.ReadSingleBigEndian(Convert.FromHexString(body.AsSpan(9 + i * 8, 8))); return float.IsFinite(v) && Math.Abs(v) < 1e12f ? decimal.Parse(v.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) : null; }
        string Raw(int i) => body.Substring(9 + i * 8, 8); var us = units == DeviceUnits.Us; var broken = (state & 4) != 0 ? "Sonda javlja neispravnu visinu." : null;
        DeviceSample S(int i, Func<decimal, decimal> convert) => broken is not null ? new(null, broken, Raw(i)) : F(i) is { } v ? new(convert(v), null, Raw(i)) : new(null, "Vrednost nije broj.", Raw(i));
        // Polje 2 je zapremina svedena na 15 °C; servis je svodi sam, pa uzima stvarnu zapreminu iz polja 1.
        var result = new Dictionary<string, DeviceSample>(StringComparer.Ordinal) { ["Volume"] = S(0, v => us ? v * 3.785411784m : v), ["Level"] = S(3, v => us ? v * 25.4m : v), ["Temperature"] = S(5, v => us ? (v - 32m) * 5m / 9m : v) };
        result["Density"] = density is { } d ? new(d) : new(null, "Gustina robe nije upisana u šifarnik."); return result;
    }
}
