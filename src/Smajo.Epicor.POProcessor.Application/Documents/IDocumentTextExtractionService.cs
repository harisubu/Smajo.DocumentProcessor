using Smajo.Epicor.POProcessor.Application.Exceptions;

namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// Use case: validate an uploaded PDF and extract its text layer.
/// </summary>
public interface IDocumentTextExtractionService
{
    /// <summary>
    /// Validates <paramref name="upload"/>, stores it in a private temporary file, extracts the text of every page
    /// and deletes the temporary file.
    /// </summary>
    /// <exception cref="DocumentValidationException">The upload is not an acceptable PDF.</exception>
    /// <exception cref="PdfExtractionException">The PDF could not be processed.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled the operation.</exception>
    Task<DocumentTextExtractionResult> ExtractTextAsync(DocumentUpload upload, CancellationToken cancellationToken);
}
