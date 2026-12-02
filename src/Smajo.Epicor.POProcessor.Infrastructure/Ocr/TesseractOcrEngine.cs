using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>
/// <see cref="IOcrEngine"/> backed by the local Tesseract 5.5 engine. Runs entirely in-process; no image or text ever
/// leaves the machine.
/// </summary>
/// <remarks>
/// Keeps a bounded pool of <see cref="TesseractEngine"/> instances (at most <see cref="OcrProcessingOptions.MaxConcurrentPages"/>),
/// created lazily and reused, so the language model is loaded once per instance rather than per page. Each instance is
/// used by one caller at a time. An instance that fails unexpectedly is discarded and recreated on demand.
/// </remarks>
public sealed partial class TesseractOcrEngine : IOcrEngine, IDisposable
{
    private readonly TesseractOptions _options;
    private readonly ILogger<TesseractOcrEngine> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentBag<TesseractEngine> _idle = [];
    private int _disposed;

    public TesseractOcrEngine(IOptions<TesseractOptions> options, IOptions<OcrProcessingOptions> ocrOptions, ILogger<TesseractOcrEngine> logger)
    {
        _options = options.Value;
        _logger = logger;
        var slots = ocrOptions.Value.MaxConcurrentPages;
        _slots = new SemaphoreSlim(slots, slots);
    }

    /// <summary>Live Tesseract instances in the process (diagnostics; used by tests).</summary>
    internal static int LiveEngineCount => TesseractEngine.LiveEngines;

    /// <inheritdoc />
    public async Task<OcrRecognitionResult> RecognizeAsync(RenderedPageImage image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _slots.WaitAsync(cancellationToken);
        TesseractEngine? engine = null;
        var reusable = true;
        try
        {
            engine = await Task.Run(() => Rent(), cancellationToken);
            var words = await Task.Run(() => engine.Recognize(image, _options.PageTimeout, cancellationToken), cancellationToken);
            return new OcrRecognitionResult(words, engine.Languages);
        }
        catch (OcrProcessingException exception) when (exception.Error == OcrErrorCode.RecognitionFailed)
        {
            reusable = false;
            throw;
        }
        catch (Exception exception) when (exception is not (OcrProcessingException or OperationCanceledException))
        {
            reusable = false;
            LogUnexpectedFailure(exception.GetType().Name);
            throw new OcrProcessingException(OcrErrorCode.RecognitionFailed, "The OCR engine failed to recognise the page.", exception);
        }
        finally
        {
            // Reached only after the native call has returned: the awaited Task.Run delegate has completed (a
            // cancellation token never abandons a running delegate), so the engine is idle when it is pooled again.
            if (engine is not null)
            {
                if (reusable)
                {
                    _idle.Add(engine);

                    // Shutdown may have started while this call was running; drain so nothing outlives Dispose.
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        DrainIdleEngines();
                    }
                }
                else
                {
                    engine.Dispose();
                }
            }

            _slots.Release();
        }
    }

    /// <summary>Releases pooled engines. Calls still in flight dispose their engine when they finish.</summary>
    /// <remarks>The semaphore is not disposed: in-flight calls still release it, and it holds no wait handle.</remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            DrainIdleEngines();
        }
    }

    private void DrainIdleEngines()
    {
        while (_idle.TryTake(out var engine))
        {
            engine.Dispose();
        }
    }

    private TesseractEngine Rent()
    {
        if (_idle.TryTake(out var engine))
        {
            return engine;
        }

        var library = TesseractLibrary.GetOrLoad(_options.NativeLibraryPath);
        engine = TesseractEngine.Create(library, _options);
        LogEngineCreated(library.EngineVersion, engine.Languages);
        return engine;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tesseract {EngineVersion} engine initialised (languages: {Languages})")]
    private partial void LogEngineCreated(string engineVersion, string languages);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OCR engine failed unexpectedly ({ExceptionType}); the instance is discarded")]
    private partial void LogUnexpectedFailure(string exceptionType);
}
