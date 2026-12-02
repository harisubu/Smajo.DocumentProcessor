using System.Runtime.InteropServices;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Infrastructure.Rendering;

/// <summary>
/// A rendered page held in unmanaged memory. PDFium renders straight into this buffer (no copy) and the OCR engine
/// reads it directly. The memory is freed on <see cref="RenderedPageImage.Dispose()"/> (or, as a safety net, by the finaliser).
/// </summary>
/// <remarks>
/// Ownership: created by <see cref="PdfiumPageRenderer"/>, owned and disposed by the caller of
/// <c>RenderPageAsync</c>. Release is atomic, so repeated or concurrent disposal frees the buffer exactly once;
/// <see cref="Pixels"/> and <see cref="Buffer"/> throw <see cref="ObjectDisposedException"/> afterwards.
/// </remarks>
internal sealed unsafe class NativeRenderedPageImage : RenderedPageImage
{
    private static int _liveImages;

    private readonly long _byteCount;
    private nint _buffer;

    private NativeRenderedPageImage(
        int pageNumber, int pixelWidth, int pixelHeight, int stride, RasterPixelFormat format, double dpi, double widthPoints, double heightPoints)
        : base(pageNumber, pixelWidth, pixelHeight, stride, format, dpi, widthPoints, heightPoints)
    {
        _byteCount = (long)stride * pixelHeight;
        _buffer = (nint)NativeMemory.Alloc((nuint)_byteCount);
        GC.AddMemoryPressure(_byteCount);
        Interlocked.Increment(ref _liveImages);
    }

    ~NativeRenderedPageImage()
    {
        Dispose(false);
    }

    /// <summary>Images whose memory has not been released yet (diagnostics; used by tests).</summary>
    public static int LiveImages => Volatile.Read(ref _liveImages);

    public byte* Buffer
    {
        get
        {
            var buffer = Volatile.Read(ref _buffer);
            return buffer != 0 ? (byte*)buffer : throw new ObjectDisposedException(nameof(NativeRenderedPageImage));
        }
    }

    public override ReadOnlySpan<byte> Pixels => new(Buffer, checked((int)_byteCount));

    /// <exception cref="OutOfMemoryException">The buffer could not be allocated.</exception>
    public static NativeRenderedPageImage Allocate(
        int pageNumber, int pixelWidth, int pixelHeight, RasterPixelFormat format, double dpi, double widthPoints, double heightPoints)
    {
        // PDFium requires 4-byte aligned rows.
        var stride = format == RasterPixelFormat.Gray8 ? (pixelWidth + 3) & ~3 : pixelWidth * 4;
        return new NativeRenderedPageImage(pageNumber, pixelWidth, pixelHeight, stride, format, dpi, widthPoints, heightPoints);
    }

    protected override void Dispose(bool disposing)
    {
        var buffer = Interlocked.Exchange(ref _buffer, 0);
        if (buffer == 0)
        {
            return;
        }

        NativeMemory.Free((void*)buffer);
        GC.RemoveMemoryPressure(_byteCount);
        Interlocked.Decrement(ref _liveImages);
    }
}
