using System.Globalization;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Integration;

namespace Smajo.Epicor.POProcessor.Worker;

/// <summary>
/// Sends approved purchase orders to the Sales Order target (Phase 1H): one integration job at a time, one DI scope per
/// job. Runs only when <see cref="IntegrationOptions.Enabled"/>. Several Worker instances may run side by side; the
/// queue never hands the same job to two of them.
/// </summary>
internal sealed partial class IntegrationWorker : BackgroundService
{
    private static readonly TimeSpan FailurePause = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly IntegrationOptions _options;
    private readonly ILogger<IntegrationWorker> _logger;
    private readonly string _workerId = string.Create(CultureInfo.InvariantCulture, $"{Environment.MachineName}:{Environment.ProcessId}:integration");

    public IntegrationWorker(IServiceScopeFactory scopes, IOptions<IntegrationOptions> options, ILogger<IntegrationWorker> logger)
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

        LogStarted(_options.Target, _options.PollIntervalSeconds);
        var idleDelay = TimeSpan.FromSeconds(_options.PollIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool processed;
                await using (var scope = _scopes.CreateAsyncScope())
                {
                    processed = await scope.ServiceProvider.GetRequiredService<IntegrationProcessingService>().ProcessNextAsync(_workerId, stoppingToken);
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
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Integration worker disabled (Integration:Enabled is false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Integration worker started (target {Target}, poll interval {PollIntervalSeconds} s)")]
    private partial void LogStarted(string target, int pollIntervalSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Integration loop failed ({ExceptionType}); retrying after a pause")]
    private partial void LogLoopFailed(string exceptionType);
}
