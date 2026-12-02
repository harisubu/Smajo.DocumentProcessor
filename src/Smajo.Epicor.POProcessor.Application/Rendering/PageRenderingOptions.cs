using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Rendering;

/// <summary>
/// Page rendering settings for OCR. Bound from the <c>PdfRendering</c> configuration section and validated at startup.
/// </summary>
/// <remarks>
/// Memory per rendered page is <c>width × height × bytes per pixel</c>: an A4 page at 300 DPI is 2479 × 3508 pixels,
/// about 8.7 MB in <see cref="RasterPixelFormat.Gray8"/>. Pages exceeding a pixel limit are rendered at a lower DPI
/// (never below <see cref="MinimumDpi"/>); otherwise they fail with <see cref="OcrErrorCode.PageTooLarge"/>.
/// </remarks>
public sealed class PageRenderingOptions
{
    public const string SectionName = "PdfRendering";

    public const int DefaultDpi = 300;
    public const int DefaultMinimumDpi = 150;
    public const int DefaultMaxPageWidthPixels = 10_000;
    public const int DefaultMaxPageHeightPixels = 10_000;
    public const long DefaultMaxPixelsPerPage = 40_000_000;
    public const long DefaultMaxPixelsPerDocument = 500_000_000;
    public const int DefaultRenderTimeoutSeconds = 30;

    /// <summary>Lowest accepted value for <see cref="Dpi"/>.</summary>
    public const int LowestDpi = 72;

    /// <summary>Highest accepted value for <see cref="Dpi"/>.</summary>
    public const int HighestDpi = 1200;

    /// <summary>Largest width or height PDFium accepts for a bitmap in this implementation.</summary>
    public const int HighestPageDimensionPixels = 32_767;

    /// <summary>Upper bound for <see cref="MaxPixelsPerPage"/>, so a 32-bit bitmap stays below 2 GB.</summary>
    public const long HighestPixelsPerPage = 500_000_000;

    /// <summary>Target rendering resolution. 300 DPI is the usual recommendation for Tesseract.</summary>
    public int Dpi { get; set; } = DefaultDpi;

    /// <summary>Oversized pages are rendered at a reduced DPI, but never below this value.</summary>
    public int MinimumDpi { get; set; } = DefaultMinimumDpi;

    public int MaxPageWidthPixels { get; set; } = DefaultMaxPageWidthPixels;

    public int MaxPageHeightPixels { get; set; } = DefaultMaxPageHeightPixels;

    /// <summary>Maximum pixels (width × height) of one rendered page.</summary>
    public long MaxPixelsPerPage { get; set; } = DefaultMaxPixelsPerPage;

    /// <summary>Maximum pixels rendered for one document; further pages fail with <see cref="OcrErrorCode.DocumentPixelLimitExceeded"/>.</summary>
    public long MaxPixelsPerDocument { get; set; } = DefaultMaxPixelsPerDocument;

    /// <summary>Output pixel format. <see cref="RasterPixelFormat.Gray8"/> is smallest and best suited to OCR.</summary>
    public RasterPixelFormat PixelFormat { get; set; } = RasterPixelFormat.Gray8;

    /// <summary>Maximum time for rendering one page. Enforced through PDFium's progressive renderer.</summary>
    public int RenderTimeoutSeconds { get; set; } = DefaultRenderTimeoutSeconds;

    /// <summary>Render annotation appearances (stamps, filled form fields) as a PDF viewer displays them.</summary>
    public bool RenderAnnotations { get; set; } = true;

    public TimeSpan RenderTimeout => TimeSpan.FromSeconds(RenderTimeoutSeconds);
}
