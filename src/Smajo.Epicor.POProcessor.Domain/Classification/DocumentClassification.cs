using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Classification;

/// <summary>
/// Number of pages per <see cref="PageContentType"/>.
/// </summary>
public sealed record PageContentTypeCounts(int TextBased, int ImageBased, int MixedContent, int Empty, int Unknown)
{
    public static PageContentTypeCounts FromPages(IReadOnlyList<PageClassification> pages) => new(
        pages.Count(page => page.ContentType == PageContentType.TextBased),
        pages.Count(page => page.ContentType == PageContentType.ImageBased),
        pages.Count(page => page.ContentType == PageContentType.MixedContent),
        pages.Count(page => page.ContentType == PageContentType.Empty),
        pages.Count(page => page.ContentType == PageContentType.Unknown));
}

/// <summary>
/// The classification of a whole document, derived exclusively from its page classifications.
/// </summary>
/// <remarks>
/// Derivation rules, in order:
/// <list type="number">
/// <item>Every page is <see cref="PageContentType.Empty"/> → <see cref="DocumentContentType.Empty"/>.</item>
/// <item>Empty and Unknown pages are set aside; if no page remains → <see cref="DocumentContentType.Unknown"/>.</item>
/// <item>All remaining pages are TextBased → TextBased; all are ImageBased → ImageBased.</item>
/// <item>Otherwise (TextBased and ImageBased pages together, or any MixedContent page) → MixedContent.</item>
/// </list>
/// Unknown pages never change the document type, but are reported in <see cref="PageCounts"/> so callers can
/// route them for review. The per-page results remain the authoritative source.
/// </remarks>
public sealed record DocumentClassification
{
    private DocumentClassification(DocumentContentType contentType, PageContentTypeCounts pageCounts, IReadOnlyList<PageClassification> pages)
    {
        ContentType = contentType;
        PageCounts = pageCounts;
        Pages = pages;
    }

    public DocumentContentType ContentType { get; }

    public PageContentTypeCounts PageCounts { get; }

    /// <summary>Page classifications in page order.</summary>
    public IReadOnlyList<PageClassification> Pages { get; }

    /// <summary>Derives the document classification from page classifications.</summary>
    /// <exception cref="DomainException">No pages, or pages are not numbered consecutively from 1.</exception>
    public static DocumentClassification FromPages(IReadOnlyList<PageClassification> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);

        if (pages.Count == 0)
        {
            throw new DomainException("A document classification requires at least one page.");
        }

        for (var index = 0; index < pages.Count; index++)
        {
            if (pages[index].PageNumber != index + 1)
            {
                throw new DomainException("Page classifications must be ordered and numbered consecutively from 1.");
            }
        }

        var counts = PageContentTypeCounts.FromPages(pages);
        return new DocumentClassification(Derive(counts, pages.Count), counts, pages);
    }

    private static DocumentContentType Derive(PageContentTypeCounts counts, int pageCount)
    {
        if (counts.Empty == pageCount)
        {
            return DocumentContentType.Empty;
        }

        var classified = counts.TextBased + counts.ImageBased + counts.MixedContent;
        if (classified == 0)
        {
            return DocumentContentType.Unknown;
        }

        if (counts.TextBased == classified)
        {
            return DocumentContentType.TextBased;
        }

        if (counts.ImageBased == classified)
        {
            return DocumentContentType.ImageBased;
        }

        return DocumentContentType.MixedContent;
    }
}
