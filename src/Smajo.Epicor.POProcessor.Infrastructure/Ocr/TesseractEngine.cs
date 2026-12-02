using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>
/// One initialised Tesseract instance (<c>TessBaseAPI</c>) with the configured languages loaded. Initialisation
/// loads the language model and is expensive, so instances are pooled and reused across pages and requests.
/// </summary>
/// <remarks>
/// Not thread-safe: an instance must be used by one caller at a time (guaranteed by <see cref="TesseractOcrEngine"/>).
/// Engine mode is LSTM only (OEM 1), which works with tessdata, tessdata_fast and tessdata_best files.
/// </remarks>
internal sealed unsafe class TesseractEngine : IDisposable
{
    private static int _liveEngines;

    private readonly TesseractLibrary _library;
    private nint _handle;

    private TesseractEngine(TesseractLibrary library, nint handle, string languages)
    {
        _library = library;
        _handle = handle;
        Languages = languages;
        Interlocked.Increment(ref _liveEngines);
    }

    /// <summary>Engines not yet disposed (diagnostics; used by tests).</summary>
    public static int LiveEngines => Volatile.Read(ref _liveEngines);

    /// <summary>Languages Tesseract actually initialised, for example <c>eng</c>.</summary>
    public string Languages { get; }

    /// <exception cref="OcrProcessingException"><see cref="OcrErrorCode.LanguageDataMissing"/> or <see cref="OcrErrorCode.EngineUnavailable"/>.</exception>
    public static TesseractEngine Create(TesseractLibrary library, TesseractOptions options)
    {
        var handle = library.Create();
        if (handle == 0)
        {
            throw new OcrProcessingException(OcrErrorCode.EngineUnavailable, "The OCR engine could not be created.");
        }

        // Language codes are validated ASCII; the data path needs the encoding the native file APIs expect.
        var dataPath = TesseractPath.Encode(options.ResolvedDataPath);
        if (dataPath is null)
        {
            library.Delete(handle);
            throw new OcrProcessingException(
                OcrErrorCode.LanguageDataMissing,
                "The configured language data path cannot be opened by the OCR engine on this system.");
        }

        var languages = Encoding.ASCII.GetBytes(options.Languages + '\0');
        int status;
        fixed (byte* dataPathPointer = dataPath)
        fixed (byte* languagesPointer = languages)
        {
            status = library.Init2(handle, dataPathPointer, languagesPointer, TesseractLibrary.OcrEngineModeLstmOnly);
        }

        if (status != 0)
        {
            library.End(handle);
            library.Delete(handle);
            throw new OcrProcessingException(
                OcrErrorCode.LanguageDataMissing,
                "The OCR engine could not be initialised with the configured language data.");
        }

        library.SetPageSegMode(handle, (int)options.PageSegmentationMode);
        var initialised = library.GetInitLanguages(handle);
        return new TesseractEngine(library, handle, initialised == null ? options.Languages : new string((sbyte*)initialised));
    }

    /// <summary>Recognises the words of <paramref name="image"/>, honouring cancellation and the per-page time limit.</summary>
    public IReadOnlyList<OcrRecognizedWord> Recognize(RenderedPageImage image, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        var pixels = image.Pixels;
        if (pixels.Length < (long)image.Stride * image.PixelHeight)
        {
            throw new OcrProcessingException(OcrErrorCode.InvalidImage, "The page image buffer is smaller than its declared size.");
        }

        try
        {
            // Tesseract copies the pixels into its own image, so the span only has to stay valid for this call.
            fixed (byte* data = pixels)
            {
                _library.SetImage(_handle, data, image.PixelWidth, image.PixelHeight, image.BytesPerPixel, image.Stride);
            }

            _library.SetSourceResolution(_handle, (int)Math.Round(image.Dpi));
            RecognizeWithMonitor(timeout, cancellationToken);
            return ReadWords();
        }
        finally
        {
            // Releases the image and the recognition results; the loaded language model is kept.
            _library.Clear(_handle);
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
        {
            _library.End(handle);
            _library.Delete(handle);
            Interlocked.Decrement(ref _liveEngines);
        }
    }

    private void RecognizeWithMonitor(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var state = new CancelState(cancellationToken, Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency));
        var stateHandle = GCHandle.Alloc(state);
        var monitor = _library.MonitorCreate();
        try
        {
            _library.MonitorSetCancelFunc(monitor, &ShouldCancel);
            _library.MonitorSetCancelThis(monitor, GCHandle.ToIntPtr(stateHandle));

            var status = _library.Recognize(_handle, monitor);

            cancellationToken.ThrowIfCancellationRequested();
            if (state.TimedOut)
            {
                throw new OcrProcessingException(OcrErrorCode.Timeout, $"Recognition exceeded the time limit of {timeout.TotalSeconds:F0} seconds.");
            }

            if (status != 0)
            {
                throw new OcrProcessingException(OcrErrorCode.RecognitionFailed, "The OCR engine failed to recognise the page.");
            }
        }
        finally
        {
            _library.MonitorDelete(monitor);
            stateHandle.Free();
        }
    }

    private List<OcrRecognizedWord> ReadWords()
    {
        var words = new List<OcrRecognizedWord>();
        var iterator = _library.GetIterator(_handle);
        if (iterator == 0)
        {
            return words;
        }

        try
        {
            var pageIterator = _library.ResultIteratorGetPageIterator(iterator);
            var block = -1;
            var line = -1;
            do
            {
                if (_library.PageIteratorIsAtBeginningOf(pageIterator, TesseractLibrary.LevelBlock) != 0)
                {
                    block++;
                }

                if (_library.PageIteratorIsAtBeginningOf(pageIterator, TesseractLibrary.LevelTextLine) != 0)
                {
                    line++;
                }

                var textPointer = _library.ResultIteratorGetUtf8Text(iterator, TesseractLibrary.LevelWord);
                if (textPointer == null)
                {
                    continue;
                }

                string text;
                try
                {
                    text = Marshal.PtrToStringUTF8((nint)textPointer) ?? string.Empty;
                }
                finally
                {
                    _library.DeleteText(textPointer);
                }

                int left, top, right, bottom;
                if (string.IsNullOrWhiteSpace(text)
                    || _library.PageIteratorBoundingBox(pageIterator, TesseractLibrary.LevelWord, &left, &top, &right, &bottom) == 0
                    || right <= left || bottom <= top || left < 0 || top < 0)
                {
                    continue;
                }

                // Tesseract word confidence is 0-100 (higher is better); the contract uses 0..1.
                var confidence = _library.ResultIteratorConfidence(iterator, TesseractLibrary.LevelWord);
                double? normalizedConfidence = confidence is >= 0 and <= 100 ? confidence / 100d : null;

                words.Add(new OcrRecognizedWord(
                    text.Trim(),
                    new PixelBoundingBox(left, top, right - left, bottom - top),
                    normalizedConfidence,
                    Math.Max(block, 0),
                    Math.Max(line, 0)));
            }
            while (_library.ResultIteratorNext(iterator, TesseractLibrary.LevelWord) != 0);
        }
        finally
        {
            _library.ResultIteratorDelete(iterator);
        }

        return words;
    }

    /// <summary>Tesseract cancel callback (<c>bool (*)(void* cancel_this, int words)</c>), polled during recognition.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ShouldCancel(nint cancelThis, int words)
    {
        try
        {
            return GCHandle.FromIntPtr(cancelThis).Target is CancelState { ShouldStop: true } ? (byte)1 : (byte)0;
        }
        catch
        {
            // Never let an exception cross into native code; cancelling is the safe answer.
            return 1;
        }
    }

    private sealed class CancelState(CancellationToken cancellationToken, long deadlineTimestamp)
    {
        public bool TimedOut => Stopwatch.GetTimestamp() > deadlineTimestamp;

        public bool ShouldStop => cancellationToken.IsCancellationRequested || TimedOut;
    }
}
