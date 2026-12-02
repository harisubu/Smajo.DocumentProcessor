using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Ocr;

/// <summary>
/// Adds OCR words to the pages of an extracted document whose classification calls for OCR.
/// </summary>
public interface IDocumentOcrProcessor
{
    /// <summary>
    /// Renders and recognises the pages selected by <see cref="OcrProcessingOptions.PageContentTypes"/>, merges the OCR
    /// words with the existing PDF-text words and returns the updated document. Other pages are returned unchanged.
    /// </summary>
    /// <exception cref="OcrProcessingException">An environment error (renderer, engine or language data unavailable).</exception>
    /// <exception cref="OperationCanceledException">Processing was cancelled or timed out.</exception>
    Task<ExtractedDocument> ProcessAsync(
        string filePath,
        ExtractedDocument document,
        DocumentClassification classification,
        CancellationToken cancellationToken);
}

/// <inheritdoc />
/// <remarks>
/// <para>
/// Pages are processed <b>sequentially</b>, so at most one bitmap per document exists at any time; each bitmap is
/// disposed as soon as recognition finishes. <see cref="OcrConcurrencyLimiter"/> additionally bounds the pages in
/// flight across concurrent requests.
/// </para>
/// <para>
/// Failure model: page-level failures (rendering, limits, recognition, per-page timeout) are recorded on the page as
/// <see cref="PageOcrStatus.Failed"/> with an <see cref="OcrErrorCode"/>, its PDF-text words are kept and the other pages
/// continue, so the response can be partial (<see cref="ExtractedDocument.HasOcrFailures"/>). Environment failures and
/// cancellation (including the document processing timeout) abort the whole document.
/// </para>
/// <para>Logs contain page numbers, sizes, counts, durations and error codes only, never recognised text.</para>
/// </remarks>
public sealed partial class DocumentOcrProcessor : IDocumentOcrProcessor
{
    private readonly IPdfPageRenderer _renderer;
    private readonly IOcrEngine _ocrEngine;
    private readonly OcrWordMapper _wordMapper;
    private readonly OcrDuplicateDetector _duplicateDetector;
    private readonly IReadingOrderStrategy _readingOrderStrategy;
    private readonly OcrConcurrencyLimiter _limiter;
    private readonly OcrProcessingOptions _options;
    private readonly PageRenderingOptions _renderingOptions;
    private readonly ILogger<DocumentOcrProcessor> _logger;

    public DocumentOcrProcessor(
        IPdfPageRenderer renderer,
        IOcrEngine ocrEngine,
        OcrWordMapper wordMapper,
        OcrDuplicateDetector duplicateDetector,
        IReadingOrderStrategy readingOrderStrategy,
        OcrConcurrencyLimiter limiter,
        IOptions<OcrProcessingOptions> options,
        IOptions<PageRenderingOptions> renderingOptions,
        ILogger<DocumentOcrProcessor> logger)
    {
        _renderer = renderer;
        _ocrEngine = ocrEngine;
        _wordMapper = wordMapper;
        _duplicateDetector = duplicateDetector;
        _readingOrderStrategy = readingOrderStrategy;
        _limiter = limiter;
        _options = options.Value;
        _renderingOptions = renderingOptions.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ExtractedDocument> ProcessAsync(
        string filePath,
        ExtractedDocument document,
        DocumentClassification classification,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(classification);

        var contentTypes = classification.Pages.ToDictionary(page => page.PageNumber, page => page.ContentType);
        var targets = document.Pages
            .Where(page => contentTypes.TryGetValue(page.PageNumber, out var type) && _options.PageContentTypes.Contains(type))
            .Select(page => page.PageNumber)
            .ToHashSet();

        if (targets.Count == 0)
        {
            return document;
        }

        if (!_options.Enabled)
        {
            LogOcrDisabled(targets.Count);
            return document.WithPages(document.Pages.Select(page => targets.Contains(page.PageNumber) ? WithOcr(page, PageOcrResult.Skipped) : page).ToList());
        }

        var pages = new List<ExtractedPage>(document.PageCount);
        IPdfRenderingSession? session = null;
        OcrErrorCode? openFailure = null;
        try
        {
            try
            {
                session = await _renderer.OpenAsync(filePath, cancellationToken);
            }
            catch (OcrProcessingException exception) when (!exception.IsEnvironmentError)
            {
                // PdfPig could read the document but PDFium cannot: keep the PDF text, fail OCR for the target pages.
                openFailure = exception.Error;
                LogOpenFailed(exception.Error);
            }

            long pixelsRendered = 0;
            foreach (var page in document.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!targets.Contains(page.PageNumber))
                {
                    pages.Add(page);
                    continue;
                }

                if (session is null)
                {
                    pages.Add(WithOcr(page, PageOcrResult.Failed(openFailure!.Value, null, 0)));
                    continue;
                }

                var (processed, pixels) = await ProcessPageAsync(session, page, pixelsRendered, cancellationToken);
                pixelsRendered += pixels;
                pages.Add(processed);
            }
        }
        finally
        {
            session?.Dispose();
        }

        return document.WithPages(pages);
    }

    private async Task<(ExtractedPage Page, long Pixels)> ProcessPageAsync(
        IPdfRenderingSession session,
        ExtractedPage page,
        long pixelsRendered,
        CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        RasterImageInfo? raster = null;
        try
        {
            var plan = RenderSizeCalculator.Calculate(page.Width, page.Height, _renderingOptions);
            if (pixelsRendered + plan.PixelCount > _renderingOptions.MaxPixelsPerDocument)
            {
                throw new OcrProcessingException(OcrErrorCode.DocumentPixelLimitExceeded, "The document pixel budget is exhausted.");
            }

            using var lease = await _limiter.AcquireAsync(cancellationToken);
            using var image = await session.RenderPageAsync(page.PageNumber, cancellationToken);
            raster = image.Info;
            var pixels = (long)image.PixelWidth * image.PixelHeight;

            if (Math.Abs(image.PageWidthInPoints - page.Width) > _options.PageSizeTolerancePoints
                || Math.Abs(image.PageHeightInPoints - page.Height) > _options.PageSizeTolerancePoints)
            {
                throw new OcrProcessingException(OcrErrorCode.PageGeometryMismatch, "The renderer and the text extractor disagree about the page size.");
            }

            var recognition = await _ocrEngine.RecognizeAsync(image, cancellationToken);
            var result = Merge(page, recognition, image, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            LogPageCompleted(
                page.PageNumber,
                image.PixelWidth,
                image.PixelHeight,
                image.Dpi,
                result.Ocr.RecognizedWordCount,
                result.Ocr.AddedWordCount,
                result.Ocr.DuplicateWordCount,
                result.Ocr.DurationMilliseconds);
            return (result, pixels);
        }
        catch (OcrProcessingException exception) when (!exception.IsEnvironmentError)
        {
            var duration = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            LogPageFailed(page.PageNumber, exception.Error, duration);
            return (WithOcr(page, PageOcrResult.Failed(exception.Error, raster, duration)), raster is null ? 0 : (long)raster.PixelWidth * raster.PixelHeight);
        }
    }

    private ExtractedPage Merge(ExtractedPage page, OcrRecognitionResult recognition, RenderedPageImage image, double durationMilliseconds)
    {
        var mapped = _wordMapper.Map(recognition.Words, image.PixelWidth, image.PixelHeight, page.Geometry);
        var confident = mapped.Where(word => (word.Confidence ?? 1) >= _options.MinimumWordConfidence).ToList();
        var filtered = _duplicateDetector.Filter(page.Words, confident);

        var arranged = _readingOrderStrategy.Arrange([.. page.Words, .. filtered.Kept]);
        var confidences = mapped.Where(word => word.Confidence.HasValue).Select(word => word.Confidence!.Value).ToList();

        var outcome = PageOcrResult.Completed(
            image.Info,
            recognition.Languages,
            mapped.Count,
            filtered.Kept.Count,
            filtered.DuplicateCount,
            confidences.Count > 0 ? confidences.Average() : null,
            durationMilliseconds);

        var method = arranged.Words.All(word => word.ExtractionMethod == ExtractionMethod.Ocr) ? ExtractionMethod.Ocr : ExtractionMethod.PdfText;
        return new ExtractedPage(page.PageNumber, page.Geometry, arranged.Text, arranged.Words, page.Graphics, method, outcome);
    }

    private static ExtractedPage WithOcr(ExtractedPage page, PageOcrResult ocr) =>
        new(page.PageNumber, page.Geometry, page.Text, page.Words, page.Graphics, page.ExtractionMethod, ocr);

    [LoggerMessage(Level = LogLevel.Information, Message = "OCR is disabled; {PageCount} page(s) that need OCR are marked as skipped")]
    private partial void LogOcrDisabled(int pageCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The renderer could not open the document ({ErrorCode}); OCR pages are marked as failed")]
    private partial void LogOpenFailed(OcrErrorCode errorCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "OCR page {PageNumber} completed. Image: {PixelWidth}x{PixelHeight} px at {Dpi:F0} DPI, Recognised: {RecognizedWords}, Added: {AddedWords}, Duplicates: {DuplicateWords}, Duration: {DurationMs:F0} ms")]
    private partial void LogPageCompleted(int pageNumber, int pixelWidth, int pixelHeight, double dpi, int recognizedWords, int addedWords, int duplicateWords, double durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OCR page {PageNumber} failed ({ErrorCode}) after {DurationMs:F0} ms")]
    private partial void LogPageFailed(int pageNumber, OcrErrorCode errorCode, double durationMs);
}
