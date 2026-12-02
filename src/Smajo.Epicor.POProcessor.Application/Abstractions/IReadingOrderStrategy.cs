using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Orders the words of a page and reconstructs the page text from their positions.
/// </summary>
/// <remarks>
/// Kept independent of the extraction method so the same strategy can be applied to OCR output later.
/// </remarks>
public interface IReadingOrderStrategy
{
    /// <summary>
    /// Arranges <paramref name="words"/> into reading order and builds the page text.
    /// </summary>
    /// <param name="words">Words in the order the extractor produced them, with PDF coordinates (origin bottom-left).</param>
    /// <returns>The ordered words and the reconstructed text.</returns>
    ReadingOrderResult Arrange(IReadOnlyList<ExtractedWord> words);
}

/// <summary>
/// Words in reading order and the page text built from them.
/// </summary>
/// <param name="Words">Words in reading order.</param>
/// <param name="Text">Page text; words on a line are separated by a space and lines by a line feed.</param>
public sealed record ReadingOrderResult(IReadOnlyList<ExtractedWord> Words, string Text);
