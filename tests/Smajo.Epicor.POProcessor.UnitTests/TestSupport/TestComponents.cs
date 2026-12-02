using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Classification;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

/// <summary>Builds real (non-mocked) components for tests.</summary>
internal static class TestComponents
{
    public static PdfPigTextExtractor CreateExtractor(Action<DocumentProcessingOptions>? configure = null) =>
        new(
            new LineBasedReadingOrderStrategy(),
            new PageCoordinateNormalizer(),
            TestOptions.DocumentProcessing(configure),
            NullLogger<PdfPigTextExtractor>.Instance);

    public static RuleBasedPageClassifier CreateClassifier(Action<PageClassificationOptions>? configure = null)
    {
        var options = new PageClassificationOptions();
        configure?.Invoke(options);
        return new RuleBasedPageClassifier(new PageContentEvidenceCalculator(), Options.Create(options));
    }

    public static PageRenderingOptions RenderingOptions(Action<PageRenderingOptions>? configure = null)
    {
        var options = new PageRenderingOptions();
        configure?.Invoke(options);
        return options;
    }

    public static OcrProcessingOptions OcrOptions(Action<OcrProcessingOptions>? configure = null)
    {
        var options = new OcrProcessingOptions { PageContentTypes = [.. OcrProcessingOptions.DefaultPageContentTypes] };
        configure?.Invoke(options);
        return options;
    }

    public static PdfiumPageRenderer CreateRenderer(Action<PageRenderingOptions>? configure = null) =>
        new(Options.Create(RenderingOptions(configure)), Options.Create(new PdfiumOptions()), NullLogger<PdfiumPageRenderer>.Instance);

    /// <summary>The real Tesseract engine; skips the test when no language data is configured.</summary>
    public static TesseractOcrEngine CreateOcrEngine(Action<TesseractOptions>? configure = null, int maxConcurrentPages = 2)
    {
        var options = new TesseractOptions { DataPath = OcrTestEnvironment.RequireTessData() };
        configure?.Invoke(options);
        return new TesseractOcrEngine(
            Options.Create(options),
            Options.Create(OcrOptions(ocr => ocr.MaxConcurrentPages = maxConcurrentPages)),
            NullLogger<TesseractOcrEngine>.Instance);
    }

    public static DocumentOcrProcessor CreateOcrProcessor(
        IPdfPageRenderer renderer,
        IOcrEngine engine,
        Action<OcrProcessingOptions>? configureOcr = null,
        Action<PageRenderingOptions>? configureRendering = null)
    {
        var ocrOptions = Options.Create(OcrOptions(configureOcr));
        return new DocumentOcrProcessor(
            renderer,
            engine,
            new OcrWordMapper(new PageCoordinateNormalizer()),
            new OcrDuplicateDetector(ocrOptions),
            new LineBasedReadingOrderStrategy(),
            new OcrConcurrencyLimiter(ocrOptions),
            ocrOptions,
            Options.Create(RenderingOptions(configureRendering)),
            NullLogger<DocumentOcrProcessor>.Instance);
    }

    /// <summary>An OCR processor that leaves documents unchanged (for tests of the text-only pipeline).</summary>
    public static IDocumentOcrProcessor NoOcr { get; } = new PassThroughOcrProcessor();

    private sealed class PassThroughOcrProcessor : IDocumentOcrProcessor
    {
        public Task<ExtractedDocument> ProcessAsync(
            string filePath, ExtractedDocument document, DocumentClassification classification, CancellationToken cancellationToken) =>
            Task.FromResult(document);
    }
}
