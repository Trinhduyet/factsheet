using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Factsheet.Web.Factsheets;

internal static class ExcelDatasetImporter
{
    public const int MaximumUploadBytes = 5_000_000;
    private const int MaximumPartBytes = 8_000_000;
    private const int MaximumUncompressedBytes = 24_000_000;
    private const int MaximumArchiveEntries = 256;
    private const int MaximumRows = 10_000;
    private const int MaximumColumns = 64;
    private const int MaximumTextLength = 8_192;
    private const string StandardWorkbookType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string OfficeRelation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly Regex HeaderPattern = new(@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex WorksheetPartPattern = new(@"\Aworksheets/[A-Za-z0-9_-][A-Za-z0-9._-]*\.xml\z", RegexOptions.CultureInvariant);
    private static readonly Regex CellReferencePattern = new(@"\A([A-Z]{1,3})([1-9][0-9]{0,6})\z", RegexOptions.CultureInvariant);

    public static async Task<ImportedDataset> ImportAsync(Stream stream, string? worksheet, int maximumJsonBytes, CancellationToken ct)
    {
        if (stream.Length is < 22 or > MaximumUploadBytes)
            throw Invalid("The uploaded file is not a valid Excel workbook of up to 5 MB.");

        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            ValidateArchive(archive);
            var contentTypes = await ReadXmlAsync(archive, "[Content_Types].xml", ContentTypes + "Types", ct);
            if (!contentTypes.Elements(ContentTypes + "Override").Any(part =>
                (string?)part.Attribute("PartName") == "/xl/workbook.xml" && (string?)part.Attribute("ContentType") == StandardWorkbookType))
                throw Invalid("Use a standard macro-free Excel workbook (.xlsx).");

            var workbook = await ReadXmlAsync(archive, "xl/workbook.xml", Spreadsheet + "workbook", ct);
            var sheets = workbook.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet");
            var sheet = string.IsNullOrWhiteSpace(worksheet)
                ? sheets?.FirstOrDefault()
                : sheets?.FirstOrDefault(candidate => (string?)candidate.Attribute("name") == worksheet);
            var name = (string?)sheet?.Attribute("name");
            var id = (string?)sheet?.Attribute(XName.Get("id", OfficeRelation));
            if (string.IsNullOrWhiteSpace(name) || name.Length > 31 || string.IsNullOrWhiteSpace(id))
                throw Invalid("The requested worksheet could not be found.");

            var relations = await ReadXmlAsync(archive, "xl/_rels/workbook.xml.rels", Relationships + "Relationships", ct);
            var relationship = GetSheetRelationship(relations, id);
            var target = (string?)relationship.Attribute("Target") ?? string.Empty;
            if (target.StartsWith("/xl/", StringComparison.Ordinal)) target = target[4..];
            if (!WorksheetPartPattern.IsMatch(target))
                throw Invalid("The workbook references an invalid worksheet path.");

            var strings = await ReadSharedStringsAsync(archive, ct);
            var sheetDocument = await ReadXmlAsync(archive, $"xl/{target}", Spreadsheet + "worksheet", ct);
            if (sheetDocument.Element(Spreadsheet + "mergeCells") is not null)
                throw Invalid("Unmerge worksheet cells before importing the data table.");
            var sheetData = sheetDocument.Element(Spreadsheet + "sheetData")
                ?? throw Invalid("The worksheet has no cell grid.");
            return ConvertRows(sheetData, name, strings, maximumJsonBytes, ct);
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
        {
            throw new FactsheetDataException("The uploaded file is not a valid Excel workbook.", exception);
        }
    }

    private static void ValidateArchive(ZipArchive archive)
    {
        if (archive.Entries.Count is 0 or > MaximumArchiveEntries)
            throw Invalid("The workbook has too many parts.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName;
            if (path.Length > 250 || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl)
                || path.TrimEnd('/').Split('/').Any(segment => segment is "" or "." or "..") || !names.Add(path))
                throw Invalid("The workbook contains an invalid or duplicate package path.");

            if (path.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("xl/macrosheets/", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                throw Invalid("Workbooks containing macros or external workbook links are unsupported.");
            if (entry.Length > MaximumPartBytes || (totalBytes += entry.Length) > MaximumUncompressedBytes)
                throw Invalid("The workbook exceeds the unpacked size limit.");
        }
    }

    private static XElement GetSheetRelationship(XElement relations, string id)
    {
        var items = relations.Elements(Relationships + "Relationship").ToArray();
        if (items.Any(item => string.Equals((string?)item.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)))
            throw Invalid("Workbooks containing external workbook links are unsupported.");

        var matches = items.Where(item => (string?)item.Attribute("Id") == id).ToArray();
        if (matches.Length != 1 || (string?)matches[0].Attribute("Type") != $"{OfficeRelation}/worksheet")
            throw Invalid("Select a worksheet containing cells.");
        return matches[0];
    }

    private static async Task<XElement> ReadXmlAsync(ZipArchive archive, string path, XName tag, CancellationToken ct)
    {
        var entry = archive.GetEntry(path) ?? throw Invalid("The workbook is missing a required package part.");
        using var part = entry.Open();
        using var reader = XmlReader.Create(part, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumPartBytes
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, ct);
        return document.Root is { } root && root.Name == tag ? root : throw Invalid("The workbook contains an unexpected XML part.");
    }

    private static async Task<string[]> ReadSharedStringsAsync(ZipArchive archive, CancellationToken ct)
    {
        const string path = "xl/sharedStrings.xml";
        if (archive.GetEntry(path) is null) return [];
        var root = await ReadXmlAsync(archive, path, Spreadsheet + "sst", ct);
        return root.Elements(Spreadsheet + "si").Select(ReadText).ToArray();
    }

    private static string ReadText(XElement? element) => element is null ? string.Empty : string.Concat(
        element.Elements(Spreadsheet + "t").Select(text => text.Value)
            .Concat(element.Elements(Spreadsheet + "r").Select(run => run.Element(Spreadsheet + "t")?.Value)));

    private static ImportedDataset ConvertRows(XElement sheetData, string sheetName, string[] strings, int maximumJsonBytes, CancellationToken ct)
    {
        using var output = new MemoryStream();
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteStartArray("rows");
        Dictionary<int, string>? headers = null;
        var inputRows = 0;
        var count = 0;
        var previousRow = 0;

        foreach (var row in sheetData.Elements(Spreadsheet + "row"))
        {
            ct.ThrowIfCancellationRequested();
            if (++inputRows > MaximumRows + 1)
                throw Invalid($"Import at most {MaximumRows:N0} rows plus one header.");
            var index = ReadRowIndex(row, previousRow);
            previousRow = index;
            var cells = ReadCells(row, index, strings);
            if (cells.Count == 0) continue;

            if (headers is null)
            {
                headers = ReadHeaders(cells);
                continue;
            }

            if (cells.Keys.Any(column => !headers.ContainsKey(column)))
                throw Invalid($"Row {index} has a value in a column with no header.");

            writer.WriteStartObject();
            foreach (var (column, header) in headers)
            {
                writer.WritePropertyName(header);
                JsonSerializer.Serialize(writer, cells.GetValueOrDefault(column));
            }
            writer.WriteEndObject();
            if (writer.BytesCommitted + writer.BytesPending > maximumJsonBytes)
                throw Invalid("The converted JSON exceeds the dataset size limit.");
            count++;
        }

        if (headers is null || count == 0) throw Invalid("Add a header row and at least one data row to the worksheet.");
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        if (output.Length > maximumJsonBytes) throw Invalid("The converted JSON exceeds the dataset size limit.");
        return new ImportedDataset(Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length)), sheetName, count);
    }

    private static int ReadRowIndex(XElement row, int previousRow)
    {
        var supplied = (string?)row.Attribute("r");
        var index = previousRow + 1;
        if (supplied is not null && (!int.TryParse(supplied, NumberStyles.None, CultureInfo.InvariantCulture, out index)
            || index <= previousRow || index > 1_048_576))
            throw Invalid("The worksheet contains an invalid row reference.");
        return index;
    }

    private static Dictionary<int, object?> ReadCells(XElement row, int rowIndex, string[] strings)
    {
        var result = new Dictionary<int, object?>();
        var columns = new HashSet<int>();
        var previousColumn = 0;
        foreach (var cell in row.Elements(Spreadsheet + "c"))
        {
            var address = (string?)cell.Attribute("r");
            var column = address is null ? previousColumn + 1 : ReadColumn(address, rowIndex);
            previousColumn = column;
            if (!columns.Add(column))
                throw Invalid($"Row {rowIndex} contains duplicate cell addresses.");

            var value = ReadValue(cell, strings, rowIndex);
            if (value is null) continue;
            if (column > MaximumColumns)
                throw Invalid($"Import at most {MaximumColumns} columns (A through BL).");
            result.Add(column, value);
        }
        return result;
    }

    private static int ReadColumn(string address, int rowIndex)
    {
        var match = CellReferencePattern.Match(address);
        if (!match.Success || !int.TryParse(match.Groups[2].ValueSpan, out var index) || index != rowIndex)
            throw Invalid($"Row {rowIndex} contains an invalid cell address.");
        var column = 0;
        foreach (var letter in match.Groups[1].ValueSpan) column = column * 26 + letter - 'A' + 1;
        if (column > 16_384) throw Invalid($"Row {rowIndex} contains an invalid cell address.");
        return column;
    }

    private static object? ReadValue(XElement cell, string[] strings, int rowIndex)
    {
        if (cell.Element(Spreadsheet + "f") is not null)
            throw Invalid($"Row {rowIndex} contains formulas. Paste values into the worksheet before importing.");
        var type = (string?)cell.Attribute("t") ?? "n";
        var value = cell.Element(Spreadsheet + "v")?.Value;
        if (type == "e") throw Invalid($"Row {rowIndex} contains an Excel error value.");
        if (type == "inlineStr") return ValidateText(ReadText(cell.Element(Spreadsheet + "is")), rowIndex);
        if (string.IsNullOrEmpty(value)) return null;

        return type switch
        {
            "s" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < strings.Length =>
                ValidateText(strings[index], rowIndex),
            "b" when value is "0" or "1" => value == "1",
            "n" => ParseNumber(value, rowIndex),
            "str" or "d" => ValidateText(value, rowIndex),
            _ => throw Invalid($"Row {rowIndex} contains an unsupported or invalid cell value.")
        };
    }

    private static decimal ParseNumber(string value, int rowIndex)
    {
        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            if (number != 0) return number;

            // Decimal parsing can round nonzero exponents to zero. Accept only a genuine zero.
            var exponent = value.IndexOfAny(['e', 'E']);
            var mantissa = exponent < 0 ? value.AsSpan() : value.AsSpan(0, exponent);
            if (!mantissa.ContainsAnyInRange('1', '9')) return 0;
        }
        throw Invalid($"Row {rowIndex} contains a value outside the supported decimal range.");
    }

    private static string? ValidateText(string value, int rowIndex)
    {
        if (value.Length > MaximumTextLength) throw Invalid($"Row {rowIndex} contains text over {MaximumTextLength} characters.");
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static Dictionary<int, string> ReadHeaders(Dictionary<int, object?> cells)
    {
        var result = new Dictionary<int, string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, cell) in cells.OrderBy(pair => pair.Key))
        {
            if (cell is not string text || !HeaderPattern.IsMatch(text.Trim()) || !keys.Add(text.Trim()))
                throw Invalid("The first nonempty row must contain unique field names such as period, revenue, and eps.");
            result.Add(column, text.Trim());
        }
        return result;
    }

    private static FactsheetDataException Invalid(string message) => new(message);
}

internal sealed record ImportedDataset(string Json, string Worksheet, int RowCount);
