using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Smajo.Epicor.POProcessor.Application;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Runs header extraction end to end on synthetic documents: synthetic PDF → real PdfPig extraction → real page
/// classification → the header extractor resolved from <c>AddApplication</c> (as registered in production), with a
/// fixed clock. Synthetic content only.
/// </summary>
internal sealed class HeaderTestHarness : IDisposable
{
    public static readonly DocumentId DocumentId = new(Guid.Parse("12345678-0000-0000-0000-000000000005"));
    public static readonly DateTimeOffset Now = new(2026, 11, 25, 8, 30, 0, TimeSpan.Zero);

    private readonly TemporaryDirectory _directory = new();
    private readonly ServiceProvider _services;

    public HeaderTestHarness(params IFieldExtractionStrategy[] extraStrategies)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
        services.AddLogging();
        services.AddApplication(new ConfigurationBuilder().Build());
        foreach (var strategy in extraStrategies)
        {
            services.AddSingleton<IFieldExtractionStrategy>(strategy);
        }

        _services = services.BuildServiceProvider();
    }

    public IPurchaseOrderExtractor Extractor => _services.GetRequiredService<IPurchaseOrderExtractor>();

    public IReadOnlyList<IFieldExtractionStrategy> Strategies => _services.GetServices<IFieldExtractionStrategy>().ToList();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    /// <summary>Extracts the PDF with PdfPig, classifies it and runs header extraction.</summary>
    public async Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunAsync(byte[] pdf)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        var document = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        return await RunAsync(document);
    }

    /// <summary>Runs header extraction on an already extracted document (for example OCR words built in a test).</summary>
    public async Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunAsync(ExtractedDocument document)
    {
        var classifier = TestComponents.CreateClassifier();
        var classification = DocumentClassification.FromPages(document.Pages.Select(classifier.Classify).ToList());
        var context = new PurchaseOrderExtractionContext(document, classification, DocumentId, new FixedTimeProvider(Now));
        return (await Extractor.ExtractAsync(context, CancellationToken), context);
    }

    /// <summary>A one-page PDF with the given text lines (x, baseline from top, text, font size).</summary>
    public static byte[] Pdf(params (double X, double Top, string Text)[] lines) => Pdf([lines]);

    public static byte[] Pdf(params (double X, double Top, string Text)[][] pages)
    {
        var builder = new RawPdfBuilder();
        foreach (var lines in pages)
        {
            var page = builder.AddPage();
            foreach (var (x, top, text) in lines)
            {
                page.DisplayText(text, x, top, 10);
            }
        }

        return builder.Build();
    }

    public void Dispose()
    {
        _services.Dispose();
        _directory.Dispose();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>Builds pages of OCR-origin words (as produced by the Phase 3 pipeline) without running an OCR engine.</summary>
internal static class OcrWords
{
    private const double PageWidth = 595;
    private const double PageHeight = 842;
    private const double CharacterWidth = 5.5;
    private const double WordHeight = 9;

    /// <summary>A page whose lines are OCR words with the given confidence (null = engine reported none).</summary>
    public static ExtractedPage Page(int pageNumber, ExtractionMethod method, params (double X, double Top, string Text, double? Confidence)[] lines)
    {
        var normalizer = new PageCoordinateNormalizer();
        var frame = CoordinateFrame.VisiblePdfPage(PageWidth, PageHeight);
        var words = new List<ExtractedWord>();
        foreach (var (x, top, text, confidence) in lines)
        {
            var left = x;
            foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var width = token.Length * CharacterWidth;
                var y = PageHeight - top - WordHeight;
                var box = normalizer.Normalize(new SourceRectangle(left, y, width, WordHeight), frame);
                words.Add(new ExtractedWord(token, left, y, width, WordHeight, method == ExtractionMethod.Ocr ? confidence : null, box, true, method));
                left += width + 3;
            }
        }

        return new ExtractedPage(pageNumber, PageGeometry.Unrotated(PageWidth, PageHeight), string.Join(' ', words.Select(word => word.Text)), words, PageGraphics.None, method);
    }
}
