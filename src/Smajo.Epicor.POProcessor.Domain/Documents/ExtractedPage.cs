using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// The text, words, graphics and geometry extracted from one page of a document.
/// </summary>
public sealed record ExtractedPage
{
    public ExtractedPage(
        int pageNumber,
        PageGeometry geometry,
        string text,
        IReadOnlyList<ExtractedWord> words,
        PageGraphics graphics,
        ExtractionMethod extractionMethod,
        PageOcrResult? ocr = null)
    {
        if (pageNumber < 1)
        {
            throw new DomainException("Page numbers start at 1.");
        }

        if (!Enum.IsDefined(extractionMethod))
        {
            throw new DomainException("Unknown extraction method.");
        }

        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(graphics);

        PageNumber = pageNumber;
        Geometry = geometry;
        Text = text;
        Words = words;
        Graphics = graphics;
        ExtractionMethod = extractionMethod;
        Ocr = ocr ?? PageOcrResult.NotRequired;
    }

    /// <summary>OCR processing outcome for the page (<see cref="PageOcrStatus.NotRequired"/> for text pages).</summary>
    public PageOcrResult Ocr { get; }

    /// <summary>The distinct origins of the page's words (PdfText first), for example both on a mixed page.</summary>
    public IReadOnlyList<ExtractionMethod> ExtractionMethods =>
        Words.Select(word => word.ExtractionMethod).Distinct().Order().ToList();

    /// <summary>One-based page number.</summary>
    public int PageNumber { get; }

    /// <summary>Page boxes, rotation and visible size.</summary>
    public PageGeometry Geometry { get; }

    /// <summary>Visible page width in points (after rotation).</summary>
    public double Width => Geometry.Width;

    /// <summary>Visible page height in points (after rotation).</summary>
    public double Height => Geometry.Height;

    /// <summary>Page rotation in degrees (/Rotate). Word coordinates already reflect it.</summary>
    public int Rotation => Geometry.Rotation.Degrees;

    /// <summary>Page text reconstructed in reading order (lines separated by line feeds).</summary>
    public string Text { get; }

    /// <summary>Words in reading order, with their original and normalised coordinates.</summary>
    public IReadOnlyList<ExtractedWord> Words { get; }

    /// <summary>Images and vector content found on the page.</summary>
    public PageGraphics Graphics { get; }

    /// <summary>
    /// How the text of this page was obtained: <see cref="ExtractionMethod.Ocr"/> when OCR completed and every word
    /// comes from OCR; otherwise <see cref="ExtractionMethod.PdfText"/>. Per-word origins are in
    /// <see cref="ExtractedWord.ExtractionMethod"/> and <see cref="ExtractionMethods"/>.
    /// </summary>
    public ExtractionMethod ExtractionMethod { get; }

    /// <summary>Whether the page yielded any text (visible or invisible).</summary>
    public bool HasText => Words.Count > 0;
}
