using Microsoft.Extensions.Options;

namespace Smajo.Epicor.POProcessor.Application.Ocr;

/// <summary>
/// Process-wide bound on pages being rendered and recognised at the same time (<see cref="OcrProcessingOptions.MaxConcurrentPages"/>).
/// Waiting is cancellable and FIFO-fair enough for request processing; no queue is kept beyond the waiting callers.
/// </summary>
/// <remarks>
/// Registered as a singleton, so the bound applies to every request handled by the host process. The semaphore is
/// intentionally not disposed: outstanding leases must still be able to release it during shutdown, and a
/// <see cref="SemaphoreSlim"/> whose wait handle is never used holds no unmanaged resources.
/// </remarks>
public sealed class OcrConcurrencyLimiter
{
    private readonly SemaphoreSlim _slots;
    private readonly int _capacity;

    public OcrConcurrencyLimiter(IOptions<OcrProcessingOptions> options)
    {
        _capacity = options.Value.MaxConcurrentPages;
        _slots = new SemaphoreSlim(_capacity, _capacity);
    }

    /// <summary>Waits for a free slot; dispose the returned lease to release it.</summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        return new Lease(_slots);
    }

    /// <summary>Pages currently holding a slot (diagnostics).</summary>
    public int InUse => _capacity - _slots.CurrentCount;

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
