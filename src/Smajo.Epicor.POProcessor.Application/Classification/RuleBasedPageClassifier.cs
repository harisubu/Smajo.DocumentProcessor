using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Classification;

/// <summary>
/// Deterministic, threshold-based page classifier. Rules are evaluated in a fixed order; the first match wins.
/// </summary>
/// <remarks>
/// <para>Definitions (thresholds from <see cref="PageClassificationOptions"/>):</para>
/// <list type="bullet">
/// <item><b>sufficient text</b>: visible words ≥ MinimumWordCount and visible letters/digits ≥ MinimumCharacterCount.</item>
/// <item><b>sufficient invisible text</b>: the same thresholds applied to invisible (render mode 3/7) words.</item>
/// <item><b>full-page images</b>: total image coverage ≥ FullPageImageCoverageRatio. Using the total recognises scans split into strips.</item>
/// <item><b>significant images</b>: total image coverage ≥ SignificantImageCoverageRatio.</item>
/// </list>
/// <para>Rules:</para>
/// <list type="number">
/// <item>Images not inspected and text not sufficient → Unknown (ContentInspectionIncomplete).</item>
/// <item>Full-page images: sufficient text with ≥ MixedContentMinimumCharacterCount visible characters → MixedContent;
/// sufficient invisible text → ImageBased (with invisible text); any other text → ImageBased (minor text); no text → ImageBased.</item>
/// <item>Significant images: sufficient text → MixedContent; otherwise → ImageBased.</item>
/// <item>Sufficient text (no or minor images) → TextBased.</item>
/// <item>Otherwise Unknown, never a guess: invisible text only, insufficient text, minor images only,
/// vector graphics only, or vector paths not inspected. A page with none of these is Empty.</item>
/// </list>
/// <para>
/// An empty text layer alone never makes a page ImageBased. Image coverage is required. A digital page with a
/// logo or signature stays TextBased because its images fall below the significant threshold.
/// </para>
/// </remarks>
public sealed class RuleBasedPageClassifier : IPdfPageClassifier
{
    private readonly PageContentEvidenceCalculator _evidenceCalculator;
    private readonly PageClassificationOptions _options;

    public RuleBasedPageClassifier(PageContentEvidenceCalculator evidenceCalculator, IOptions<PageClassificationOptions> options)
    {
        _evidenceCalculator = evidenceCalculator;
        _options = options.Value;
    }

    /// <inheritdoc />
    public PageClassification Classify(ExtractedPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var evidence = _evidenceCalculator.Calculate(page);
        var (contentType, rule) = Decide(evidence);
        return new PageClassification(page.PageNumber, contentType, rule, evidence);
    }

    private (PageContentType ContentType, PageClassificationRule Rule) Decide(PageContentEvidence evidence)
    {
        var sufficientText = IsSufficient(evidence.VisibleWordCount, evidence.VisibleCharacterCount);
        var sufficientInvisibleText = IsSufficient(evidence.InvisibleWordCount, evidence.InvisibleCharacterCount);
        var anyText = evidence.VisibleWordCount + evidence.InvisibleWordCount > 0;

        if (!evidence.ImagesInspected && !sufficientText)
        {
            return (PageContentType.Unknown, PageClassificationRule.ContentInspectionIncomplete);
        }

        if (evidence.TotalImageCoverageRatio >= _options.FullPageImageCoverageRatio)
        {
            if (sufficientText && evidence.VisibleCharacterCount >= _options.MixedContentMinimumCharacterCount)
            {
                return (PageContentType.MixedContent, PageClassificationRule.TextOverFullPageImage);
            }

            if (sufficientInvisibleText)
            {
                return (PageContentType.ImageBased, PageClassificationRule.FullPageImageWithInvisibleText);
            }

            return anyText
                ? (PageContentType.ImageBased, PageClassificationRule.FullPageImageWithMinorText)
                : (PageContentType.ImageBased, PageClassificationRule.FullPageImage);
        }

        if (evidence.TotalImageCoverageRatio >= _options.SignificantImageCoverageRatio)
        {
            return sufficientText
                ? (PageContentType.MixedContent, PageClassificationRule.TextWithSignificantImages)
                : (PageContentType.ImageBased, PageClassificationRule.SignificantImagesWithoutSufficientText);
        }

        if (sufficientText)
        {
            return evidence.ImageCount > 0
                ? (PageContentType.TextBased, PageClassificationRule.TextWithMinorImages)
                : (PageContentType.TextBased, PageClassificationRule.TextOnly);
        }

        if (sufficientInvisibleText)
        {
            return (PageContentType.Unknown, PageClassificationRule.InvisibleTextWithoutSignificantImages);
        }

        if (anyText)
        {
            return (PageContentType.Unknown, PageClassificationRule.InsufficientText);
        }

        if (evidence.ImageCount > 0)
        {
            return (PageContentType.Unknown, PageClassificationRule.MinorImagesOnly);
        }

        return evidence.VectorPathCount switch
        {
            null => (PageContentType.Unknown, PageClassificationRule.ContentInspectionIncomplete),
            > 0 => (PageContentType.Unknown, PageClassificationRule.VectorGraphicsOnly),
            _ => (PageContentType.Empty, PageClassificationRule.NoContent),
        };
    }

    private bool IsSufficient(int wordCount, int characterCount) =>
        wordCount >= _options.MinimumWordCount && characterCount >= _options.MinimumCharacterCount;
}
