using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Tms.Application;

public class PrintingOptions
{
    /// <summary>TrueType fontovi za PDF; prazno: Arial na Windows-u, DejaVu ili Liberation na Linuxu.</summary>
    public string Font { get; set; } = "";
    public string BoldFont { get; set; } = "";

    private static readonly (string Regular, string Bold)[] Known =
    {
        (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arialbd.ttf")),
        ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
        ("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf")
    };
    public (string Regular, string Bold) Resolve()
    {
        if (Font.Length > 0) return (Font, BoldFont.Length > 0 ? BoldFont : Font);
        foreach (var k in Known) if (File.Exists(k.Regular) && File.Exists(k.Bold)) return k;
        throw new TmsException("Nije nađen font za PDF. Zadajte Printing:Font i Printing:BoldFont (TrueType fajlovi).", 500);
    }
}

/// <summary>
/// Pretvara dokument koji je napravio TMS (naslov, parovi naziv–vrednost, tabele) u PDF na listu A4. Bez dodatne biblioteke:
/// razume samo ono što pravi <see cref="DocumentService"/>, a u fajl ugrađuje samo upotrebljene znake fonta.
/// </summary>
public sealed class PdfRenderer
{
    private const float W = 595, H = 842, M = 42;
    private readonly TrueTypeFont _regular, _bold;
    public PdfRenderer(PrintingOptions options) { var (r, b) = options.Resolve(); _regular = TrueTypeFont.Load(r); _bold = TrueTypeFont.Load(b); }

    public byte[] Render(string title, string html)
    {
        XElement root;
        try { root = XElement.Parse("<r>" + html + "</r>", LoadOptions.PreserveWhitespace); }
        catch (System.Xml.XmlException) { throw new TmsException("Dokument se ne može pretvoriti u PDF.", 500); }
        var page = new Layout(_regular, _bold);
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName is "h1" or "h2" or "p" or "svg" or "table" && !e.Ancestors("table").Any()))
            switch (e.Name.LocalName)
            {
                case "h1": page.Text(e.Value, 15, true); page.Rule(); break;
                case "h2": page.Gap(6); page.Text(e.Value, 12, true); break;
                case "p": page.Gap(6); page.Text(e.Value, 8.5f, false); break;
                case "svg": page.Qr((string?)e.Attribute("viewBox") ?? "", string.Concat(e.Elements("path").Select(p => (string?)p.Attribute("d")))); break;
                case "table": page.Table(e.Elements("tr").Select(r => r.Elements().Select(c => (c.Value.Trim(), c.Name.LocalName == "th")).ToList()).ToList(), (string?)e.Attribute("class") != "kv"); break;
            }
        return Write(title, page.Pages);
    }

    /// <summary>Slaganje teksta odozgo naniže, sa prelomom redova i strana.</summary>
    private sealed class Layout
    {
        private readonly TrueTypeFont _r, _b; private float _y = H - M;
        public List<StringBuilder> Pages { get; } = new() { new() };
        public Layout(TrueTypeFont r, TrueTypeFont b) { _r = r; _b = b; }
        private StringBuilder Out => Pages[^1];
        private static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        private bool Need(float height) { if (_y - height >= M + 14) return false; Pages.Add(new()); _y = H - M; return true; }
        public void Gap(float h) => _y -= h;
        public void Rule() { _y -= 3; Out.Append($"1 w {F(M)} {F(_y)} m {F(W - M)} {F(_y)} l S\n"); _y -= 8; }
        private void Draw(string s, float x, float y, float size, bool bold) { if (s.Length > 0) Out.Append($"BT /{(bold ? "B" : "R")} {F(size)} Tf {F(x)} {F(y)} Td <{(bold ? _b : _r).Encode(s)}> Tj ET\n"); }

        private static List<string> Wrap(string text, TrueTypeFont font, float size, float width)
        {
            var lines = new List<string>(); var line = "";
            foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var word = raw;
                // Reč duža od kolone (oznaka, adresa) se prelama gde stane.
                while (font.Width(word, size) > width && word.Length > 1)
                {
                    if (line.Length > 0) { lines.Add(line); line = ""; }
                    var n = word.Length; while (n > 1 && font.Width(word[..n], size) > width) n--;
                    lines.Add(word[..n]); word = word[n..];
                }
                var next = line.Length == 0 ? word : line + " " + word;
                if (font.Width(next, size) <= width) line = next; else { lines.Add(line); line = word; }
            }
            if (line.Length > 0 || lines.Count == 0) lines.Add(line);
            return lines;
        }
        public void Text(string text, float size, bool bold)
        {
            foreach (var line in Wrap(text, bold ? _b : _r, size, W - 2 * M)) { Need(size * 1.35f); _y -= size * 1.15f; Draw(line, M, _y, size, bold); _y -= size * 0.25f; }
        }
        /// <summary>QR kod: crtež od pravougaonika (M x y h širina), kakav pravi QrCode.Svg.</summary>
        public void Qr(string box, string path)
        {
            if (!int.TryParse(box.Split(' ')[^1], out var size) || size <= 0) return;
            const float side = 92; var unit = side / size; Need(side + 6); _y -= side + 6;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(path, @"M(\d+) (\d+)h(\d+)"))
                Out.Append(FormattableString.Invariant($"{M + int.Parse(m.Groups[1].Value) * unit:0.###} {_y + side - (int.Parse(m.Groups[2].Value) + 1) * unit:0.###} {int.Parse(m.Groups[3].Value) * unit:0.###} {unit:0.###} re\n"));
            Out.Append("f\n");
        }
        public void Table(List<List<(string Text, bool Head)>> rows, bool grid)
        {
            if (rows.Count == 0) return;
            const float size = 9, lead = 11.5f; var pad = grid ? 4f : 0; var columns = rows.Max(r => r.Count); var total = W - 2 * M; var natural = new float[columns];
            foreach (var r in rows) for (var i = 0; i < r.Count; i++) natural[i] = Math.Max(natural[i], (r[i].Head ? _b : _r).Width(r[i].Text, size) + 2 * pad + (grid ? 2 : 14));
            var widths = natural.ToArray();
            if (natural.Sum() > total)
            {
                // Uske kolone zadržavaju svoju širinu, a višak se oduzima najširim.
                float low = 0, high = natural.Max();
                for (var i = 0; i < 30; i++) { var mid = (low + high) / 2; if (natural.Sum(n => Math.Min(n, mid)) > total) high = mid; else low = mid; }
                widths = natural.Select(n => Math.Min(n, low)).ToArray();
            }
            _y -= 4;
            void Row(List<(string Text, bool Head)> r)
            {
                var cells = r.Select((c, i) => Wrap(c.Text, c.Head ? _b : _r, size, Math.Max(8, widths[i] - 2 * pad - (grid ? 0 : 6)))).ToList();
                var height = cells.Max(c => c.Count) * lead + (grid ? 5 : 2); var x = M;
                for (var i = 0; i < r.Count; i++)
                {
                    if (grid) Out.Append($"0.5 w {F(x)} {F(_y - height)} {F(widths[i])} {F(height)} re S\n");
                    for (var n = 0; n < cells[i].Count; n++) Draw(cells[i][n], x + pad, _y - (n + 1) * lead + 1, size, r[i].Head);
                    x += widths[i];
                }
                _y -= height;
            }
            float Height(List<(string Text, bool Head)> r) => r.Select((c, i) => Wrap(c.Text, c.Head ? _b : _r, size, Math.Max(8, widths[i] - 2 * pad - (grid ? 0 : 6))).Count).DefaultIfEmpty(1).Max() * lead + 5;
            foreach (var (r, index) in rows.Select((r, i) => (r, i)))
            {
                if (r.Count == 0) continue;
                // Zaglavlje tabele se ponavlja na svakoj strani.
                if (Need(Height(r)) && grid && index > 0 && rows[0].All(c => c.Head)) Row(rows[0]);
                Row(r);
            }
            _y -= 8;
        }
    }

    private byte[] Write(string title, List<StringBuilder> pages)
    {
        for (var i = 0; i < pages.Count && pages.Count > 1; i++)
            pages[i].Append($"BT /R 8 Tf {(W - M - 30).ToString(CultureInfo.InvariantCulture)} 26 Td <{_regular.Encode($"{i + 1} / {pages.Count}")}> Tj ET\n");
        using var file = new MemoryStream(); var offsets = new List<long>();
        void Raw(string s) => file.Write(Encoding.Latin1.GetBytes(s));
        int Object(string dictionary, byte[]? stream = null)
        {
            offsets.Add(file.Position); Raw($"{offsets.Count} 0 obj\n");
            if (stream is null) Raw(dictionary);
            else
            {
                using var packed = new MemoryStream(); using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(stream);
                Raw($"<< {dictionary} /Length {packed.Length} /Filter /FlateDecode >>\nstream\n"); packed.WriteTo(file); Raw("\nendstream");
            }
            Raw("\nendobj\n");
            return offsets.Count;
        }
        int Font(TrueTypeFont f, string name)
        {
            var data = f.Subset(); var file2 = Object($"/Length1 {data.Length}", data);
            var descriptor = Object($"<< /Type /FontDescriptor /FontName /{name} /Flags 32 /FontBBox [{f.Box}] /ItalicAngle 0 /Ascent {f.Ascent} /Descent {f.Descent} /CapHeight {f.Ascent} /StemV 80 /FontFile2 {file2} 0 R >>");
            var cid = Object($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptor} 0 R /CIDToGIDMap /Identity /DW 1000 /W [{f.Widths()}] >>");
            var map = Object("", Encoding.ASCII.GetBytes(f.ToUnicode()));
            return Object($"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{cid} 0 R] /ToUnicode {map} 0 R >>");
        }
        Raw("%PDF-1.5\n%\u00e2\u00e3\u00cf\u00d3\n");
        int regular = Font(_regular, "TMSAAA+Regular"), bold = Font(_bold, "TMSBBB+Bold");
        var contents = pages.Select(p => Object("", Encoding.ASCII.GetBytes(p.ToString()))).ToList(); var tree = offsets.Count + pages.Count + 1;
        var kids = contents.Select(c => Object($"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 595 842] /Resources << /Font << /R {regular} 0 R /B {bold} 0 R >> >> /Contents {c} 0 R >>")).ToList();
        Object($"<< /Type /Pages /Count {kids.Count} /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] >>");
        var catalog = Object($"<< /Type /Catalog /Pages {tree} 0 R >>");
        var info = Object($"<< /Title <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(title))}> /Producer (TMS) >>");
        var start = file.Position;
        Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n"); foreach (var o in offsets) Raw($"{o:0000000000} 00000 n \n");
        Raw($"trailer\n<< /Size {offsets.Count + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return file.ToArray();
    }
}

/// <summary>Koliko je od TrueType fonta potrebno za PDF: širine, oznake znakova i izvod sa samo upotrebljenim znacima.</summary>
public sealed class TrueTypeFont
{
    private readonly byte[] _d; private readonly Dictionary<string, (int At, int Length)> _tables = new(); private readonly Dictionary<int, int> _cmap = new();
    private readonly SortedDictionary<int, int> _used = new(); private readonly int _units, _metrics, _glyphs; private readonly bool _longLoca;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files = new();
    public static TrueTypeFont Load(string path) => new(Files.GetOrAdd(path, File.ReadAllBytes));

    private int U16(int at) => _d[at] << 8 | _d[at + 1];
    private int S16(int at) => (short)U16(at);
    private int U32(int at) => _d[at] << 24 | _d[at + 1] << 16 | _d[at + 2] << 8 | _d[at + 3];
    private int T(string table) => _tables.TryGetValue(table, out var t) ? t.At : throw new TmsException("Font za PDF mora biti TrueType (.ttf).", 500);

    private TrueTypeFont(byte[] data)
    {
        _d = data;
        for (int i = 0, n = U16(4); i < n; i++) { var at = 12 + i * 16; _tables[Encoding.ASCII.GetString(_d, at, 4)] = (U32(at + 8), U32(at + 12)); }
        _units = U16(T("head") + 18); _longLoca = U16(T("head") + 50) == 1; _metrics = U16(T("hhea") + 34); _glyphs = U16(T("maxp") + 4); T("glyf");
        var cmap = T("cmap");
        for (int i = 0, n = U16(cmap + 2); i < n; i++)
        {
            var sub = cmap + U32(cmap + 4 + i * 8 + 4);
            if (U16(sub) != 4 || U16(cmap + 4 + i * 8) is not (0 or 3)) continue;
            var count = U16(sub + 6) / 2; int ends = sub + 14, starts = ends + count * 2 + 2, deltas = starts + count * 2, offsets = deltas + count * 2;
            for (var s = 0; s < count; s++)
                for (int c = U16(starts + s * 2), end = U16(ends + s * 2), offset = U16(offsets + s * 2); c <= end && c != 0xFFFF; c++)
                {
                    var glyph = offset == 0 ? c : U16(offsets + s * 2 + offset + (c - U16(starts + s * 2)) * 2);
                    if (offset == 0 || glyph != 0) _cmap[c] = glyph + U16(deltas + s * 2) & 0xFFFF;
                }
            break;
        }
    }
    private int Glyph(char c) => _cmap.TryGetValue(c, out var g) ? g : _cmap.GetValueOrDefault('?');
    private int Advance(int glyph) => U16(T("hmtx") + Math.Min(glyph, _metrics - 1) * 4);
    private int Scale(int v) => (int)Math.Round(v * 1000.0 / _units);
    public float Width(string s, float size) => s.Sum(c => Advance(Glyph(c))) * size / _units;
    public string Encode(string s) { var sb = new StringBuilder(); foreach (var c in s) { var g = Glyph(c); _used.TryAdd(g, c); sb.Append(g.ToString("X4")); } return sb.ToString(); }
    public int Ascent => Scale(S16(T("hhea") + 4));
    public int Descent => Scale(S16(T("hhea") + 6));
    public string Box => string.Join(" ", Enumerable.Range(0, 4).Select(i => Scale(S16(T("head") + 36 + i * 2))));
    public string Widths() => string.Join(" ", _used.Keys.Select(g => $"{g} [{Scale(Advance(g))}]"));
    public string ToUnicode()
    {
        var sb = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapType 2 def /CMapName /T def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
        foreach (var chunk in _used.Chunk(100)) { sb.Append($"{chunk.Length} beginbfchar\n"); foreach (var (g, c) in chunk) sb.Append($"<{g:X4}> <{c:X4}>\n"); sb.Append("endbfchar\n"); }
        return sb.Append("endcmap CMapName currentdict /CMap defineresource pop end end").ToString();
    }
    private (int At, int Length) Outline(int g)
    {
        int loca = T("loca"), glyf = T("glyf"); int a = _longLoca ? U32(loca + g * 4) : U16(loca + g * 2) * 2, b = _longLoca ? U32(loca + g * 4 + 4) : U16(loca + g * 2 + 2) * 2;
        return (glyf + a, b - a);
    }
    /// <summary>Font sa istim oznakama znakova, ali sa crtežima samo upotrebljenih (i delova od kojih su sastavljeni).</summary>
    public byte[] Subset()
    {
        var keep = new HashSet<int> { 0 }; var open = new Stack<int>(_used.Keys);
        while (open.TryPop(out var g))
        {
            if (!keep.Add(g) && g != 0) continue;
            var (at, length) = Outline(g); if (length == 0 || S16(at) >= 0) continue;
            for (int p = at + 10, flags = 32; (flags & 32) != 0; p += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 64) != 0 ? 4 : (flags & 128) != 0 ? 8 : 0)) { flags = U16(p); open.Push(U16(p + 2)); }
        }
        using var glyf = new MemoryStream(); var loca = new byte[(_glyphs + 1) * 4];
        for (var g = 0; g <= _glyphs; g++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(g * 4), (int)glyf.Position);
            if (g < _glyphs && keep.Contains(g)) { var (at, length) = Outline(g); glyf.Write(_d, at, length); while (glyf.Position % 4 != 0) glyf.WriteByte(0); }
        }
        var parts = new List<(string Name, byte[] Data)>();
        foreach (var name in new[] { "cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep" })
        {
            if (name == "glyf") { parts.Add((name, glyf.ToArray())); continue; }
            if (name == "loca") { parts.Add((name, loca)); continue; }
            if (!_tables.TryGetValue(name, out var t)) continue;
            var copy = _d.AsSpan(t.At, t.Length).ToArray(); if (name == "head") { copy[50] = 0; copy[51] = 1; copy[8] = copy[9] = copy[10] = copy[11] = 0; }
            parts.Add((name, copy));
        }
        using var file = new MemoryStream();
        void U2(int v) { file.WriteByte((byte)(v >> 8)); file.WriteByte((byte)v); }
        void U4(uint v) { U2((int)(v >> 16)); U2((int)(v & 0xFFFF)); }
        var power = (int)Math.Pow(2, Math.Floor(Math.Log2(parts.Count)));
        U4(0x00010000); U2(parts.Count); U2(power * 16); U2((int)Math.Log2(power)); U2(parts.Count * 16 - power * 16);
        var offset = 12 + parts.Count * 16;
        foreach (var (name, data) in parts)
        {
            uint sum = 0; for (var i = 0; i < data.Length; i += 4) { uint v = 0; for (var k = 0; k < 4; k++) v = v << 8 | (i + k < data.Length ? data[i + k] : 0u); sum += v; }
            file.Write(Encoding.ASCII.GetBytes(name)); U4(sum); U4((uint)offset); U4((uint)data.Length); offset += (data.Length + 3) / 4 * 4;
        }
        foreach (var (_, data) in parts) { file.Write(data); while (file.Position % 4 != 0) file.WriteByte(0); }
        return file.ToArray();
    }
}
