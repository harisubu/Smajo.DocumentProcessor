namespace Smajo.Epicor.POProcessor.Application.Classification;

/// <summary>
/// Thresholds for <see cref="RuleBasedPageClassifier"/>. Bound from the <c>PageClassification</c> configuration section.
/// </summary>
/// <remarks>
/// Defaults are deliberately generic (not tuned to any customer layout). Coverage ratios are fractions of the
/// visible page area. "Characters" counts letters and digits only.
/// </remarks>
public sealed class PageClassificationOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "PageClassification";

    /// <summary>Default <see cref="MinimumWordCount"/>.</summary>
    public const int DefaultMinimumWordCount = 3;

    /// <summary>Default <see cref="MinimumCharacterCount"/>.</summary>
    public const int DefaultMinimumCharacterCount = 20;

    /// <summary>Default <see cref="MixedContentMinimumCharacterCount"/>.</summary>
    public const int DefaultMixedContentMinimumCharacterCount = 100;

    /// <summary>Default <see cref="SignificantImageCoverageRatio"/> (10 % of the page).</summary>
    public const double DefaultSignificantImageCoverageRatio = 0.10;

    /// <summary>Default <see cref="FullPageImageCoverageRatio"/> (70 % of the page).</summary>
    public const double DefaultFullPageImageCoverageRatio = 0.70;

    /// <summary>Minimum number of words for text to count as sufficient.</summary>
    public int MinimumWordCount { get; set; } = DefaultMinimumWordCount;

    /// <summary>Minimum number of letters/digits for text to count as sufficient.</summary>
    public int MinimumCharacterCount { get; set; } = DefaultMinimumCharacterCount;

    /// <summary>
    /// Visible letters/digits required to call a page with full-page image coverage <c>MixedContent</c> rather
    /// than <c>ImageBased</c>, so a short caption or stamp on a scan does not make it mixed.
    /// </summary>
    public int MixedContentMinimumCharacterCount { get; set; } = DefaultMixedContentMinimumCharacterCount;

    /// <summary>Total image coverage at or above which images are significant page content (not a logo/signature).</summary>
    public double SignificantImageCoverageRatio { get; set; } = DefaultSignificantImageCoverageRatio;

    /// <summary>Total image coverage at or above which the page is treated as covered by image(s), e.g. a scan.</summary>
    public double FullPageImageCoverageRatio { get; set; } = DefaultFullPageImageCoverageRatio;
}
