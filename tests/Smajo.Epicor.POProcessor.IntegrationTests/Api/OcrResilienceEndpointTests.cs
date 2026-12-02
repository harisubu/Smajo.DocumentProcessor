using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Production-readiness behaviour of the OCR pipeline through the HTTP API: concurrent requests, failure isolation,
/// timeouts, client disconnects, runtime dependency failures (503) and startup validation of native libraries.
/// Uses the real PDFium and Tesseract components. Skipped with a reason without local language data.
/// </summary>
public sealed class OcrResilienceEndpointTests
{
    private const string Endpoint = "/api/documents/extract-text";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SimultaneousRequests_AllComplete_AndAFailingRequestDoesNotAffectTheOthers()
    {
        OcrTestEnvironment.RequireTessData();
        await using var factory = new ApiFactory();
        var scanned = await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 2, dpi: 150);

        var requests = Enumerable.Range(0, 5).Select(_ => SendAsync(factory, scanned, CancellationToken))
            .Append(SendAsync(factory, TestPdfFactory.Corrupted(), CancellationToken))
            .Append(SendAsync(factory, TestPdfFactory.SamplePurchaseOrder(), CancellationToken))
            .ToList();
        var responses = await Task.WhenAll(requests);

        for (var index = 0; index < 5; index++)
        {
            Assert.Equal(HttpStatusCode.OK, responses[index].Status);
            using var json = JsonDocument.Parse(responses[index].Body);
            Assert.All(json.RootElement.GetProperty("pages").EnumerateArray(), page =>
            {
                Assert.Equal("Completed", page.GetProperty("ocr").GetProperty("status").GetString());
                Assert.Contains(SyntheticDocuments.PoNumber, page.GetProperty("text").GetString());
            });
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, responses[5].Status);
        Assert.Contains("InvalidPdf", responses[5].Body);
        Assert.Equal(HttpStatusCode.OK, responses[6].Status);
        Assert.Empty(factory.TemporaryFiles());
    }

    [Fact]
    public async Task ProcessingTimeoutDuringOcr_Returns422_AndTheServiceRecovers()
    {
        OcrTestEnvironment.RequireTessData();
        await using var factory = new ApiFactory();
        factory.Settings["DocumentProcessing:ProcessingTimeoutSeconds"] = "1";

        // Eight scanned pages at 300 DPI need several seconds of OCR.
        var (status, body) = await SendAsync(factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 8), CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        using (var problem = JsonDocument.Parse(body))
        {
            Assert.Equal("ProcessingTimeout", problem.RootElement.GetProperty("errorCode").GetString());
            Assert.True(problem.RootElement.TryGetProperty("traceId", out _));
        }

        Assert.Empty(factory.TemporaryFiles());

        // The engine pool and limiter are not left in a broken state: a single scanned page still succeeds in time.
        var (nextStatus, nextBody) = await SendAsync(factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(dpi: 150), CancellationToken);
        Assert.Equal(HttpStatusCode.OK, nextStatus);
        Assert.Contains(SyntheticDocuments.PoNumber, nextBody);
    }

    [Fact]
    public async Task ClientDisconnectDuringOcr_StopsProcessing_AndCleansUp()
    {
        OcrTestEnvironment.RequireTessData();
        await using var factory = new ApiFactory();
        var pdf = await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 8);

        using var disconnect = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync(factory, pdf, disconnect.Token));

        // The aborted request releases its temporary file once the pipeline observes the cancellation.
        for (var attempt = 0; attempt < 100 && factory.TemporaryFiles().Length > 0; attempt++)
        {
            await Task.Delay(100, CancellationToken);
        }

        Assert.Empty(factory.TemporaryFiles());
        var (status, body) = await SendAsync(factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(dpi: 150), CancellationToken);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(SyntheticDocuments.PoNumber, body);
    }

    [Fact]
    public async Task UnusableLanguageDataAtRuntime_Returns503ProblemDetails_WhileDigitalPdfsStillWork()
    {
        OcrTestEnvironment.RequireTessData();
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Smajo.Epicor.POProcessor.IntegrationTests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // Passes startup validation (the file exists) but cannot be loaded by Tesseract.
            await File.WriteAllBytesAsync(Path.Combine(directory, "eng.traineddata"), [], CancellationToken);
            await using var factory = new ApiFactory();
            factory.Settings["Tesseract:DataPath"] = directory;

            var (status, body) = await SendAsync(factory, await SyntheticDocuments.ScannedPurchaseOrderAsync(dpi: 150), CancellationToken);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            using var problem = JsonDocument.Parse(body);
            Assert.Equal(503, problem.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("LanguageDataMissing", problem.RootElement.GetProperty("errorCode").GetString());
            Assert.True(problem.RootElement.TryGetProperty("traceId", out _));
            Assert.DoesNotContain(directory, body, StringComparison.OrdinalIgnoreCase); // no server paths leak to clients
            Assert.DoesNotContain("   at ", body, StringComparison.Ordinal); // no stack trace
            Assert.Empty(factory.TemporaryFiles());

            var (digitalStatus, _) = await SendAsync(factory, TestPdfFactory.SamplePurchaseOrder(), CancellationToken);
            Assert.Equal(HttpStatusCode.OK, digitalStatus);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Tesseract:NativeLibraryPath", "tesseract55.dll")]
    [InlineData("Pdfium:NativeLibraryPath", "pdfium.dll")]
    public async Task MissingNativeLibrary_PreventsStartup(string key, string library)
    {
        OcrTestEnvironment.RequireTessData();
        var emptyDirectory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Smajo.Epicor.POProcessor.IntegrationTests", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await using var factory = new ApiFactory();
            factory.Settings[key] = emptyDirectory;

            var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            Assert.Contains(library, exception.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(emptyDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidOcrConfiguration_PreventsStartup()
    {
        await using var factory = new ApiFactory();
        factory.Settings["PdfRendering:Dpi"] = "10";

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("PdfRendering:Dpi", exception.ToString(), StringComparison.Ordinal);
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(ApiFactory factory, byte[] pdf, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, cancellationToken);
        using var client = factory.CreateClient();
        client.Timeout = Timeout.InfiniteTimeSpan;
        var file = new ByteArrayContent(pdf);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "synthetic.pdf" } };

        using var response = await client.PostAsync(Endpoint, form, linked.Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(linked.Token));
    }
}
