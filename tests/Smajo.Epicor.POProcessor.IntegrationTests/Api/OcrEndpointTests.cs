using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// End-to-end Phase 3 behaviour of <c>POST /api/documents/extract-text</c> with the real PdfPig, PDFium and Tesseract
/// components: digital, scanned, mixed and multi-page documents, duplicates, partial results and coordinates.
/// Skipped with an explicit reason when no local language data is configured (<c>POPROCESSOR_TEST_TESSDATA</c>).
/// </summary>
public sealed class OcrEndpointTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-text";

    private readonly ApiFactory _factory;

    public OcrEndpointTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DigitalPdf_UsesPdfTextOnly()
    {
        OcrTestEnvironment.RequireTessData();

        using var json = await PostAsync(_factory, TestPdfFactory.SamplePurchaseOrder());
        var root = json.RootElement;
        var page = Page(root, 1);

        Assert.Equal("PdfText", root.GetProperty("extractionMethod").GetString());
        Assert.Equal(["PdfText"], Strings(root.GetProperty("extractionMethods")));
        Assert.Equal("NotRequired", page.GetProperty("ocr").GetProperty("status").GetString());
        Assert.Equal(0, root.GetProperty("ocr").GetProperty("pagesCompleted").GetInt32());
        Assert.False(root.GetProperty("ocr").GetProperty("isPartial").GetBoolean());
        Assert.All(Words(page), word =>
        {
            Assert.Equal("PdfText", word.GetProperty("extractionMethod").GetString());
            Assert.Equal(JsonValueKind.Null, word.GetProperty("pixelBounds").ValueKind);
            Assert.Equal(JsonValueKind.Null, word.GetProperty("confidence").ValueKind);
        });
    }

    [Fact]
    public async Task ScannedPdf_ReturnsOcrWordsWithBoxesAndConfidence()
    {
        OcrTestEnvironment.RequireTessData();

        using var json = await PostAsync(_factory, await SyntheticDocuments.ScannedPurchaseOrderAsync());
        var root = json.RootElement;
        var page = Page(root, 1);
        var ocr = page.GetProperty("ocr");

        Assert.Equal("ImageBased", page.GetProperty("classification").GetProperty("contentType").GetString());
        Assert.Equal("OCR", page.GetProperty("extractionMethod").GetString());
        Assert.Equal("OCR", root.GetProperty("extractionMethod").GetString());
        Assert.True(root.GetProperty("hasExtractableText").GetBoolean());
        Assert.Equal("Completed", ocr.GetProperty("status").GetString());
        Assert.Equal("eng", ocr.GetProperty("languages").GetString());
        Assert.Equal(2479, ocr.GetProperty("raster").GetProperty("pixelWidth").GetInt32());
        Assert.Equal(3508, ocr.GetProperty("raster").GetProperty("pixelHeight").GetInt32());
        Assert.Equal("Gray8", ocr.GetProperty("raster").GetProperty("format").GetString());
        Assert.Contains(SyntheticDocuments.PoNumber, page.GetProperty("text").GetString());
        Assert.Contains(SyntheticDocuments.Total, page.GetProperty("text").GetString());

        var words = Words(page);
        Assert.All(words, word =>
        {
            Assert.Equal("OCR", word.GetProperty("extractionMethod").GetString());
            Assert.InRange(word.GetProperty("confidence").GetDouble(), 0, 1);
            Assert.True(word.GetProperty("pixelBounds").GetProperty("width").GetInt32() > 0);
            Assert.NotEqual(JsonValueKind.Null, word.GetProperty("normalized").ValueKind);
        });
        Assert.Equal(words.Count, ocr.GetProperty("addedWordCount").GetInt32());
    }

    [Fact]
    public async Task MixedPage_PreservesPdfTextAndAddsOnlyNewOcrWords()
    {
        OcrTestEnvironment.RequireTessData();

        using var json = await PostAsync(_factory, await SyntheticDocuments.MixedPurchaseOrderAsync());
        var page = Page(json.RootElement, 1);
        var words = Words(page);
        var ocr = page.GetProperty("ocr");

        Assert.Equal("MixedContent", page.GetProperty("classification").GetProperty("contentType").GetString());
        Assert.Equal("Completed", ocr.GetProperty("status").GetString());
        Assert.Equal(["PdfText", "OCR"], Strings(page.GetProperty("extractionMethods")));

        // Digital words are kept as PDF text and are not repeated by OCR.
        Assert.Equal("PdfText", Assert.Single(words, word => Text(word) == SyntheticDocuments.PoNumber).GetProperty("extractionMethod").GetString());
        Assert.Single(words, word => Text(word) == "Warehouse");
        Assert.Single(words, word => Text(word) == "7788"); // digital text drawn over the scanned area
        Assert.True(ocr.GetProperty("duplicateWordCount").GetInt32() > 0);

        // New content from the scanned area comes from OCR.
        Assert.Equal("OCR", Assert.Single(words, word => Text(word) == "4,560.00").GetProperty("extractionMethod").GetString());
        Assert.Contains(words, word => Text(word) == "2002" && word.GetProperty("extractionMethod").GetString() == "OCR");
    }

    [Fact]
    public async Task RepeatedValuesInDifferentRows_AreAllPreserved()
    {
        OcrTestEnvironment.RequireTessData();

        using var json = await PostAsync(_factory, await SyntheticDocuments.MixedPurchaseOrderAsync());
        var hundreds = Words(Page(json.RootElement, 1)).Where(word => Text(word) == "100").ToList();

        Assert.Equal(2, hundreds.Count);
        Assert.NotEqual(Top(hundreds[0]), Top(hundreds[1]));
    }

    [Fact]
    public async Task InvisibleTextLayerOverScan_IsNotDuplicatedByOcr()
    {
        OcrTestEnvironment.RequireTessData();

        using var json = await PostAsync(_factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(withInvisibleTextLayer: true));
        var page = Page(json.RootElement, 1);
        var words = Words(page);

        var poNumber = Assert.Single(words, word => Text(word) == SyntheticDocuments.PoNumber);
        Assert.Equal("PdfText", poNumber.GetProperty("extractionMethod").GetString());
        Assert.False(poNumber.GetProperty("isVisible").GetBoolean());
        Assert.True(page.GetProperty("ocr").GetProperty("duplicateWordCount").GetInt32() >= 1);
        Assert.Contains(words, word => Text(word) == SyntheticDocuments.Total && word.GetProperty("extractionMethod").GetString() == "OCR");
    }

    [Fact]
    public async Task VisibleTextOverScannedBackground_IsNotDuplicated()
    {
        OcrTestEnvironment.RequireTessData();

        // A full-page scan with visible digital text printed exactly over the scanned PO number line.
        var raster = await SyntheticRaster.RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), 1, 200);
        var builder = new RawPdfBuilder();
        builder.AddPage().FullPageScan(raster).DisplayText($"PO Number: {SyntheticDocuments.PoNumber}", 60, 120, 12);

        using var json = await PostAsync(_factory, builder.Build());
        var page = Page(json.RootElement, 1);
        var words = Words(page);

        var poNumber = Assert.Single(words, word => Text(word) == SyntheticDocuments.PoNumber);
        Assert.Equal("PdfText", poNumber.GetProperty("extractionMethod").GetString());
        Assert.True(poNumber.GetProperty("isVisible").GetBoolean());
        Assert.Single(words, word => Text(word) == "Number:");
        Assert.True(page.GetProperty("ocr").GetProperty("duplicateWordCount").GetInt32() >= 2);
        Assert.Contains(words, word => Text(word) == SyntheticDocuments.Total && word.GetProperty("extractionMethod").GetString() == "OCR");
    }

    [Fact]
    public async Task BlankScannedPage_IsCompletedWithNoWords_NotFailed()
    {
        OcrTestEnvironment.RequireTessData();

        var blank = new GrayRaster(400, 560, Enumerable.Repeat((byte)250, 400 * 560).ToArray());
        var builder = new RawPdfBuilder();
        builder.AddPage().FullPageScan(blank);

        using var json = await PostAsync(_factory, builder.Build());
        var root = json.RootElement;
        var ocr = Page(root, 1).GetProperty("ocr");

        Assert.Equal("Completed", ocr.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, ocr.GetProperty("errorCode").ValueKind);
        Assert.Equal(0, ocr.GetProperty("recognizedWordCount").GetInt32());
        Assert.Empty(Words(Page(root, 1)));
        Assert.False(root.GetProperty("hasExtractableText").GetBoolean());
        Assert.False(root.GetProperty("ocr").GetProperty("isPartial").GetBoolean());
    }

    [Fact]
    public async Task MultiPageDocument_ProcessesEachPageByItsClassification()
    {
        OcrTestEnvironment.RequireTessData();

        var builder = new RawPdfBuilder();
        SyntheticDocuments.PurchaseOrder(builder.AddPage());
        var raster = await SyntheticRaster.RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), 1, 150);
        builder.AddPage().FullPageScan(raster);
        builder.AddPage().FullPageScan(raster);

        using var json = await PostAsync(_factory, builder.Build());
        var root = json.RootElement;

        Assert.Equal(
            ["NotRequired", "Completed", "Completed"],
            root.GetProperty("pages").EnumerateArray().Select(page => page.GetProperty("ocr").GetProperty("status").GetString()));
        Assert.Equal(["PdfText", "OCR", "OCR"], root.GetProperty("pages").EnumerateArray().Select(page => page.GetProperty("extractionMethod").GetString()));
        Assert.Equal("PdfText", root.GetProperty("extractionMethod").GetString());
        Assert.Equal(["PdfText", "OCR"], Strings(root.GetProperty("extractionMethods")));
        Assert.Equal(2, root.GetProperty("ocr").GetProperty("pagesCompleted").GetInt32());
        Assert.All([2, 3], number => Assert.Contains(SyntheticDocuments.PoNumber, Page(root, number).GetProperty("text").GetString()));
    }

    [Fact]
    public async Task OcrFailureOnOnePage_IsReturnedAsAPartialResult()
    {
        OcrTestEnvironment.RequireTessData();

        // A pixel budget for exactly one A4 page at 300 DPI: the second scanned page fails, the first is kept.
        await using var factory = new ApiFactory();
        factory.Settings["PdfRendering:MaxPixelsPerPage"] = "9000000";
        factory.Settings["PdfRendering:MaxPixelsPerDocument"] = "9000000";

        using var json = await PostAsync(factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 2, dpi: 150));
        var root = json.RootElement;

        Assert.True(root.GetProperty("ocr").GetProperty("isPartial").GetBoolean());
        Assert.Equal(1, root.GetProperty("ocr").GetProperty("pagesFailed").GetInt32());
        Assert.Equal("Completed", Page(root, 1).GetProperty("ocr").GetProperty("status").GetString());
        Assert.Contains(SyntheticDocuments.PoNumber, Page(root, 1).GetProperty("text").GetString());

        var failed = Page(root, 2).GetProperty("ocr");
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Equal("DocumentPixelLimitExceeded", failed.GetProperty("errorCode").GetString());
        Assert.Empty(Words(Page(root, 2)));
    }

    [Fact]
    public async Task RotatedScannedPage_ReturnsWordsInTheSameNormalisedPositionsAsPdfText()
    {
        OcrTestEnvironment.RequireTessData();

        using var digital = await PostAsync(_factory, SyntheticDocuments.PurchaseOrderPdf(rotation: 90));
        using var scanned = await PostAsync(_factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(rotation: 90));

        var expected = Assert.Single(Words(Page(digital.RootElement, 1)), word => Text(word) == SyntheticDocuments.PoNumber).GetProperty("normalized");
        var scannedPage = Page(scanned.RootElement, 1);
        var actual = Assert.Single(Words(scannedPage), word => Text(word) == SyntheticDocuments.PoNumber).GetProperty("normalized");

        Assert.Equal(90, scannedPage.GetProperty("rotation").GetInt32());
        Assert.Equal("OCR", scannedPage.GetProperty("extractionMethod").GetString());
        Assert.InRange(Centre(actual, "x", "width") - Centre(expected, "x", "width"), -0.01, 0.01);
        Assert.InRange(Centre(actual, "y", "height") - Centre(expected, "y", "height"), -0.01, 0.01);
    }

    [Fact]
    public async Task MissingLanguageData_PreventsStartup()
    {
        OcrTestEnvironment.RequireTessData();

        await using var factory = new ApiFactory();
        factory.Settings["Tesseract:Languages"] = "eng+zzz";

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("zzz.traineddata", exception.ToString());
    }

    private static JsonElement Page(JsonElement root, int number) => root.GetProperty("pages")[number - 1];

    private static List<JsonElement> Words(JsonElement page) => page.GetProperty("words").EnumerateArray().ToList();

    private static string? Text(JsonElement word) => word.GetProperty("text").GetString();

    private static double Top(JsonElement word) => word.GetProperty("normalized").GetProperty("y").GetDouble();

    private static double Centre(JsonElement box, string position, string size) =>
        box.GetProperty(position).GetDouble() + (box.GetProperty(size).GetDouble() / 2);

    private static string?[] Strings(JsonElement array) => array.EnumerateArray().Select(value => value.GetString()).ToArray();

    private static async Task<JsonDocument> PostAsync(ApiFactory factory, byte[] pdf)
    {
        using var client = factory.CreateClient();
        var file = new ByteArrayContent(pdf);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "synthetic.pdf" } };

        using var response = await client.PostAsync(Endpoint, form, CancellationToken);
        var body = await response.Content.ReadAsStringAsync(CancellationToken);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Status {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body);
    }
}
