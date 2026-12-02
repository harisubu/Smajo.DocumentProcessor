using System.Text.Json;
using Microsoft.Extensions.Logging;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Review;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Rules;

/// <summary>
/// Customer rules administration (Phase 1G-2, Administrators, audited): create, change metadata, add versions,
/// dry-run (simulate) and read evaluations. Conditions are never changed in place: every change is a new version.
/// </summary>
public sealed class RuleAdministrationService
{
    public const int MaxPageSize = 200;
    public const int MaxSimulationDocuments = 500;
    public const int DefaultSimulationDays = 30;

    private readonly IRuleStore _rules;
    private readonly IReviewStore _review;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;

    public RuleAdministrationService(IRuleStore rules, IReviewStore review, IAuditWriter audit, IUnitOfWork unitOfWork, ICurrentUser currentUser, TimeProvider timeProvider)
    {
        _rules = rules;
        _review = review;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
    }

    public Task<PagedResult<RuleSummary>> ListAsync(Guid? customerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        CheckPaging(page, pageSize);
        return _rules.ListAsync(customerId, page, pageSize, cancellationToken);
    }

    public async Task<RuleDetail> GetAsync(Guid ruleId, CancellationToken cancellationToken) =>
        await _rules.GetAsync(ruleId, cancellationToken) ?? throw new NotFoundException("The rule does not exist.");

    public async Task<RuleDetail> CreateAsync(RuleInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = RequiredText(input.Name, "name", 200);
        if (!Enum.IsDefined(input.Action) || !Enum.IsDefined(input.Mode))
        {
            throw new InvalidRequestException("action or mode is not valid.");
        }

        if (!await _review.IsActiveCustomerAsync(input.CustomerId, cancellationToken))
        {
            throw new InvalidRequestException("The customer does not exist or is inactive.");
        }

        var now = _timeProvider.GetUtcNow();
        var ruleId = Guid.CreateVersion7();
        var version = NewVersion(ruleId, 1, input.Action, new RuleVersionInput(input.Conditions, input.RejectReason, input.EffectiveFrom, input.EffectiveTo, "Created"), now);
        _rules.AddRule(new NewRule(ruleId, input.CustomerId, name, input.Action, input.Mode, input.Priority, input.IsEnabled, now, _currentUser.UserId), version);
        Audit("Rule.Created", ruleId, now, new { input.CustomerId, Name = name, input.Action, input.Mode, input.Priority, input.IsEnabled, VersionId = version.Id, version.Conditions, version.RejectReason, version.EffectiveFrom, version.EffectiveTo });
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(ruleId, cancellationToken);
    }

    public async Task<RuleDetail> UpdateAsync(Guid ruleId, uint? expectedVersion, RuleUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var normalized = update with { Name = RequiredText(update.Name, "name", 200) };
        if (!Enum.IsDefined(update.Mode))
        {
            throw new InvalidRequestException("mode is not valid.");
        }

        var now = _timeProvider.GetUtcNow();
        if (!await _rules.StageUpdateAsync(ruleId, expectedVersion, normalized, _currentUser.UserId, now, cancellationToken))
        {
            throw new NotFoundException("The rule does not exist.");
        }

        Audit("Rule.Updated", ruleId, now, normalized);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(ruleId, cancellationToken);
    }

    public async Task<RuleDetail> AddVersionAsync(Guid ruleId, RuleVersionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var rule = await GetAsync(ruleId, cancellationToken);
        var now = _timeProvider.GetUtcNow();
        var version = NewVersion(ruleId, rule.Versions.Max(item => item.VersionNumber) + 1, rule.Action, input, now);
        _rules.AddVersion(version);
        Audit("Rule.VersionAdded", ruleId, now, new { VersionId = version.Id, version.VersionNumber, version.Conditions, version.RejectReason, version.EffectiveFrom, version.EffectiveTo, version.Comment });
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetAsync(ruleId, cancellationToken);
    }

    /// <summary>
    /// Dry run of a version (default: the latest) over the customer's documents processed in the last
    /// <paramref name="days"/> days, with their values at processing time. The duplicate-approval guard is evaluated
    /// against today's approvals. Nothing is written.
    /// </summary>
    public async Task<RuleSimulation> SimulateAsync(Guid ruleId, Guid? versionId, int? days, CancellationToken cancellationToken)
    {
        if (days is < 1 or > 366)
        {
            throw new InvalidRequestException("days must be between 1 and 366.");
        }

        var rule = await GetAsync(ruleId, cancellationToken);
        var version = versionId is { } id
            ? rule.Versions.FirstOrDefault(item => item.Id == id) ?? throw new NotFoundException("The rule version does not exist.")
            : rule.Versions.MaxBy(item => item.VersionNumber)!;
        var effective = new EffectiveRule(rule.Id, version.Id, version.VersionNumber, rule.Name, rule.Action, RuleMode.Shadow, rule.Priority, version.Conditions, version.RejectReason);
        var from = _timeProvider.GetUtcNow().AddDays(-(days ?? DefaultSimulationDays));
        var documents = await _rules.GetSimulationDocumentsAsync(rule.CustomerId, from, MaxSimulationDocuments, cancellationToken);

        var results = new List<SimulatedDocument>();
        foreach (var document in documents)
        {
            var extraction = JsonSerializer.Deserialize<PurchaseOrderExtractionResultDto>(document.ExtractionResultJson, PurchaseOrderExtractionJson.Options);
            if (extraction?.PurchaseOrder is not { } purchaseOrder)
            {
                continue;
            }

            var facts = RuleFacts.From(purchaseOrder, extraction);
            var reviewDocument = new ReviewDocument(document.DocumentId, DocumentProcessingStatus.Processed, null, false, rule.CustomerId, document.CustomerMatchStatus, purchaseOrder, null);
            var duplicate = await FindDuplicateAsync(reviewDocument, purchaseOrder, document.DocumentId, cancellationToken);
            var initialStatus = extraction.Status == Domain.PurchaseOrders.PurchaseOrderExtractionStatus.Completed ? DocumentReviewStatus.PendingReview : DocumentReviewStatus.NeedsCorrection;
            var (outcome, conditions, guards) = RuleEngine.EvaluateOne(
                effective, new RuleGuardContext(facts, document.CustomerMatchStatus == CustomerMatchStatus.Matched, initialStatus, false, duplicate), alreadyActed: false);
            results.Add(new SimulatedDocument(document.DocumentId, document.FileName, document.ReviewStatus, outcome, conditions, guards));
        }

        return new RuleSimulation(
            rule.Id, version.Id, version.VersionNumber, rule.Action, from, results.Count,
            results.Count(item => item.Outcome == RuleEvaluationOutcome.ShadowMatched),
            results.Count(item => item.Outcome == RuleEvaluationOutcome.BlockedByGuard),
            results.Count(item => item.Outcome == RuleEvaluationOutcome.NotMatched),
            results);
    }

    public Task<PagedResult<RuleEvaluationView>> GetEvaluationsAsync(Guid? ruleId, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken)
    {
        CheckPaging(page, pageSize);
        return _rules.GetEvaluationsAsync(ruleId, documentId, page, pageSize, cancellationToken);
    }

    private async Task<Guid?> FindDuplicateAsync(ReviewDocument document, PurchaseOrderDto purchaseOrder, Guid documentId, CancellationToken cancellationToken)
    {
        var normalized = CustomerPoNumber.Normalize(purchaseOrder.Header.PurchaseOrderNumber);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        var existing = await _review.FindActiveApprovalAsync(ReviewService.CustomerKey(document, purchaseOrder), normalized, cancellationToken);
        return existing == documentId ? null : existing;
    }

    private NewRuleVersion NewVersion(Guid ruleId, int number, RuleAction action, RuleVersionInput input, DateTimeOffset now)
    {
        RuleConditionEvaluator.Validate(input.Conditions);
        var reason = input.RejectReason?.Trim();
        if (action == RuleAction.AutoReject && string.IsNullOrEmpty(reason))
        {
            throw new InvalidRequestException("rejectReason is required for AutoReject rules (it becomes the rejection comment).");
        }

        if (reason is { Length: > 2000 } || input.Comment is { Length: > 2000 })
        {
            throw new InvalidRequestException("rejectReason and comment must not exceed 2000 characters.");
        }

        var effectiveFrom = input.EffectiveFrom ?? now;
        if (input.EffectiveTo is { } to && to <= effectiveFrom)
        {
            throw new InvalidRequestException("effectiveTo must be after effectiveFrom.");
        }

        return new NewRuleVersion(
            Guid.CreateVersion7(), ruleId, number, input.Conditions!, string.IsNullOrEmpty(reason) ? null : reason, effectiveFrom, input.EffectiveTo,
            string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim(), now, _currentUser.UserId);
    }

    private void Audit(string eventType, Guid ruleId, DateTimeOffset at, object data) =>
        _audit.Add(new AuditEntry(eventType, "Rule", ruleId.ToString(), AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles), at, _currentUser.CorrelationId, data));

    private static void CheckPaging(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
        {
            throw new InvalidRequestException($"page must be 1 or greater and pageSize between 1 and {MaxPageSize}.");
        }
    }

    private static string RequiredText(string? value, string name, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > maxLength)
        {
            throw new InvalidRequestException($"{name} is required (at most {maxLength} characters).");
        }

        return trimmed;
    }
}

/// <summary>
/// Runs the customer's rules once, right after processing (decision D6: never after a correction). Every enabled rule
/// with an effective version is evaluated and recorded; the first active rule that matches and passes the guard rails
/// acts (auto-approve with approved snapshot, or auto-reject with the rule's reason). Shadow rules never act. Rules
/// only run for documents whose customer was identified by a mapping. A failure here never fails processing: the
/// document simply stays in manual review.
/// </summary>
public sealed partial class RuleEngine
{
    private readonly IRuleStore _rules;
    private readonly IReviewStore _review;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RuleEngine> _logger;
    private readonly Integration.IntegrationOptions _integration;

    public RuleEngine(IRuleStore rules, IReviewStore review, IAuditWriter audit, IUnitOfWork unitOfWork, TimeProvider timeProvider, Microsoft.Extensions.Options.IOptions<Integration.IntegrationOptions> integration, ILogger<RuleEngine> logger)
    {
        _integration = integration.Value;
        _rules = rules;
        _review = review;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public static (RuleEvaluationOutcome Outcome, IReadOnlyList<ConditionResult> Conditions, IReadOnlyList<string> GuardFailures) EvaluateOne(
        EffectiveRule rule, RuleGuardContext context, bool alreadyActed)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(context);
        var (matched, conditions) = RuleConditionEvaluator.Evaluate(rule.Conditions, context.Facts);
        if (!matched)
        {
            return (RuleEvaluationOutcome.NotMatched, conditions, []);
        }

        var guards = RuleGuards.Check(rule.Action, context);
        var outcome = guards.Count > 0 ? RuleEvaluationOutcome.BlockedByGuard
            : rule.Mode == RuleMode.Shadow ? RuleEvaluationOutcome.ShadowMatched
            : alreadyActed ? RuleEvaluationOutcome.Superseded
            : RuleEvaluationOutcome.Applied;
        return (outcome, conditions, guards);
    }

    /// <summary>Evaluates and, when a rule applies, acts. Returns the applied action, if any.</summary>
    public async Task<RuleAction?> EvaluateAfterProcessingAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _review.LoadAsync(documentId, cancellationToken);
        if (document is null || document.CustomerMatchStatus != CustomerMatchStatus.Matched || document.CustomerId is not { } customerId
            || document.CurrentValues is not { } current || document.ExtractionResultJson is null)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var rules = await _rules.GetEffectiveRulesAsync(customerId, now, cancellationToken);
        if (rules.Count == 0)
        {
            return null;
        }

        var extraction = JsonSerializer.Deserialize<PurchaseOrderExtractionResultDto>(document.ExtractionResultJson, PurchaseOrderExtractionJson.Options)!;
        var facts = RuleFacts.From(current, extraction);
        Guid? duplicate = null;
        if (CustomerPoNumber.Normalize(current.Header.PurchaseOrderNumber) is { Length: > 0 } normalized)
        {
            duplicate = await _review.FindActiveApprovalAsync(ReviewService.CustomerKey(document, current), normalized, cancellationToken);
        }

        var context = new RuleGuardContext(facts, CustomerMatched: true, document.ReviewStatus, document.IsCorrected, duplicate);
        var evaluations = new List<NewRuleEvaluation>();
        EffectiveRule? applied = null;
        foreach (var rule in rules)
        {
            var (outcome, conditions, guards) = EvaluateOne(rule, context, applied is not null);
            evaluations.Add(new NewRuleEvaluation(documentId, rule, outcome, conditions, guards, now));
            if (outcome == RuleEvaluationOutcome.Applied)
            {
                applied = rule;
            }
        }

        _rules.AddEvaluations(evaluations);
        if (applied is not null)
        {
            var approve = applied.Action == RuleAction.AutoApprove;
            var snapshot = approve ? ReviewService.CreateSnapshot(document, current) : null;
            var comment = approve ? $"Approved automatically by rule '{applied.Name}' (version {applied.VersionNumber})." : applied.RejectReason;
            await _review.StageAsync(
                new ReviewChange(documentId, document.Version, null, now)
                {
                    ActorType = ActorType.Rule,
                    RuleVersionId = applied.VersionId,
                    Action = approve ? WorkflowAction.AutoApprove : WorkflowAction.AutoReject,
                    ToStatus = approve ? DocumentReviewStatus.Approved : DocumentReviewStatus.Rejected,
                    Comment = comment,
                    Snapshot = snapshot,
                    IntegrationTarget = approve && _integration.Enabled ? _integration.Target : null,
                },
                cancellationToken);
            _audit.Add(new AuditEntry(
                approve ? "Document.AutoApproved" : "Document.AutoRejected", "Document", documentId.ToString(), new AuditActor(ActorType.Rule, null, []),
                now, null, new { applied.RuleId, RuleVersionId = applied.VersionId, applied.VersionNumber, RuleName = applied.Name, Comment = comment, SnapshotId = snapshot?.Id },
                documentId));
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogEvaluated(rules.Count, applied?.Action.ToString() ?? "None");
        return applied?.Action;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Customer rules evaluated: {RuleCount}, applied action: {Action}")]
    private partial void LogEvaluated(int ruleCount, string action);
}
