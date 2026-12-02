using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Phase 2 additions to <c>POST /api/documents/extract-text</c>: page and document classification, normalised
/// coordinates and page boxes. These are purely additive to the Phase 1 contract.
/// </summary>
public sealed class ClassificationEndpointTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-text";
    private const double A4Width = TestPdfFactory.A4Width;
    private const double A4Height = TestPdfFactory.A4Height;

    private readonly ApiFactory _factory;

    public ClassificationEndpointTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MixedFivePageDocument_ReturnsPageAndDocumentClassification()
    {
        var builder = new RawPdfBuilder();
        DigitalPage(builder.AddPage());
        DigitalPage(builder.AddPage());
        builder.AddPage().Image(0, 0, A4Width, A4Height);
        builder.AddPage().Image(0, 0, A4Width, A4Height);
        DigitalPage(builder.AddPage());

        using var json = await PostAsync(builder.Build());
        var root = json.RootElement;

        var classification = root.GetProperty("classification");
        Assert.Equal("MixedContent", classification.GetProperty("contentType").GetString());
        Assert.Equal(3, classification.GetProperty("pageCounts").GetProperty("textBased").GetInt32());
        Assert.Equal(2, classification.GetProperty("pageCounts").GetProperty("imageBased").GetInt32());

        var pages = root.GetProperty("pages").EnumerateArray().ToList();
        Assert.Equal(
            ["TextBased", "TextBased", "ImageBased", "ImageBased", "TextBased"],
            pages.Select(page => page.GetProperty("classification").GetProperty("contentType").GetString()));

        var scanned = pages[2].GetProperty("classification");
        Assert.Equal("FullPageImage", scanned.GetProperty("rule").GetString());
        Assert.Equal(1, scanned.GetProperty("evidence").GetProperty("imageCount").GetInt32());
        Assert.Equal(1, scanned.GetProperty("evidence").GetProperty("totalImageCoverageRatio").GetDouble(), 6);
        Assert.Single(pages[2].GetProperty("images").EnumerateArray());

        // The Phase 1 document flag keeps its meaning (at least one page has a text layer).
        Assert.True(root.GetProperty("hasExtractableText").GetBoolean());
        Assert.Empty(_factory.TemporaryFiles());
    }

    [Fact]
    public async Task Words_CarryOriginalAndNormalisedCoordinates()
    {
        using var json = await PostAsync(TestPdfFactory.SamplePurchaseOrder());
        var root = json.RootElement;

        var coordinateSystem = root.GetProperty("coordinateSystem");
        Assert.Equal("BottomLeft", coordinateSystem.GetProperty("origin").GetString());
        Assert.Equal("Up", coordinateSystem.GetProperty("yAxis").GetString());
        Assert.Equal("PdfPoint", coordinateSystem.GetProperty("unit").GetString());
        Assert.Equal("CropBox", coordinateSystem.GetProperty("referenceBox").GetString());

        var normalizedSystem = root.GetProperty("normalizedCoordinateSystem");
        Assert.Equal("TopLeft", normalizedSystem.GetProperty("origin").GetString());
        Assert.Equal("Down", normalizedSystem.GetProperty("yAxis").GetString());
        Assert.Equal("PageFraction", normalizedSystem.GetProperty("unit").GetString());

        var page = root.GetProperty("pages")[0];
        Assert.Equal(842, page.GetProperty("cropBox").GetProperty("y1").GetDouble());
        var word = page.GetProperty("words").EnumerateArray().Single(item => item.GetProperty("text").GetString() == "TEST-0001");
        var y = word.GetProperty("y").GetDouble();
        var height = word.GetProperty("height").GetDouble();
        var normalized = word.GetProperty("normalized");

        Assert.True(word.GetProperty("isVisible").GetBoolean());
        Assert.Equal(word.GetProperty("x").GetDouble() / A4Width, normalized.GetProperty("x").GetDouble(), 9);
        Assert.Equal(1 - ((y + height) / A4Height), normalized.GetProperty("y").GetDouble(), 9);
        Assert.False(normalized.GetProperty("isClipped").GetBoolean());
    }

    [Fact]
    public async Task OpenApiDocument_PublishesClassificationEnumsAsStrings()
    {
        using var client = _factory.CreateClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", CancellationToken));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        Assert.Equal(Enum.GetNames<PageContentType>(), EnumValues(schemas, nameof(PageContentType)));
        Assert.Equal(Enum.GetNames<DocumentContentType>(), EnumValues(schemas, nameof(DocumentContentType)));
        Assert.Equal(Enum.GetNames<PageClassificationRule>(), EnumValues(schemas, nameof(PageClassificationRule)));
    }

    [Theory]
    [InlineData(PageContentType.Unknown, "Unknown")]
    [InlineData(PageContentType.TextBased, "TextBased")]
    [InlineData(PageContentType.ImageBased, "ImageBased")]
    [InlineData(PageContentType.MixedContent, "MixedContent")]
    [InlineData(PageContentType.Empty, "Empty")]
    public void PageContentType_JsonValues_AreLocked(PageContentType value, string expected)
    {
        Assert.Equal($"\"{expected}\"", JsonSerializer.Serialize(value, SerializerOptions()));
    }

    [Theory]
    [InlineData(DocumentContentType.Unknown, "Unknown")]
    [InlineData(DocumentContentType.TextBased, "TextBased")]
    [InlineData(DocumentContentType.ImageBased, "ImageBased")]
    [InlineData(DocumentContentType.MixedContent, "MixedContent")]
    [InlineData(DocumentContentType.Empty, "Empty")]
    public void DocumentContentType_JsonValues_AreLocked(DocumentContentType value, string expected)
    {
        Assert.Equal($"\"{expected}\"", JsonSerializer.Serialize(value, SerializerOptions()));
    }

    private static string?[] EnumValues(JsonElement schemas, string name) =>
        schemas.GetProperty(name).GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ToArray();

    private JsonSerializerOptions SerializerOptions() =>
        _factory.Services.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;

    private static void DigitalPage(RawPdfPage page) => page
        .Text("PURCHASE ORDER", 72, 780, 16)
        .Text("PO Number: TEST-0001   Date: 2026-01-15", 72, 740)
        .Text("Supplier: Example Components Ltd", 72, 720);

    private async Task<JsonDocument> PostAsync(byte[] pdf)
    {
        using var client = _factory.CreateClient();
        var file = new ByteArrayContent(pdf);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "synthetic.pdf" } };

        using var response = await client.PostAsync(Endpoint, form, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));
    }
}
