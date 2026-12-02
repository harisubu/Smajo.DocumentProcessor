using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// The normalised result of extracting text from every page of a document.
/// </summary>
public sealed record ExtractedDocument
{
    public ExtractedDocument(IReadOnlyList<ExtractedPage> pages, ExtractionMethod extractionMethod)
    {
        ArgumentNullException.ThrowIfNull(pages);

        if (pages.Count == 0)
        {
            throw new DomainException("An extracted document must contain at least one page.");
        }

        for (var index = 0; index < pages.Count; index++)
        {
            if (pages[index].PageNumber != index + 1)
            {
                throw new DomainException("Pages must be ordered and numbered consecutively from 1.");
            }
        }

        Pages = pages;
        ExtractionMethod = extractionMethod;
    }

    /// <summary>Pages in document order.</summary>
    public IReadOnlyList<ExtractedPage> Pages { get; }

    /// <summary>The extraction method used for the document.</summary>
    public ExtractionMethod ExtractionMethod { get; }

    /// <summary>Total number of pages.</summary>
    public int PageCount => Pages.Count;

    /// <summary>
    /// <see langword="false"/> when no page yielded any word, from the PDF text layer or from OCR.
    /// </summary>
    public bool HasExtractableText => Pages.Any(page => page.HasText);

    /// <summary>
    /// True when OCR failed on at least one page: the result is partial for those pages (their PDF-text words, if
    /// any, are still present). See <see cref="ExtractedPage.Ocr"/>.
    /// </summary>
    public bool HasOcrFailures => Pages.Any(page => page.Ocr.Status == PageOcrStatus.Failed);

    /// <summary>The distinct origins of all words in the document (PdfText first).</summary>
    public IReadOnlyList<ExtractionMethod> ExtractionMethods =>
        Pages.SelectMany(page => page.ExtractionMethods).Distinct().Order().ToList();

    /// <summary>
    /// Returns a copy with <paramref name="pages"/> replaced. The document method is <see cref="ExtractionMethod.Ocr"/>
    /// only when every page's method is OCR.
    /// </summary>
    public ExtractedDocument WithPages(IReadOnlyList<ExtractedPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var method = pages.Count > 0 && pages.All(page => page.ExtractionMethod == ExtractionMethod.Ocr)
            ? ExtractionMethod.Ocr
            : ExtractionMethod.PdfText;
        return new ExtractedDocument(pages, method);
    }
}
