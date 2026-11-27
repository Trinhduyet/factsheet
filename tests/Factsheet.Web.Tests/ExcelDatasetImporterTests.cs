using System.IO.Compression;
using System.Text.Json;
using Factsheet.Web.Factsheets;
using Xunit;

namespace Factsheet.Web.Tests;

[Trait("Category", "Mock")]
public sealed class ExcelDatasetImporterTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeRelations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Header = """<row r="1"><c r="A1" t="inlineStr"><is><t>period</t></is></c><c r="B1" t="inlineStr"><is><t>revenue</t></is></c><c r="C1" t="inlineStr"><is><t>eps</t></is></c><c r="D1" t="inlineStr"><is><t>audited</t></is></c></row>""";
    private const string FixtureRow = """<row r="3"><c r="A3" t="s"><v>0</v></c><c r="B3"><v>12.25</v></c><c r="D3" t="b"><v>1</v></c></row>""";

    [Fact]
    public async Task Workbook_converts_shared_strings_and_sparse_cells_to_json_without_losing_types()
    {
        using var workbook = Workbook(Header + FixtureRow);
        var imported = await ExcelDatasetImporter.ImportAsync(workbook, "Demo Annual", 5_000_000, CancellationToken.None);

        Assert.Equal("Demo Annual", imported.Worksheet);
        Assert.Equal(1, imported.RowCount);
        using var json = JsonDocument.Parse(imported.Json);
        var record = json.RootElement.GetProperty("rows")[0];
        Assert.Equal("DEMO FY2025", record.GetProperty("period").GetString());
        Assert.Equal(12.25m, record.GetProperty("revenue").GetDecimal());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("eps").ValueKind);
        Assert.True(record.GetProperty("audited").GetBoolean());
    }

    [Theory]
    [InlineData("""<row r="3"><c r="A3"><f>1+1</f><v>2</v></c></row>""", "formulas")]
    [InlineData("""<row r="3"><c r="A3" t="e"><v>#REF!</v></c></row>""", "Excel error")]
    [InlineData("""<row r="3"><c r="E3"><v>2</v></c></row>""", "no header")]
    [InlineData("""<row r="3"><c r="A3" t="s"><v>12</v></c></row>""", "invalid cell value")]
    [InlineData("""<row r="3"><c r="A3"><v>1E-50</v></c></row>""", "decimal range")]
    [InlineData("""<row r="3"><c r="A3"><v>2</v></c><c r="A3"><v>1</v></c></row>""", "duplicate cell")]
    public async Task Invalid_cells_are_rejected_even_with_a_cached_value(string row, string message)
    {
        using var workbook = Workbook(Header + row);
        var error = await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(workbook, null, 5_000_000, CancellationToken.None));
        Assert.Contains(message, error.Message);
    }

    [Theory]
    [InlineData("../other/sheet.xml")]
    [InlineData("https://workbook.example/external.xml")]
    public async Task Unsafe_worksheet_relationships_are_rejected(string path)
    {
        using var workbook = Workbook(Header + FixtureRow, sheetTarget: path);
        var error = await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(workbook, null, 5_000_000, CancellationToken.None));
        Assert.Contains("invalid worksheet path", error.Message);
    }

    [Theory]
    [InlineData("../unsafe.xml", "package path")]
    [InlineData("xl/vbaProject.bin", "macros")]
    [InlineData("xl/externalLinks/externalLink1.xml", "external")]
    public async Task Unsafe_packaged_parts_are_rejected(string path, string message)
    {
        using var workbook = Workbook(Header + FixtureRow, extraPart: path);
        var error = await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(workbook, null, 5_000_000, CancellationToken.None));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task Malformed_archive_and_xml_entity_declaration_are_rejected()
    {
        using var renamedText = new MemoryStream("plain file"u8.ToArray());
        await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(renamedText, null, 5_000_000, CancellationToken.None));

        using var xmlEntity = Workbook(Header + FixtureRow, worksheetPrefix: "<!DOCTYPE worksheet [<!ENTITY demo 'invalid'>]>");
        await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(xmlEntity, null, 5_000_000, CancellationToken.None));
    }

    [Fact]
    public async Task Missing_worksheet_and_oversized_conversion_are_rejected()
    {
        using var workbook = Workbook(Header + FixtureRow);
        var missing = await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(workbook, "Missing", 5_000_000, CancellationToken.None));
        Assert.Contains("not be found", missing.Message);

        workbook.Position = 0;
        var tooLarge = await Assert.ThrowsAsync<FactsheetDataException>(() =>
            ExcelDatasetImporter.ImportAsync(workbook, null, 30, CancellationToken.None));
        Assert.Contains("size limit", tooLarge.Message);
    }

    private static MemoryStream Workbook(string rows, string sheetTarget = "/xl/worksheets/sheet1.xml",
        string? extraPart = null, string worksheetPrefix = "")
    {
        var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                    <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                </Types>
                """);
            Write("xl/workbook.xml",
                $"""<workbook xmlns="{Spreadsheet}" xmlns:r="{OfficeRelations}"><sheets><sheet name="Demo Annual" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Write("xl/_rels/workbook.xml.rels",
                $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{OfficeRelations}/worksheet" Target="{sheetTarget}"/></Relationships>""");
            Write("xl/sharedStrings.xml", $"""<sst xmlns="{Spreadsheet}"><si><r><t xml:space="preserve">DEMO </t></r><r><t>FY2025</t></r></si></sst>""");
            Write("xl/worksheets/sheet1.xml", $"""{worksheetPrefix}<worksheet xmlns="{Spreadsheet}"><sheetData>{rows}</sheetData></worksheet>""");
            if (extraPart is not null) Write(extraPart, "fixture");

            void Write(string path, string content)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(content);
            }
        }

        bytes.Position = 0;
        return bytes;
    }
}
