using System.Diagnostics;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Concurrency, cancellation, timeout and recovery behaviour of the real PDFium and Tesseract components.
/// </summary>
/// <remarks>
/// Heavy synthetic pages make native work slow enough to interrupt (development machine): 300 full-page image draws
/// parse in about 10 ms and rasterise in about 3 s at 300 DPI; 900,000 vector shapes spend about 1.5 s in
/// FPDF_LoadPage content parsing (not interruptible); a dense 7 pt text page takes about 4–5 s to recognise.
/// Timing assertions compare against a generous fraction of the uninterrupted duration.
/// </remarks>
[Collection(NativeCollection.Name)]
public sealed class NativeConcurrencyTests : IDisposable
{
    private const int HeavyShapeCount = 900_000;
    private const int RenderHeavyDraws = 300;

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentMultiPageDocuments_NeverExceedTheGlobalPageLimit()
    {
        const int limit = 2;
        using var tesseract = TestComponents.CreateOcrEngine(maxConcurrentPages: limit);
        var renderer = new CountingRenderer(TestComponents.CreateRenderer(options => options.Dpi = 150));
        var engine = new CountingEngine(tesseract);
        var processor = TestComponents.CreateOcrProcessor(renderer, engine, ocr => ocr.MaxConcurrentPages = limit, rendering => rendering.Dpi = 150);

        var pdf = await SyntheticDocuments.ScannedPurchaseOrderAsync(pageCount: 2, dpi: 150);
        var documents = await Task.WhenAll(Enumerable.Range(0, 6).Select(async index =>
        {
            var path = _directory.WriteFile($"doc{index}.pdf", pdf);
            var extracted = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
            return (Path: path, Document: extracted);
        }));

        var results = await Task.WhenAll(documents.Select(item =>
            Task.Run(() => processor.ProcessAsync(item.Path, item.Document, ImageBased(item.Document.PageCount), CancellationToken), CancellationToken)));

        Assert.All(results, result => Assert.All(result.Pages, page =>
        {
            Assert.Equal(PageOcrStatus.Completed, page.Ocr.Status);
            Assert.Contains(page.Words, word => word.Text == SyntheticDocuments.PoNumber);
        }));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"12 pages from 6 concurrent documents: peak images alive {renderer.PeakLiveImages}, peak concurrent OCR {engine.PeakConcurrent}, engines {TesseractOcrEngine.LiveEngineCount}");
        Assert.InRange(renderer.PeakLiveImages, 1, limit);
        Assert.InRange(engine.PeakConcurrent, 1, limit);
        Assert.InRange(TesseractOcrEngine.LiveEngineCount, 1, limit);
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Equal((0, 0, 0), PdfiumLibrary.LiveHandles);
    }

    [Fact]
    public async Task CancellationDuringRendering_StopsPromptlyAndReleasesEverything()
    {
        // Cheap to parse, expensive to rasterise (about 3 s at 300 DPI): exercises PDFium's pause callback.
        var path = _directory.WriteFile("heavy.pdf", HeavyDocuments.RenderHeavyPdf(RenderHeavyDraws));
        using var session = await TestComponents.CreateRenderer().OpenAsync(path, CancellationToken);

        var full = Stopwatch.StartNew();
        using (await session.RenderPageAsync(1, CancellationToken))
        {
        }

        full.Stop();

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var cancelled = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RenderPageAsync(1, cancellation.Token));
        cancelled.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"full render {full.ElapsedMilliseconds} ms, cancelled after {cancelled.ElapsedMilliseconds} ms");
        Assert.True(cancelled.Elapsed < full.Elapsed * 0.6, $"cancelled render took {cancelled.ElapsedMilliseconds} ms of {full.ElapsedMilliseconds} ms");
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Equal(1, PdfiumLibrary.LiveHandles.Documents); // the session itself is still open
        Assert.Equal(0, PdfiumLibrary.LiveHandles.Pages);
        Assert.Equal(0, PdfiumLibrary.LiveHandles.Bitmaps);

        // The session and PDFium remain usable.
        using var again = await session.RenderPageAsync(1, CancellationToken);
        Assert.NotNull(RasterInspection.DarkBounds(again));
    }

    [Fact]
    public async Task RenderTimeout_InterruptsRasterisation()
    {
        var path = _directory.WriteFile("heavy.pdf", HeavyDocuments.RenderHeavyPdf(RenderHeavyDraws * 2));
        using var session = await TestComponents.CreateRenderer(options => options.RenderTimeoutSeconds = 1).OpenAsync(path, CancellationToken);

        var timer = Stopwatch.StartNew();
        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => session.RenderPageAsync(1, CancellationToken));
        timer.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"render timeout (1 s limit) after {timer.ElapsedMilliseconds} ms");
        Assert.Equal(OcrErrorCode.Timeout, exception.Error);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3), $"took {timer.ElapsedMilliseconds} ms");
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Equal(0, PdfiumLibrary.LiveHandles.Pages);
    }

    /// <summary>
    /// Regression: content parsing (FPDF_LoadPage) cannot be interrupted, but it counts towards the time limit, and a
    /// page whose parsing alone exceeds the limit is not rasterised afterwards.
    /// </summary>
    [Fact]
    public async Task RenderTimeout_IncludesContentParsing()
    {
        var path = _directory.WriteFile("heavy.pdf", HeavyDocuments.VectorHeavyPdf(HeavyShapeCount * 2));
        using var session = await TestComponents.CreateRenderer(options => options.RenderTimeoutSeconds = 1).OpenAsync(path, CancellationToken);

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => session.RenderPageAsync(1, CancellationToken));

        Assert.Equal(OcrErrorCode.Timeout, exception.Error);
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Equal(0, PdfiumLibrary.LiveHandles.Pages);
    }

    [Fact]
    public async Task CancellationDuringOcr_StopsTheEngine_WhichIsReturnedUsable()
    {
        using var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1);
        using var dense = await RenderAsync(HeavyDocuments.DenseTextPdf());
        using var clean = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());
        await engine.RecognizeAsync(clean, CancellationToken); // create and warm the single engine

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var cancelled = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RecognizeAsync(dense, cancellation.Token));
        cancelled.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"OCR cancelled after {cancelled.ElapsedMilliseconds} ms (uninterrupted about 4-5 s)");
        Assert.True(cancelled.Elapsed < TimeSpan.FromSeconds(2.5), $"took {cancelled.ElapsedMilliseconds} ms");
        Assert.Equal(1, TesseractOcrEngine.LiveEngineCount);

        // The same pooled engine (pool size 1) recognises the next page correctly: no state leaked from the cancelled run.
        var result = await engine.RecognizeAsync(clean, CancellationToken);
        Assert.Contains(result.Words, word => word.Text == SyntheticDocuments.PoNumber);
        Assert.DoesNotContain(result.Words, word => word.Text == "Bracket" && word.Bounds.Top > clean.PixelHeight / 2);
        Assert.Equal(1, TesseractOcrEngine.LiveEngineCount);
    }

    [Fact]
    public async Task OcrTimeout_FailsWithTimeout_AndTheEngineStaysCorrect()
    {
        var options = new TesseractOptions { DataPath = OcrTestEnvironment.RequireTessData() };
        using var engine = TesseractEngine.Create(TesseractLibrary.GetOrLoad(null), options);
        using var dense = await RenderAsync(HeavyDocuments.DenseTextPdf());
        using var clean = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());
        var expected = engine.Recognize(clean, TimeSpan.FromMinutes(1), CancellationToken).Select(word => (word.Text, word.Bounds)).ToList();

        var timer = Stopwatch.StartNew();
        var exception = Assert.Throws<OcrProcessingException>(() => engine.Recognize(dense, TimeSpan.FromMilliseconds(400), CancellationToken));
        timer.Stop();

        Assert.Equal(OcrErrorCode.Timeout, exception.Error);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2.5), $"took {timer.ElapsedMilliseconds} ms");
        Assert.Equal(expected, engine.Recognize(clean, TimeSpan.FromMinutes(1), CancellationToken).Select(word => (word.Text, word.Bounds)).ToList());
    }

    [Fact]
    public async Task PoolExhaustion_QueuesCallers_CancelledWaitersDoNotLeakSlots()
    {
        using var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1);
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 150);
        using var dense = await RenderAsync(HeavyDocuments.DenseTextPdf(), dpi: 150);

        // One long call occupies the only engine; a waiter is cancelled while queued; four more callers queue up.
        var busy = engine.RecognizeAsync(dense, CancellationToken);
        using var waiterCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var cancelledWaiter = engine.RecognizeAsync(image, waiterCancellation.Token);
        var queued = Enumerable.Range(0, 4).Select(_ => engine.RecognizeAsync(image, CancellationToken)).ToList();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);
        await busy;
        var results = await Task.WhenAll(queued);

        Assert.All(results, result => Assert.Contains(result.Words, word => word.Text == SyntheticDocuments.PoNumber));
        Assert.Equal(1, TesseractOcrEngine.LiveEngineCount);

        // The slot released by the cancelled waiter is still available: a further call completes promptly.
        using var prompt = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await engine.RecognizeAsync(image, prompt.Token);
    }

    [Fact]
    public async Task RepeatedFailures_DoNotCorruptOrLeakEngines()
    {
        using var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1);
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 150);
        using var truncated = new TruncatedImage();

        for (var iteration = 0; iteration < 5; iteration++)
        {
            var invalid = await Assert.ThrowsAsync<OcrProcessingException>(() => engine.RecognizeAsync(truncated, CancellationToken));
            Assert.Equal(OcrErrorCode.InvalidImage, invalid.Error);

            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RecognizeAsync(image, cancelled.Token));

            var result = await engine.RecognizeAsync(image, CancellationToken);
            Assert.Contains(result.Words, word => word.Text == SyntheticDocuments.PoNumber);
        }

        Assert.Equal(1, TesseractOcrEngine.LiveEngineCount);
    }

    [Fact]
    public async Task EngineDisposedWhileARequestIsRunning_ReleasesTheEngineWhenTheRequestEnds()
    {
        using var dense = await RenderAsync(HeavyDocuments.DenseTextPdf(), dpi: 150);
        var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1);
        var running = engine.RecognizeAsync(dense, CancellationToken);
        await Task.Delay(200, CancellationToken);

        engine.Dispose(); // host shutdown while OCR is in progress
        await running; // the in-flight call completes normally (no ObjectDisposedException from the pool)

        Assert.Equal(0, TesseractOcrEngine.LiveEngineCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.RecognizeAsync(dense, CancellationToken));
    }

    [Fact]
    public async Task ImageDisposedTwiceOrConcurrently_IsFreedOnce()
    {
        var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 72);

        Parallel.For(0, 8, _ => image.Dispose());

        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Throws<ObjectDisposedException>(() => image.Pixels.Length);
    }

    public void Dispose() => _directory.Dispose();

    private static DocumentClassification ImageBased(int pageCount) => DocumentClassification.FromPages(
        Enumerable.Range(1, pageCount)
            .Select(number => new PageClassification(number, PageContentType.ImageBased, PageClassificationRule.FullPageImage, new PageContentEvidence(0, 0, 0, 0, 0, 0, 1, 1, 1, true, 0)))
            .ToList());

    private async Task<RenderedPageImage> RenderAsync(byte[] pdf, int dpi = 300)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        using var session = await TestComponents.CreateRenderer(options => options.Dpi = dpi).OpenAsync(path, CancellationToken);
        return await session.RenderPageAsync(1, CancellationToken);
    }

    /// <summary>Counts rendered images that are alive at the same time.</summary>
    private sealed class CountingRenderer(IPdfPageRenderer inner) : IPdfPageRenderer
    {
        private int _live;
        private int _peak;

        public int PeakLiveImages => Volatile.Read(ref _peak);

        public async Task<IPdfRenderingSession> OpenAsync(string filePath, CancellationToken cancellationToken) =>
            new Session(await inner.OpenAsync(filePath, cancellationToken), this);

        private void Opened()
        {
            var live = Interlocked.Increment(ref _live);
            int peak;
            while (live > (peak = Volatile.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, live, peak) != peak)
            {
            }
        }

        private void Closed() => Interlocked.Decrement(ref _live);

        private sealed class Session(IPdfRenderingSession inner, CountingRenderer owner) : IPdfRenderingSession
        {
            public int PageCount => inner.PageCount;

            public async Task<RenderedPageImage> RenderPageAsync(int pageNumber, CancellationToken cancellationToken)
            {
                var image = await inner.RenderPageAsync(pageNumber, cancellationToken);
                owner.Opened();
                return new Tracked(image, owner);
            }

            public void Dispose() => inner.Dispose();
        }

        private sealed class Tracked(RenderedPageImage inner, CountingRenderer owner)
            : RenderedPageImage(inner.PageNumber, inner.PixelWidth, inner.PixelHeight, inner.Stride, inner.Format, inner.Dpi, inner.PageWidthInPoints, inner.PageHeightInPoints)
        {
            private int _disposed;

            public override ReadOnlySpan<byte> Pixels => inner.Pixels;

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    inner.Dispose();
                    owner.Closed();
                }
            }
        }
    }

    /// <summary>Counts concurrent recognitions.</summary>
    private sealed class CountingEngine(IOcrEngine inner) : IOcrEngine
    {
        private int _current;
        private int _peak;

        public int PeakConcurrent => Volatile.Read(ref _peak);

        public async Task<OcrRecognitionResult> RecognizeAsync(RenderedPageImage image, CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _current);
            int peak;
            while (current > (peak = Volatile.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, current, peak) != peak)
            {
            }

            try
            {
                return await inner.RecognizeAsync(image, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }
    }

    private sealed class TruncatedImage() : RenderedPageImage(1, 100, 100, 100, RasterPixelFormat.Gray8, 300, 24, 24)
    {
        public override ReadOnlySpan<byte> Pixels => new byte[10];

        protected override void Dispose(bool disposing)
        {
        }
    }
}
