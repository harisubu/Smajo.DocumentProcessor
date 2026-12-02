using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Exceptions;

namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// Validates uploaded PDF documents. The client-supplied file name and content type are treated as
/// untrusted hints; the file signature is always checked against the actual content.
/// </summary>
public sealed class PdfUploadValidator
{
    /// <summary>
    /// The PDF specification allows the <c>%PDF-</c> header to appear anywhere in the first 1024 bytes.
    /// </summary>
    public const int SignatureSearchWindowBytes = 1024;

    /// <summary>Maximum length of a file name returned to clients.</summary>
    public const int MaxFileNameLength = 255;

    private readonly DocumentProcessingOptions _options;

    public PdfUploadValidator(IOptions<DocumentProcessingOptions> options)
    {
        _options = options.Value;
    }

    /// <summary>The PDF file header signature (<c>%PDF-</c>).</summary>
    public static ReadOnlySpan<byte> PdfSignature => "%PDF-"u8;

    /// <summary>
    /// Validates the declared metadata of an upload and returns a sanitised file name.
    /// </summary>
    /// <exception cref="DocumentValidationException">The upload metadata is not acceptable.</exception>
    public string ValidateMetadata(DocumentUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);

        var fileName = SanitizeFileName(upload.FileName);
        if (fileName.Length == 0)
        {
            throw new DocumentValidationException(DocumentValidationError.MissingFileName, "A file name is required.");
        }

        var extension = Path.GetExtension(fileName);
        if (!_options.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new DocumentValidationException(
                DocumentValidationError.UnsupportedFileExtension,
                $"Only the following file extensions are accepted: {string.Join(", ", _options.AllowedExtensions)}.");
        }

        var contentType = NormalizeContentType(upload.ContentType);
        if (!_options.AllowedContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase))
        {
            throw new DocumentValidationException(
                DocumentValidationError.UnsupportedContentType,
                $"Only the following content types are accepted: {string.Join(", ", _options.AllowedContentTypes)}.");
        }

        if (upload.Length <= 0)
        {
            throw new DocumentValidationException(DocumentValidationError.EmptyFile, "The uploaded file is empty.");
        }

        EnsureWithinSizeLimit(upload.Length);
        return fileName;
    }

    /// <summary>
    /// Throws when <paramref name="sizeInBytes"/> exceeds the configured maximum.
    /// </summary>
    /// <exception cref="DocumentValidationException">The size limit is exceeded.</exception>
    public void EnsureWithinSizeLimit(long sizeInBytes)
    {
        if (sizeInBytes > _options.MaxFileSizeBytes)
        {
            throw new DocumentValidationException(
                DocumentValidationError.FileTooLarge,
                $"The file exceeds the maximum allowed size of {_options.MaxFileSizeBytes} bytes.");
        }
    }

    /// <summary>
    /// Validates that the leading bytes of the content contain the PDF header.
    /// </summary>
    /// <param name="leadingBytes">Up to <see cref="SignatureSearchWindowBytes"/> bytes from the start of the file.</param>
    /// <exception cref="DocumentValidationException">The content is empty or is not a PDF.</exception>
    public void ValidateSignature(ReadOnlySpan<byte> leadingBytes)
    {
        if (leadingBytes.IsEmpty)
        {
            throw new DocumentValidationException(DocumentValidationError.EmptyFile, "The uploaded file is empty.");
        }

        var window = leadingBytes.Length > SignatureSearchWindowBytes
            ? leadingBytes[..SignatureSearchWindowBytes]
            : leadingBytes;

        if (window.IndexOf(PdfSignature) < 0)
        {
            throw new DocumentValidationException(
                DocumentValidationError.InvalidFileSignature,
                "The file content is not a PDF document.");
        }
    }

    /// <summary>
    /// Strips any directory components and control characters from a client-supplied file name.
    /// </summary>
    public string SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        // Clients may send either separator regardless of the server OS.
        var lastSeparator = fileName.LastIndexOfAny(['/', '\\']);
        var name = lastSeparator >= 0 ? fileName[(lastSeparator + 1)..] : fileName;
        name = new string(name.Where(character => !char.IsControl(character)).ToArray()).Trim();

        return name.Length > MaxFileNameLength ? name[..MaxFileNameLength] : name;
    }

    private static string NormalizeContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return string.Empty;
        }

        // Ignore parameters such as "; charset=...".
        var parameterStart = contentType.IndexOf(';');
        return (parameterStart >= 0 ? contentType[..parameterStart] : contentType).Trim();
    }
}
