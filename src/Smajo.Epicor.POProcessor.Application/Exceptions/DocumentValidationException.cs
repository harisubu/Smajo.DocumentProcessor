namespace Smajo.Epicor.POProcessor.Application.Exceptions;

/// <summary>
/// Reasons an uploaded document is rejected before processing.
/// </summary>
public enum DocumentValidationError
{
    /// <summary>No file name was supplied.</summary>
    MissingFileName = 1,

    /// <summary>The file has no content.</summary>
    EmptyFile = 2,

    /// <summary>The file is larger than the configured maximum.</summary>
    FileTooLarge = 3,

    /// <summary>The file extension is not allowed.</summary>
    UnsupportedFileExtension = 4,

    /// <summary>The declared content type is not allowed.</summary>
    UnsupportedContentType = 5,

    /// <summary>The file content does not start with a PDF header.</summary>
    InvalidFileSignature = 6,
}

/// <summary>
/// Raised when an uploaded document fails validation. The message is safe to show to API consumers.
/// </summary>
public sealed class DocumentValidationException : Exception
{
    public DocumentValidationException(DocumentValidationError error, string message)
        : base(message)
    {
        Error = error;
    }

    /// <summary>The validation failure category.</summary>
    public DocumentValidationError Error { get; }
}
