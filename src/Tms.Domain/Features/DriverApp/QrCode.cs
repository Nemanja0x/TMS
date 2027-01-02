using System.Text;

namespace Tms.Domain.Rules;

/// <summary>
/// Mali koder za QR kod (ISO/IEC 18004): bajtovi, ispravljanje grešaka M, verzije 1–10 (do 213 bajtova). Dovoljno za adresu sa oznakom.
/// </summary>
public static class QrCode
{
    public const int MaxBytes = 213, Quiet = 4;
    // Za svaku verziju: bajtova za ispravljanje po bloku, pa broj i veličina blokova sa podacima (nivo M).
    private static readonly (int Ec, int[] Blocks)[] Versions =
    {
        (10, new[] { 16 }), (16, new[] { 28 }), (26, new[] { 44 }), (18, new[] { 32, 32 }), (24, new[] { 43, 43 }), (16, new[] { 27, 27, 27, 27 }), (18, new[] { 31, 31, 31, 31 }),
        (22, new[] { 38, 38, 39, 39 }), (22, new[] { 36, 36, 36, 37, 37 }), (26, new[] { 43, 43, 43, 43, 44 })
    };
    private static readonly int[][] Align = { new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 }, new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 } };

    /// <summary>Polja koda, [red, kolona]; true je tamno. Beli okvir nije uključen.</summary>
    public static bool[,] Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text); var version = 0;
        for (var v = 1; v <= Versions.Length && version == 0; v++) if (bytes.Length * 8 + 4 + (v < 10 ? 8 : 16) <= Versions[v - 1].Blocks.Sum() * 8) version = v;
        if (version == 0) throw new DomainException("Tekst je predugačak za QR kod.");
        var words = Codewords(bytes, version); var size = 17 + 4 * version;
        bool[,]? best = null; var lowest = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var m = Draw(words, version, size, mask); var penalty = Penalty(m, size);
            if (penalty < lowest) { lowest = penalty; best = m; }
        }
        return best!;
    }

    /// <summary>SVG putanja tamnih polja, sa belim okvirom; veličina polja za crtanje je Size × Size.</summary>
    public static (int Size, string Path) Svg(string text)
    {
        var m = Encode(text); var n = m.GetLength(0); var sb = new StringBuilder();
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
            {
                if (!m[r, c]) continue;
                var from = c; while (c + 1 < n && m[r, c + 1]) c++;
                sb.Append('M').Append(from + Quiet).Append(' ').Append(r + Quiet).Append('h').Append(c - from + 1).Append("v1h-").Append(c - from + 1).Append('z');
            }
        return (n + 2 * Quiet, sb.ToString());
    }

    private static byte[] Codewords(byte[] bytes, int version)
    {
        var (ec, blocks) = Versions[version - 1]; var total = blocks.Sum(); var bits = new List<bool>();
        void Put(int value, int count) { for (var i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) == 1); }
        Put(4, 4); Put(bytes.Length, version < 10 ? 8 : 16); foreach (var b in bytes) Put(b, 8);
        Put(0, Math.Min(4, total * 8 - bits.Count)); while (bits.Count % 8 != 0) bits.Add(false);
        var data = Enumerable.Range(0, bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => bits[i * 8 + k] ? 128 >> k : 0)).ToList();
        for (var pad = 0; data.Count < total; pad++) data.Add((byte)(pad % 2 == 0 ? 236 : 17));
        var parts = new List<byte[]>(); var at = 0; foreach (var length in blocks) { parts.Add(data.GetRange(at, length).ToArray()); at += length; }
        var checks = parts.Select(p => Correction(p, ec)).ToList(); var result = new List<byte>();
        for (var i = 0; i < blocks.Max(); i++) foreach (var p in parts) if (i < p.Length) result.Add(p[i]);
        for (var i = 0; i < ec; i++) foreach (var c in checks) result.Add(c[i]);
        return result.ToArray();
    }

    /// <summary>Množenje u polju GF(256) sa polinomom 0x11D.</summary>
    private static byte Multiply(byte a, byte b)
    {
        int x = a, y = b, z = 0;
        for (; y > 0; y >>= 1) { if ((y & 1) == 1) z ^= x; x <<= 1; if (x > 255) x ^= 0x11D; }
        return (byte)z;
    }
    /// <summary>Reed–Solomon ostatak za jedan blok.</summary>
    public static byte[] Correction(byte[] data, int count)
    {
        var generator = new byte[] { 1 }; byte root = 1;
        for (var i = 0; i < count; i++)
        {
            var next = new byte[generator.Length + 1];
            for (var k = 0; k < generator.Length; k++) { next[k] ^= generator[k]; next[k + 1] ^= Multiply(generator[k], root); }
            generator = next; root = Multiply(root, 2);
        }
        var rest = new byte[count];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rest[0]); Array.Copy(rest, 1, rest, 0, count - 1); rest[count - 1] = 0;
            for (var i = 0; i < count; i++) rest[i] ^= Multiply(generator[i + 1], factor);
        }
        return rest;
    }

    public static bool Masked(int mask, int r, int c) => mask switch
    {
        0 => (r + c) % 2 == 0, 1 => r % 2 == 0, 2 => c % 3 == 0, 3 => (r + c) % 3 == 0, 4 => (r / 2 + c / 3) % 2 == 0, 5 => r * c % 2 + r * c % 3 == 0, 6 => (r * c % 2 + r * c % 3) % 2 == 0, _ => ((r + c) % 2 + r * c % 3) % 2 == 0
    };
    /// <summary>15 bita sa nivoom M i maskom.</summary>
    public static int Format(int mask) { int data = mask, rest = data << 10; for (var i = 14; i >= 10; i--) if ((rest >> i & 1) == 1) rest ^= 0x537 << (i - 10); return (data << 10 | rest) ^ 0x5412; }
    private static int VersionBits(int version) { var rest = version << 12; for (var i = 17; i >= 12; i--) if ((rest >> i & 1) == 1) rest ^= 0x1F25 << (i - 12); return version << 12 | rest; }

    private static bool[,] Draw(byte[] words, int version, int size, int mask)
    {
        var m = new bool[size, size]; var fixedAt = new bool[size, size];
        void Set(int r, int c, bool dark) { if (r < 0 || c < 0 || r >= size || c >= size) return; m[r, c] = dark; fixedAt[r, c] = true; }
        for (var i = 0; i < size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        foreach (var (r0, c0) in new[] { (3, 3), (3, size - 4), (size - 4, 3) })
            for (var r = -4; r <= 4; r++) for (var c = -4; c <= 4; c++) { var d = Math.Max(Math.Abs(r), Math.Abs(c)); Set(r0 + r, c0 + c, d is not (2 or 4)); }
        var marks = Align[version - 1];
        foreach (var r0 in marks) foreach (var c0 in marks)
        {
            if (r0 == 6 && c0 == 6 || r0 == 6 && c0 == marks[^1] || r0 == marks[^1] && c0 == 6) continue;
            for (var r = -2; r <= 2; r++) for (var c = -2; c <= 2; c++) Set(r0 + r, c0 + c, Math.Max(Math.Abs(r), Math.Abs(c)) != 1);
        }
        var format = Format(mask); bool F(int i) => (format >> i & 1) == 1;
        for (var i = 0; i <= 5; i++) Set(i, 8, F(i));
        Set(7, 8, F(6)); Set(8, 8, F(7)); Set(8, 7, F(8)); for (var i = 9; i < 15; i++) Set(8, 14 - i, F(i));
        for (var i = 0; i < 8; i++) Set(8, size - 1 - i, F(i));
        for (var i = 8; i < 15; i++) Set(size - 15 + i, 8, F(i));
        Set(size - 8, 8, true);
        if (version >= 7) { var bits = VersionBits(version); for (var i = 0; i < 18; i++) { var dark = (bits >> i & 1) == 1; Set(i / 3, size - 11 + i % 3, dark); Set(size - 11 + i % 3, i / 3, dark); } }
        var bit = 0;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var step = 0; step < size; step++)
                for (var j = 0; j < 2; j++)
                {
                    var c = right - j; var r = (right + 1 & 2) == 0 ? size - 1 - step : step;
                    if (fixedAt[r, c]) continue;
                    var dark = bit < words.Length * 8 && (words[bit / 8] >> (7 - bit % 8) & 1) == 1; bit++;
                    m[r, c] = dark ^ Masked(mask, r, c);
                }
        }
        return m;
    }

    private static int Penalty(bool[,] m, int size)
    {
        var score = 0; var dark = 0;
        for (var turn = 0; turn < 2; turn++)
            for (var a = 0; a < size; a++)
            {
                bool At(int b) => turn == 0 ? m[a, b] : m[b, a];
                var run = 1;
                for (var b = 1; b <= size; b++) if (b < size && At(b) == At(b - 1)) run++; else { if (run >= 5) score += run - 2; run = 1; }
                for (var b = 0; b + 7 <= size; b++)
                {
                    if (!(At(b) && !At(b + 1) && At(b + 2) && At(b + 3) && At(b + 4) && !At(b + 5) && At(b + 6))) continue;
                    bool Light(int from, int to) { for (var i = from; i < to; i++) if (i >= 0 && i < size && At(i)) return false; return true; }
                    if (Light(b - 4, b)) score += 40; if (Light(b + 7, b + 11)) score += 40;
                }
            }
        for (var r = 0; r < size; r++) for (var c = 0; c < size; c++)
        {
            if (m[r, c]) dark++;
            if (r + 1 < size && c + 1 < size && m[r, c] == m[r + 1, c] && m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c + 1]) score += 3;
        }
        return score + Math.Abs(dark * 20 - size * size * 10) / (size * size) * 10;
    }
}
