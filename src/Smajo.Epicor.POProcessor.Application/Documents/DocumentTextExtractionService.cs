using System.Buffers;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <inheritdoc />
/// <remarks>
/// Logging records only technical metadata (correlation id, size, page count, duration). File names and
/// document content are never logged.
/// </remarks>
public sealed partial class DocumentTextExtractionService : IDocumentTextExtractionService
{
    private const string PdfFileExtension = ".pdf";
    private const int CopyBufferSizeBytes = 81_920;

    private readonly PdfUploadValidator _validator;
    private readonly ITemporaryFileStore _temporaryFileStore;
    private readonly IPdfTextExtractor _pdfTextExtractor;
    private readonly IPdfPageClassifier _pageClassifier;
    private readonly IDocumentOcrProcessor _ocrProcessor;
    private readonly DocumentProcessingOptions _options;
    private readonly ILogger<DocumentTextExtractionService> _logger;

    public DocumentTextExtractionService(
        PdfUploadValidator validator,
        ITemporaryFileStore temporaryFileStore,
        IPdfTextExtractor pdfTextExtractor,
        IPdfPageClassifier pageClassifier,
        IDocumentOcrProcessor ocrProcessor,
        IOptions<DocumentProcessingOptions> options,
        ILogger<DocumentTextExtractionService> logger)
    {
        _validator = validator;
        _temporaryFileStore = temporaryFileStore;
        _pdfTextExtractor = pdfTextExtractor;
        _pageClassifier = pageClassifier;
        _ocrProcessor = ocrProcessor;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<DocumentTextExtractionResult> ExtractTextAsync(DocumentUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);

        var fileName = _validator.ValidateMetadata(upload);
        var documentId = Guid.NewGuid();
        var startedAt = Stopwatch.GetTimestamp();

        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["DocumentId"] = documentId });
        LogExtractionStarted(upload.Length);

        await using var temporaryFile = await _temporaryFileStore.CreateAsync(PdfFileExtension, cancellationToken);
        await CopyToTemporaryFileAsync(upload.Content, temporaryFile, cancellationToken);

        var (document, classification) = await ProcessWithTimeoutAsync(temporaryFile.Path, cancellationToken);

        LogExtractionCompleted(
            document.PageCount,
            document.HasExtractableText,
            classification.ContentType,
            document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Completed),
            document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Failed),
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return new DocumentTextExtractionResult(fileName, document, classification);
    }

    private DocumentClassification Classify(ExtractedDocument document, CancellationToken cancellationToken)
    {
        var pages = new List<PageClassification>(document.PageCount);
        foreach (var page in document.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pages.Add(_pageClassifier.Classify(page));
        }

        return DocumentClassification.FromPages(pages);
    }

    /// <summary>
    /// Extraction, classification and OCR share one time limit (<see cref="DocumentProcessingOptions.ProcessingTimeoutSeconds"/>).
    /// </summary>
    private async Task<(ExtractedDocument Document, DocumentClassification Classification)> ProcessWithTimeoutAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.ProcessingTimeout);

        try
        {
            var document = await _pdfTextExtractor.ExtractAsync(filePath, timeout.Token);
            var classification = Classify(document, timeout.Token);

            // Classification describes the PDF as delivered; OCR then adds words to the pages that need it.
            document = await _ocrProcessor.ProcessAsync(filePath, document, classification, timeout.Token);
            return (document, classification);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogExtractionTimedOut(_options.ProcessingTimeoutSeconds);
            throw new PdfExtractionException(
                PdfExtractionError.ProcessingTimeout,
                $"Processing exceeded the time limit of {_options.ProcessingTimeoutSeconds} seconds.");
        }
    }

    /// <summary>
    /// Copies the upload into the temporary file while verifying the PDF signature and the actual
    /// (not just the declared) size.
    /// </summary>
    private async Task CopyToTemporaryFileAsync(Stream source, ITemporaryFile temporaryFile, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(CopyBufferSizeBytes, PdfUploadValidator.SignatureSearchWindowBytes));
        try
        {
            await using var target = temporaryFile.OpenWrite();

            var headerLength = await source.ReadAtLeastAsync(
                buffer.AsMemory(0, PdfUploadValidator.SignatureSearchWindowBytes),
                PdfUploadValidator.SignatureSearchWindowBytes,
                throwOnEndOfStream: false,
                cancellationToken);

            _validator.ValidateSignature(buffer.AsSpan(0, headerLength));
            await target.WriteAsync(buffer.AsMemory(0, headerLength), cancellationToken);

            long totalBytes = headerLength;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, CopyBufferSizeBytes), cancellationToken)) > 0)
            {
                totalBytes += bytesRead;
                _validator.EnsureWithinSizeLimit(totalBytes);
                await target.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }

            await target.FlushAsync(cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "PDF text extraction started. Size: {SizeBytes} bytes")]
    private partial void LogExtractionStarted(long sizeBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "PDF text extraction completed. Pages: {PageCount}, HasText: {HasText}, Classification: {DocumentContentType}, OcrPages: {OcrPageCount}, OcrFailedPages: {OcrFailedPageCount}, Duration: {DurationMs} ms")]
    private partial void LogExtractionCompleted(int pageCount, bool hasText, DocumentContentType documentContentType, int ocrPageCount, int ocrFailedPageCount, double durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PDF text extraction exceeded the {TimeoutSeconds}s time limit")]
    private partial void LogExtractionTimedOut(int timeoutSeconds);
}
