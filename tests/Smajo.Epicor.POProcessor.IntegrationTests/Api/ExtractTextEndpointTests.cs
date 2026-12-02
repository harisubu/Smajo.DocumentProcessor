using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// End-to-end tests of <c>POST /api/documents/extract-text</c>, including upload validation and temp-file cleanup.
/// </summary>
public sealed class ExtractTextEndpointTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-text";
    private const string PdfContentType = "application/pdf";
    private const string FormFieldName = "file";

    private readonly ApiFactory _factory;

    public ExtractTextEndpointTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Post_DigitalPdf_ReturnsStructuredExtraction()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(TestPdfFactory.SamplePurchaseOrder(), "order.pdf"), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var root = json.RootElement;

        Assert.Equal("order.pdf", root.GetProperty("fileName").GetString());
        Assert.Equal(1, root.GetProperty("pageCount").GetInt32());
        Assert.Equal("PdfText", root.GetProperty("extractionMethod").GetString());
        Assert.True(root.GetProperty("hasExtractableText").GetBoolean());
        Assert.Equal("BottomLeft", root.GetProperty("coordinateSystem").GetProperty("origin").GetString());
        Assert.Equal("PdfPoint", root.GetProperty("coordinateSystem").GetProperty("unit").GetString());

        var page = root.GetProperty("pages")[0];
        Assert.Equal(1, page.GetProperty("pageNumber").GetInt32());
        Assert.Equal("PdfText", page.GetProperty("extractionMethod").GetString());
        Assert.Contains("PO Number: TEST-0001", page.GetProperty("text").GetString());

        var words = page.GetProperty("words").EnumerateArray().ToList();
        Assert.Equal(page.GetProperty("wordCount").GetInt32(), words.Count);
        var poNumber = Assert.Single(words, word => word.GetProperty("text").GetString() == "TEST-0001");
        Assert.True(poNumber.GetProperty("x").GetDouble() > 72);
        Assert.InRange(poNumber.GetProperty("y").GetDouble(), 715, 725);
        Assert.True(poNumber.GetProperty("width").GetDouble() > 0);
        Assert.True(poNumber.GetProperty("height").GetDouble() > 0);
        Assert.Equal(JsonValueKind.Null, poNumber.GetProperty("confidence").ValueKind);

        Assert.Empty(_factory.TemporaryFiles());
    }

    [Fact]
    public async Task Post_MultiPagePdf_ReturnsEveryPage()
    {
        using var client = _factory.CreateClient();
        var pdf = TestPdfFactory.Create([new TestText("Page one", 72, 700)], [new TestText("Page two", 72, 700)]);

        using var response = await client.PostAsync(Endpoint, Form(pdf, "multi.pdf"), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var pages = json.RootElement.GetProperty("pages").EnumerateArray().ToList();
        Assert.Equal(2, json.RootElement.GetProperty("pageCount").GetInt32());
        Assert.Equal(["Page one", "Page two"], pages.Select(page => page.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Post_ScannedLikePdfWithoutText_ReturnsEmptyPages()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form(TestPdfFactory.BlankPage(), "scan.pdf"), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.False(json.RootElement.GetProperty("hasExtractableText").GetBoolean());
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
        using var body = new ByteArrayContent(TestPdfFactory.SamplePurchaseOrder());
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

        using var response = await client.PostAsync(Endpoint, Form(TestPdfFactory.SamplePurchaseOrder(), fileName, contentType), CancellationToken);

        await AssertProblemAsync(response, expectedStatus, expectedErrorCode);
    }

    [Fact]
    public async Task Post_EmptyFile_Returns400()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(Endpoint, Form([], "empty.pdf"), CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "EmptyFile");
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
    public async Task Post_FileLargerThanLimit_Returns413()
    {
        await using var factory = new ApiFactory(maxFileSizeBytes: 1_024);
        using var client = factory.CreateClient();
        var pdf = TestPdfFactory.Create(Enumerable.Range(0, 20).Select(index => new[] { new TestText($"Line {index}", 72, 700) }).ToArray());
        Assert.True(pdf.Length > 1_024);

        using var response = await client.PostAsync(Endpoint, Form(pdf, "large.pdf"), CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "FileTooLarge");
        Assert.Empty(factory.TemporaryFiles());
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
}
