using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.Infrastructure.Storage;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Performance;

/// <summary>
/// Basic timing and resource checks for the full pipeline (PdfPig, classification, PDFium, Tesseract) at the default
/// 300 DPI. Bounds are generous smoke limits, not benchmarks; measured durations are written to the test output.
/// </summary>
[Collection(NativeCollection.Name)]
[Trait("Category", "Performance")]
public sealed class OcrPerformanceTests : IDisposable
{
    private readonly TemporaryDirectory _storage = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SingleScannedPage()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var pdf = await SyntheticDocuments.ScannedPurchaseOrderAsync();

        var (result, elapsed) = await TimedAsync(engine, pdf);

        Assert.Equal(PageOcrStatus.Completed, result.Document.Pages[0].Ocr.Status);
        Report("1 scanned page", elapsed, result);
        Assert.True(elapsed < TimeSpan.FromSeconds(30), $"took {elapsed}");
    }

    [Fact]
    public async Task MultiPageScannedDocument()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var pdf = await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 5);

        var (result, elapsed) = await TimedAsync(engine, pdf);

        Assert.All(result.Document.Pages, page => Assert.Equal(PageOcrStatus.Completed, page.Ocr.Status));
        Report("5 scanned pages", elapsed, result);
        Assert.True(elapsed < TimeSpan.FromSeconds(120), $"took {elapsed}");
    }

    [Fact]
    public async Task MixedDocument()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var pdf = await SyntheticDocuments.MixedPurchaseOrderAsync();

        var (result, elapsed) = await TimedAsync(engine, pdf);

        Assert.Equal(PageOcrStatus.Completed, result.Document.Pages[0].Ocr.Status);
        Report("1 mixed page", elapsed, result);
        Assert.True(elapsed < TimeSpan.FromSeconds(30), $"took {elapsed}");
    }

    [Fact]
    public async Task RepeatedProcessing_ReleasesNativeAndManagedResources()
    {
        using var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1);
        var pdf = await SyntheticDocuments.ScannedPurchaseOrderAsync(dpi: 150);

        // Warm up (engine initialisation, JIT) before measuring.
        await TimedAsync(engine, pdf);
        var managedBefore = ManagedMemory();
        var privateBefore = Process.GetCurrentProcess().PrivateMemorySize64;

        for (var iteration = 0; iteration < 10; iteration++)
        {
            var (result, _) = await TimedAsync(engine, pdf);
            Assert.Equal(PageOcrStatus.Completed, result.Document.Pages[0].Ocr.Status);
        }

        var managedGrowth = ManagedMemory() - managedBefore;
        var privateGrowth = Process.GetCurrentProcess().PrivateMemorySize64 - privateBefore;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"10 iterations: managed growth {managedGrowth / 1024 / 1024} MB, private bytes growth {privateGrowth / 1024 / 1024} MB");

        Assert.Equal((0, 0, 0), PdfiumLibrary.LiveHandles);
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Equal(1, TesseractOcrEngine.LiveEngineCount); // one pooled engine, reused
        Assert.True(managedGrowth < 32L * 1024 * 1024, $"managed memory grew by {managedGrowth} bytes");
        Assert.Empty(_storage.Files());
    }

    public void Dispose() => _storage.Dispose();

    private static long ManagedMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static void Report(string scenario, TimeSpan elapsed, DocumentTextExtractionResult result)
    {
        var pages = result.Document.Pages;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{scenario}: {elapsed.TotalMilliseconds:F0} ms total; OCR per page: {string.Join(", ", pages.Select(page => $"{page.Ocr.DurationMilliseconds:F0} ms"))}; " +
            $"words: {pages.Sum(page => page.Words.Count)}");
    }

    private async Task<(DocumentTextExtractionResult Result, TimeSpan Elapsed)> TimedAsync(TesseractOcrEngine engine, byte[] pdf)
    {
        var options = TestOptions.DocumentProcessing(processing => processing.ProcessingTimeoutSeconds = 300);
        var service = new DocumentTextExtractionService(
            new PdfUploadValidator(options),
            new FileSystemTemporaryFileStore(
                Options.Create(new TemporaryStorageOptions { RootPath = _storage.Path }),
                NullLogger<FileSystemTemporaryFileStore>.Instance),
            TestComponents.CreateExtractor(),
            TestComponents.CreateClassifier(),
            TestComponents.CreateOcrProcessor(TestComponents.CreateRenderer(), engine),
            options,
            NullLogger<DocumentTextExtractionService>.Instance);

        var started = Stopwatch.GetTimestamp();
        var result = await service.ExtractTextAsync(new DocumentUpload("synthetic.pdf", "application/pdf", pdf.Length, new MemoryStream(pdf)), CancellationToken);
        return (result, Stopwatch.GetElapsedTime(started));
    }
}
