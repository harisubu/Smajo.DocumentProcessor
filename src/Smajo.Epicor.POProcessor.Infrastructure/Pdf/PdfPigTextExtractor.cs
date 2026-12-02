using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace Smajo.Epicor.POProcessor.Infrastructure.Pdf;

/// <summary>
/// Extracts the embedded text layer of a PDF using PdfPig (Apache-2.0). Runs fully in-process.
/// </summary>
/// <remarks>
/// <para>
/// Opens the document, enforces document limits and maps parser failures. Per-page mapping (geometry,
/// words, images, normalised coordinates) is done by <see cref="PdfPigPageReader"/>. Coordinates are in
/// PdfPig's visible-page space: CropBox-relative, rotation applied, bottom-left origin, points.
/// </para>
/// <para>PdfPig types never leave the Infrastructure layer.</para>
/// </remarks>
public sealed partial class PdfPigTextExtractor : IPdfTextExtractor
{
    /// <summary>
    /// Lenient parsing tolerates the minor structural defects common in generated PDFs; missing fonts are
    /// skipped so a single bad font does not fail the whole document.
    /// </summary>
    private static readonly ParsingOptions PdfParsingOptions = new()
    {
        UseLenientParsing = true,
        SkipMissingFonts = true,
        ClipPaths = false,
    };

    private readonly PdfPigPageReader _pageReader;
    private readonly DocumentProcessingOptions _options;
    private readonly ILogger<PdfPigTextExtractor> _logger;

    public PdfPigTextExtractor(
        IReadingOrderStrategy readingOrderStrategy,
        ICoordinateNormalizer coordinateNormalizer,
        IOptions<DocumentProcessingOptions> options,
        ILogger<PdfPigTextExtractor> logger)
    {
        _pageReader = new PdfPigPageReader(readingOrderStrategy, coordinateNormalizer, logger);
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<ExtractedDocument> ExtractAsync(string filePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        // PdfPig is synchronous and CPU-bound; run it off the caller's thread. Cancellation is observed between pages.
        return Task.Run(() => Extract(filePath, cancellationToken), cancellationToken);
    }

    private ExtractedDocument Extract(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(filePath))
        {
            throw FileNotFound(null);
        }

        try
        {
            using var document = PdfDocument.Open(filePath, PdfParsingOptions);

            var pageCount = document.NumberOfPages;
            if (pageCount == 0)
            {
                throw new PdfExtractionException(PdfExtractionError.NoPages, "The PDF document contains no pages.");
            }

            if (pageCount > _options.MaxPageCount)
            {
                throw new PdfExtractionException(
                    PdfExtractionError.PageLimitExceeded,
                    $"The PDF document has {pageCount} pages; the maximum is {_options.MaxPageCount}.");
            }

            var pages = new List<ExtractedPage>(pageCount);
            for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pages.Add(_pageReader.Read(document.GetPage(pageNumber)));
            }

            return new ExtractedDocument(pages, ExtractionMethod.PdfText);
        }
        catch (Exception exception) when (exception is PdfExtractionException or OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw FileNotFound(exception);
        }
        catch (PdfDocumentEncryptedException exception)
        {
            throw new PdfExtractionException(
                PdfExtractionError.EncryptedPdf,
                "The PDF document is encrypted or password protected.",
                exception);
        }
        catch (UnauthorizedAccessException)
        {
            // A storage permission problem is an infrastructure fault, not an invalid document.
            // Other IOExceptions (for example EndOfStreamException on truncated files) are treated as invalid PDFs below.
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Only the exception type is logged: parser messages can contain fragments of document content.
            LogInvalidPdf(exception.GetType().Name);
            throw new PdfExtractionException(
                PdfExtractionError.InvalidPdf,
                "The file is not a valid PDF document or is corrupted.",
                exception);
        }
    }

    private static PdfExtractionException FileNotFound(Exception? innerException) =>
        new(PdfExtractionError.FileNotFound, "The PDF file was not found.", innerException);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PDF could not be parsed ({ExceptionType})")]
    private partial void LogInvalidPdf(string exceptionType);
}
