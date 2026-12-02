using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>
/// Writes minimal, spec-conformant PDF files byte by byte so tests can control structures that
/// PdfPig's own writer does not expose: /Rotate, non-zero MediaBox/CropBox origins, image XObjects,
/// inline images, invisible text (render mode 3) and vector-only content.
/// </summary>
/// <remarks>
/// Synthetic content only. Placeholder images are tiny uncompressed DeviceGray samples scaled by the CTM; raster
/// images (synthetic "scans", see <see cref="GrayRaster"/>) are Flate-compressed DeviceGray samples.
/// </remarks>
internal sealed class RawPdfBuilder
{
    private readonly List<RawPdfPage> _pages = [];

    public RawPdfPage AddPage(double width = TestPdfFactory.A4Width, double height = TestPdfFactory.A4Height)
    {
        var page = new RawPdfPage(new PdfBox(0, 0, width, height));
        _pages.Add(page);
        return page;
    }

    public byte[] Build()
    {
        var objects = new List<string> { string.Empty, string.Empty }; // 1 = catalog, 2 = pages (filled below)
        var fontId = Add(objects, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var pageIds = new List<int>();

        foreach (var page in _pages)
        {
            var xObjects = new StringBuilder();
            for (var index = 0; index < page.Images.Count; index++)
            {
                var image = page.Images[index];
                var (samples, filter) = image.Samples is { } raw
                    ? (Encoding.Latin1.GetString(Deflate(raw)), "/Filter /FlateDecode ")
                    : (new string('\u0080', image.PixelWidth * image.PixelHeight), string.Empty);
                var imageId = Add(
                    objects,
                    $"<< /Type /XObject /Subtype /Image /Width {image.PixelWidth} /Height {image.PixelHeight} " +
                    $"/ColorSpace /DeviceGray /BitsPerComponent 8 {filter}/Length {samples.Length} >>\nstream\n{samples}\nendstream");
                xObjects.Append(CultureInfo.InvariantCulture, $"/Im{index} {imageId} 0 R ");
            }

            var content = page.Content.ToString();
            if (page.WrapContentInFormXObject)
            {
                // Move the whole drawing into a Form XObject (as many generators do for logos, templates and scans).
                var resources = $"<< /Font << /F1 {fontId} 0 R >> /XObject << {xObjects}>> >>";
                var formId = Add(
                    objects,
                    $"<< /Type /XObject /Subtype /Form /BBox {page.MediaBox} /Resources {resources} " +
                    $"/Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream");
                xObjects.Append(CultureInfo.InvariantCulture, $"/Fm0 {formId} 0 R ");
                content = "q /Fm0 Do Q\n";
            }

            var contentId = Add(objects, $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream");

            var dictionary = new StringBuilder();
            dictionary.Append(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox {page.MediaBox} ");
            if (page.CropBox is { } cropBox)
            {
                dictionary.Append(CultureInfo.InvariantCulture, $"/CropBox {cropBox} ");
            }

            if (page.Rotation != 0)
            {
                dictionary.Append(CultureInfo.InvariantCulture, $"/Rotate {page.Rotation} ");
            }

            dictionary.Append(CultureInfo.InvariantCulture, $"/Resources << /Font << /F1 {fontId} 0 R >> /XObject << {xObjects}>> >> ");
            dictionary.Append(CultureInfo.InvariantCulture, $"/Contents {contentId} 0 R >>");
            pageIds.Add(Add(objects, dictionary.ToString()));
        }

        objects[0] = "<< /Type /Catalog /Pages 2 0 R >>";
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>";

        return Serialize(objects);
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static int Add(List<string> objects, string body)
    {
        objects.Add(body);
        return objects.Count;
    }

    private static byte[] Serialize(List<string> objects)
    {
        var output = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(output.ToString()));
            output.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = Encoding.Latin1.GetByteCount(output.ToString());
        output.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            output.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        output.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(output.ToString());
    }
}

/// <summary>A rectangle in PDF user space: lower-left (X0, Y0), upper-right (X1, Y1).</summary>
internal readonly record struct PdfBox(double X0, double Y0, double X1, double Y1)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{X0} {Y0} {X1} {Y1}]");
}

internal sealed record RawPdfImage(int PixelWidth, int PixelHeight, byte[]? Samples = null);

/// <summary>An 8-bit grayscale raster (rows top to bottom, no padding), used as synthetic scanned content.</summary>
internal sealed record GrayRaster(int Width, int Height, byte[] Pixels);

internal sealed class RawPdfPage
{
    public RawPdfPage(PdfBox mediaBox)
    {
        MediaBox = mediaBox;
    }

    public PdfBox MediaBox { get; private set; }

    public PdfBox? CropBox { get; private set; }

    public int Rotation { get; private set; }

    public bool WrapContentInFormXObject { get; private set; }

    /// <summary>Draws the page's content through a Form XObject instead of directly in the page content stream.</summary>
    public RawPdfPage InFormXObject()
    {
        WrapContentInFormXObject = true;
        return this;
    }

    public List<RawPdfImage> Images { get; } = [];

    public StringBuilder Content { get; } = new();

    public RawPdfPage WithMediaBox(double x0, double y0, double x1, double y1)
    {
        MediaBox = new PdfBox(x0, y0, x1, y1);
        return this;
    }

    public RawPdfPage WithCropBox(double x0, double y0, double x1, double y1)
    {
        CropBox = new PdfBox(x0, y0, x1, y1);
        return this;
    }

    public RawPdfPage WithRotation(int degrees)
    {
        Rotation = degrees;
        return this;
    }

    /// <summary>Visible Helvetica text with its baseline starting at (x, y).</summary>
    public RawPdfPage Text(string text, double x, double y, double fontSize = TestPdfFactory.DefaultFontSize) =>
        AppendText(text, x, y, fontSize, renderingMode: 0);

    /// <summary>Text filled and then stroked (render mode 2), a common way generators produce "fake bold".</summary>
    public RawPdfPage FillThenStrokeText(string text, double x, double y, double fontSize = TestPdfFactory.DefaultFontSize) =>
        AppendText(text, x, y, fontSize, renderingMode: 2);

    /// <summary>Text drawn with an explicit PDF text rendering mode (Tr 0–7).</summary>
    public RawPdfPage TextWithRenderMode(string text, double x, double y, int renderingMode, double fontSize = TestPdfFactory.DefaultFontSize) =>
        AppendText(text, x, y, fontSize, renderingMode);

    /// <summary>Invisible text (render mode 3), as used by OCR text layers on scanned pages.</summary>
    public RawPdfPage InvisibleText(string text, double x, double y, double fontSize = TestPdfFactory.DefaultFontSize) =>
        AppendText(text, x, y, fontSize, renderingMode: 3);

    /// <summary>Draws an image XObject scaled to the rectangle (x, y, width, height) in user space.</summary>
    public RawPdfPage Image(double x, double y, double width, double height, int pixelWidth = 4, int pixelHeight = 4)
    {
        var name = $"Im{Images.Count}";
        Images.Add(new RawPdfImage(pixelWidth, pixelHeight));
        Content.Append(CultureInfo.InvariantCulture, $"q {width} 0 0 {height} {x} {y} cm /{name} Do Q\n");
        return this;
    }

    /// <summary>Draws a 2x2 inline image (BI … ID … EI) scaled to the rectangle.</summary>
    public RawPdfPage InlineImage(double x, double y, double width, double height)
    {
        Content.Append(CultureInfo.InvariantCulture, $"q {width} 0 0 {height} {x} {y} cm\nBI /W 2 /H 2 /CS /G /BPC 8 ID \u0080\u0080\u0080\u0080 EI\nQ\n");
        return this;
    }

    /// <summary>Width of the page as displayed (MediaBox width, or height for 90/270 degrees).</summary>
    public double DisplayWidth => Rotation is 90 or 270 ? MediaBox.Y1 - MediaBox.Y0 : MediaBox.X1 - MediaBox.X0;

    /// <summary>Height of the page as displayed.</summary>
    public double DisplayHeight => Rotation is 90 or 270 ? MediaBox.X1 - MediaBox.X0 : MediaBox.Y1 - MediaBox.Y0;

    /// <summary>
    /// Visible text that appears <b>upright</b> when the page is displayed (whatever its /Rotate), with its baseline
    /// starting at (<paramref name="displayX"/>, <paramref name="displayBaselineFromTop"/>) measured in points from the
    /// top-left corner of the displayed page. Requires a MediaBox at the origin and no CropBox.
    /// </summary>
    public RawPdfPage DisplayText(string text, double displayX, double displayBaselineFromTop, double fontSize = TestPdfFactory.DefaultFontSize)
    {
        var matrix = ToUserSpace(1, 0, 0, 1, displayX, DisplayHeight - displayBaselineFromTop);
        Content.Append(CultureInfo.InvariantCulture, $"BT /F1 {fontSize} Tf 0 Tr {matrix} Tm ({Escape(text)}) Tj ET\n");
        return this;
    }

    /// <summary>
    /// Draws <paramref name="raster"/> upright in the displayed rectangle whose top-left corner is
    /// (<paramref name="displayX"/>, <paramref name="displayTop"/>) points from the displayed top-left corner.
    /// </summary>
    public RawPdfPage DisplayImage(GrayRaster raster, double displayX, double displayTop, double displayWidth, double displayHeight)
    {
        var name = $"Im{Images.Count}";
        Images.Add(new RawPdfImage(raster.Width, raster.Height, raster.Pixels));
        var matrix = ToUserSpace(displayWidth, 0, 0, displayHeight, displayX, DisplayHeight - displayTop - displayHeight);
        Content.Append(CultureInfo.InvariantCulture, $"q {matrix} cm /{name} Do Q\n");
        return this;
    }

    /// <summary>Fills the whole displayed page with <paramref name="raster"/>, like a scanner would.</summary>
    public RawPdfPage FullPageScan(GrayRaster raster) => DisplayImage(raster, 0, 0, DisplayWidth, DisplayHeight);

    /// <summary>
    /// Converts a matrix defined in displayed-page space (bottom-left origin, Y up) into user space by composing it
    /// with the inverse of the /Rotate display transform.
    /// </summary>
    private string ToUserSpace(double a, double b, double c, double d, double e, double f)
    {
        var width = MediaBox.X1 - MediaBox.X0;
        var height = MediaBox.Y1 - MediaBox.Y0;

        // Inverse display transform N (display -> user) for a MediaBox at the origin.
        var (na, nb, nc, nd, ne, nf) = Rotation switch
        {
            90 => (0d, 1d, -1d, 0d, width, 0d),
            180 => (-1d, 0d, 0d, -1d, width, height),
            270 => (0d, -1d, 1d, 0d, 0d, height),
            _ => (1d, 0d, 0d, 1d, 0d, 0d),
        };

        // PDF row-vector convention: M × N.
        var ra = (a * na) + (b * nc);
        var rb = (a * nb) + (b * nd);
        var rc = (c * na) + (d * nc);
        var rd = (c * nb) + (d * nd);
        var re = (e * na) + (f * nc) + ne;
        var rf = (e * nb) + (f * nd) + nf;
        return string.Create(CultureInfo.InvariantCulture, $"{ra:0.####} {rb:0.####} {rc:0.####} {rd:0.####} {re:0.####} {rf:0.####}");
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("(", "\\(", StringComparison.Ordinal)
        .Replace(")", "\\)", StringComparison.Ordinal);

    /// <summary>Fills a black rectangle in user space (a crisp target for rendering-position tests).</summary>
    public RawPdfPage FilledRectangle(double x, double y, double width, double height)
    {
        Content.Append(CultureInfo.InvariantCulture, $"0 g {x} {y} {width} {height} re f\n");
        return this;
    }

    /// <summary>Strokes a rectangle (vector graphics, no text or image).</summary>
    public RawPdfPage Rectangle(double x, double y, double width, double height)
    {
        Content.Append(CultureInfo.InvariantCulture, $"{x} {y} {width} {height} re S\n");
        return this;
    }

    private RawPdfPage AppendText(string text, double x, double y, double fontSize, int renderingMode)
    {
        var escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
        Content.Append(CultureInfo.InvariantCulture, $"BT /F1 {fontSize} Tf {renderingMode} Tr {x} {y} Td ({escaped}) Tj ET\n");
        return this;
    }
}
