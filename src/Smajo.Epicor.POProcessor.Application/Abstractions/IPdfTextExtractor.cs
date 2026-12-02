using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Extracts the embedded text layer from a PDF document, page by page.
/// </summary>
/// <remarks>
/// Implementations must run entirely in-process and must not send document content to any
/// external service. Implementation-specific (library) types must not leak through this contract.
/// </remarks>
public interface IPdfTextExtractor
{
    /// <summary>
    /// Extracts text and word-level bounding boxes from every page of the PDF at <paramref name="filePath"/>.
    /// </summary>
    /// <param name="filePath">Absolute path of a local PDF file. The caller owns the file.</param>
    /// <param name="cancellationToken">Cancels extraction; checked between pages.</param>
    /// <returns>The normalised extraction result, with pages in document order.</returns>
    /// <exception cref="PdfExtractionException">
    /// The file is missing, is not a readable PDF, is encrypted, has no pages or exceeds the page limit.
    /// </exception>
    /// <exception cref="OperationCanceledException">Extraction was cancelled.</exception>
    Task<ExtractedDocument> ExtractAsync(string filePath, CancellationToken cancellationToken);
}
