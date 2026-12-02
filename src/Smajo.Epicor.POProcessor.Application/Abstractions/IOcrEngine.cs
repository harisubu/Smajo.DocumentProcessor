using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Recognises words in a rendered page image. Implementations run locally and must never send image data or text
/// outside the machine. They must be safe to call concurrently (for example through a pool of engine instances).
/// </summary>
public interface IOcrEngine
{
    /// <summary>Recognises the words of <paramref name="image"/>. The caller keeps ownership of the image.</summary>
    /// <exception cref="OcrProcessingException">
    /// <see cref="OcrErrorCode.InvalidImage"/>, <see cref="OcrErrorCode.Timeout"/>, <see cref="OcrErrorCode.RecognitionFailed"/>,
    /// <see cref="OcrErrorCode.EngineUnavailable"/> or <see cref="OcrErrorCode.LanguageDataMissing"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">Recognition was cancelled.</exception>
    Task<OcrRecognitionResult> RecognizeAsync(RenderedPageImage image, CancellationToken cancellationToken);
}

/// <summary>Words recognised on one image, in the engine's reading order.</summary>
/// <param name="Words">Recognised words.</param>
/// <param name="Languages">Language codes the engine used, for example <c>eng</c>.</param>
public sealed record OcrRecognitionResult(IReadOnlyList<OcrRecognizedWord> Words, string Languages);

/// <summary>A word recognised by the OCR engine.</summary>
/// <param name="Text">Recognised text (never logged).</param>
/// <param name="Bounds">Box in image pixels (top-left origin).</param>
/// <param name="Confidence">Engine confidence 0..1, or null when the engine reports none.</param>
/// <param name="BlockIndex">Zero-based text block in engine reading order.</param>
/// <param name="LineIndex">Zero-based text line in engine reading order (across the whole image).</param>
public sealed record OcrRecognizedWord(string Text, PixelBoundingBox Bounds, double? Confidence, int BlockIndex, int LineIndex);
