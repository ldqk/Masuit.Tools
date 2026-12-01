using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using ExcelEncryptor;
using Masuit.Tools.Excel;
using SkiaSharp;
using Masuit.Tools.Database;
using System.ComponentModel;
using System.Data;
using System.Reflection;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace Masuit.Tools.Excel.Test;

public class ExcelExtensionTests
{
    [Fact]
    public void ToDataTable_HeaderSelector_ExportsPropertyDescriptionToExcel()
    {
        var rows = new List<DescribedRow> { new() { Name = "Widget" } };
        var table = rows.ToDataTable("Report", headerSelector: p =>
            p.GetCustomAttribute<DescriptionAttribute>()?.Description);
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet(table);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        using var exported = new XLWorkbook(stream);

        Assert.Equal("Display name", exported.Worksheet("Report").Cell("A1").GetString());
        Assert.Equal("Widget", exported.Worksheet("Report").Cell("A2").GetString());
    }

    [Fact]
    public void ToExcel_DataTable_ExportsValuesAndColumnFormats()
    {
        var table = new DataTable();
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Amount", typeof(decimal));
        table.Rows.Add("Widget", 12.5m);

        using var stream = table.ToExcel(settings: new ColumnSettings().SetColumnFormat("B", "0.00"));
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet("Sheet1");

        Assert.Equal("Widget", worksheet.Cell("A2").GetString());
        Assert.Equal(12.5, worksheet.Cell("B2").GetDouble());
        Assert.Equal("0.00", worksheet.Cell("B2").Style.NumberFormat.Format);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ToExcel_UriValues_ExportsClickableLinks(bool dataTable, bool mergeCells)
    {
        var uri = new Uri("http://example.com");
        var relativeUri = new Uri("documents/report.xlsx", UriKind.Relative);
        const string urlText = "https://example.org/";
        var table = new DataTable();
        table.Columns.Add("Uri", typeof(Uri));
        table.Columns.Add("Text", typeof(string));
        table.Rows.Add(uri, urlText);
        table.Rows.Add(relativeUri, "plain text");
        table.Rows.Add(DBNull.Value, "");
        var rows = new[]
        {
            new LinkRow { Uri = uri, Text = urlText },
            new LinkRow { Uri = relativeUri, Text = "plain text" },
            new LinkRow()
        };

        using var stream = dataTable ? table.ToExcel(mergeCells: mergeCells) : rows.ToExcel(mergeCells: mergeCells);
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("Sheet1");

        Assert.Equal(uri.ToString(), sheet.Cell("A2").GetString());
        Assert.Equal(uri, sheet.Cell("A2").GetHyperlink().ExternalAddress);
        Assert.Equal(relativeUri.ToString(), sheet.Cell("A3").GetString());
        Assert.Equal(relativeUri, sheet.Cell("A3").GetHyperlink().ExternalAddress);
        Assert.Equal("", sheet.Cell("A4").GetString());
        Assert.False(sheet.Cell("A4").HasHyperlink);
        Assert.Equal(urlText, sheet.Cell("B2").GetString());
        Assert.False(sheet.Cell("B2").HasHyperlink);
    }

    [Fact]
    public void FillWorksheet_UriValue_ExportsClickableLinkAtOffset()
    {
        var uri = new Uri("https://example.com/path?query=value");
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Links");
        sheet.FillWorksheet(new[] { new LinkRow { Uri = uri } }, startRow: 3, startColumn: 2);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        using var exported = new XLWorkbook(stream);

        var cell = exported.Worksheet("Links").Cell("B4");
        Assert.Equal(uri.ToString(), cell.GetString());
        Assert.Equal(uri, cell.GetHyperlink().ExternalAddress);
    }

    [Fact]
    public void ToExcel_MergeCells_MergesAdjacentEqualNonEmptyValues()
    {
        var table = CreateMergeTable();

        using var stream = table.ToExcel(mergeCells: true);
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet("Sheet1");
        var mergedRanges = worksheet.MergedRanges
            .Select(range => range.RangeAddress.ToString())
            .OrderBy(address => address)
            .ToArray();

        Assert.Equal(new[] { "A2:B2", "A3:A4", "C3:C4" }, mergedRanges);
        Assert.Empty(worksheet.Tables);
    }

    [Fact]
    public void ToExcel_Default_DoesNotMergeAndKeepsTableStyle()
    {
        var table = CreateMergeTable();

        using var stream = table.ToExcel();
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet("Sheet1");

        Assert.Empty(worksheet.MergedRanges);
        Assert.Equal(XLTableTheme.TableStyleLight15, worksheet.Tables.Single().Theme);
    }

    [Fact]
    public void ToExcel_Collection_ExportsAttributesAndMultipleSheets()
    {
        var rows = new[]
        {
            new ReportRow { Name = "Widget", Amount = 12.5m, InternalCode = "hidden" }
        };
        var sheets = new Dictionary<string, IEnumerable<ReportRow>>
        {
            ["Report"] = rows
        };

        using var stream = sheets.ToExcel();
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet("Report");

        Assert.Equal("Name", worksheet.Cell("A1").GetString());
        Assert.Equal("Widget", worksheet.Cell("A2").GetString());
        Assert.Equal(12.5, worksheet.Cell("B2").GetDouble());
        Assert.Equal("#,##0.00", worksheet.Cell("B2").Style.NumberFormat.Format);
        Assert.Equal(2, worksheet.Tables.Single().Fields.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToExcel_Collection_UsesHeaderSelector(bool multipleSheets)
    {
        var rows = new[] { new ReportRow { Name = "Widget", Amount = 12.5m, InternalCode = "hidden" } };
        var selectedProperties = new List<string>();
        string? SelectHeader(PropertyInfo property)
        {
            selectedProperties.Add(property.Name);
            return property.GetCustomAttribute<DescriptionAttribute>()?.Description;
        }

        using var stream = multipleSheets
            ? new Dictionary<string, IEnumerable<ReportRow>> { ["First"] = rows, ["Second"] = rows }
                .ToExcel(null, null, false, SelectHeader)
            : rows.ToExcel(null, null, false, SelectHeader);
        using var workbook = new XLWorkbook(stream);

        foreach (var worksheet in workbook.Worksheets)
        {
            Assert.Equal("Display name", worksheet.Cell("A1").GetString());
            Assert.Equal("Amount", worksheet.Cell("B1").GetString());
            Assert.Equal("Widget", worksheet.Cell("A2").GetString());
            Assert.Equal(12.5, worksheet.Cell("B2").GetDouble());
            Assert.Equal("#,##0.00", worksheet.Cell("B2").Style.NumberFormat.Format);
            Assert.Equal(2, worksheet.Tables.Single().Fields.Count());
        }
        Assert.DoesNotContain(nameof(ReportRow.InternalCode), selectedProperties);
        Assert.Equal(multipleSheets ? 4 : 2, selectedProperties.Count);
    }

    [Fact]
    public void CollectionWorksheetMethods_UseHeaderSelector()
    {
        var rows = new[] { new DescribedRow { Name = "Widget" } };
        string? SelectHeader(PropertyInfo property) => property.GetCustomAttribute<DescriptionAttribute>()?.Description;
        using var workbook = new XLWorkbook();
        workbook.CreateWorksheet(new KeyValuePair<string, IEnumerable<DescribedRow>>("Created", rows), null, true, SelectHeader);
        var sheet = workbook.AddWorksheet("Filled");
        sheet.FillWorksheet(rows, null, 3, 2, SelectHeader);

        Assert.Equal("Display name", workbook.Worksheet("Created").Cell("A1").GetString());
        Assert.Equal("Widget", workbook.Worksheet("Created").Cell("A2").GetString());
        Assert.Empty(workbook.Worksheet("Created").Tables);
        Assert.Equal("Display name", sheet.Cell("B3").GetString());
        Assert.Equal("Widget", sheet.Cell("B4").GetString());
    }

    [Fact]
    public void CollectionOverloads_WithoutHeaderSelector_KeepPropertyNames()
    {
        var rows = new[] { new DescribedRow { Name = "Widget" } };
        using var stream = rows.ToExcel();
        using var exported = new XLWorkbook(stream);
        Assert.Equal("Name", exported.Worksheet("Sheet1").Cell("A1").GetString());

        using var workbook = new XLWorkbook();
        workbook.CreateWorksheet(new KeyValuePair<string, IEnumerable<DescribedRow>>("Created", rows));
        var sheet = workbook.AddWorksheet("Filled");
        sheet.FillWorksheet(rows);
        Assert.Equal("Name", workbook.Worksheet("Created").Cell("A1").GetString());
        Assert.Equal("Name", sheet.Cell("A1").GetString());
    }

    [Fact]
    public void ToExcel_ImageDictionary_PreservesPictureHyperlink()
    {
        const string url = "https://example.com/image";
        var table = new DataTable();
        table.Columns.Add("Image", typeof(IDictionary<string, Stream>));
        table.Rows.Add(new Dictionary<string, Stream>
        {
            [url] = new MemoryStream(CreatePng())
        });

        using var stream = table.ToExcel();
        using var document = SpreadsheetDocument.Open(stream, false);
        var worksheetPart = document.WorkbookPart!.WorksheetParts.Single();
        var drawingPart = worksheetPart.DrawingsPart!;
        var picture = drawingPart.WorksheetDrawing!.Descendants<Xdr.Picture>().Single();
        var hyperlink = Assert.Single(drawingPart.HyperlinkRelationships);
        var pictureHyperlinkId = picture.NonVisualPictureProperties!
            .NonVisualDrawingProperties!
            .HyperlinkOnClick!
            .Id!
            .Value;

        Assert.Equal(new Uri(url), hyperlink.Uri);
        Assert.Equal(hyperlink.Id, pictureHyperlinkId);
    }

    [Fact]
    public void ToExcel_WithPassword_ProducesDecryptableWorkbook()
    {
        var table = new DataTable();
        table.Columns.Add("Name", typeof(string));
        table.Rows.Add("Widget");
        const string password = "test-password";
        var encryptedPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

        try
        {
            using (var stream = table.ToExcel(password: password))
            {
                File.WriteAllBytes(encryptedPath, stream.ToArray());
            }

            var decryptedBytes = Encrypt.Decrypt(encryptedPath, password);
            using var decryptedStream = new MemoryStream(decryptedBytes);
            using var workbook = new XLWorkbook(decryptedStream);

            Assert.Equal("Widget", workbook.Worksheet("Sheet1").Cell("A2").GetString());
        }
        finally
        {
            File.Delete(encryptedPath);
        }
    }

    private static DataTable CreateMergeTable()
    {
        var table = new DataTable();
        table.Columns.Add("A", typeof(string));
        table.Columns.Add("B", typeof(string));
        table.Columns.Add("C", typeof(string));
        table.Rows.Add("same", "same", "");
        table.Rows.Add("group", "x", "z");
        table.Rows.Add("group", "y", "z");
        return table;
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private sealed class ReportRow
    {
        [Description("Display name")]
        public string Name { get; set; } = string.Empty;

        [ColumnFormat("#,##0.00")]
        public decimal Amount { get; set; }

        [ExportIgnore]
        public string InternalCode { get; set; } = string.Empty;
    }

    private sealed class DescribedRow
    {
        [Description("Display name")]
        public string Name { get; set; } = string.Empty;
    }

    private sealed class LinkRow
    {
        public Uri? Uri { get; set; }

        public string Text { get; set; } = string.Empty;
    }
}
