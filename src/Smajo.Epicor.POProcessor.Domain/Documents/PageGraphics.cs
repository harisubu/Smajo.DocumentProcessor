using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// Non-text content found on a page, used as classification evidence.
/// </summary>
public sealed record PageGraphics
{
    public PageGraphics(IReadOnlyList<ExtractedImage> images, bool imagesInspected, int? vectorPathCount)
    {
        ArgumentNullException.ThrowIfNull(images);

        if (vectorPathCount < 0)
        {
            throw new DomainException("Vector path count must not be negative.");
        }

        if (!imagesInspected && images.Count > 0)
        {
            throw new DomainException("Images cannot be reported when image inspection did not succeed.");
        }

        Images = images;
        ImagesInspected = imagesInspected;
        VectorPathCount = vectorPathCount;
    }

    /// <summary>A page that was inspected and contains no images or vector paths.</summary>
    public static PageGraphics None { get; } = new([], imagesInspected: true, vectorPathCount: 0);

    public IReadOnlyList<ExtractedImage> Images { get; }

    /// <summary>False when the page's images could not be inspected (evidence is incomplete).</summary>
    public bool ImagesInspected { get; }

    /// <summary>Number of vector paths, or <see langword="null"/> when they could not be inspected.</summary>
    public int? VectorPathCount { get; }
}
