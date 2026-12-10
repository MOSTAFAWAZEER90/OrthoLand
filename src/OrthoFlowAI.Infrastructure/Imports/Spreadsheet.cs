using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OrthoFlowAI.Infrastructure.Imports;

/// <summary>The file isn't a table we can read; the message is shown to the user.</summary>
public sealed class SpreadsheetException(string message) : Exception(message);

/// <summary>
/// Reads the first sheet of an Excel file (.xlsx) or a CSV file into rows of text, and writes simple
/// Excel files. Only values are read: formulas, macros and links in an uploaded file are ignored.
/// </summary>
public static class Spreadsheet
{
    public const int MaxRows = 2001; // the heading and 2000 patients
    private const int MaxColumns = 60;
    private const long MaxUnpackedBytes = 60 * 1024 * 1024; // a small zip can hide gigabytes

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static List<string[]> Read(byte[] file)
    {
        if (file.Length == 0) throw new SpreadsheetException("The file is empty.");
        // Told by the content, not by the name the browser sent.
        if (file is [0x50, 0x4B, ..]) return ReadExcel(file);
        if (file is [0xD0, 0xCF, 0x11, 0xE0, ..])
            throw new SpreadsheetException("This is an old Excel file (.xls). Open it in Excel and save it as .xlsx first.");
        return ReadCsv(Decode(file));
    }

    // ── Excel ──

    private static List<string[]> ReadExcel(byte[] file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            var shared = Load(zip, "xl/sharedStrings.xml")?.Root!.Elements(Main + "si").Select(TextOf).ToList() ?? [];
            var sheet = Load(zip, FirstSheetPath(zip)) ?? throw new SpreadsheetException("Could not read this file. Save it again from Excel and retry.");

            var rows = new List<string[]>();
            foreach (var row in sheet.Descendants(Main + "row"))
            {
                var cells = new List<string>();
                foreach (var c in row.Elements(Main + "c"))
                {
                    var column = ColumnOf((string?)c.Attribute("r")) ?? cells.Count;
                    if (column >= MaxColumns) continue;
                    while (cells.Count <= column) cells.Add("");
                    var value = (string?)c.Element(Main + "v") ?? "";
                    cells[column] = ((string?)c.Attribute("t") switch
                    {
                        "s" => int.TryParse(value, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
                        "inlineStr" => c.Element(Main + "is") is { } inline ? TextOf(inline) : "",
                        "e" => "", // #N/A and friends
                        "str" => value,
                        _ => PlainNumber(value),
                    }).Trim();
                }
                Add(rows, cells);
            }
            return rows;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or NullReferenceException)
        {
            throw new SpreadsheetException("Could not read this file. Save it again from Excel and retry.");
        }
    }

    private static string FirstSheetPath(ZipArchive zip)
    {
        var id = (string?)Load(zip, "xl/workbook.xml")?.Descendants(Main + "sheet").FirstOrDefault()?.Attribute(Rel + "id");
        var target = (string?)Load(zip, "xl/_rels/workbook.xml.rels")?.Root!.Elements()
            .FirstOrDefault(r => (string?)r.Attribute("Id") == id)?.Attribute("Target");
        if (target is null) return "xl/worksheets/sheet1.xml";
        return target.StartsWith('/') ? target[1..] : "xl/" + target;
    }

    private static XDocument? Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        if (entry is null) return null;
        if (entry.Length > MaxUnpackedBytes) throw new SpreadsheetException("The file is too big.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxUnpackedBytes,
        });
        return XDocument.Load(reader);
    }

    /// <summary>All the text of a cell, without the phonetic hints.</summary>
    private static string TextOf(XElement e) =>
        string.Concat(e.Descendants(Main + "t").Where(t => t.Parent!.Name != Main + "rPh").Select(t => t.Value));

    /// <summary>"C7" → 2.</summary>
    private static int? ColumnOf(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var n = 0;
        foreach (var ch in reference.TakeWhile(char.IsAsciiLetterUpper)) n = Math.Min(n * 26 + (ch - 'A' + 1), 100_000);
        return n == 0 ? null : n - 1;
    }

    /// <summary>Excel stores long numbers (phones) as 1.012345678E9.</summary>
    private static string PlainNumber(string value) =>
        value.Contains('E', StringComparison.OrdinalIgnoreCase)
        && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d.ToString("0.##########", CultureInfo.InvariantCulture)
            : value;

    // ── CSV ──

    /// <summary>UTF-8 when it is valid UTF-8; otherwise the Arabic Windows encoding Excel uses for "CSV".</summary>
    private static string Decode(byte[] file)
    {
        if (file is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(file, 2, file.Length - 2);
        if (file is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(file, 2, file.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(file).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1256).GetString(file);
        }
    }

    private static List<string[]> ReadCsv(string text)
    {
        if (text.Contains('\0')) throw new SpreadsheetException("Choose an Excel (.xlsx) or CSV file.");
        var firstLine = text.AsSpan(0, text.IndexOf('\n') is var end and >= 0 ? end : text.Length);
        var separator = ',';
        var most = 0;
        foreach (var candidate in ",;\t")
            if (firstLine.Count(candidate) is var count && count > most) (separator, most) = (candidate, count);

        var rows = new List<string[]>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch != '"') cell.Append(ch);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (ch == '"' && cell.Length == 0) quoted = true;
            else if (ch == separator) EndCell();
            else if (ch == '\n') { EndCell(); Add(rows, cells); cells = []; }
            else if (ch != '\r') cell.Append(ch);
        }
        if (cell.Length > 0 || cells.Count > 0) { EndCell(); Add(rows, cells); }
        return rows;

        void EndCell()
        {
            if (cells.Count < MaxColumns) cells.Add(cell.ToString().Trim());
            cell.Clear();
        }
    }

    private static void Add(List<string[]> rows, List<string> cells)
    {
        if (cells.All(string.IsNullOrWhiteSpace)) return;
        if (rows.Count >= MaxRows) throw new SpreadsheetException("The file has more than 2000 patients. Split it into smaller files.");
        rows.Add(cells.ToArray());
    }

    // ── Writing ──

    /// <summary>A one-sheet Excel file where every cell is text (so 010… keeps its zero).</summary>
    public static byte[] Write(IReadOnlyList<string[]> rows, bool rightToLeft)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string path, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
            }

            const string package = "http://schemas.openxmlformats.org/package/2006";
            Part("[Content_Types].xml", $"<Types xmlns=\"{package}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Part("_rels/.rels", $"<Relationships xmlns=\"{package}/relationships\"><Relationship Id=\"rId1\" Type=\"{Rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Part("xl/workbook.xml", $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"Patients\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{package}/relationships\"><Relationship Id=\"rId1\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/></Relationships>");
            // Style 1 = text format, style 2 = bold text for the heading.
            Part("xl/styles.xml", $"<styleSheet xmlns=\"{Main}\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/><xf numFmtId=\"49\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\"/></cellXfs></styleSheet>");

            var columns = rows.Count == 0 ? 1 : rows.Max(r => r.Length);
            var data = new XElement(Main + "sheetData", rows.Select((row, r) => new XElement(Main + "row", new XAttribute("r", r + 1),
                row.Select((value, c) => new XElement(Main + "c", new XAttribute("r", $"{(char)('A' + c)}{r + 1}"), new XAttribute("s", r == 0 ? 2 : 1),
                    new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", value)))))));
            var sheet = new XElement(Main + "worksheet",
                new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("rightToLeft", rightToLeft ? 1 : 0), new XAttribute("workbookViewId", 0))),
                new XElement(Main + "cols", new XElement(Main + "col", new XAttribute("min", 1), new XAttribute("max", columns), new XAttribute("width", 20),
                    new XAttribute("style", 1), new XAttribute("customWidth", 1))),
                data);
            Part("xl/worksheets/sheet1.xml", sheet.ToString(SaveOptions.DisableFormatting));
        }
        return buffer.ToArray();
    }
}
