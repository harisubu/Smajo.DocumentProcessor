using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.Rules;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IRuleStore"/>.</summary>
internal sealed class EfRuleStore : IRuleStore
{
    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly POProcessorDbContext _context;

    public EfRuleStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<RuleSummary>> ListAsync(Guid? customerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var rules = _context.CustomerRules.AsNoTracking();
        if (customerId is { } id)
        {
            rules = rules.Where(rule => rule.CustomerId == id);
        }

        var total = await rules.CountAsync(cancellationToken);
        var rows = await (from rule in rules
                          join customer in _context.Customers.AsNoTracking() on rule.CustomerId equals customer.Id
                          orderby customer.Name, rule.Priority, rule.Name
                          select new
                          {
                              Rule = rule,
                              CustomerName = customer.Name,
                              Latest = _context.CustomerRuleVersions.Where(version => version.RuleId == rule.Id).Max(version => (int?)version.VersionNumber) ?? 0,
                          })
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<RuleSummary>(
            rows.Select(row => new RuleSummary(
                row.Rule.Id, row.Rule.CustomerId, row.CustomerName, row.Rule.Name, row.Rule.Action, row.Rule.Mode, row.Rule.Priority,
                row.Rule.IsEnabled, row.Latest, ETag(row.Rule.Version))).ToList(),
            page,
            pageSize,
            total);
    }

    public async Task<RuleDetail?> GetAsync(Guid ruleId, CancellationToken cancellationToken)
    {
        var row = await (from rule in _context.CustomerRules.AsNoTracking()
                         join customer in _context.Customers.AsNoTracking() on rule.CustomerId equals customer.Id
                         where rule.Id == ruleId
                         select new { Rule = rule, CustomerName = customer.Name }).FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var versions = await _context.CustomerRuleVersions.AsNoTracking()
            .Where(version => version.RuleId == ruleId)
            .OrderBy(version => version.VersionNumber)
            .ToListAsync(cancellationToken);
        return new RuleDetail(
            row.Rule.Id, row.Rule.CustomerId, row.CustomerName, row.Rule.Name, row.Rule.Action, row.Rule.Mode, row.Rule.Priority, row.Rule.IsEnabled,
            row.Rule.CreatedAt, row.Rule.UpdatedAt, versions.Select(ToView).ToList(), ETag(row.Rule.Version));
    }

    public void AddRule(NewRule rule, NewRuleVersion firstVersion)
    {
        _context.CustomerRules.Add(new CustomerRuleEntity
        {
            Id = rule.Id,
            CustomerId = rule.CustomerId,
            Name = rule.Name,
            Action = rule.Action,
            Mode = rule.Mode,
            Priority = rule.Priority,
            IsEnabled = rule.IsEnabled,
            CreatedAt = rule.CreatedAt,
            CreatedBy = rule.CreatedBy,
        });
        AddVersion(firstVersion);
    }

    public async Task<bool> StageUpdateAsync(Guid ruleId, uint? expectedVersion, RuleUpdate update, Guid updatedBy, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        var rule = await _context.CustomerRules.FirstOrDefaultAsync(item => item.Id == ruleId, cancellationToken);
        if (rule is null)
        {
            return false;
        }

        if (expectedVersion is { } version)
        {
            _context.Entry(rule).Property(item => item.Version).OriginalValue = version;
        }

        rule.Name = update.Name!;
        rule.Mode = update.Mode;
        rule.Priority = update.Priority;
        rule.IsEnabled = update.IsEnabled;
        rule.UpdatedAt = updatedAt;
        rule.UpdatedBy = updatedBy;
        return true;
    }

    public void AddVersion(NewRuleVersion version) =>
        _context.CustomerRuleVersions.Add(new CustomerRuleVersionEntity
        {
            Id = version.Id,
            RuleId = version.RuleId,
            VersionNumber = version.VersionNumber,
            Conditions = JsonSerializer.Serialize(version.Conditions, Json),
            RejectReason = version.RejectReason,
            EffectiveFrom = version.EffectiveFrom,
            EffectiveTo = version.EffectiveTo,
            Comment = version.Comment,
            CreatedAt = version.CreatedAt,
            CreatedBy = version.CreatedBy,
        });

    public async Task<IReadOnlyList<EffectiveRule>> GetEffectiveRulesAsync(Guid customerId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        // Per rule, the highest version number whose period contains "at".
        var rows = await (from rule in _context.CustomerRules.AsNoTracking()
                          join customer in _context.Customers.AsNoTracking() on rule.CustomerId equals customer.Id
                          where rule.CustomerId == customerId && rule.IsEnabled && customer.IsActive
                          let version = _context.CustomerRuleVersions
                              .Where(item => item.RuleId == rule.Id && item.EffectiveFrom <= at && (item.EffectiveTo == null || item.EffectiveTo > at))
                              .OrderByDescending(item => item.VersionNumber)
                              .FirstOrDefault()
                          where version != null
                          orderby rule.Priority, rule.CreatedAt
                          select new { Rule = rule, Version = version })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new EffectiveRule(
            row.Rule.Id, row.Version!.Id, row.Version.VersionNumber, row.Rule.Name, row.Rule.Action, row.Rule.Mode, row.Rule.Priority,
            Conditions(row.Version.Conditions), row.Version.RejectReason)).ToList();
    }

    public void AddEvaluations(IEnumerable<NewRuleEvaluation> evaluations) =>
        _context.RuleEvaluations.AddRange(evaluations.Select(evaluation => new RuleEvaluationEntity
        {
            DocumentId = evaluation.DocumentId,
            RuleId = evaluation.Rule.RuleId,
            RuleVersionId = evaluation.Rule.VersionId,
            Action = evaluation.Rule.Action,
            Mode = evaluation.Rule.Mode,
            Outcome = evaluation.Outcome,
            ConditionResults = JsonSerializer.Serialize(evaluation.ConditionResults, Json),
            GuardFailures = [.. evaluation.GuardFailures],
            EvaluatedAt = evaluation.EvaluatedAt,
        }));

    public async Task<PagedResult<RuleEvaluationView>> GetEvaluationsAsync(Guid? ruleId, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var evaluations = _context.RuleEvaluations.AsNoTracking();
        if (ruleId is { } rule)
        {
            evaluations = evaluations.Where(item => item.RuleId == rule);
        }

        if (documentId is { } document)
        {
            evaluations = evaluations.Where(item => item.DocumentId == document);
        }

        var total = await evaluations.CountAsync(cancellationToken);
        var rows = await (from evaluation in evaluations
                          join version in _context.CustomerRuleVersions.AsNoTracking() on evaluation.RuleVersionId equals version.Id
                          join item in _context.CustomerRules.AsNoTracking() on evaluation.RuleId equals item.Id
                          orderby evaluation.EvaluatedAt descending, evaluation.Id descending
                          select new { Evaluation = evaluation, version.VersionNumber, RuleName = item.Name })
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<RuleEvaluationView>(
            rows.Select(row => new RuleEvaluationView(
                row.Evaluation.Id, row.Evaluation.DocumentId, row.Evaluation.RuleId, row.RuleName, row.Evaluation.RuleVersionId, row.VersionNumber,
                row.Evaluation.Action, row.Evaluation.Mode, row.Evaluation.Outcome,
                JsonSerializer.Deserialize<List<ConditionResult>>(row.Evaluation.ConditionResults, Json) ?? [],
                row.Evaluation.GuardFailures, row.Evaluation.EvaluatedAt)).ToList(),
            page,
            pageSize,
            total);
    }

    public async Task<IReadOnlyList<SimulationDocument>> GetSimulationDocumentsAsync(Guid customerId, DateTimeOffset since, int max, CancellationToken cancellationToken) =>
        await (from document in _context.Documents.AsNoTracking()
               join extraction in _context.ExtractionResults.AsNoTracking() on document.CurrentExtractionId equals (Guid?)extraction.Id
               where document.CustomerId == customerId && document.ProcessingStatus == DocumentProcessingStatus.Processed
                   && document.ProcessedAt >= since && document.ArchivedAt == null
               orderby document.ProcessedAt descending
               select new SimulationDocument(document.Id, document.OriginalFileName, document.ReviewStatus, document.IsCorrected, document.CustomerMatchStatus, extraction.Result))
            .Take(max)
            .ToListAsync(cancellationToken);

    private static RuleVersionView ToView(CustomerRuleVersionEntity version) => new(
        version.Id, version.VersionNumber, Conditions(version.Conditions), version.RejectReason, version.EffectiveFrom, version.EffectiveTo,
        version.Comment, version.CreatedAt, version.CreatedBy);

    private static List<RuleCondition> Conditions(string json) => JsonSerializer.Deserialize<List<RuleCondition>>(json, Json) ?? [];

    private static string ETag(uint version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
