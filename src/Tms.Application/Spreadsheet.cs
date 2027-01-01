using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace Tms.Application;

/// <summary>Mali pisač Excel fajla (.xlsx): jedan list, zaglavlje, brojevi kao brojevi. Bez dodatne biblioteke.</summary>
public static class Spreadsheet
{
    public static byte[] Write(string sheet, IReadOnlyList<string> head, IEnumerable<IReadOnlyList<object?>> rows)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Part(string name, string xml) { using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false)); w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml); }
            Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Part("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Part("xl/workbook.xml", $"<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"{X(SheetName(sheet))}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            // Stilovi: 0 običan, 1 zaglavlje, 2 broj, 3 datum i vreme.
            Part("xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.###\"/><numFmt numFmtId=\"165\" formatCode=\"yyyy-mm-dd hh:mm\"/></numFmts><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"4\"><xf/><xf fontId=\"1\" applyFont=\"1\"/><xf numFmtId=\"164\" applyNumberFormat=\"1\"/><xf numFmtId=\"165\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>");
            var sb = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
            for (var i = 0; i < head.Count; i++) sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{Math.Clamp(head[i].Length + 4, 14, 40)}\" customWidth=\"1\"/>");
            sb.Append("</cols><sheetData>");
            Row(sb, 1, head.Select(h => (object?)h).ToList(), true);
            var n = 2;
            foreach (var r in rows) Row(sb, n++, r, false);
            Part("xl/worksheets/sheet1.xml", sb.Append("</sheetData></worksheet>").ToString());
        }
        return stream.ToArray();
    }

    private static void Row(StringBuilder sb, int number, IReadOnlyList<object?> cells, bool head)
    {
        sb.Append($"<row r=\"{number}\">");
        for (var i = 0; i < cells.Count; i++)
        {
            var at = Column(i) + number;
            switch (cells[i])
            {
                case null: break;
                case decimal or int or long or double: sb.Append($"<c r=\"{at}\" s=\"2\"><v>{Convert.ToString(cells[i], CultureInfo.InvariantCulture)}</v></c>"); break;
                case DateTime d: sb.Append($"<c r=\"{at}\" s=\"3\"><v>{d.ToOADate().ToString(CultureInfo.InvariantCulture)}</v></c>"); break;
                // Tekst ide kao tekst, nikad kao formula, i kada počinje znakom =.
                case var v: sb.Append($"<c r=\"{at}\" t=\"inlineStr\"{(head ? " s=\"1\"" : "")}><is><t xml:space=\"preserve\">{X(v.ToString() ?? "")}</t></is></c>"); break;
            }
        }
        sb.Append("</row>");
    }
    private static string Column(int i) { var s = ""; for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s; return s; }
    private static string X(string s) => SecurityElement.Escape(new string(s.Where(System.Xml.XmlConvert.IsXmlChar).ToArray())) ?? "";
    private static string SheetName(string s) { var clean = new string(s.Where(c => !":\\/?*[]".Contains(c)).ToArray()).Trim('\'', ' '); return clean.Length == 0 ? "Report" : clean.Length > 31 ? clean[..31] : clean; }
}
