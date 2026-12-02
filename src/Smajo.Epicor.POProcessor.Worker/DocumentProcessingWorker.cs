using System.Globalization;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;

namespace Smajo.Epicor.POProcessor.Worker;

/// <summary>
/// Processes uploaded documents from the PostgreSQL job queue (Phase 1D): one document at a time, one DI scope per
/// document. Several Worker instances may run side by side; the queue never hands the same job to two of them.
/// </summary>
/// <remarks>
/// When the queue is empty the worker waits <see cref="ProcessingQueueOptions.PollIntervalSeconds"/>. Infrastructure
/// failures (database unavailable) are logged with their exception type only and retried after a longer pause, so a
/// temporary outage does not stop the host.
/// </remarks>
internal sealed partial class DocumentProcessingWorker : BackgroundService
{
    private static readonly TimeSpan FailurePause = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly ProcessingQueueOptions _options;
    private readonly ILogger<DocumentProcessingWorker> _logger;
    private readonly string _workerId = string.Create(CultureInfo.InvariantCulture, $"{Environment.MachineName}:{Environment.ProcessId}");

    public DocumentProcessingWorker(IServiceScopeFactory scopes, IOptions<ProcessingQueueOptions> options, ILogger<DocumentProcessingWorker> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            LogDisabled();
            return;
        }

        LogStarted(_options.PollIntervalSeconds);
        var idleDelay = TimeSpan.FromSeconds(_options.PollIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool processed;
                await using (var scope = _scopes.CreateAsyncScope())
                {
                    processed = await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().ProcessNextAsync(_workerId, stoppingToken);
                }

                if (!processed)
                {
                    await Task.Delay(idleDelay, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogLoopFailed(exception.GetType().Name);
                try
                {
                    await Task.Delay(FailurePause, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        LogStopped();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Document processing worker started (poll interval {PollIntervalSeconds} s)")]
    private partial void LogStarted(int pollIntervalSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Document processing worker disabled (ProcessingQueue:Enabled = false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Error, Message = "Document processing loop failed ({ExceptionType}); retrying in 30 s")]
    private partial void LogLoopFailed(string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Document processing worker stopped")]
    private partial void LogStopped();
}
