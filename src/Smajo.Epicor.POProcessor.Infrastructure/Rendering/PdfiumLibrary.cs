using System.Runtime.InteropServices;
using System.Text;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Native;

namespace Smajo.Epicor.POProcessor.Infrastructure.Rendering;

/// <summary>
/// Minimal binding to the PDFium C API (fpdfview.h, fpdf_progressive.h) through unmanaged function pointers.
/// </summary>
/// <remarks>
/// <para>
/// PDFium keeps global state and is <b>not thread-safe</b>: every call must be made while holding <see cref="Gate"/>.
/// The library is loaded and initialised once per process (<c>FPDF_InitLibrary</c>) and intentionally never
/// unloaded; documents, pages and bitmaps are released deterministically by their owners.
/// </para>
/// <para>
/// The binary is the non-V8, non-XFA build from <c>bblanchon.PDFium.Win32</c>, so PDF JavaScript is not supported
/// and cannot run. Exports use <c>__stdcall</c> on 32-bit Windows (FPDF_CALLCONV) and the single x64 convention otherwise.
/// </para>
/// </remarks>
internal sealed unsafe class PdfiumLibrary
{
    public const int BitmapGray = 1;
    public const int BitmapBgra = 4;
    public const int RenderAnnotations = 0x01;
    public const int RenderToBeContinued = 1;
    public const int RenderDone = 2;
    public const uint ErrorPassword = 4;
    public const uint ErrorSecurity = 5;

    private static readonly Lock LoadLock = new();
    private static PdfiumLibrary? _instance;

    private static int _liveDocuments;
    private static int _livePages;
    private static int _liveBitmaps;

    private PdfiumLibrary(nint library)
    {
        var initLibrary = (delegate* unmanaged[Stdcall]<void>)NativeLibraryLocator.Export(library, "FPDF_InitLibrary");
        LoadDocument = (delegate* unmanaged[Stdcall]<byte*, byte*, nint>)NativeLibraryLocator.Export(library, "FPDF_LoadDocument");
        CloseDocumentFunction = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibraryLocator.Export(library, "FPDF_CloseDocument");
        GetPageCount = (delegate* unmanaged[Stdcall]<nint, int>)NativeLibraryLocator.Export(library, "FPDF_GetPageCount");
        LoadPageFunction = (delegate* unmanaged[Stdcall]<nint, int, nint>)NativeLibraryLocator.Export(library, "FPDF_LoadPage");
        ClosePageFunction = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibraryLocator.Export(library, "FPDF_ClosePage");
        GetPageWidth = (delegate* unmanaged[Stdcall]<nint, float>)NativeLibraryLocator.Export(library, "FPDF_GetPageWidthF");
        GetPageHeight = (delegate* unmanaged[Stdcall]<nint, float>)NativeLibraryLocator.Export(library, "FPDF_GetPageHeightF");
        GetLastError = (delegate* unmanaged[Stdcall]<uint>)NativeLibraryLocator.Export(library, "FPDF_GetLastError");
        BitmapCreateFunction = (delegate* unmanaged[Stdcall]<int, int, int, void*, int, nint>)NativeLibraryLocator.Export(library, "FPDFBitmap_CreateEx");
        BitmapFillRect = (delegate* unmanaged[Stdcall]<nint, int, int, int, int, uint, int>)NativeLibraryLocator.Export(library, "FPDFBitmap_FillRect");
        BitmapDestroyFunction = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibraryLocator.Export(library, "FPDFBitmap_Destroy");
        RenderStart = (delegate* unmanaged[Stdcall]<nint, nint, int, int, int, int, int, int, PauseInterface*, int>)NativeLibraryLocator.Export(library, "FPDF_RenderPageBitmap_Start");
        RenderContinue = (delegate* unmanaged[Stdcall]<nint, PauseInterface*, int>)NativeLibraryLocator.Export(library, "FPDF_RenderPage_Continue");
        RenderClose = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibraryLocator.Export(library, "FPDF_RenderPage_Close");

        initLibrary();
    }

    /// <summary>Serialises all PDFium calls in the process.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Open PDFium documents, pages and bitmaps (diagnostics; used by tests to verify disposal).</summary>
    public static (int Documents, int Pages, int Bitmaps) LiveHandles => (Volatile.Read(ref _liveDocuments), Volatile.Read(ref _livePages), Volatile.Read(ref _liveBitmaps));

    public delegate* unmanaged[Stdcall]<nint, int> GetPageCount { get; }

    public delegate* unmanaged[Stdcall]<nint, float> GetPageWidth { get; }

    public delegate* unmanaged[Stdcall]<nint, float> GetPageHeight { get; }

    public delegate* unmanaged[Stdcall]<uint> GetLastError { get; }

    public delegate* unmanaged[Stdcall]<nint, int, int, int, int, uint, int> BitmapFillRect { get; }

    public delegate* unmanaged[Stdcall]<nint, nint, int, int, int, int, int, int, PauseInterface*, int> RenderStart { get; }

    public delegate* unmanaged[Stdcall]<nint, PauseInterface*, int> RenderContinue { get; }

    public delegate* unmanaged[Stdcall]<nint, void> RenderClose { get; }

    private delegate* unmanaged[Stdcall]<byte*, byte*, nint> LoadDocument { get; }

    private delegate* unmanaged[Stdcall]<nint, void> CloseDocumentFunction { get; }

    private delegate* unmanaged[Stdcall]<nint, int, nint> LoadPageFunction { get; }

    private delegate* unmanaged[Stdcall]<nint, void> ClosePageFunction { get; }

    private delegate* unmanaged[Stdcall]<int, int, int, void*, int, nint> BitmapCreateFunction { get; }

    private delegate* unmanaged[Stdcall]<nint, void> BitmapDestroyFunction { get; }

    /// <summary>Loads and initialises PDFium once per process.</summary>
    /// <exception cref="OcrProcessingException"><see cref="OcrErrorCode.RendererUnavailable"/>.</exception>
    public static PdfiumLibrary GetOrLoad(string? configuredDirectory)
    {
        if (Volatile.Read(ref _instance) is { } existing)
        {
            return existing;
        }

        lock (LoadLock)
        {
            if (_instance is not null)
            {
                return _instance;
            }

            var path = NativeLibraryLocator.Find(PdfiumOptions.LibraryFileName, configuredDirectory);
            if (path is null || !NativeLibraryLocator.TryLoad(path, out var handle))
            {
                throw Unavailable(null);
            }

            try
            {
                _instance = new PdfiumLibrary(handle);
                return _instance;
            }
            catch (EntryPointNotFoundException exception)
            {
                throw Unavailable(exception);
            }
        }
    }

    /// <summary>Opens a document (UTF-8 path). Must hold <see cref="Gate"/>. Returns 0 on failure.</summary>
    public nint OpenDocument(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path + '\0');
        nint document;
        fixed (byte* pathPointer = bytes)
        {
            document = LoadDocument(pathPointer, null);
        }

        if (document != 0)
        {
            Interlocked.Increment(ref _liveDocuments);
        }

        return document;
    }

    public void CloseDocument(nint document)
    {
        CloseDocumentFunction(document);
        Interlocked.Decrement(ref _liveDocuments);
    }

    public nint LoadPage(nint document, int index)
    {
        var page = LoadPageFunction(document, index);
        if (page != 0)
        {
            Interlocked.Increment(ref _livePages);
        }

        return page;
    }

    public void ClosePage(nint page)
    {
        ClosePageFunction(page);
        Interlocked.Decrement(ref _livePages);
    }

    /// <summary>Wraps caller-owned pixel memory as a PDFium bitmap (PDFium does not free it). Returns 0 on failure.</summary>
    public nint CreateBitmap(int width, int height, int format, void* buffer, int stride)
    {
        var bitmap = BitmapCreateFunction(width, height, format, buffer, stride);
        if (bitmap != 0)
        {
            Interlocked.Increment(ref _liveBitmaps);
        }

        return bitmap;
    }

    public void DestroyBitmap(nint bitmap)
    {
        BitmapDestroyFunction(bitmap);
        Interlocked.Decrement(ref _liveBitmaps);
    }

    private static OcrProcessingException Unavailable(Exception? inner) =>
        new(OcrErrorCode.RendererUnavailable, "The PDF rendering engine (PDFium) is not available on this server.", inner);

    /// <summary>IFSDK_PAUSE (fpdf_progressive.h), version 1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PauseInterface
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<PauseInterface*, int> NeedToPauseNow;
        public nint User;
    }
}
