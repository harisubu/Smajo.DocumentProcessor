using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>
/// Row-level provenance of one line item: where the table row was found, independent of its fields. A row is
/// recorded even when none of its fields could be resolved, so it never disappears from the result.
/// </summary>
/// <remarks>
/// Kept separate from field candidates: candidates say where a <b>value</b> came from, a row says which part of the
/// document <b>is</b> the line item (all its lines: body, notes and release sub-table). <see cref="Index"/> is the
/// row's identity and the index of its line item (<c>lineItems[Index]</c>).
/// </remarks>
public sealed record LineItemRow
{
    public LineItemRow(int index, IReadOnlyList<LineItemRowRegion> regions)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentNullException.ThrowIfNull(regions);
        if (regions.Count == 0 || regions.Any(region => region is null))
        {
            throw new DomainException("A line-item row needs at least one region.");
        }

        var pages = regions.Select(region => region.PageNumber).ToList();
        if (pages.Distinct().Count() != pages.Count || !pages.SequenceEqual(pages.Order()))
        {
            throw new DomainException("A line-item row has at most one region per page, in page order.");
        }

        Index = index;
        Regions = regions.ToList();
    }

    /// <summary>Zero-based row identity in document order; the line item is <c>lineItems[Index]</c>.</summary>
    public int Index { get; }

    /// <summary>The row's region on each page it occupies (more than one when it continues after a page break).</summary>
    public IReadOnlyList<LineItemRowRegion> Regions { get; }

    public bool Equals(LineItemRow? other) => other is not null && Index == other.Index && Regions.SequenceEqual(other.Regions);

    public override int GetHashCode() => HashCode.Combine(Index, Regions.Count);
}

/// <summary>The part of a line-item row on one page: the words of its lines and their envelope.</summary>
public sealed record LineItemRowRegion
{
    public LineItemRowRegion(int pageNumber, IReadOnlyList<WordReference> words, NormalizedBoundingBox? boundingBox)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (pageNumber < 1)
        {
            throw new DomainException("Row region page numbers start at 1.");
        }

        if (words.Count == 0 || words.Any(word => word is null || word.PageNumber != pageNumber))
        {
            throw new DomainException("A row region needs at least one word, all on its page.");
        }

        PageNumber = pageNumber;
        Words = words.ToList();
        BoundingBox = boundingBox;
    }

    public int PageNumber { get; }

    /// <summary>The words of the row on this page, in reading order.</summary>
    public IReadOnlyList<WordReference> Words { get; }

    /// <summary>The envelope of the words in normalised page space, when they have boxes.</summary>
    public NormalizedBoundingBox? BoundingBox { get; }

    public bool Equals(LineItemRowRegion? other) =>
        other is not null && PageNumber == other.PageNumber && Words.SequenceEqual(other.Words) && Equals(BoundingBox, other.BoundingBox);

    public override int GetHashCode() => HashCode.Combine(PageNumber, Words.Count, BoundingBox);
}
