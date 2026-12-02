using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Phase 6a: words made of touching text runs that PdfPig chains out of visual order (the Epicor "Order Qty" cell
/// "16.00EA" read as "E00.61A"). The correction is narrow: every other word keeps PdfPig's text.
/// </summary>
public sealed class WordRunOrderTests : IDisposable
{
    /// <summary>Helvetica advance widths at 9 pt (AFM units / 1000 × 9).</summary>
    private const double FontSize = 9;
    private const double Digit = 0.556 * FontSize;
    private const double Period = 0.278 * FontSize;
    private const double Comma = 0.278 * FontSize;

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    // Pure rule tests (letters as PdfPig reports them: PdfPig order, positions, run, drawing index).

    [Fact]
    public void EpicorQuantityCell_IsReadAsDrawnOnThePage()
    {
        // Run 36 "EA" drawn first at 332.86; run 41 "16.00" drawn later at 309.31..331.82. PdfPig order: E 0 0 . 6 1 A.
        RunLetter[] pdfPigOrder =
        [
            new("E", 332.86, 338.85, 372.89, true, 36, 308), new("0", 326.82, 331.82, 372.89, true, 41, 366),
            new("0", 321.81, 326.82, 372.89, true, 41, 365), new(".", 319.32, 321.81, 372.89, true, 41, 364),
            new("6", 314.32, 319.32, 372.89, true, 41, 363), new("1", 309.31, 314.32, 372.89, true, 41, 362),
            new("A", 338.85, 344.84, 372.89, true, 36, 309),
        ];

        Assert.Equal("16.00EA", WordRunOrder.Correct(pdfPigOrder));
    }

    [Fact]
    public void WordInPositionOrder_IsNeverChanged()
    {
        // "10.00EA" from a release row: two runs, already left to right.
        RunLetter[] letters =
        [
            new("1", 306.94, 311.94, 299.66, true, 49, 438), new("0", 311.94, 316.94, 299.66, true, 49, 439),
            new(".", 316.94, 319.44, 299.66, true, 49, 440), new("E", 330.41, 336.40, 299.66, true, 50, 443),
            new("A", 336.40, 342.39, 299.66, true, 50, 444),
        ];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    [Fact]
    public void SingleRunOutOfPositionOrder_IsLeftAlone()
    {
        // One run whose letters run right to left (for example right-to-left script): its own order is kept.
        RunLetter[] letters = [new("a", 120, 125, 700, true, 1, 0), new("b", 115, 120, 700, true, 1, 1), new("c", 110, 115, 700, true, 1, 2)];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    [Fact]
    public void RunThatIsNotLeftToRightInDrawingOrder_IsLeftAlone()
    {
        // Run 2 is drawn right to left, so its text order is not known: no correction.
        RunLetter[] letters =
        [
            new("E", 130, 135, 700, true, 1, 0), new("2", 120, 125, 700, true, 2, 5), new("1", 115, 120, 700, true, 2, 6),
        ];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    [Fact]
    public void OverlappingRuns_AreLeftAlone()
    {
        // "EA" starts inside "12": the left-to-right order of the runs is ambiguous.
        RunLetter[] letters =
        [
            new("E", 112, 118, 700, true, 1, 0), new("1", 105, 110, 700, true, 2, 2), new("2", 110, 115, 700, true, 2, 3),
            new("A", 118, 124, 700, true, 1, 1),
        ];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    [Fact]
    public void RunsOnDifferentBaselines_AreLeftAlone()
    {
        RunLetter[] letters = [new("E", 120, 126, 703, true, 1, 0), new("1", 110, 115, 700, true, 2, 1), new("2", 115, 120, 700, true, 2, 2)];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    [Fact]
    public void NonHorizontalLetters_AreLeftAlone()
    {
        RunLetter[] letters = [new("E", 120, 126, 700, false, 1, 0), new("1", 110, 115, 700, false, 2, 1), new("2", 115, 120, 700, false, 2, 2)];

        Assert.Null(WordRunOrder.Correct(letters));
    }

    // Through the real PdfPig reader with synthetic PDFs (Helvetica, standard metrics).

    [Theory]
    [InlineData("16.00", "16.00EA")]
    [InlineData("3,00", "3,00EA")]
    [InlineData("12,00", "12,00EA")]
    public async Task TouchingRunsDrawnRightToLeft_AreExtractedInVisualOrder(string quantity, string expected)
    {
        // As in the Epicor form: the unit run is drawn first, then the quantity run ending exactly where it begins.
        var unitX = 333.0;
        var quantityX = unitX - Width(quantity);
        var pdf = Pdf(page => page.Text("EA", unitX, 400, FontSize).Text(quantity, quantityX, 400, FontSize));

        Assert.Equal(Scrambled(quantity), PdfPigWordTexts(pdf).Single()); // PdfPig itself chains the letters out of order
        var word = Assert.Single((await ExtractAsync(pdf)).Words);
        Assert.Equal(expected, word.Text);
        Assert.Equal(quantityX, word.X, 0.5); // the box is unchanged: it spans both runs
    }

    [Fact]
    public async Task TouchingRunsDrawnLeftToRight_AreUnchanged()
    {
        var pdf = Pdf(page => page.Text("Date:", 100, 400, FontSize).Text("14.03.2026", 100 + Width("Date:"), 400, FontSize));

        Assert.Equal("Date:14.03.2026", Assert.Single((await ExtractAsync(pdf)).Words).Text);
    }

    [Fact]
    public async Task NormalText_IsUnchanged()
    {
        var pdf = Pdf(page => page
            .Text("PO Number: 200417", 40, 700, FontSize)
            .Text("Unit Price 37,50000/1", 300, 700, FontSize)
            .Text("16.00", 300, 650, FontSize).Text("EA", 340, 650, FontSize)); // separate words: a real gap between them

        var page = await ExtractAsync(pdf);

        Assert.Equal(PdfPigWordTexts(pdf).Order(), page.Words.Select(word => word.Text).Order());
        Assert.Contains(page.Words, word => word.Text == "16.00");
        Assert.Contains(page.Words, word => word.Text == "EA");
    }

    public void Dispose() => _directory.Dispose();

    private static double Width(string text) => text.Sum(character => character switch
    {
        '.' => Period,
        ',' => Comma,
        ':' => 0.278 * FontSize,
        'D' => 0.722 * FontSize,
        'a' => 0.556 * FontSize,
        't' => 0.278 * FontSize,
        'e' => 0.556 * FontSize,
        _ => Digit,
    });

    /// <summary>The text PdfPig builds for a quantity run drawn after the "EA" run: E, the digits right to left, A.</summary>
    private static string Scrambled(string quantity) => "E" + new string(quantity.Reverse().ToArray()) + "A";

    private static byte[] Pdf(Action<RawPdfPage> draw)
    {
        var builder = new RawPdfBuilder();
        draw(builder.AddPage());
        return builder.Build();
    }

    private static List<string> PdfPigWordTexts(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPage(1).GetWords(NearestNeighbourWordExtractor.Instance)
            .Select(word => word.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
    }

    private async Task<ExtractedPage> ExtractAsync(byte[] pdf)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        var document = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        return Assert.Single(document.Pages);
    }
}
