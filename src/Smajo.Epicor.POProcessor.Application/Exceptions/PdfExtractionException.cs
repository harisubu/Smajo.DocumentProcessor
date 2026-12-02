namespace Smajo.Epicor.POProcessor.Application.Exceptions;

/// <summary>
/// Reasons a PDF could not be processed.
/// </summary>
public enum PdfExtractionError
{
    /// <summary>The PDF file does not exist at the given path.</summary>
    FileNotFound = 1,

    /// <summary>The file is not a readable PDF (corrupted, truncated or not a PDF).</summary>
    InvalidPdf = 2,

    /// <summary>The PDF is encrypted or password protected.</summary>
    EncryptedPdf = 3,

    /// <summary>The PDF contains no pages.</summary>
    NoPages = 4,

    /// <summary>The PDF has more pages than the configured maximum.</summary>
    PageLimitExceeded = 5,

    /// <summary>Processing exceeded the configured time limit.</summary>
    ProcessingTimeout = 6,
}

/// <summary>
/// Raised when a PDF cannot be processed. The message is safe to show to API consumers and never
/// contains document content.
/// </summary>
public sealed class PdfExtractionException : Exception
{
    public PdfExtractionException(PdfExtractionError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>The failure category.</summary>
    public PdfExtractionError Error { get; }
}
