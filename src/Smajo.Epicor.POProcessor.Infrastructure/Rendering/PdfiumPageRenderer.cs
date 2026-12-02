using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Infrastructure.Rendering;

/// <summary>
/// Renders PDF pages locally with PDFium. Pages are rendered upright: PDFium applies the page /Rotate itself and
/// renders the visible page (CropBox intersected with MediaBox), which matches PdfPig's visible-page space.
/// </summary>
/// <remarks>
/// Rendering uses PDFium's progressive API with a pause callback, so a render is abandoned promptly when the request is
/// cancelled or <see cref="PageRenderingOptions.RenderTimeoutSeconds"/> elapses. Bitmaps are rendered directly into
/// unmanaged memory owned by <see cref="NativeRenderedPageImage"/>; nothing is written to disk.
/// </remarks>
public sealed unsafe partial class PdfiumPageRenderer : IPdfPageRenderer
{
    private readonly PageRenderingOptions _options;
    private readonly PdfiumOptions _pdfiumOptions;
    private readonly ILogger<PdfiumPageRenderer> _logger;

    public PdfiumPageRenderer(IOptions<PageRenderingOptions> options, IOptions<PdfiumOptions> pdfiumOptions, ILogger<PdfiumPageRenderer> logger)
    {
        _options = options.Value;
        _pdfiumOptions = pdfiumOptions.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<IPdfRenderingSession> OpenAsync(string filePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return Task.Run(() => Open(filePath, cancellationToken), cancellationToken);
    }

    private IPdfRenderingSession Open(string filePath, CancellationToken cancellationToken)
    {
        var library = PdfiumLibrary.GetOrLoad(_pdfiumOptions.NativeLibraryPath);
        if (!File.Exists(filePath))
        {
            throw new OcrProcessingException(OcrErrorCode.RenderingFailed, "The PDF file to render was not found.");
        }

        library.Gate.Wait(cancellationToken);
        try
        {
            var document = library.OpenDocument(Path.GetFullPath(filePath));
            if (document == 0)
            {
                var error = library.GetLastError();
                LogOpenFailed(error);
                throw new OcrProcessingException(
                    OcrErrorCode.RenderingFailed,
                    error is PdfiumLibrary.ErrorPassword or PdfiumLibrary.ErrorSecurity
                        ? "The PDF document is encrypted and cannot be rendered."
                        : "The PDF document could not be opened for rendering.");
            }

            return new Session(library, document, library.GetPageCount(document), _options);
        }
        finally
        {
            library.Gate.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "PDFium could not open the document (PDFium error {PdfiumError})")]
    private partial void LogOpenFailed(uint pdfiumError);

    private sealed unsafe class Session : IPdfRenderingSession
    {
        private readonly PdfiumLibrary _library;
        private readonly PageRenderingOptions _options;
        private nint _document;

        public Session(PdfiumLibrary library, nint document, int pageCount, PageRenderingOptions options)
        {
            _library = library;
            _document = document;
            _options = options;
            PageCount = pageCount;
        }

        public int PageCount { get; }

        public Task<RenderedPageImage> RenderPageAsync(int pageNumber, CancellationToken cancellationToken) =>
            Task.Run(() => Render(pageNumber, cancellationToken), cancellationToken);

        public void Dispose()
        {
            _library.Gate.Wait();
            try
            {
                if (_document != 0)
                {
                    _library.CloseDocument(_document);
                    _document = 0;
                }
            }
            finally
            {
                _library.Gate.Release();
            }
        }

        private RenderedPageImage Render(int pageNumber, CancellationToken cancellationToken)
        {
            if (pageNumber < 1 || pageNumber > PageCount)
            {
                throw new OcrProcessingException(OcrErrorCode.InvalidPageNumber, $"Page {pageNumber} does not exist in the document.");
            }

            _library.Gate.Wait(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_document == 0, this);

                // The time limit covers content parsing as well as rasterisation. FPDF_LoadPage parses the whole content
                // stream and cannot be interrupted, so cancellation and the deadline are checked right after it, and then
                // polled by PDFium during progressive rendering (about every 100 page objects).
                var state = new PauseState(cancellationToken, Stopwatch.GetTimestamp() + (long)(_options.RenderTimeout.TotalSeconds * Stopwatch.Frequency));
                var page = _library.LoadPage(_document, pageNumber - 1);
                if (page == 0)
                {
                    throw new OcrProcessingException(OcrErrorCode.RenderingFailed, $"Page {pageNumber} could not be loaded for rendering.");
                }

                try
                {
                    ThrowIfStopped(state);
                    return RenderPage(page, pageNumber, state);
                }
                finally
                {
                    _library.ClosePage(page);
                }
            }
            finally
            {
                _library.Gate.Release();
            }
        }

        private NativeRenderedPageImage RenderPage(nint page, int pageNumber, PauseState state)
        {
            // Visible size after /Rotate, in points.
            double width = _library.GetPageWidth(page);
            double height = _library.GetPageHeight(page);
            var size = RenderSizeCalculator.Calculate(width, height, _options);

            NativeRenderedPageImage image;
            try
            {
                image = NativeRenderedPageImage.Allocate(pageNumber, size.PixelWidth, size.PixelHeight, _options.PixelFormat, size.Dpi, width, height);
            }
            catch (OutOfMemoryException exception)
            {
                throw new OcrProcessingException(OcrErrorCode.ResourceAllocationFailed, "Memory for the page image could not be allocated.", exception);
            }

            try
            {
                var format = _options.PixelFormat == RasterPixelFormat.Gray8 ? PdfiumLibrary.BitmapGray : PdfiumLibrary.BitmapBgra;
                var bitmap = _library.CreateBitmap(image.PixelWidth, image.PixelHeight, format, image.Buffer, image.Stride);
                if (bitmap == 0)
                {
                    throw new OcrProcessingException(OcrErrorCode.ResourceAllocationFailed, "The rendering bitmap could not be created.");
                }

                try
                {
                    _library.BitmapFillRect(bitmap, 0, 0, image.PixelWidth, image.PixelHeight, 0xFFFFFFFF);
                    RenderProgressively(bitmap, page, image.PixelWidth, image.PixelHeight, state);
                }
                finally
                {
                    _library.DestroyBitmap(bitmap);
                }

                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        private void RenderProgressively(nint bitmap, nint page, int width, int height, PauseState state)
        {
            // The handle keeps the state reachable while native code may call back; it is freed only after
            // FPDF_RenderPage_Close, after which PDFium no longer uses the pause interface.
            var handle = GCHandle.Alloc(state);
            try
            {
                var pause = new PdfiumLibrary.PauseInterface
                {
                    Version = 1,
                    NeedToPauseNow = &NeedToPauseNow,
                    User = GCHandle.ToIntPtr(handle),
                };

                var flags = _options.RenderAnnotations ? PdfiumLibrary.RenderAnnotations : 0;
                int status;
                try
                {
                    // rotate = 0: no rotation in addition to the page's own /Rotate, which PDFium applies.
                    status = _library.RenderStart(bitmap, page, 0, 0, width, height, 0, flags, &pause);
                    while (status == PdfiumLibrary.RenderToBeContinued && !state.ShouldStop)
                    {
                        status = _library.RenderContinue(page, &pause);
                    }
                }
                finally
                {
                    _library.RenderClose(page);
                }

                if (status != PdfiumLibrary.RenderDone)
                {
                    ThrowIfStopped(state);
                    throw new OcrProcessingException(OcrErrorCode.RenderingFailed, "The page could not be rendered.");
                }
            }
            finally
            {
                handle.Free();
            }
        }

        private void ThrowIfStopped(PauseState state)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            if (state.TimedOut)
            {
                throw new OcrProcessingException(OcrErrorCode.Timeout, $"Rendering exceeded the time limit of {_options.RenderTimeoutSeconds} seconds.");
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int NeedToPauseNow(PdfiumLibrary.PauseInterface* pause)
        {
            try
            {
                return GCHandle.FromIntPtr(pause->User).Target is PauseState { ShouldStop: true } ? 1 : 0;
            }
            catch
            {
                // Never let an exception cross into native code; pausing is the safe answer.
                return 1;
            }
        }
    }

    private sealed class PauseState(CancellationToken cancellationToken, long deadlineTimestamp)
    {
        public CancellationToken CancellationToken => cancellationToken;

        public bool TimedOut => Stopwatch.GetTimestamp() > deadlineTimestamp;

        public bool ShouldStop => cancellationToken.IsCancellationRequested || TimedOut;
    }
}
