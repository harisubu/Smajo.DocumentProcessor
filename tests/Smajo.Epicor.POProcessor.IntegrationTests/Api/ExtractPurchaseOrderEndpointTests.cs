using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// End-to-end tests of <c>POST /api/documents/extract-purchase-order</c> on a real Epicor purchase order
/// (<c>Fixtures/PurchaseOrder_380215_Sanitized.pdf</c>, a sanitized layout replica of a digitally generated, single-page,
/// text-based PDF: every word at its original position, synthetic values, see <c>tools/FixtureSanitizer</c>), plus the upload
/// validation and error conventions it shares with <c>extract-text</c>.
/// </summary>
/// <remarks>
/// The expected values were read from the PDF itself: PO Number 200417, Order Date 14.05.2026, a "Vendor:" box with a
/// company name ending in the legal form "Sp. z o.o." and a two-line address in Poland, a "Ship To:" box with a
/// three-line address (company, street, town) in Poland, Line(s) Subtotal 473,55, Misc. Charge Subtotal 0,00,
/// Tax Subtotal 0,00, Total 473,55 zł, and "Buyer:" followed by a person's name (the purchasing agent). The buying
/// organisation is the unlabelled letterhead, read by the Epicor POForm layout profile (Track C). Party names, addresses and contact details of the real
/// document are deliberately not asserted (fixture privacy); the assertions check structure and provenance instead.
/// </remarks>
public sealed class ExtractPurchaseOrderEndpointTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-purchase-order";
    private const string ExtractTextEndpoint = "/api/documents/extract-text";
    private const string PdfContentType = "application/pdf";
    private const string FormFieldName = "file";
    private const string FixtureFileName = "PurchaseOrder_380215_Sanitized.pdf";

    /// <summary>Index of the word "200417" in the page's word list (PdfPig reading order: "PO", "Number:", "200417").</summary>
    private const int PoNumberWordIndex = 20;

    private readonly ApiFactory _factory;

    public ExtractPurchaseOrderEndpointTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private static byte[] FixturePdf() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", FixtureFileName));

    [Fact]
    public async Task Post_EpicorPurchaseOrder_ReturnsTheStructuredHeader()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(FixturePdf(), FixtureFileName), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = await ReadJsonAsync(response);
        var root = json.RootElement;

        // Every key field is resolved and no field is ambiguous: Completed by the existing completion rules.
        Assert.Equal("Completed", root.GetProperty("status").GetString());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("failure").ValueKind);
        // Phase 6f: consistency validation reports; the line amounts print no currency, so they are noted as not checked.
        Assert.Equal("Passed", root.GetProperty("validation").GetProperty("outcome").GetString());
        Assert.All(root.GetProperty("validation").GetProperty("issues").EnumerateArray(), issue =>
        {
            Assert.Equal("Consistency.NotChecked", issue.GetProperty("code").GetString());
            Assert.Equal("Information", issue.GetProperty("severity").GetString());
        });
        Assert.NotEqual(JsonValueKind.Null, root.GetProperty("startedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, root.GetProperty("finishedAt").ValueKind);

        var header = root.GetProperty("purchaseOrder").GetProperty("header");
        Assert.Equal("200417", header.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal("2026-05-14", header.GetProperty("orderDate").GetString());
        Assert.Equal("PLN", header.GetProperty("currency").GetString());

        // Party values are checked structurally and against their own evidence, not by the real names and addresses.
        var supplier = header.GetProperty("supplier");
        var supplierName = supplier.GetProperty("name").GetString()!;
        Assert.EndsWith(" Sp. z o.o.", supplierName, StringComparison.Ordinal); // a company with a legal form
        Assert.Equal(supplierName, SelectedSourceText(root, "supplier.name"));
        var supplierLines = Strings(supplier.GetProperty("address").GetProperty("lines")).ToList();
        Assert.Equal(2, supplierLines.Count); // street, then postal code and town
        Assert.Matches(@"^\d{5} \p{L}+$", supplierLines[1]);
        Assert.Equal("Poland", supplier.GetProperty("address").GetProperty("country").GetString());
        Assert.Equal("PL", supplier.GetProperty("address").GetProperty("countryCode").GetString());

        var shipTo = header.GetProperty("shipToAddress");
        var shipToLines = Strings(shipTo.GetProperty("lines")).ToList();
        Assert.Equal(3, shipToLines.Count); // company, street, town with postal code
        Assert.EndsWith(" Sp. z o.o.", shipToLines[0], StringComparison.Ordinal);
        Assert.Matches(@" \d{2}-\d{3}$", shipToLines[2]);
        Assert.DoesNotContain(supplierName, shipToLines); // the ship-to block is not the vendor block
        Assert.Equal("PL", shipTo.GetProperty("countryCode").GetString());

        Assert.Equal("473.55", header.GetProperty("subtotal").GetProperty("amount").GetString());
        Assert.Equal("0.00", header.GetProperty("taxAmount").GetProperty("amount").GetString());
        Assert.Equal("0.00", header.GetProperty("otherCharges").GetProperty("amount").GetString());
        Assert.Equal("473.55", header.GetProperty("grandTotal").GetProperty("amount").GetString());
        Assert.Equal("PLN", header.GetProperty("grandTotal").GetProperty("currency").GetString());
        // No currency is printed next to these amounts: they inherit the resolved document currency (evidenced by "zł").
        foreach (var amount in new[] { "subtotal", "taxAmount", "otherCharges" })
        {
            Assert.Equal("PLN", header.GetProperty(amount).GetProperty("currency").GetString());
        }

        // The printed title "Purchase Order" identifies the document type.
        Assert.Equal("PurchaseOrder", header.GetProperty("documentType").GetString());

        // Track C: the buying organisation is the unlabelled letterhead (Epicor POForm layout profile); "Buyer: <person>"
        // stays the purchasing agent.
        var buyer = header.GetProperty("buyer");
        Assert.EndsWith("Sp. z o.o.", buyer.GetProperty("name").GetString(), StringComparison.Ordinal); // wrapped "Sp." / "z o.o."
        Assert.Equal("PL", buyer.GetProperty("address").GetProperty("countryCode").GetString());
        var contactName = header.GetProperty("buyerContact").GetProperty("name").GetString()!;
        Assert.Matches(@"^\p{Lu}\p{Ll}+ \p{Lu}\p{Ll}+$", contactName); // a single-line personal name, no legal form
        Assert.Equal(contactName, SelectedSourceText(root, "buyerContact.name"));
        Assert.Equal(JsonValueKind.Null, header.GetProperty("buyerContact").GetProperty("address").ValueKind);

        // Phase 4 contract conventions: absent values are written as null, not omitted.
        Assert.Equal(JsonValueKind.Null, header.GetProperty("revisionNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, header.GetProperty("billToAddress").ValueKind);

        // Since Phase 6c the two table rows are line items (their fields: ExtractPurchaseOrderLineItemsTests).
        Assert.Equal(2, root.GetProperty("purchaseOrder").GetProperty("lineItems").GetArrayLength());
        Assert.Equal(2, root.GetProperty("lineItemRows").GetArrayLength());

        Assert.Empty(_factory.TemporaryFiles());
    }

    [Fact]
    public async Task Post_EpicorPurchaseOrder_ReturnsEvidenceAndResolutionForPurchaseOrderNumber()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(FixturePdf(), FixtureFileName), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var root = json.RootElement;

        var candidate = Assert.Single(
            root.GetProperty("candidates").EnumerateArray(),
            item => item.GetProperty("field").GetString() == "header.purchaseOrderNumber");
        Assert.Equal("200417", candidate.GetProperty("value").GetProperty("text").GetString());
        Assert.Equal("Text", candidate.GetProperty("value").GetProperty("kind").GetString());
        Assert.Equal("200417", candidate.GetProperty("rawText").GetString());
        Assert.Equal("header.identification.right", candidate.GetProperty("strategyId").GetString());

        var evidence = Assert.Single(candidate.GetProperty("evidence").EnumerateArray());
        Assert.Equal(1, evidence.GetProperty("pageNumber").GetInt32());
        Assert.Equal("200417", evidence.GetProperty("sourceText").GetString());
        Assert.Equal("header.identification.right", evidence.GetProperty("strategyId").GetString());
        var word = Assert.Single(evidence.GetProperty("words").EnumerateArray());
        Assert.Equal(1, word.GetProperty("pageNumber").GetInt32());
        Assert.Equal(PoNumberWordIndex, word.GetProperty("wordIndex").GetInt32());
        Assert.Equal(["PdfText"], evidence.GetProperty("extractionMethods").EnumerateArray().Select(method => method.GetString()));
        Assert.Equal(JsonValueKind.Null, evidence.GetProperty("ocrConfidence").ValueKind);

        // Top-left normalised box of the PO number, near the top-left of the page.
        var box = evidence.GetProperty("boundingBox");
        Assert.InRange(box.GetProperty("x").GetDouble(), 0.15, 0.25);
        Assert.InRange(box.GetProperty("y").GetDouble(), 0.10, 0.15);

        var resolution = Assert.Single(
            root.GetProperty("resolutions").EnumerateArray(),
            item => item.GetProperty("field").GetString() == "header.purchaseOrderNumber");
        Assert.Equal("Resolved", resolution.GetProperty("outcome").GetString());
        Assert.Equal(candidate.GetProperty("id").GetGuid(), resolution.GetProperty("selectedCandidateId").GetGuid());
        var decision = Assert.Single(resolution.GetProperty("decisions").EnumerateArray());
        Assert.Equal("Selected", decision.GetProperty("status").GetString());
        Assert.Equal(candidate.GetProperty("id").GetGuid(), decision.GetProperty("candidateId").GetGuid());

        // Each "… Subtotal:" label yields exactly one candidate for its own field, so none is ambiguous.
        foreach (var (field, sourceText) in new[] { ("header.subtotal", "473,55"), ("header.taxAmount", "0,00"), ("header.otherCharges", "0,00") })
        {
            var amount = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == field);
            Assert.Equal(sourceText, amount.GetProperty("evidence")[0].GetProperty("sourceText").GetString());
            Assert.Equal("Resolved", Resolution(root, field).GetProperty("outcome").GetString());
        }

        // The document currency is evidenced by the printed "zł" next to the total, not by the Polish addresses.
        var currency = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "header.currency");
        Assert.Equal("PLN", currency.GetProperty("value").GetProperty("currency").GetString());
        Assert.Equal("zł", currency.GetProperty("evidence")[0].GetProperty("sourceText").GetString());

        // The inherited currency lives in the canonical model only: the amount candidates keep what was printed (none).
        var subtotalCandidate = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "header.subtotal");
        Assert.Equal(JsonValueKind.Null, subtotalCandidate.GetProperty("value").GetProperty("money").GetProperty("currency").ValueKind);

        // The document type is evidenced by the two title words, not by the endpoint.
        var documentType = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "header.documentType");
        Assert.Equal("PurchaseOrder", documentType.GetProperty("value").GetProperty("documentType").GetString());
        Assert.Equal("header.documentType.title", documentType.GetProperty("strategyId").GetString());
        Assert.Equal("Purchase Order", documentType.GetProperty("evidence")[0].GetProperty("sourceText").GetString());
        Assert.Equal(2, documentType.GetProperty("evidence")[0].GetProperty("words").GetArrayLength());
        Assert.Equal("Resolved", Resolution(root, "header.documentType").GetProperty("outcome").GetString());

        // Supplier and ship-to come from the labelled boxes, with word-level evidence.
        var supplierName = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "supplier.name");
        Assert.Equal("header.parties.block", supplierName.GetProperty("strategyId").GetString());
        Assert.Equal(5, supplierName.GetProperty("evidence")[0].GetProperty("words").GetArrayLength()); // two name words + "Sp. z o.o."

        Assert.Equal("Resolved", Resolution(root, "buyer.name").GetProperty("outcome").GetString());
        var buyerName = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "buyer.name");
        Assert.Equal("header.parties.letterhead", buyerName.GetProperty("strategyId").GetString());
        Assert.Equal("Resolved", Resolution(root, "buyerContact.name").GetProperty("outcome").GetString());
        Assert.DoesNotContain(root.GetProperty("resolutions").EnumerateArray(), item => item.GetProperty("outcome").GetString() == "Ambiguous");
    }

    /// <summary>The source text of the evidence of the selected candidate of <paramref name="field"/>.</summary>
    private static string? SelectedSourceText(JsonElement root, string field)
    {
        var selected = Resolution(root, field).GetProperty("selectedCandidateId").GetGuid();
        var candidate = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("id").GetGuid() == selected);
        return candidate.GetProperty("evidence")[0].GetProperty("sourceText").GetString();
    }

    private static JsonElement Resolution(JsonElement root, string field) =>
        Assert.Single(root.GetProperty("resolutions").EnumerateArray(), item => item.GetProperty("field").GetString() == field);

    private static IEnumerable<string?> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString());

    [Fact]
    public async Task Post_TextBasedPurchaseOrder_WithOcrEnabled_NeverRendersOrRecognisesPages()
    {
        // OCR is forced on (with placeholder language data that is never loaded, because the engine is replaced), so
        // the only reason for the renderer and engine not to run is the TextBased page classification.
        var tessData = Directory.CreateTempSubdirectory("smajo-poprocessor-tessdata-");
        await File.WriteAllBytesAsync(Path.Combine(tessData.FullName, "eng.traineddata"), [], CancellationToken);
        var renderer = new RecordingRenderer();
        var engine = new RecordingOcrEngine();

        try
        {
            await using var factory = _factory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Ocr:Enabled", "true");
                builder.UseSetting("Tesseract:DataPath", tessData.FullName);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IPdfPageRenderer>(renderer);
                    services.AddSingleton<IOcrEngine>(engine);
                });
            });
            using var client = factory.CreateClient();

            using var response = await client.PostAsync(Endpoint, Form(FixturePdf(), FixtureFileName), CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = await ReadJsonAsync(response);
            Assert.Equal("200417", json.RootElement.GetProperty("purchaseOrder").GetProperty("header").GetProperty("purchaseOrderNumber").GetString());
            Assert.All(
                json.RootElement.GetProperty("candidates").EnumerateArray().SelectMany(candidate => candidate.GetProperty("evidence").EnumerateArray()),
                evidence => Assert.Equal(["PdfText"], evidence.GetProperty("extractionMethods").EnumerateArray().Select(method => method.GetString())));
            Assert.Equal(0, renderer.OpenCount);
            Assert.Equal(0, engine.RecognizeCount);
        }
        finally
        {
            tessData.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtractText_SamePdf_IsUnchangedByThePurchaseOrderEndpoint()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(ExtractTextEndpoint, Form(FixturePdf(), FixtureFileName), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var root = json.RootElement;

        // Exactly the Phase 1–3 members; no purchase-order data leaks into the text contract.
        Assert.Equal(
            ["classification", "coordinateSystem", "extractionMethod", "extractionMethods", "fileName", "hasExtractableText",
             "normalizedCoordinateSystem", "ocr", "pageCount", "pages", "pixelCoordinateSystem"],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("TextBased", root.GetProperty("classification").GetProperty("contentType").GetString());

        var page = root.GetProperty("pages")[0];
        Assert.Equal("NotRequired", page.GetProperty("ocr").GetProperty("status").GetString());
        Assert.Equal(153, page.GetProperty("wordCount").GetInt32());
        var words = page.GetProperty("words");
        Assert.Equal("PO", words[PoNumberWordIndex - 2].GetProperty("text").GetString());
        Assert.Equal(37.44, words[PoNumberWordIndex - 2].GetProperty("x").GetDouble(), 2);
        Assert.Equal(685.584, words[PoNumberWordIndex - 2].GetProperty("y").GetDouble(), 3);
        Assert.Equal("200417", words[PoNumberWordIndex].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Post_WithoutFile_Returns400()
    {
        using var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent { { new StringContent("value"), "other" } };

        using var response = await client.PostAsync(Endpoint, form, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Post_NonMultipartBody_Returns415()
    {
        using var client = _factory.CreateClient();
        using var body = new ByteArrayContent(FixturePdf());
        body.Headers.ContentType = new MediaTypeHeaderValue(PdfContentType);

        using var response = await client.PostAsync(Endpoint, body, CancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Theory]
    [InlineData("order.txt", PdfContentType, HttpStatusCode.BadRequest, "UnsupportedFileExtension")]
    [InlineData("order.pdf", "text/plain", HttpStatusCode.UnsupportedMediaType, "UnsupportedContentType")]
    public async Task Post_DisallowedFileNameOrContentType_IsRejected(
        string fileName, string contentType, HttpStatusCode expectedStatus, string expectedErrorCode)
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(FixturePdf(), fileName, contentType), CancellationToken);

        await AssertProblemAsync(response, expectedStatus, expectedErrorCode);
    }

    [Fact]
    public async Task Post_NonPdfContentDisguisedAsPdf_Returns400()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(TestPdfFactory.NotAPdf(), "fake.pdf"), CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "InvalidFileSignature");
        Assert.Empty(_factory.TemporaryFiles());
    }

    [Fact]
    public async Task Post_CorruptedPdf_Returns422WithoutInternalDetails()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(TestPdfFactory.Corrupted(), "broken.pdf"), CancellationToken);

        var body = await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "InvalidPdf");
        Assert.DoesNotContain("UglyToad", body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);
        Assert.Empty(_factory.TemporaryFiles());
    }

    [Fact]
    public async Task Post_DocumentWithoutHeaderLabels_ReturnsPartiallyCompletedWithKeyFieldWarnings()
    {
        using var client = _factory.CreateClient();
        var pdf = TestPdfFactory.Create([new TestText("Thank you for your business", 72, 700)]);

        using var response = await client.PostAsync(Endpoint, Form(pdf, "letter.pdf"), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var root = json.RootElement;
        Assert.Equal("PartiallyCompleted", root.GetProperty("status").GetString());
        Assert.Empty(root.GetProperty("candidates").EnumerateArray());
        Assert.Equal(
            ["header.orderDate", "header.purchaseOrderNumber"],
            root.GetProperty("warnings").EnumerateArray()
                .Where(warning => warning.GetProperty("code").GetString() == "Header.KeyFieldMissing")
                .Select(warning => warning.GetProperty("field").GetString())
                .Order(StringComparer.Ordinal));
    }

    private static MultipartFormDataContent Form(byte[] content, string fileName, string contentType = PdfContentType)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return new MultipartFormDataContent { { file, FormFieldName, fileName } };
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));

    private static async Task<string> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedErrorCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync(CancellationToken);
        using var json = JsonDocument.Parse(body);
        Assert.Equal((int)expectedStatus, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(expectedErrorCode, json.RootElement.GetProperty("errorCode").GetString());
        Assert.True(json.RootElement.TryGetProperty("traceId", out _));
        return body;
    }

    /// <summary>Counts render sessions; fails loudly if one is opened.</summary>
    private sealed class RecordingRenderer : IPdfPageRenderer
    {
        private int _openCount;

        public int OpenCount => Volatile.Read(ref _openCount);

        public Task<IPdfRenderingSession> OpenAsync(string filePath, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _openCount);
            throw new InvalidOperationException("A text-based page must not be rendered for OCR.");
        }
    }

    /// <summary>Counts recognitions; fails loudly if one is requested.</summary>
    private sealed class RecordingOcrEngine : IOcrEngine
    {
        private int _recognizeCount;

        public int RecognizeCount => Volatile.Read(ref _recognizeCount);

        public Task<OcrRecognitionResult> RecognizeAsync(RenderedPageImage image, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _recognizeCount);
            throw new InvalidOperationException("A text-based page must not be recognised by OCR.");
        }
    }
}
