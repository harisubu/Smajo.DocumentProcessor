using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>
/// Rule and threshold tests on synthetic pages, independent of any PDF library.
/// Image coverage is modelled as normalised boxes of width = coverage and height = 1, so the area is exact.
/// </summary>
public sealed class RuleBasedPageClassifierTests
{
    /// <summary>4 words, exactly 20 letters/digits: the default sufficiency boundary.</summary>
    private const string SufficientText = "Order 4711 Supplier ABC"; // 5 + 4 + 8 + 3 = 20

    /// <summary>A long text (> 100 letters/digits) for mixed content over a full-page image.</summary>
    private static readonly string SubstantialText = string.Join(' ', Enumerable.Repeat("Purchase order terms apply", 6));

    [Fact]
    public void TextOnly_IsTextBased()
    {
        var result = Classify(Page(SufficientText));

        AssertClassified(result, PageContentType.TextBased, PageClassificationRule.TextOnly);
        Assert.Equal(4, result.Evidence.VisibleWordCount);
        Assert.Equal(20, result.Evidence.VisibleCharacterCount);
    }

    [Fact]
    public void TextWithLogoSizedImage_IsTextBased()
    {
        var result = Classify(Page(SufficientText, images: [0.03]));

        AssertClassified(result, PageContentType.TextBased, PageClassificationRule.TextWithMinorImages);
        Assert.Equal(1, result.Evidence.ImageCount);
    }

    [Fact]
    public void TextWithSeveralImagesAddingUpToSignificant_IsMixedContent()
    {
        var result = Classify(Page(SufficientText, images: [0.06, 0.06]));

        AssertClassified(result, PageContentType.MixedContent, PageClassificationRule.TextWithSignificantImages);
        Assert.Equal(0.12, result.Evidence.TotalImageCoverageRatio, 9);
        Assert.Equal(0.06, result.Evidence.LargestImageCoverageRatio, 9);
    }

    [Fact]
    public void FullPageImage_WithoutText_IsImageBased()
    {
        AssertClassified(Classify(Page(images: [1.0])), PageContentType.ImageBased, PageClassificationRule.FullPageImage);
    }

    [Fact]
    public void ScanSplitIntoStrips_IsRecognisedAsFullPageImage()
    {
        AssertClassified(Classify(Page(images: [0.25, 0.25, 0.25, 0.25])), PageContentType.ImageBased, PageClassificationRule.FullPageImage);
    }

    [Fact]
    public void FullPageImage_WithInvisibleTextLayer_IsImageBased()
    {
        var result = Classify(Page(invisibleText: SufficientText, images: [1.0]));

        AssertClassified(result, PageContentType.ImageBased, PageClassificationRule.FullPageImageWithInvisibleText);
        Assert.Equal(0, result.Evidence.VisibleWordCount);
        Assert.Equal(4, result.Evidence.InvisibleWordCount);
    }

    [Fact]
    public void FullPageImage_WithShortVisibleCaption_StaysImageBased()
    {
        AssertClassified(
            Classify(Page(SufficientText, images: [1.0])),
            PageContentType.ImageBased,
            PageClassificationRule.FullPageImageWithMinorText);
    }

    [Fact]
    public void FullPageImage_WithSubstantialVisibleText_IsMixedContent()
    {
        AssertClassified(
            Classify(Page(SubstantialText, images: [1.0])),
            PageContentType.MixedContent,
            PageClassificationRule.TextOverFullPageImage);
    }

    [Fact]
    public void SignificantImageWithoutText_IsImageBased()
    {
        AssertClassified(
            Classify(Page(images: [0.4])),
            PageContentType.ImageBased,
            PageClassificationRule.SignificantImagesWithoutSufficientText);
    }

    [Fact]
    public void EmptyPage_IsEmpty()
    {
        AssertClassified(Classify(Page()), PageContentType.Empty, PageClassificationRule.NoContent);
    }

    [Fact]
    public void EmptyTextLayerAlone_IsNeverImageBased()
    {
        Assert.NotEqual(PageContentType.ImageBased, Classify(Page()).ContentType);
    }

    [Fact]
    public void MinimalText_IsUnknown()
    {
        AssertClassified(Classify(Page("Page 3")), PageContentType.Unknown, PageClassificationRule.InsufficientText);
    }

    [Fact]
    public void LogoOnly_IsUnknown()
    {
        AssertClassified(Classify(Page(images: [0.02])), PageContentType.Unknown, PageClassificationRule.MinorImagesOnly);
    }

    [Fact]
    public void VectorGraphicsOnly_IsUnknown()
    {
        AssertClassified(Classify(Page(vectorPaths: 25)), PageContentType.Unknown, PageClassificationRule.VectorGraphicsOnly);
    }

    [Fact]
    public void InvisibleTextWithoutImage_IsUnknown()
    {
        AssertClassified(
            Classify(Page(invisibleText: SufficientText)),
            PageContentType.Unknown,
            PageClassificationRule.InvisibleTextWithoutSignificantImages);
    }

    [Fact]
    public void ImagesNotInspected_AndNoText_IsUnknown()
    {
        var result = Classify(Page(imagesInspected: false));

        AssertClassified(result, PageContentType.Unknown, PageClassificationRule.ContentInspectionIncomplete);
        Assert.False(result.Evidence.ImagesInspected);
    }

    [Fact]
    public void VectorPathsNotInspected_AndNothingElse_IsUnknown()
    {
        AssertClassified(Classify(Page(vectorPaths: null)), PageContentType.Unknown, PageClassificationRule.ContentInspectionIncomplete);
    }

    [Fact]
    public void ImagesNotInspected_ButSufficientText_IsTextBased()
    {
        var result = Classify(Page(SufficientText, imagesInspected: false));

        AssertClassified(result, PageContentType.TextBased, PageClassificationRule.TextOnly);
        Assert.False(result.Evidence.ImagesInspected);
    }

    // ---- Threshold boundaries -------------------------------------------------------------------------------

    [Fact]
    public void CharacterThreshold_IsInclusive()
    {
        Assert.Equal(PageContentType.TextBased, Classify(Page("aaaaa bbbbb ccccc ddddd")).ContentType); // 20
        Assert.Equal(PageContentType.Unknown, Classify(Page("aaaaa bbbbb ccccc dddd")).ContentType); // 19
    }

    [Fact]
    public void WordThreshold_IsInclusive()
    {
        Assert.Equal(PageContentType.TextBased, Classify(Page("aaaaaaa bbbbbbb cccccc")).ContentType); // 3 words, 20
        Assert.Equal(PageContentType.Unknown, Classify(Page("aaaaaaaaaa bbbbbbbbbb")).ContentType); // 2 words, 20
    }

    [Fact]
    public void PunctuationDoesNotCountAsMeaningfulText()
    {
        var result = Classify(Page("---- .... ;;;; ==== ////"));

        Assert.Equal(0, result.Evidence.VisibleCharacterCount);
        Assert.Equal(PageContentType.Unknown, result.ContentType);
    }

    [Fact]
    public void SignificantImageThreshold_IsInclusive()
    {
        var threshold = PageClassificationDefaults.Significant;

        Assert.Equal(PageContentType.MixedContent, Classify(Page(SufficientText, images: [threshold])).ContentType);
        Assert.Equal(PageContentType.TextBased, Classify(Page(SufficientText, images: [threshold - 1e-6])).ContentType);
    }

    [Fact]
    public void FullPageImageThreshold_IsInclusive()
    {
        var threshold = PageClassificationDefaults.FullPage;

        Assert.Equal(PageClassificationRule.FullPageImage, Classify(Page(images: [threshold])).Rule);
        Assert.Equal(PageClassificationRule.SignificantImagesWithoutSufficientText, Classify(Page(images: [threshold - 1e-6])).Rule);
    }

    [Fact]
    public void MixedContentCharacterThreshold_IsInclusive()
    {
        var hundred = string.Join(' ', Enumerable.Repeat("abcdefghij", 10)); // 10 words, 100 characters
        var ninetyNine = hundred[..^1];

        Assert.Equal(PageContentType.MixedContent, Classify(Page(hundred, images: [1.0])).ContentType);
        Assert.Equal(PageContentType.ImageBased, Classify(Page(ninetyNine, images: [1.0])).ContentType);
    }

    [Fact]
    public void Thresholds_AreConfigurable()
    {
        var page = Page(SufficientText, images: [0.05]);
        var strict = TestComponents.CreateClassifier(options => options.SignificantImageCoverageRatio = 0.04);

        Assert.Equal(PageContentType.TextBased, Classify(page).ContentType);
        Assert.Equal(PageContentType.MixedContent, strict.Classify(page).ContentType);
    }

    /// <summary>
    /// False-positive guard: logos, signatures and product images never turn a page with sufficient visible text
    /// into ImageBased. Only coverage at or above the full-page threshold with little visible text can do that.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.01)]
    [InlineData(0.05)]
    [InlineData(0.0999)]
    [InlineData(0.10)]
    [InlineData(0.30)]
    [InlineData(0.6999)]
    public void SufficientVisibleText_IsNeverImageBased_BelowFullPageCoverage(double coverage)
    {
        var result = Classify(Page(SufficientText, images: coverage > 0 ? [coverage] : []));

        Assert.NotEqual(PageContentType.ImageBased, result.ContentType);
        Assert.Equal(
            coverage >= PageClassificationDefaults.Significant ? PageContentType.MixedContent : PageContentType.TextBased,
            result.ContentType);
    }

    [Fact]
    public void FullPageThreshold_IsConfigurable()
    {
        var page = Page(images: [0.6]);
        var lenient = TestComponents.CreateClassifier(options => options.FullPageImageCoverageRatio = 0.5);

        Assert.Equal(PageClassificationRule.SignificantImagesWithoutSufficientText, Classify(page).Rule);
        Assert.Equal(PageClassificationRule.FullPageImage, lenient.Classify(page).Rule);
    }

    [Fact]
    public void TextThresholds_AreConfigurable()
    {
        var page = Page("Page 3");
        var lenient = TestComponents.CreateClassifier(options =>
        {
            options.MinimumWordCount = 2;
            options.MinimumCharacterCount = 5;
        });

        Assert.Equal(PageContentType.Unknown, Classify(page).ContentType);
        Assert.Equal(PageContentType.TextBased, lenient.Classify(page).ContentType);
    }

    [Fact]
    public void MixedContentCharacterThreshold_IsConfigurable()
    {
        var page = Page(SufficientText, images: [1.0]);
        var lenient = TestComponents.CreateClassifier(options => options.MixedContentMinimumCharacterCount = 20);

        Assert.Equal(PageContentType.ImageBased, Classify(page).ContentType);
        Assert.Equal(PageContentType.MixedContent, lenient.Classify(page).ContentType);
    }

    [Fact]
    public void Evidence_MeasuresTextCoverageAndExtent()
    {
        ExtractedWord[] words =
        [
            Word("Alpha", new NormalizedBoundingBox(0.1, 0.1, 0.1, 0.1, false)),
            Word("Bravo", new NormalizedBoundingBox(0.5, 0.5, 0.2, 0.1, false)),
        ];
        var page = new ExtractedPage(1, PageGeometry.Unrotated(100, 100), "Alpha Bravo", words, PageGraphics.None, ExtractionMethod.PdfText);

        var evidence = Classify(page).Evidence;

        Assert.Equal(0.03, evidence.TextCoverageRatio, 9); // 0.01 + 0.02
        Assert.Equal(0.6 * 0.5, evidence.TextExtentRatio, 9); // x 0.1..0.7, y 0.1..0.6
    }

    private static PageClassification Classify(ExtractedPage page) => TestComponents.CreateClassifier().Classify(page);

    private static void AssertClassified(PageClassification result, PageContentType contentType, PageClassificationRule rule)
    {
        Assert.Equal(contentType, result.ContentType);
        Assert.Equal(rule, result.Rule);
    }

    private static ExtractedPage Page(
        string visibleText = "",
        string invisibleText = "",
        double[]? images = null,
        int? vectorPaths = 0,
        bool imagesInspected = true)
    {
        var words = Words(visibleText, isVisible: true).Concat(Words(invisibleText, isVisible: false)).ToList();
        var extractedImages = (images ?? [])
            .Select(coverage => new ExtractedImage(0, 0, coverage * 100, 100, 10, 10, false, new NormalizedBoundingBox(0, 0, coverage, 1, false)))
            .ToList();

        return new ExtractedPage(
            1,
            PageGeometry.Unrotated(100, 100),
            visibleText,
            words,
            new PageGraphics(imagesInspected ? extractedImages : [], imagesInspected, vectorPaths),
            ExtractionMethod.PdfText);
    }

    private static IEnumerable<ExtractedWord> Words(string text, bool isVisible) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => Word(word, new NormalizedBoundingBox(0.1, 0.1, 0.05, 0.01, false), isVisible));

    private static ExtractedWord Word(string text, NormalizedBoundingBox normalized, bool isVisible = true) =>
        new(text, 0, 0, 1, 1, confidence: null, normalized, isVisible);

    private static class PageClassificationDefaults
    {
        public const double Significant = Smajo.Epicor.POProcessor.Application.Classification.PageClassificationOptions.DefaultSignificantImageCoverageRatio;
        public const double FullPage = Smajo.Epicor.POProcessor.Application.Classification.PageClassificationOptions.DefaultFullPageImageCoverageRatio;
    }
}
