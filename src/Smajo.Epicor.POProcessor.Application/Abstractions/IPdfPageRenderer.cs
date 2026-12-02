using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Renders PDF pages to raster images for OCR. Implementations run entirely in-process, never write rendered images
/// to disk and apply the <c>PdfRendering</c> limits.
/// </summary>
public interface IPdfPageRenderer
{
    /// <summary>Opens the PDF at <paramref name="filePath"/> for rendering. The caller disposes the session.</summary>
    /// <exception cref="OcrProcessingException">
    /// <see cref="OcrErrorCode.RendererUnavailable"/> (native library missing) or <see cref="OcrErrorCode.RenderingFailed"/>.
    /// </exception>
    Task<IPdfRenderingSession> OpenAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>An open document from which pages can be rendered one at a time.</summary>
public interface IPdfRenderingSession : IDisposable
{
    /// <summary>Number of pages as seen by the renderer.</summary>
    int PageCount { get; }

    /// <summary>
    /// Renders one page upright (the page /Rotate is applied), covering the visible page (CropBox clipped to the
    /// MediaBox), at the DPI derived by <c>RenderSizeCalculator</c>. The caller owns and disposes the image.
    /// </summary>
    /// <exception cref="OcrProcessingException">
    /// <see cref="OcrErrorCode.InvalidPageNumber"/>, <see cref="OcrErrorCode.PageTooLarge"/>,
    /// <see cref="OcrErrorCode.ResourceAllocationFailed"/>, <see cref="OcrErrorCode.Timeout"/> or <see cref="OcrErrorCode.RenderingFailed"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">Rendering was cancelled.</exception>
    Task<RenderedPageImage> RenderPageAsync(int pageNumber, CancellationToken cancellationToken);
}

/// <summary>
/// A rendered page bitmap: top-left origin, rows top to bottom, displayed (upright) orientation.
/// </summary>
/// <remarks>
/// Ownership: the renderer creates it and the caller disposes it as soon as OCR is finished. Implementations may
/// hold unmanaged memory, which is released deterministically on <see cref="Dispose()"/>; <see cref="Pixels"/>
/// must not be used afterwards.
/// </remarks>
public abstract class RenderedPageImage : IDisposable
{
    protected RenderedPageImage(
        int pageNumber,
        int pixelWidth,
        int pixelHeight,
        int stride,
        RasterPixelFormat format,
        double dpi,
        double pageWidthInPoints,
        double pageHeightInPoints)
    {
        if (!Enum.IsDefined(format))
        {
            throw new OcrProcessingException(OcrErrorCode.InvalidImage, "Unsupported pixel format.");
        }

        if (pageNumber < 1 || pixelWidth < 1 || pixelHeight < 1 || stride < pixelWidth * BytesPerPixelOf(format)
            || !double.IsFinite(dpi) || dpi <= 0
            || !double.IsFinite(pageWidthInPoints) || pageWidthInPoints <= 0
            || !double.IsFinite(pageHeightInPoints) || pageHeightInPoints <= 0)
        {
            throw new OcrProcessingException(OcrErrorCode.InvalidImage, "The rendered image dimensions are invalid.");
        }

        PageNumber = pageNumber;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Stride = stride;
        Format = format;
        Dpi = dpi;
        PageWidthInPoints = pageWidthInPoints;
        PageHeightInPoints = pageHeightInPoints;
    }

    public int PageNumber { get; }

    public int PixelWidth { get; }

    public int PixelHeight { get; }

    /// <summary>Bytes per row (at least <see cref="PixelWidth"/> × <see cref="BytesPerPixel"/>).</summary>
    public int Stride { get; }

    public RasterPixelFormat Format { get; }

    /// <summary>Effective resolution in pixels per inch.</summary>
    public double Dpi { get; }

    /// <summary>Visible page width in points as seen by the renderer (rotation applied).</summary>
    public double PageWidthInPoints { get; }

    /// <summary>Visible page height in points as seen by the renderer (rotation applied).</summary>
    public double PageHeightInPoints { get; }

    public int BytesPerPixel => BytesPerPixelOf(Format);

    /// <summary>Image metadata for the page OCR result.</summary>
    public RasterImageInfo Info => new(PixelWidth, PixelHeight, Dpi, Format);

    /// <summary><see cref="Stride"/> × <see cref="PixelHeight"/> bytes of pixel data.</summary>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    public abstract ReadOnlySpan<byte> Pixels { get; }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected abstract void Dispose(bool disposing);

    private static int BytesPerPixelOf(RasterPixelFormat format) => format == RasterPixelFormat.Gray8 ? 1 : 4;
}
