using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace PantryGo.Web.Infrastructure;

/// <summary>A worksheet to write: header row, data rows, column widths, optional drop-down lists.</summary>
public sealed class XlsxSheet(string name)
{
    public string Name { get; } = name;
    public List<string> Headers { get; } = [];
    public List<double> Widths { get; } = [];
    /// <summary>Header cells drawn in grey: information-only columns that the import ignores.</summary>
    public HashSet<int> InfoColumns { get; } = [];
    public List<object?[]> Rows { get; } = [];
    /// <summary>Column index → allowed values, offered as an in-cell drop-down for the data rows.</summary>
    public Dictionary<int, string[]> Lists { get; } = [];
    public bool FreezeHeader { get; set; } = true;
    /// <summary>For plain text sheets (instructions): no header styling, wrapped text.</summary>
    public bool IsText { get; set; }
}

/// <summary>
/// Writes a minimal, standards-compliant .xlsx (SpreadsheetML) without third-party libraries: inline strings,
/// numbers, a bold header style, frozen header row and list validations. Opens in Excel, LibreOffice and Google Sheets.
/// Text that starts with = + - @ is written as a string, so it can never become a formula.
/// </summary>
public static class XlsxWriter
{
    public static byte[] Write(IReadOnlyList<XlsxSheet> sheets)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            var ct = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>""");
            for (var i = 1; i <= sheets.Count; i++)
                ct.Append($"""<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
            ct.Append("</Types>");
            Add("[Content_Types].xml", ct.ToString());
            Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>""");
            Add("docProps/core.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:creator>PantryGo</dc:creator><dcterms:created xsi:type="dcterms:W3CDTF">{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}</dcterms:created></cp:coreProperties>""");

            var wb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>""");
            var rels = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
            for (var i = 1; i <= sheets.Count; i++)
            {
                wb.Append($"""<sheet name="{Esc(sheets[i - 1].Name)}" sheetId="{i}" r:id="rId{i}"/>""");
                rels.Append($"""<Relationship Id="rId{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i}.xml"/>""");
            }
            wb.Append("</sheets></workbook>");
            rels.Append($"""<Relationship Id="rId{sheets.Count + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            Add("xl/workbook.xml", wb.ToString());
            Add("xl/_rels/workbook.xml.rels", rels.ToString());
            // Styles: 0 normal, 1 bold white on green (header), 2 bold on grey (info header), 3 wrapped text, 4 bold (text title)
            Add("xl/styles.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="3"><font><sz val="11"/><name val="Arial"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Arial"/></font><font><b/><sz val="11"/><name val="Arial"/></font></fonts><fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF335940"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE2E2E2"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="5"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/><xf numFmtId="0" fontId="2" fillId="3" borderId="0" xfId="0" applyFont="1" applyFill="1"/><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment wrapText="1" vertical="top"/></xf><xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");

            for (var i = 0; i < sheets.Count; i++) Add($"xl/worksheets/sheet{i + 1}.xml", SheetXml(sheets[i]));
        }
        return ms.ToArray();
    }

    private static string SheetXml(XlsxSheet s)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        if (s.FreezeHeader && !s.IsText)
            sb.Append("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        if (s.Widths.Count > 0)
        {
            sb.Append("<cols>");
            for (var c = 0; c < s.Widths.Count; c++) sb.Append(CultureInfo.InvariantCulture, $"""<col min="{c + 1}" max="{c + 1}" width="{s.Widths[c]}" customWidth="1"/>""");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        var r = 1;
        if (s.Headers.Count > 0)
        {
            sb.Append($"<row r=\"{r}\">");
            for (var c = 0; c < s.Headers.Count; c++)
                sb.Append(Cell(c, r, s.Headers[c], s.IsText ? 4 : s.InfoColumns.Contains(c) ? 2 : 1));
            sb.Append("</row>");
            r++;
        }
        foreach (var row in s.Rows)
        {
            sb.Append($"<row r=\"{r}\">");
            for (var c = 0; c < row.Length; c++)
                if (row[c] is not null) sb.Append(Cell(c, r, row[c], s.IsText ? 3 : 0));
            sb.Append("</row>");
            r++;
        }
        sb.Append("</sheetData>");
        if (s.Lists.Count > 0)
        {
            sb.Append($"<dataValidations count=\"{s.Lists.Count}\">");
            foreach (var (col, values) in s.Lists)
            {
                var range = $"{Col(col)}2:{Col(col)}10000";
                var list = "\"" + string.Join(",", values).Replace("\"", "") + "\"";
                sb.Append($"""<dataValidation type="list" allowBlank="1" showErrorMessage="1" errorTitle="PantryGo" error="Choose a value from the list." sqref="{range}"><formula1>{Esc(list)}</formula1></dataValidation>""");
            }
            sb.Append("</dataValidations>");
        }
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    private static string Cell(int c, int r, object? v, int style)
    {
        var refName = Col(c) + r;
        var s = style == 0 ? "" : $" s=\"{style}\"";
        return v switch
        {
            int or long or decimal or double => $"<c r=\"{refName}\"{s}><v>{Convert.ToString(v, CultureInfo.InvariantCulture)}</v></c>",
            _ => $"<c r=\"{refName}\"{s} t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(Clean(v?.ToString() ?? ""))}</t></is></c>",
        };
    }

    public static string Col(int index)
    {
        var name = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    /// <summary>Removes characters that are not allowed in XML 1.0.</summary>
    private static string Clean(string s) => new(s.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ' && ch != '￾' && ch != '￿').ToArray());
}
