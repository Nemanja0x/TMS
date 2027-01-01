using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Tms.Application;

/// <summary>Čita prvi list .xlsx fajla ili .csv kao redove teksta. Datumi iz Excel-a stižu kao yyyy-MM-dd (sa vremenom ako ga ima).</summary>
public static class TableReader
{
    public const int MaxRows = 20_000, MaxColumns = 200; private const long MaxPart = 200_000_000;

    public static List<List<string>> Read(byte[] data, string fileName)
    {
        List<List<string>> rows;
        try { rows = data.Length > 3 && data[0] == 'P' && data[1] == 'K' ? Xlsx(data) : Csv(data); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or NullReferenceException) { throw new TmsException($"Fajl '{fileName}' se ne može pročitati. Podržani su .xlsx i .csv."); }
        while (rows.Count > 0 && rows[^1].All(string.IsNullOrWhiteSpace)) rows.RemoveAt(rows.Count - 1);
        if (rows.Count > MaxRows + 1) throw new TmsException($"Fajl ima više od {MaxRows} redova. Podelite ga.");
        return rows;
    }

    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static List<List<string>> Xlsx(byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        XElement? Part(string name)
        {
            if (zip.GetEntry(name) is not { } e) return null;
            if (e.Length > MaxPart) throw new InvalidDataException();       // mali fajl koji se raspakuje u ogroman
            using var stream = e.Open(); using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPart });
            return XElement.Load(reader);
        }
        var workbook = Part("xl/workbook.xml") ?? throw new InvalidDataException(); var first = workbook.Element(S + "sheets")!.Elements(S + "sheet").First();
        var target = Part("xl/_rels/workbook.xml.rels")!.Elements(P + "Relationship").First(r => (string?)r.Attribute("Id") == (string?)first.Attribute(R + "id")).Attribute("Target")!.Value;
        var sheet = Part(target.StartsWith('/') ? target[1..] : "xl/" + target) ?? throw new InvalidDataException();
        var strings = Part("xl/sharedStrings.xml")?.Elements(S + "si").Select(Text).ToList() ?? new();
        var styles = Part("xl/styles.xml"); var epoch1904 = (string?)workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";
        var custom = styles?.Element(S + "numFmts")?.Elements(S + "numFmt").ToDictionary(f => (int)f.Attribute("numFmtId")!, f => f.Attribute("formatCode")!.Value) ?? new();
        var dates = styles?.Element(S + "cellXfs")?.Elements(S + "xf").Select(x => IsDate((int?)x.Attribute("numFmtId") ?? 0)).ToList() ?? new();
        bool IsDate(int id) => id is >= 14 and <= 22 || custom.TryGetValue(id, out var code) && System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "").IndexOfAny(new[] { 'y', 'd', 'Y', 'D', 'h' }) >= 0;

        var rows = new List<List<string>>();
        foreach (var row in sheet.Element(S + "sheetData")!.Elements(S + "row"))
        {
            var number = (int?)row.Attribute("r") ?? rows.Count + 1;
            if (number > MaxRows + 1_000) throw new TmsException($"Fajl ima više od {MaxRows} redova. Podelite ga.");
            while (rows.Count < number) rows.Add(new());       // prazni redovi se čuvaju, da broj reda u poruci odgovara onom u Excel-u
            var cells = rows[number - 1];
            foreach (var c in row.Elements(S + "c"))
            {
                var at = c.Attribute("r") is { } reference ? Column(reference.Value) : cells.Count;
                if (at >= MaxColumns) continue;
                while (cells.Count <= at) cells.Add("");
                var v = (string?)c.Element(S + "v");
                cells[at] = (string?)c.Attribute("t") switch
                {
                    "s" => v is null ? "" : strings[int.Parse(v, CultureInfo.InvariantCulture)],
                    "inlineStr" => c.Element(S + "is") is { } inline ? Text(inline) : "",
                    "b" => v == "1" ? "1" : "0",
                    "str" or "d" => v ?? "",
                    "e" => "",
                    _ => Number(v, dates.ElementAtOrDefault((int?)c.Attribute("s") ?? 0))
                };
            }
        }
        return rows;

        string Number(string? v, bool date)
        {
            if (string.IsNullOrEmpty(v) || !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return v ?? "";
            if (!date) return Math.Abs(d) < 1e15 ? ((decimal)d).ToString("0.###############", CultureInfo.InvariantCulture) : v;
            var t = DateTime.FromOADate(d + (epoch1904 ? 1462 : 0)); t = new DateTime((t.Ticks + 5_000_000) / 10_000_000 * 10_000_000);
            return t.ToString(t.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        static string Text(XElement e) => string.Concat(e.Descendants(S + "t").Where(t => t.Parent!.Name != S + "rPh").Select(t => t.Value));
        static int Column(string reference) { var n = 0; foreach (var c in reference.TakeWhile(char.IsAsciiLetter)) n = n * 26 + (char.ToUpperInvariant(c) - 'A' + 1); return n - 1; }
    }

    private static List<List<string>> Csv(byte[] data)
    {
        if (data.Take(4000).Contains((byte)0) && !(data.Length > 1 && data[0] == 0xFF && data[1] == 0xFE)) throw new InvalidDataException();
        string text;
        if (data.Length > 1 && data[0] == 0xFF && data[1] == 0xFE) text = Encoding.Unicode.GetString(data, 2, data.Length - 2);
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); }
            // Stariji programi kod nas čuvaju csv u Windows-1250.
            catch (DecoderFallbackException) { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); text = Encoding.GetEncoding(1250).GetString(data); }
        }
        var head = new string(text.TakeWhile(c => c is not ('\n' or '\r')).ToArray()); var separator = new[] { ';', '\t', ',' }.MaxBy(s => head.Count(c => c == s));
        var rows = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder(); var quoted = false;
        void EndCell() { if (row.Count < MaxColumns) row.Add(cell.ToString()); cell.Clear(); }
        void EndRow() { EndCell(); rows.Add(row); row = new(); if (rows.Count > MaxRows + 1_000) throw new TmsException($"Fajl ima više od {MaxRows} redova. Podelite ga."); }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted) { if (c != '"') cell.Append(c); else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) EndCell();
            else if (c == '\n') EndRow();
            else if (c != '\r') cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }
}
