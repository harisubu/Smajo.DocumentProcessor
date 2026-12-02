using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Exceptions;

/// <summary>
/// Raised when page rendering or OCR fails. The message is safe to show to API consumers and never contains
/// document content, recognised text or file paths.
/// </summary>
/// <remarks>
/// Page-level codes (for example <see cref="OcrErrorCode.RenderingFailed"/> or <see cref="OcrErrorCode.Timeout"/>) are
/// caught by the OCR pipeline and recorded on the page. Environment codes (<see cref="OcrErrorCode.RendererUnavailable"/>,
/// <see cref="OcrErrorCode.EngineUnavailable"/>, <see cref="OcrErrorCode.LanguageDataMissing"/>) fail the whole
/// document, because every page would fail the same way; see <see cref="IsEnvironmentError"/>.
/// </remarks>
public sealed class OcrProcessingException : Exception
{
    public OcrProcessingException(OcrErrorCode error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>The failure category.</summary>
    public OcrErrorCode Error { get; }

    /// <summary>True when the failure is caused by the deployment (missing native library or language data).</summary>
    public bool IsEnvironmentError => IsEnvironment(Error);

    /// <summary>Whether <paramref name="error"/> is an environment (whole-document) failure.</summary>
    public static bool IsEnvironment(OcrErrorCode error) =>
        error is OcrErrorCode.RendererUnavailable or OcrErrorCode.EngineUnavailable or OcrErrorCode.LanguageDataMissing;
}
