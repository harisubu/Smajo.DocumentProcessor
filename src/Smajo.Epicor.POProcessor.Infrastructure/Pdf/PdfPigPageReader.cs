using Microsoft.Extensions.Logging;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Smajo.Epicor.POProcessor.Infrastructure.Pdf;

/// <summary>
/// Maps one PdfPig <see cref="Page"/> to the library-independent <see cref="ExtractedPage"/> model.
/// </summary>
/// <remarks>
/// <para>
/// PdfPig 0.1.16 reports letters, words, images and paths in <b>visible-page space</b>, which was verified
/// empirically for 0/90/180/270° and non-zero MediaBox/CropBox origins: coordinates are relative to the
/// CropBox (clipped to the MediaBox), /Rotate is already applied, the origin is the bottom-left of the
/// displayed page, Y points up and the unit is the PDF point. <see cref="Page.Width"/>/<see cref="Page.Height"/>
/// are the visible (rotated) size. Normalisation therefore uses <see cref="CoordinateFrame.VisiblePdfPage"/>.
/// </para>
/// <para>
/// Rectangles from PdfPig can be rotated or inverted (Left &gt; Right on rotated pages and inline images), so
/// every box is taken as the axis-aligned envelope of its four corners.
/// </para>
/// <para>Image data is never decoded: only placement bounds and declared sample sizes are read.</para>
/// </remarks>
internal sealed partial class PdfPigPageReader
{
    private readonly IReadingOrderStrategy _readingOrderStrategy;
    private readonly ICoordinateNormalizer _coordinateNormalizer;
    private readonly ILogger _logger;

    public PdfPigPageReader(IReadingOrderStrategy readingOrderStrategy, ICoordinateNormalizer coordinateNormalizer, ILogger logger)
    {
        _readingOrderStrategy = readingOrderStrategy;
        _coordinateNormalizer = coordinateNormalizer;
        _logger = logger;
    }

    public ExtractedPage Read(Page page)
    {
        var geometry = ReadGeometry(page);
        var frame = geometry.VisibleFrame;

        var drawingOrder = new Lazy<Dictionary<Letter, int>>(() => DrawingOrder(page));
        var corrected = 0;
        var words = page
            .GetWords(NearestNeighbourWordExtractor.Instance)
            .Select(word => ToExtractedWord(word, WordText(word, drawingOrder, ref corrected), frame))
            .OfType<ExtractedWord>()
            .ToList();

        if (corrected > 0)
        {
            LogRunOrderCorrected(page.Number, corrected);
        }

        var arranged = _readingOrderStrategy.Arrange(words);

        return new ExtractedPage(
            page.Number,
            geometry,
            arranged.Text,
            arranged.Words,
            ReadGraphics(page, frame),
            ExtractionMethod.PdfText);
    }

    private static PageGeometry ReadGeometry(Page page) => new(
        ToPageBox(page.MediaBox.Bounds),
        ToPageBox(page.CropBox.Bounds),
        PageRotation.FromDegrees(page.Rotation.Value),
        page.Width,
        page.Height);

    /// <summary>
    /// The word's text: PdfPig's text, or the run-order correction of <see cref="WordRunOrder"/> for a word made of
    /// touching runs whose letters PdfPig chained out of visual order (see there for the exact conditions).
    /// </summary>
    private static string WordText(Word word, Lazy<Dictionary<Letter, int>> drawingOrder, ref int corrected)
    {
        var letters = word.Letters;
        if (letters.Count < 2 || letters.Select(letter => letter.TextSequence).Distinct().Count() < 2)
        {
            return word.Text;
        }

        var runLetters = new List<RunLetter>(letters.Count);
        foreach (var letter in letters)
        {
            if (!drawingOrder.Value.TryGetValue(letter, out var index))
            {
                return word.Text;
            }

            runLetters.Add(new RunLetter(
                letter.Value, letter.StartBaseLine.X, letter.EndBaseLine.X, letter.StartBaseLine.Y,
                letter.TextOrientation == TextOrientation.Horizontal, letter.TextSequence, index));
        }

        if (WordRunOrder.Correct(runLetters) is not { } text || text == word.Text)
        {
            return word.Text;
        }

        corrected++;
        return text;
    }

    /// <summary>Each letter's index in the page's drawing (content-stream) order, by reference.</summary>
    private static Dictionary<Letter, int> DrawingOrder(Page page)
    {
        var order = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < page.Letters.Count; index++)
        {
            order[page.Letters[index]] = index;
        }

        return order;
    }

    private ExtractedWord? ToExtractedWord(Word word, string text, CoordinateFrame frame)
    {
        if (string.IsNullOrWhiteSpace(text) || Envelope(word.BoundingBox) is not { } box)
        {
            return null;
        }

        return new ExtractedWord(
            text,
            box.X,
            box.Y,
            box.Width,
            box.Height,
            confidence: null,
            normalized: _coordinateNormalizer.Normalize(box, frame),
            isVisible: word.Letters.Any(letter => IsVisible(letter.RenderingMode)));
    }

    private PageGraphics ReadGraphics(Page page, CoordinateFrame frame)
    {
        IReadOnlyList<ExtractedImage> images;
        var imagesInspected = true;
        try
        {
            images = page.GetImages().Select(image => ToExtractedImage(image, frame)).OfType<ExtractedImage>().ToList();
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            LogInspectionFailed("images", exception.GetType().Name);
            images = [];
            imagesInspected = false;
        }

        int? vectorPathCount;
        try
        {
            vectorPathCount = page.Paths.Count;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            LogInspectionFailed("vector paths", exception.GetType().Name);
            vectorPathCount = null;
        }

        return new PageGraphics(images, imagesInspected, vectorPathCount);
    }

    private ExtractedImage? ToExtractedImage(IPdfImage image, CoordinateFrame frame)
    {
        if (Envelope(image.BoundingBox) is not { } box)
        {
            return null;
        }

        return new ExtractedImage(
            box.X,
            box.Y,
            box.Width,
            box.Height,
            image.WidthInSamples > 0 ? image.WidthInSamples : null,
            image.HeightInSamples > 0 ? image.HeightInSamples : null,
            image.IsInlineImage,
            _coordinateNormalizer.Normalize(box, frame));
    }

    /// <summary>Text render modes 3 (Neither) and 7 (NeitherClip) paint nothing.</summary>
    private static bool IsVisible(TextRenderingMode mode) =>
        mode is not (TextRenderingMode.Neither or TextRenderingMode.NeitherClip);

    private static SourceRectangle? Envelope(PdfRectangle rectangle)
    {
        double[] xs = [rectangle.BottomLeft.X, rectangle.BottomRight.X, rectangle.TopLeft.X, rectangle.TopRight.X];
        double[] ys = [rectangle.BottomLeft.Y, rectangle.BottomRight.Y, rectangle.TopLeft.Y, rectangle.TopRight.Y];

        if (!xs.All(double.IsFinite) || !ys.All(double.IsFinite))
        {
            return null;
        }

        var left = xs.Min();
        var bottom = ys.Min();
        return new SourceRectangle(left, bottom, xs.Max() - left, ys.Max() - bottom);
    }

    private static PageBox ToPageBox(PdfRectangle rectangle)
    {
        var envelope = Envelope(rectangle)
            ?? throw new InvalidOperationException("The page box is not a finite rectangle.");
        return new PageBox(envelope.X, envelope.Y, envelope.X + envelope.Width, envelope.Y + envelope.Height);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Page {PageNumber}: corrected the run order of {WordCount} word(s)")]
    private partial void LogRunOrderCorrected(int pageNumber, int wordCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Page {Inspection} could not be inspected ({ExceptionType})")]
    private partial void LogInspectionFailed(string inspection, string exceptionType);
}
