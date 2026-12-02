using System.Net;
using System.Text.Json;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

public sealed class HostingTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public HostingTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_ReturnsOk()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/health", CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesExtractTextEndpoint()
    {
        using var client = _factory.CreateClient();

        var document = await client.GetStringAsync("/openapi/v1.json", CancellationToken);

        Assert.Contains("/api/documents/extract-text", document, StringComparison.Ordinal);
        Assert.Contains("multipart/form-data", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesExtractionMethodAsTheStringsSentOnTheWire()
    {
        using var client = _factory.CreateClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", CancellationToken));
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ExtractionMethod");

        // Contract lock: these JSON values must not change, even if the C# enum members are renamed.
        Assert.Equal(["PdfText", "OCR"], schema.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesOcrMetadataAndServiceUnavailable()
    {
        using var client = _factory.CreateClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", CancellationToken));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        string?[] Values(string name) => schemas.GetProperty(name).GetProperty("enum").EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()).ToArray();

        Assert.Equal(["NotRequired", "Completed", "Failed", "Skipped"], Values("PageOcrStatus"));
        Assert.Contains("PageTooLarge", Values("OcrErrorCode"));
        Assert.Contains("Timeout", Values("OcrErrorCode"));
        Assert.True(schemas.GetProperty("PageOcrResponse").GetProperty("properties").TryGetProperty("errorCode", out _));
        Assert.True(schemas.GetProperty("ExtractedWordResponse").GetProperty("properties").TryGetProperty("pixelBounds", out _));

        var responses = document.RootElement.GetProperty("paths").GetProperty("/api/documents/extract-text")
            .GetProperty("post").GetProperty("responses");
        Assert.True(responses.TryGetProperty("503", out _));
    }

    [Fact]
    public async Task SwaggerUi_IsServedLocally()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/swagger/index.html", CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
