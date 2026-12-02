namespace Smajo.Epicor.POProcessor.Domain.Classification;

/// <summary>
/// What kind of content a single page carries. Serialised by name; the names are part of the API contract.
/// </summary>
public enum PageContentType
{
    /// <summary>The evidence is insufficient or contradictory; no classification is claimed.</summary>
    Unknown = 0,

    /// <summary>Sufficient selectable text and no significant image content (logos and similar small images allowed).</summary>
    TextBased = 1,

    /// <summary>Page content is carried by images (e.g. a scanned page), with or without an invisible text layer.</summary>
    ImageBased = 2,

    /// <summary>Sufficient selectable text together with significant image content on the same page.</summary>
    MixedContent = 3,

    /// <summary>No text, images or vector graphics.</summary>
    Empty = 4,
}

/// <summary>
/// Document-level content type derived from its page classifications. Serialised by name.
/// </summary>
public enum DocumentContentType
{
    /// <summary>No page could be classified with sufficient evidence.</summary>
    Unknown = 0,

    /// <summary>All classified pages are text-based.</summary>
    TextBased = 1,

    /// <summary>All classified pages are image-based.</summary>
    ImageBased = 2,

    /// <summary>Classified pages differ in type, or at least one page has mixed content.</summary>
    MixedContent = 3,

    /// <summary>Every page is empty.</summary>
    Empty = 4,
}

/// <summary>
/// The rule that produced a page classification, kept so decisions can be audited and tested. Serialised by name.
/// </summary>
public enum PageClassificationRule
{
    /// <summary>Empty: no text, no images and no vector paths.</summary>
    NoContent = 1,

    /// <summary>TextBased: sufficient visible text and no images.</summary>
    TextOnly = 2,

    /// <summary>TextBased: sufficient visible text; images cover less than the significant-image threshold.</summary>
    TextWithMinorImages = 3,

    /// <summary>MixedContent: sufficient visible text and significant (but not full-page) image coverage.</summary>
    TextWithSignificantImages = 4,

    /// <summary>MixedContent: substantial visible text drawn over full-page image coverage.</summary>
    TextOverFullPageImage = 5,

    /// <summary>ImageBased: full-page image coverage and no text.</summary>
    FullPageImage = 6,

    /// <summary>ImageBased: full-page image coverage with an invisible text layer (typical of OCR'd scans).</summary>
    FullPageImageWithInvisibleText = 7,

    /// <summary>ImageBased: full-page image coverage with only a small amount of visible text.</summary>
    FullPageImageWithMinorText = 8,

    /// <summary>ImageBased: significant image coverage without sufficient visible text.</summary>
    SignificantImagesWithoutSufficientText = 9,

    /// <summary>Unknown: some text exists, but below the sufficiency thresholds, and no significant images.</summary>
    InsufficientText = 10,

    /// <summary>Unknown: an invisible text layer without significant image content.</summary>
    InvisibleTextWithoutSignificantImages = 11,

    /// <summary>Unknown: only small images and no sufficient text.</summary>
    MinorImagesOnly = 12,

    /// <summary>Unknown: only vector graphics (for example text converted to outlines, or drawings).</summary>
    VectorGraphicsOnly = 13,

    /// <summary>Unknown: part of the page content could not be inspected.</summary>
    ContentInspectionIncomplete = 14,
}
