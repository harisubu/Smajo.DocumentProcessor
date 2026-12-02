namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// An uploaded document as received from a transport (HTTP, e-mail, file drop).
/// </summary>
/// <param name="FileName">The client-supplied file name. Untrusted; used only for display and extension checks.</param>
/// <param name="ContentType">The client-declared MIME type. Untrusted.</param>
/// <param name="Length">The declared length in bytes.</param>
/// <param name="Content">The document content. The caller owns and disposes the stream.</param>
public sealed record DocumentUpload(string FileName, string? ContentType, long Length, Stream Content);
