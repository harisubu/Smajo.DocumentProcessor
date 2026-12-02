using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;

namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>
/// Produces synthetic raster images for OCR tests by rendering synthetic digital PDFs with PDFium, and synthetic
/// "scanned" PDFs by embedding such rasters as image-only pages. No customer documents or binary fixtures are used.
/// </summary>
internal static class SyntheticRaster
{
    /// <summary>Renders one page of <paramref name="pdf"/> to an 8-bit grayscale raster.</summary>
    public static async Task<GrayRaster> RenderAsync(byte[] pdf, int pageNumber = 1, int dpi = 200)
    {
        var renderer = new PdfiumPageRenderer(
            Options.Create(new PageRenderingOptions { Dpi = dpi, MinimumDpi = Math.Min(dpi, PageRenderingOptions.LowestDpi) }),
            Options.Create(new PdfiumOptions()),
            NullLogger<PdfiumPageRenderer>.Instance);

        var path = Path.Combine(Path.GetTempPath(), $"smajo-poprocessor-test-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(path, pdf);
        try
        {
            using var session = await renderer.OpenAsync(path, CancellationToken.None);
            using var image = await session.RenderPageAsync(pageNumber, CancellationToken.None);

            var pixels = new byte[image.PixelWidth * image.PixelHeight];
            var source = image.Pixels;
            for (var row = 0; row < image.PixelHeight; row++)
            {
                source.Slice(row * image.Stride, image.PixelWidth).CopyTo(pixels.AsSpan(row * image.PixelWidth));
            }

            return new GrayRaster(image.PixelWidth, image.PixelHeight, pixels);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Builds an image-only PDF: each digital page is rasterised and placed as a full-page scan (no text layer).
    /// </summary>
    public static async Task<byte[]> ScanAsync(byte[] digitalPdf, int pageCount = 1, int dpi = 200)
    {
        var builder = new RawPdfBuilder();
        for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
        {
            var raster = await RenderAsync(digitalPdf, pageNumber, dpi);
            builder.AddPage().FullPageScan(raster);
        }

        return builder.Build();
    }

    /// <summary>Renders a small snippet of text lines (top-left aligned) as a raster of the given size in points.</summary>
    public static Task<GrayRaster> TextSnippetAsync(double widthPoints, double heightPoints, int dpi, params (string Text, double X, double BaselineFromTop, double FontSize)[] lines)
    {
        var builder = new RawPdfBuilder();
        var page = builder.AddPage(widthPoints, heightPoints);
        foreach (var line in lines)
        {
            page.DisplayText(line.Text, line.X, line.BaselineFromTop, line.FontSize);
        }

        return RenderAsync(builder.Build(), 1, dpi);
    }
}
