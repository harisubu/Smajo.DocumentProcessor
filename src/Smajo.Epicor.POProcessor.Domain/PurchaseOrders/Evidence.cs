using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>
/// References one word of an <see cref="ExtractedDocument"/>: the page number and the zero-based index into that page's
/// <see cref="ExtractedPage.Words"/> (reading order). References are stable for a given extraction result, which is
/// the document the evidence was created from; they do not copy word content.
/// </summary>
public sealed record WordReference
{
    public WordReference(int pageNumber, int wordIndex)
    {
        if (pageNumber < 1 || wordIndex < 0)
        {
            throw new DomainException("A word reference needs a page number from 1 and a word index from 0.");
        }

        PageNumber = pageNumber;
        WordIndex = wordIndex;
    }

    public int PageNumber { get; }

    public int WordIndex { get; }

    /// <summary>Resolves the reference against the document it was created from.</summary>
    /// <exception cref="DomainException">The page or word does not exist in <paramref name="document"/>.</exception>
    public ExtractedWord Resolve(ExtractedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (PageNumber > document.PageCount || WordIndex >= document.Pages[PageNumber - 1].Words.Count)
        {
            throw new DomainException($"Word reference {PageNumber}/{WordIndex} does not exist in the document.");
        }

        return document.Pages[PageNumber - 1].Words[WordIndex];
    }
}

/// <summary>
/// How confident an <b>extraction strategy</b> is that a text region represents a particular purchase-order field,
/// in the range 0..1. Strategy-specific and not comparable across strategies; there is no universal formula.
/// </summary>
/// <remarks>
/// Deliberately a different type from OCR confidence (<see cref="FieldEvidence.OcrConfidence"/>, a character-recognition
/// measure) and from business validation (<see cref="ValidationReport"/>), so the three can never be mixed up. When a
/// strategy cannot estimate its confidence, the value is <see langword="null"/>, which is not the same as 0 or 1.
/// </remarks>
public sealed record ExtractionConfidence
{
    public ExtractionConfidence(double value)
    {
        if (double.IsNaN(value) || value is < 0 or > 1)
        {
            throw new DomainException("Extraction confidence must be between 0 and 1.");
        }

        Value = value;
    }

    public double Value { get; }
}

/// <summary>
/// Where (part of) a field value was found: one region on one page, with the supporting words.
/// </summary>
/// <remarks>
/// <para>
/// Evidence holds references, not content: <see cref="Words"/> point into the extracted document and
/// <see cref="SourceText"/> is only the short text of those words. Images and page text are never copied. A value
/// found on several pages, or in several places, has several evidence records.
/// </para>
/// <para>
/// <see cref="OcrConfidence"/> is the <b>lowest</b> Tesseract confidence (0..1) among the referenced OCR words, and is
/// <see langword="null"/> when no OCR word is referenced or when any referenced OCR word has no confidence (unknown is
/// not guessed).
/// </para>
/// </remarks>
public sealed record FieldEvidence
{
    public FieldEvidence(
        int pageNumber,
        string sourceText,
        IReadOnlyList<WordReference> words,
        IReadOnlyList<ExtractionMethod> extractionMethods,
        NormalizedBoundingBox? boundingBox,
        double? ocrConfidence = null,
        ExtractionStrategyId? strategyId = null,
        DocumentId? documentId = null,
        DateTimeOffset? createdAt = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(extractionMethods);

        if (pageNumber < 1)
        {
            throw new DomainException("Evidence page numbers start at 1.");
        }

        if (words.Any(word => word is null || word.PageNumber != pageNumber))
        {
            throw new DomainException("All evidence words must be on the evidence page; use one evidence record per page.");
        }

        if (words.Distinct().Count() != words.Count)
        {
            throw new DomainException("Evidence must not reference the same word twice.");
        }

        if (words.Count == 0 && boundingBox is null)
        {
            throw new DomainException("Evidence needs supporting words or at least a region.");
        }

        if (extractionMethods.Count == 0 || extractionMethods.Any(method => !Enum.IsDefined(method)) || extractionMethods.Distinct().Count() != extractionMethods.Count)
        {
            throw new DomainException("Evidence needs one or more distinct, known extraction methods.");
        }

        if (ocrConfidence is { } confidence && (double.IsNaN(confidence) || confidence is < 0 or > 1 || !extractionMethods.Contains(ExtractionMethod.Ocr)))
        {
            throw new DomainException("OCR confidence must be between 0 and 1 and requires OCR as an extraction method.");
        }

        PageNumber = pageNumber;
        SourceText = Text.Required(sourceText, nameof(sourceText));
        Words = words.ToList();
        ExtractionMethods = extractionMethods.Order().ToList();
        BoundingBox = boundingBox;
        OcrConfidence = ocrConfidence;
        StrategyId = strategyId;
        DocumentId = documentId;
        CreatedAt = createdAt;
    }

    public int PageNumber { get; }

    /// <summary>The text of the supporting words as extracted (before any interpretation).</summary>
    public string SourceText { get; }

    /// <summary>Supporting words in the order they form <see cref="SourceText"/>.</summary>
    public IReadOnlyList<WordReference> Words { get; }

    /// <summary>Origins of the supporting words (PdfText first): both on mixed pages.</summary>
    public IReadOnlyList<ExtractionMethod> ExtractionMethods { get; }

    /// <summary>Envelope of the supporting words (or the region) in the Phase 2 normalised page space.</summary>
    public NormalizedBoundingBox? BoundingBox { get; }

    /// <summary>Lowest OCR engine confidence of the referenced OCR words (0..1); null when not applicable or unknown.</summary>
    public double? OcrConfidence { get; }

    /// <summary>The strategy or rule that produced the evidence, when known.</summary>
    public ExtractionStrategyId? StrategyId { get; }

    public DocumentId? DocumentId { get; }

    public DateTimeOffset? CreatedAt { get; }

    /// <summary>
    /// Builds evidence from words of <paramref name="document"/>: the text is the words joined by spaces, the box is
    /// their envelope, the methods are their origins and the OCR confidence is derived as described on the type.
    /// </summary>
    /// <exception cref="DomainException">A word does not exist or no index is given.</exception>
    public static FieldEvidence FromWords(
        ExtractedDocument document,
        int pageNumber,
        IReadOnlyList<int> wordIndexes,
        ExtractionStrategyId? strategyId = null,
        DocumentId? documentId = null,
        DateTimeOffset? createdAt = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(wordIndexes);
        if (wordIndexes.Count == 0)
        {
            throw new DomainException("Evidence from words needs at least one word.");
        }

        var references = wordIndexes.Select(index => new WordReference(pageNumber, index)).ToList();
        var words = references.Select(reference => reference.Resolve(document)).ToList();
        var ocrWords = words.Where(word => word.ExtractionMethod == ExtractionMethod.Ocr).ToList();
        double? ocrConfidence = ocrWords.Count > 0 && ocrWords.All(word => word.Confidence.HasValue)
            ? ocrWords.Min(word => word.Confidence!.Value)
            : null;

        return new FieldEvidence(
            pageNumber,
            string.Join(' ', words.Select(word => word.Text)),
            references,
            words.Select(word => word.ExtractionMethod).Distinct().ToList(),
            Envelope(words.Select(word => word.Normalized).OfType<NormalizedBoundingBox>().ToList()),
            ocrConfidence,
            strategyId,
            documentId,
            createdAt);
    }

    /// <summary>Resolves the supporting words against the document the evidence was created from.</summary>
    public IReadOnlyList<ExtractedWord> ResolveWords(ExtractedDocument document) =>
        Words.Select(reference => reference.Resolve(document)).ToList();

    public bool Equals(FieldEvidence? other) =>
        other is not null
        && PageNumber == other.PageNumber
        && SourceText == other.SourceText
        && Words.SequenceEqual(other.Words)
        && ExtractionMethods.SequenceEqual(other.ExtractionMethods)
        && Equals(BoundingBox, other.BoundingBox)
        && OcrConfidence == other.OcrConfidence
        && Equals(StrategyId, other.StrategyId)
        && Equals(DocumentId, other.DocumentId)
        && CreatedAt == other.CreatedAt;

    public override int GetHashCode() => HashCode.Combine(PageNumber, SourceText, Words.Count, BoundingBox, OcrConfidence, StrategyId, DocumentId, CreatedAt);

    private static NormalizedBoundingBox? Envelope(IReadOnlyList<NormalizedBoundingBox> boxes)
    {
        if (boxes.Count == 0)
        {
            return null;
        }

        var left = boxes.Min(box => box.X);
        var top = boxes.Min(box => box.Y);
        var right = boxes.Max(box => box.Right);
        var bottom = boxes.Max(box => box.Bottom);
        return new NormalizedBoundingBox(left, top, right - left, bottom - top, boxes.Any(box => box.IsClipped));
    }
}
