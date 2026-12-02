using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Native;

namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>
/// Minimal binding to the Tesseract 5 C API (capi.h) through unmanaged function pointers (cdecl).
/// </summary>
/// <remarks>
/// Leptonica is loaded first from the same directory, so Windows resolves Tesseract's dependency to that exact file
/// rather than searching PATH. The libraries are loaded once per process and never unloaded. Individual
/// <c>TessBaseAPI</c> instances are not thread-safe; see <see cref="TesseractEngine"/>.
/// </remarks>
internal sealed unsafe class TesseractLibrary
{
    public const int OcrEngineModeLstmOnly = 1;
    public const int LevelBlock = 0;
    public const int LevelTextLine = 2;
    public const int LevelWord = 3;

    private static readonly Lock LoadLock = new();
    private static TesseractLibrary? _instance;

    private TesseractLibrary(nint library)
    {
        nint Export(string name) => NativeLibraryLocator.Export(library, name);

        Version = (delegate* unmanaged[Cdecl]<byte*>)Export("TessVersion");
        Create = (delegate* unmanaged[Cdecl]<nint>)Export("TessBaseAPICreate");
        Delete = (delegate* unmanaged[Cdecl]<nint, void>)Export("TessBaseAPIDelete");
        End = (delegate* unmanaged[Cdecl]<nint, void>)Export("TessBaseAPIEnd");
        Init2 = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, int>)Export("TessBaseAPIInit2");
        GetInitLanguages = (delegate* unmanaged[Cdecl]<nint, byte*>)Export("TessBaseAPIGetInitLanguagesAsString");
        SetPageSegMode = (delegate* unmanaged[Cdecl]<nint, int, void>)Export("TessBaseAPISetPageSegMode");
        SetImage = (delegate* unmanaged[Cdecl]<nint, byte*, int, int, int, int, void>)Export("TessBaseAPISetImage");
        SetSourceResolution = (delegate* unmanaged[Cdecl]<nint, int, void>)Export("TessBaseAPISetSourceResolution");
        Recognize = (delegate* unmanaged[Cdecl]<nint, nint, int>)Export("TessBaseAPIRecognize");
        Clear = (delegate* unmanaged[Cdecl]<nint, void>)Export("TessBaseAPIClear");
        GetIterator = (delegate* unmanaged[Cdecl]<nint, nint>)Export("TessBaseAPIGetIterator");
        ResultIteratorDelete = (delegate* unmanaged[Cdecl]<nint, void>)Export("TessResultIteratorDelete");
        ResultIteratorNext = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("TessResultIteratorNext");
        ResultIteratorGetUtf8Text = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Export("TessResultIteratorGetUTF8Text");
        ResultIteratorConfidence = (delegate* unmanaged[Cdecl]<nint, int, float>)Export("TessResultIteratorConfidence");
        ResultIteratorGetPageIterator = (delegate* unmanaged[Cdecl]<nint, nint>)Export("TessResultIteratorGetPageIterator");
        PageIteratorBoundingBox = (delegate* unmanaged[Cdecl]<nint, int, int*, int*, int*, int*, int>)Export("TessPageIteratorBoundingBox");
        PageIteratorIsAtBeginningOf = (delegate* unmanaged[Cdecl]<nint, int, int>)Export("TessPageIteratorIsAtBeginningOf");
        DeleteText = (delegate* unmanaged[Cdecl]<byte*, void>)Export("TessDeleteText");
        MonitorCreate = (delegate* unmanaged[Cdecl]<nint>)Export("TessMonitorCreate");
        MonitorDelete = (delegate* unmanaged[Cdecl]<nint, void>)Export("TessMonitorDelete");
        MonitorSetCancelFunc = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, byte>, void>)Export("TessMonitorSetCancelFunc");
        MonitorSetCancelThis = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("TessMonitorSetCancelThis");
    }

    public delegate* unmanaged[Cdecl]<byte*> Version { get; }

    public delegate* unmanaged[Cdecl]<nint> Create { get; }

    public delegate* unmanaged[Cdecl]<nint, void> Delete { get; }

    public delegate* unmanaged[Cdecl]<nint, void> End { get; }

    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, int> Init2 { get; }

    public delegate* unmanaged[Cdecl]<nint, byte*> GetInitLanguages { get; }

    public delegate* unmanaged[Cdecl]<nint, int, void> SetPageSegMode { get; }

    public delegate* unmanaged[Cdecl]<nint, byte*, int, int, int, int, void> SetImage { get; }

    public delegate* unmanaged[Cdecl]<nint, int, void> SetSourceResolution { get; }

    public delegate* unmanaged[Cdecl]<nint, nint, int> Recognize { get; }

    public delegate* unmanaged[Cdecl]<nint, void> Clear { get; }

    public delegate* unmanaged[Cdecl]<nint, nint> GetIterator { get; }

    public delegate* unmanaged[Cdecl]<nint, void> ResultIteratorDelete { get; }

    public delegate* unmanaged[Cdecl]<nint, int, int> ResultIteratorNext { get; }

    public delegate* unmanaged[Cdecl]<nint, int, byte*> ResultIteratorGetUtf8Text { get; }

    public delegate* unmanaged[Cdecl]<nint, int, float> ResultIteratorConfidence { get; }

    public delegate* unmanaged[Cdecl]<nint, nint> ResultIteratorGetPageIterator { get; }

    public delegate* unmanaged[Cdecl]<nint, int, int*, int*, int*, int*, int> PageIteratorBoundingBox { get; }

    public delegate* unmanaged[Cdecl]<nint, int, int> PageIteratorIsAtBeginningOf { get; }

    public delegate* unmanaged[Cdecl]<byte*, void> DeleteText { get; }

    public delegate* unmanaged[Cdecl]<nint> MonitorCreate { get; }

    public delegate* unmanaged[Cdecl]<nint, void> MonitorDelete { get; }

    public delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, int, byte>, void> MonitorSetCancelFunc { get; }

    public delegate* unmanaged[Cdecl]<nint, nint, void> MonitorSetCancelThis { get; }

    /// <summary>The native engine version string, for example <c>5.5.0</c>.</summary>
    public string EngineVersion => new((sbyte*)Version());

    /// <summary>Loads Leptonica and Tesseract once per process.</summary>
    /// <exception cref="OcrProcessingException"><see cref="OcrErrorCode.EngineUnavailable"/>.</exception>
    public static TesseractLibrary GetOrLoad(string? configuredDirectory)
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

            var leptonica = NativeLibraryLocator.Find(TesseractOptions.LeptonicaFileName, configuredDirectory);
            var tesseract = NativeLibraryLocator.Find(TesseractOptions.LibraryFileName, configuredDirectory);
            if (leptonica is null || tesseract is null
                || !NativeLibraryLocator.TryLoad(leptonica, out _)
                || !NativeLibraryLocator.TryLoad(tesseract, out var handle))
            {
                // A load failure usually means a missing Microsoft Visual C++ 2015-2022 runtime (x64/x86).
                throw Unavailable(null);
            }

            try
            {
                _instance = new TesseractLibrary(handle);
                return _instance;
            }
            catch (EntryPointNotFoundException exception)
            {
                throw Unavailable(exception);
            }
        }
    }

    private static OcrProcessingException Unavailable(Exception? inner) =>
        new(OcrErrorCode.EngineUnavailable, "The OCR engine (Tesseract) is not available on this server.", inner);
}
