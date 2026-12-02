using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Integration;

/// <summary>
/// Phase 1H Worker step: claims the next due integration job and sends its approved snapshot to the configured Sales
/// Order target. Checks first that the customer is assigned and has an Epicor reference (resolved at integration time,
/// not at approval). Asks the target for an order already created with the job's idempotency key before submitting,
/// so a retry after an unknown outcome never creates a second Sales Order. Every attempt is recorded. Temporary
/// failures are retried with exponential back-off up to <see cref="IntegrationOptions.MaxAttempts"/>; permanent failures
/// stop immediately. The review status is never changed: an integration failure cannot undo an approval.
/// </summary>
public sealed partial class IntegrationProcessingService
{
    public const string CustomerNotAssigned = "CustomerNotAssigned";
    public const string CustomerEpicorReferenceMissing = "CustomerEpicorReferenceMissing";
    public const string TargetMismatch = "TargetMismatch";
    public const string AttemptsExhausted = "IntegrationAttemptsExhausted";

    private readonly IIntegrationStore _store;
    private readonly ISalesOrderGateway _gateway;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly IntegrationOptions _options;
    private readonly ILogger<IntegrationProcessingService> _logger;

    public IntegrationProcessingService(
        IIntegrationStore store,
        ISalesOrderGateway gateway,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        IOptions<IntegrationOptions> options,
        ILogger<IntegrationProcessingService> logger)
    {
        _store = store;
        _gateway = gateway;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Processes one due job. Returns false when nothing is due.</summary>
    public async Task<bool> ProcessNextAsync(string workerId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var job = await _store.TryClaimNextAsync(workerId, now, TimeSpan.FromMinutes(_options.LeaseMinutes), cancellationToken);
        if (job is null)
        {
            return false;
        }

        SalesOrderResult result;
        if (job.AttemptCount > _options.MaxAttempts)
        {
            result = SalesOrderResult.PermanentFailure(AttemptsExhausted, "The integration attempts are used up.");
        }
        else if (!string.Equals(job.TargetKind, _gateway.TargetKind, StringComparison.Ordinal))
        {
            result = SalesOrderResult.PermanentFailure(TargetMismatch, $"The job was queued for target '{job.TargetKind}', but '{_gateway.TargetKind}' is configured.");
        }
        else
        {
            result = await SendAsync(job, cancellationToken);
        }

        var finished = _timeProvider.GetUtcNow();
        var outcome = result.Succeeded ? IntegrationAttemptOutcome.Succeeded
            : result.Permanent || job.AttemptCount >= _options.MaxAttempts ? IntegrationAttemptOutcome.PermanentFailure
            : IntegrationAttemptOutcome.TransientFailure;
        DateTimeOffset? retryAt = outcome == IntegrationAttemptOutcome.TransientFailure
            ? finished.AddSeconds(_options.RetryDelaySeconds * Math.Pow(2, job.AttemptCount - 1))
            : null;

        await _store.StageResultAsync(new IntegrationAttemptResult(job, outcome, finished, result.Reference, result.ErrorCode, result.ErrorMessage, retryAt), cancellationToken);
        if (outcome != IntegrationAttemptOutcome.TransientFailure)
        {
            _audit.Add(new AuditEntry(
                outcome == IntegrationAttemptOutcome.Succeeded ? "Integration.Succeeded" : "Integration.Failed",
                "IntegrationJob", job.JobId.ToString(System.Globalization.CultureInfo.InvariantCulture), AuditActor.System, finished, null,
                new { job.TargetKind, job.AttemptCount, result.Reference?.ExternalId, result.Reference?.DisplayNumber, result.ErrorCode },
                job.DocumentId));
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogAttempt(job.AttemptCount, outcome.ToString(), result.ErrorCode ?? "-");
        return true;
    }

    private async Task<SalesOrderResult> SendAsync(ClaimedIntegrationJob job, CancellationToken cancellationToken)
    {
        try
        {
            var source = await _store.GetSourceAsync(job, cancellationToken);
            if (source.Customer is not { } customer)
            {
                return SalesOrderResult.PermanentFailure(CustomerNotAssigned, "The purchase order was approved without a customer; it cannot become a Sales Order.");
            }

            if (string.IsNullOrWhiteSpace(customer.EpicorCustId) && customer.EpicorCustNum is null)
            {
                return SalesOrderResult.PermanentFailure(CustomerEpicorReferenceMissing, "The customer has no Epicor customer id or number; maintain it and retry.");
            }

            if (await _gateway.FindExistingAsync(job.IdempotencyKey, cancellationToken) is { } existing)
            {
                return SalesOrderResult.Success(existing);
            }

            var purchaseOrder = JsonSerializer.Deserialize<PurchaseOrderDto>(source.PurchaseOrderJson, PurchaseOrderExtractionJson.Options)
                ?? throw new InvalidOperationException("The approved snapshot is empty.");
            return await _gateway.SubmitAsync(
                new SalesOrderRequest(job.DocumentId, job.SnapshotId, job.IdempotencyKey, source.CustomerPoNumber, purchaseOrder, customer), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Unknown outcome: retried; the idempotency lookup protects against a duplicate order.
            return SalesOrderResult.TransientFailure("GatewayError", exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Integration attempt {AttemptCount} finished: {Outcome} ({ErrorCode})")]
    private partial void LogAttempt(int attemptCount, string outcome, string errorCode);
}

/// <summary>Integration monitoring (every role) and manual retry (Administrators, audited).</summary>
public sealed class IntegrationService
{
    public const int MaxPageSize = 200;

    private readonly IIntegrationStore _store;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public IntegrationService(IIntegrationStore store, IAuditWriter audit, IUnitOfWork unitOfWork, ICurrentUser currentUser, TimeProvider timeProvider)
    {
        _store = store;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public Task<PagedResult<IntegrationJobView>> ListAsync(IntegrationJobStatus? status, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
        {
            throw new InvalidRequestException($"page must be 1 or greater and pageSize between 1 and {MaxPageSize}.");
        }

        return _store.ListAsync(status, documentId, page, pageSize, cancellationToken);
    }

    public async Task<IntegrationJobView> GetAsync(long jobId, CancellationToken cancellationToken) =>
        await _store.GetAsync(jobId, cancellationToken) ?? throw new NotFoundException("The integration job does not exist.");

    /// <summary>Queues a Failed job again (for example after the customer's Epicor reference was maintained).</summary>
    public async Task<IntegrationJobView> RetryAsync(long jobId, CancellationToken cancellationToken)
    {
        var job = await GetAsync(jobId, cancellationToken);
        var now = _timeProvider.GetUtcNow();
        if (!await _store.StageRetryAsync(jobId, _currentUser.UserId, now, cancellationToken))
        {
            throw new InvalidRequestException($"Only failed integration jobs can be retried; this job is {job.Status}.");
        }

        _audit.Add(new AuditEntry(
            "Integration.RetryRequested", "IntegrationJob", jobId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles), now, _currentUser.CorrelationId,
            new { job.LastErrorCode, job.AttemptCount }, job.DocumentId));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(jobId, cancellationToken);
    }
}
