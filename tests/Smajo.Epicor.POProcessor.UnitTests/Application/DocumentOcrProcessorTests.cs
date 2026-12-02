using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>
/// Orchestration rules of the OCR pipeline with fake renderer and engine (the real ones are covered by the
/// Infrastructure and end-to-end tests): page selection, merging, failure isolation, limits and cancellation.
/// </summary>
public sealed class DocumentOcrProcessorTests
{
    private const string FilePath = "C:\\synthetic\\document.pdf";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TextBasedPages_AreNotRenderedOrRecognised()
    {
        var renderer = new FakeRenderer();
        var engine = new FakeEngine();
        var document = Document(Page(1, Pdf("Hello", 0.1, 0.1)));

        var result = await TestComponents.CreateOcrProcessor(renderer, engine)
            .ProcessAsync(FilePath, document, Classification(PageContentType.TextBased), CancellationToken);

        Assert.Same(document, result);
        Assert.Equal(0, renderer.OpenCount);
        Assert.Equal(0, engine.CallCount);
        Assert.Equal(PageOcrStatus.NotRequired, result.Pages[0].Ocr.Status);
    }

    [Fact]
    public async Task ImageBasedPage_GetsOcrWordsAndOcrMethod()
    {
        var engine = new FakeEngine(page => [Recognized("PO-4711", 0.10, 0.10), Recognized("ACME", 0.10, 0.20)]);

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        var page = Assert.Single(result.Pages);
        Assert.Equal(ExtractionMethod.Ocr, page.ExtractionMethod);
        Assert.Equal(ExtractionMethod.Ocr, result.ExtractionMethod);
        Assert.Equal(["PO-4711", "ACME"], page.Words.Select(word => word.Text));
        Assert.Equal("PO-4711\nACME", page.Text);
        Assert.All(page.Words, word => Assert.Equal(ExtractionMethod.Ocr, word.ExtractionMethod));
        Assert.Equal(PageOcrStatus.Completed, page.Ocr.Status);
        Assert.Equal(2, page.Ocr.AddedWordCount);
        Assert.Equal("eng", page.Ocr.Languages);
        Assert.Equal(0.9, page.Ocr.MeanConfidence!.Value, 9);
        Assert.Equal(new RasterImageInfo(FakeRenderer.Width, FakeRenderer.Height, 72, RasterPixelFormat.Gray8), page.Ocr.Raster);
    }

    [Fact]
    public async Task MixedPage_KeepsPdfWords_AddsNewOcrWords_AndDropsDuplicates()
    {
        var page = Page(1, Pdf("Invoice", 0.10, 0.10), Pdf("100", 0.10, 0.30));
        var engine = new FakeEngine(_ =>
        [
            Recognized("Invoice", 0.10, 0.10), // duplicate of the PDF word
            Recognized("100", 0.10, 0.50), // same value, different row: kept
            Recognized("Scanned", 0.10, 0.60),
        ]);

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine)
            .ProcessAsync(FilePath, Document(page), Classification(PageContentType.MixedContent), CancellationToken);

        var processed = Assert.Single(result.Pages);
        Assert.Equal(["Invoice", "100", "100", "Scanned"], processed.Words.Select(word => word.Text));
        Assert.Equal(
            [ExtractionMethod.PdfText, ExtractionMethod.PdfText, ExtractionMethod.Ocr, ExtractionMethod.Ocr],
            processed.Words.Select(word => word.ExtractionMethod));
        Assert.Equal(ExtractionMethod.PdfText, processed.ExtractionMethod);
        Assert.Equal([ExtractionMethod.PdfText, ExtractionMethod.Ocr], processed.ExtractionMethods);
        Assert.Equal((3, 2, 1), (processed.Ocr.RecognizedWordCount, processed.Ocr.AddedWordCount, processed.Ocr.DuplicateWordCount));
    }

    [Fact]
    public async Task FailureOnOnePage_IsRecorded_AndOtherPagesAreProcessed()
    {
        var renderer = new FakeRenderer(failOnPage: 2, error: OcrErrorCode.RenderingFailed);
        var engine = new FakeEngine(_ => [Recognized("Text", 0.1, 0.1)]);
        var document = Document(Page(1), Page(2, Pdf("Kept", 0.1, 0.1)), Page(3));

        var result = await TestComponents.CreateOcrProcessor(renderer, engine)
            .ProcessAsync(FilePath, document, Classification(PageContentType.ImageBased, PageContentType.ImageBased, PageContentType.ImageBased), CancellationToken);

        Assert.Equal([PageOcrStatus.Completed, PageOcrStatus.Failed, PageOcrStatus.Completed], result.Pages.Select(page => page.Ocr.Status));
        Assert.Equal(OcrErrorCode.RenderingFailed, result.Pages[1].Ocr.ErrorCode);
        Assert.Equal("Kept", Assert.Single(result.Pages[1].Words).Text); // PDF text of the failed page is kept
        Assert.True(result.HasOcrFailures);
        Assert.Equal(0, renderer.LiveImages);
    }

    [Theory]
    [InlineData(OcrErrorCode.Timeout)]
    [InlineData(OcrErrorCode.RecognitionFailed)]
    [InlineData(OcrErrorCode.InvalidImage)]
    public async Task EngineFailure_IsRecordedOnThePage(OcrErrorCode error)
    {
        var renderer = new FakeRenderer();
        var engine = new FakeEngine(_ => throw new OcrProcessingException(error, "synthetic"));

        var result = await TestComponents.CreateOcrProcessor(renderer, engine)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        var ocr = result.Pages[0].Ocr;
        Assert.Equal(PageOcrStatus.Failed, ocr.Status);
        Assert.Equal(error, ocr.ErrorCode);
        Assert.NotNull(ocr.Raster);
        Assert.Empty(result.Pages[0].Words); // no silent "successful empty" page: the status says Failed
        Assert.Equal(0, renderer.LiveImages);
    }

    [Theory]
    [InlineData(OcrErrorCode.EngineUnavailable)]
    [InlineData(OcrErrorCode.LanguageDataMissing)]
    public async Task EnvironmentError_FailsTheWholeDocument(OcrErrorCode error)
    {
        var renderer = new FakeRenderer();
        var engine = new FakeEngine(_ => throw new OcrProcessingException(error, "synthetic"));

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => TestComponents.CreateOcrProcessor(renderer, engine)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken));

        Assert.Equal(error, exception.Error);
        Assert.Equal(0, renderer.LiveImages);
        Assert.True(renderer.SessionDisposed);
    }

    [Fact]
    public async Task RendererUnavailable_FailsTheWholeDocument()
    {
        var renderer = new FakeRenderer(openError: OcrErrorCode.RendererUnavailable);

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => TestComponents.CreateOcrProcessor(renderer, new FakeEngine())
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken));

        Assert.Equal(OcrErrorCode.RendererUnavailable, exception.Error);
    }

    [Fact]
    public async Task DocumentTheRendererCannotOpen_FailsOcrPagesButKeepsTheDocument()
    {
        var renderer = new FakeRenderer(openError: OcrErrorCode.RenderingFailed);
        var document = Document(Page(1, Pdf("Digital", 0.1, 0.1)), Page(2));

        var result = await TestComponents.CreateOcrProcessor(renderer, new FakeEngine())
            .ProcessAsync(FilePath, document, Classification(PageContentType.TextBased, PageContentType.ImageBased), CancellationToken);

        Assert.Equal(PageOcrStatus.NotRequired, result.Pages[0].Ocr.Status);
        Assert.Equal(OcrErrorCode.RenderingFailed, result.Pages[1].Ocr.ErrorCode);
    }

    [Fact]
    public async Task OcrDisabled_MarksPagesAsSkipped()
    {
        var renderer = new FakeRenderer();

        var result = await TestComponents.CreateOcrProcessor(renderer, new FakeEngine(), ocr => ocr.Enabled = false)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        Assert.Equal(PageOcrStatus.Skipped, result.Pages[0].Ocr.Status);
        Assert.Equal(0, renderer.OpenCount);
    }

    [Fact]
    public async Task ConfiguredContentTypes_SelectThePages()
    {
        var engine = new FakeEngine(_ => []);

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine, ocr => ocr.PageContentTypes = [PageContentType.Unknown])
            .ProcessAsync(FilePath, Document(Page(1), Page(2)), Classification(PageContentType.ImageBased, PageContentType.Unknown), CancellationToken);

        Assert.Equal([PageOcrStatus.NotRequired, PageOcrStatus.Completed], result.Pages.Select(page => page.Ocr.Status));
        Assert.Equal(1, engine.CallCount);
    }

    [Fact]
    public async Task DocumentPixelBudget_StopsFurtherPages()
    {
        var renderer = new FakeRenderer();
        var pixelsPerPage = (long)FakeRenderer.Width * FakeRenderer.Height;

        var result = await TestComponents.CreateOcrProcessor(
                renderer,
                new FakeEngine(_ => []),
                configureRendering: rendering =>
                {
                    rendering.Dpi = 72;
                    rendering.MaxPixelsPerPage = pixelsPerPage;
                    rendering.MaxPixelsPerDocument = pixelsPerPage + 1;
                })
            .ProcessAsync(FilePath, Document(Page(1), Page(2)), Classification(PageContentType.ImageBased, PageContentType.ImageBased), CancellationToken);

        Assert.Equal(PageOcrStatus.Completed, result.Pages[0].Ocr.Status);
        Assert.Equal(OcrErrorCode.DocumentPixelLimitExceeded, result.Pages[1].Ocr.ErrorCode);
        Assert.Equal(1, renderer.RenderCount);
    }

    [Fact]
    public async Task RendererAndExtractorDisagreeingOnPageSize_FailsThePage()
    {
        var renderer = new FakeRenderer(pageWidthInPoints: 612);

        var result = await TestComponents.CreateOcrProcessor(renderer, new FakeEngine())
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        Assert.Equal(OcrErrorCode.PageGeometryMismatch, result.Pages[0].Ocr.ErrorCode);
    }

    [Fact]
    public async Task MinimumWordConfidence_FiltersLowConfidenceWords()
    {
        var engine = new FakeEngine(_ => [Recognized("Good", 0.1, 0.1, 0.95), Recognized("Noise", 0.1, 0.3, 0.2)]);

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine, ocr => ocr.MinimumWordConfidence = 0.5)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        Assert.Equal("Good", Assert.Single(result.Pages[0].Words).Text);
        Assert.Equal((2, 1), (result.Pages[0].Ocr.RecognizedWordCount, result.Pages[0].Ocr.AddedWordCount));
    }

    [Fact]
    public async Task LowConfidenceWords_AreKeptByDefault()
    {
        var engine = new FakeEngine(_ => [Recognized("Faint", 0.1, 0.1, 0.03), Recognized("Clear", 0.1, 0.3, 0.97)]);

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine)
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        Assert.Equal(["Faint", "Clear"], result.Pages[0].Words.Select(word => word.Text));
    }

    [Fact]
    public async Task EngineConfidence_StaysWithItsWordAfterMergingAndReordering()
    {
        // The engine returns words bottom-up; reading order reverses them. PDF text has no confidence.
        var engine = new FakeEngine(_ => [Recognized("Third", 0.1, 0.7, 0.33), Recognized("Second", 0.1, 0.5, 0.22), Recognized("First", 0.1, 0.3, 0.11)]);
        var page = Page(1, Pdf("Digital", 0.1, 0.1));

        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), engine)
            .ProcessAsync(FilePath, Document(page), Classification(PageContentType.MixedContent), CancellationToken);

        var words = result.Pages[0].Words;
        Assert.Equal(["Digital", "First", "Second", "Third"], words.Select(word => word.Text));
        Assert.Equal([null, 0.11, 0.22, 0.33], words.Select(word => word.Confidence));
        Assert.Equal(0.22, result.Pages[0].Ocr.MeanConfidence!.Value, 9); // engine confidence only, no business scoring
    }

    [Fact]
    public async Task OcrReturningNoWords_IsCompletedNotFailed()
    {
        var result = await TestComponents.CreateOcrProcessor(new FakeRenderer(), new FakeEngine(_ => []))
            .ProcessAsync(FilePath, Document(Page(1)), Classification(PageContentType.ImageBased), CancellationToken);

        var ocr = result.Pages[0].Ocr;
        Assert.Equal(PageOcrStatus.Completed, ocr.Status);
        Assert.Equal((0, 0, 0), (ocr.RecognizedWordCount, ocr.AddedWordCount, ocr.DuplicateWordCount));
        Assert.Null(ocr.MeanConfidence);
        Assert.False(result.HasOcrFailures);
    }

    [Fact]
    public async Task Cancellation_AbortsTheDocumentAndReleasesResources()
    {
        using var cancellation = new CancellationTokenSource();
        var renderer = new FakeRenderer();
        var engine = new FakeEngine(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestComponents.CreateOcrProcessor(renderer, engine)
            .ProcessAsync(FilePath, Document(Page(1), Page(2)), Classification(PageContentType.ImageBased, PageContentType.ImageBased), cancellation.Token));

        Assert.Equal(0, renderer.LiveImages);
        Assert.True(renderer.SessionDisposed);
    }

    private static ExtractedDocument Document(params ExtractedPage[] pages) => new(pages, ExtractionMethod.PdfText);

    private static ExtractedPage Page(int number, params ExtractedWord[] words) =>
        new(number, PageGeometry.Unrotated(FakeRenderer.Width, FakeRenderer.Height), string.Join(' ', words.Select(word => word.Text)), words, PageGraphics.None, ExtractionMethod.PdfText);

    private static ExtractedWord Pdf(string text, double x, double y) =>
        new(text, x * FakeRenderer.Width, (1 - y - 0.02) * FakeRenderer.Height, 0.1 * FakeRenderer.Width, 0.02 * FakeRenderer.Height,
            normalized: new NormalizedBoundingBox(x, y, 0.1, 0.02, false));

    private static OcrRecognizedWord Recognized(string text, double x, double y, double confidence = 0.9) =>
        new(text, new PixelBoundingBox((int)(x * FakeRenderer.Width), (int)(y * FakeRenderer.Height), (int)(0.1 * FakeRenderer.Width), (int)(0.02 * FakeRenderer.Height)), confidence, 0, 0);

    private static DocumentClassification Classification(params PageContentType[] types) =>
        DocumentClassification.FromPages(types.Select((type, index) => new PageClassification(index + 1, type, Rule(type), NoEvidence)).ToList());

    private static PageContentEvidence NoEvidence { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, true, 0);

    private static PageClassificationRule Rule(PageContentType type) => type switch
    {
        PageContentType.TextBased => PageClassificationRule.TextOnly,
        PageContentType.ImageBased => PageClassificationRule.FullPageImage,
        PageContentType.MixedContent => PageClassificationRule.TextWithSignificantImages,
        PageContentType.Empty => PageClassificationRule.NoContent,
        _ => PageClassificationRule.ContentInspectionIncomplete,
    };

    private sealed class FakeRenderer(int? failOnPage = null, OcrErrorCode error = OcrErrorCode.RenderingFailed, OcrErrorCode? openError = null, double pageWidthInPoints = FakeRenderer.Width) : IPdfPageRenderer
    {
        public const int Width = 600;
        public const int Height = 800;

        private int _liveImages;

        public int? FailOnPage { get; } = failOnPage;

        public OcrErrorCode Error { get; } = error;

        public double PageWidthInPoints { get; } = pageWidthInPoints;

        public int OpenCount { get; private set; }

        public int RenderCount { get; private set; }

        public bool SessionDisposed { get; private set; }

        public int LiveImages => _liveImages;

        public Task<IPdfRenderingSession> OpenAsync(string filePath, CancellationToken cancellationToken)
        {
            OpenCount++;
            if (openError is { } code)
            {
                throw new OcrProcessingException(code, "synthetic");
            }

            return Task.FromResult<IPdfRenderingSession>(new Session(this));
        }

        private sealed class Session(FakeRenderer owner) : IPdfRenderingSession
        {
            public int PageCount => 10;

            public Task<RenderedPageImage> RenderPageAsync(int pageNumber, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                owner.RenderCount++;
                if (pageNumber == owner.FailOnPage)
                {
                    throw new OcrProcessingException(owner.Error, "synthetic");
                }

                Interlocked.Increment(ref owner._liveImages);
                return Task.FromResult<RenderedPageImage>(new Image(owner, pageNumber));
            }

            public void Dispose() => owner.SessionDisposed = true;
        }

        private sealed class Image(FakeRenderer owner, int pageNumber)
            : RenderedPageImage(pageNumber, Width, Height, Width, RasterPixelFormat.Gray8, 72, owner.PageWidthInPoints, Height)
        {
            private readonly byte[] _pixels = new byte[Width * Height];

            public override ReadOnlySpan<byte> Pixels => _pixels;

            protected override void Dispose(bool disposing) => Interlocked.Decrement(ref owner._liveImages);
        }
    }

    private sealed class FakeEngine(Func<int, IReadOnlyList<OcrRecognizedWord>>? recognize = null) : IOcrEngine
    {
        public int CallCount { get; private set; }

        public Task<OcrRecognitionResult> RecognizeAsync(RenderedPageImage image, CancellationToken cancellationToken)
        {
            CallCount++;
            var words = recognize?.Invoke(image.PageNumber) ?? [];
            return Task.FromResult(new OcrRecognitionResult(words, "eng"));
        }
    }
}
