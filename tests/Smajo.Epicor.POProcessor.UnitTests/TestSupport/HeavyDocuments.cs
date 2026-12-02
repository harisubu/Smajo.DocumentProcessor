using System.Globalization;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

/// <summary>Synthetic pages that take long enough to render or recognise for cancellation and timeout tests.</summary>
internal static class HeavyDocuments
{
    /// <summary>A page with <paramref name="shapeCount"/> small filled rectangles (slow to render, nothing to read).</summary>
    public static byte[] VectorHeavyPdf(int shapeCount)
    {
        var builder = new RawPdfBuilder();
        var page = builder.AddPage();
        var random = new Random(42);
        for (var index = 0; index < shapeCount; index++)
        {
            page.Content.Append(CultureInfo.InvariantCulture, $"{random.Next(0, 590)} {random.Next(0, 838)} 2 2 re f\n");
        }

        return builder.Build();
    }

    /// <summary>
    /// A page that is cheap to parse but expensive to rasterise: <paramref name="draws"/> full-page image draws
    /// (each one is a full-resolution resampling of an image).
    /// </summary>
    public static byte[] RenderHeavyPdf(int draws)
    {
        var raster = new GrayRaster(64, 64, Enumerable.Range(0, 64 * 64).Select(index => (byte)(index % 251)).ToArray());
        var builder = new RawPdfBuilder();
        var page = builder.AddPage();
        for (var index = 0; index < draws; index++)
        {
            page.FullPageScan(raster);
        }

        return builder.Build();
    }

    /// <summary>A page densely filled with small text (slow to recognise).</summary>
    public static byte[] DenseTextPdf()
    {
        var builder = new RawPdfBuilder();
        var page = builder.AddPage();
        string[] vocabulary = ["Order", "4711", "Bracket", "Steel", "Delivery", "2026-03-15", "Qty", "100", "Price", "12.50", "Total", "Washer", "Invoice", "Supplier", "Northwind"];
        var random = new Random(7);
        for (var line = 0; line < 90; line++)
        {
            var words = Enumerable.Range(0, 12).Select(_ => vocabulary[random.Next(vocabulary.Length)]);
            page.DisplayText(string.Join(' ', words), 20, 20 + (line * 9), 7);
        }

        return builder.Build();
    }
}
