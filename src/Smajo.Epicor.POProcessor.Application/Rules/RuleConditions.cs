using System.Globalization;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.Rules;

public enum RuleOperator
{
    Equals = 1,
    NotEquals = 2,
    Contains = 3,
    StartsWith = 4,
    In = 5,
    NotIn = 6,
    LessThan = 7,
    LessOrEqual = 8,
    GreaterThan = 9,
    GreaterOrEqual = 10,
    Exists = 11,
    NotExists = 12,
}

/// <summary>
/// One declarative condition; all conditions of a rule must hold. <c>Field</c> is a header or party field path
/// (<c>header.grandTotal</c>, <c>buyer.name</c>) or a document fact (<see cref="RuleFacts"/>). <c>Value</c> is an
/// invariant text (decimal "1000.00", ISO date "2026-01-31"); <c>Values</c> is used by <c>In</c>/<c>NotIn</c>.
/// Text comparisons ignore case. Money fields compare their amount. A missing value only satisfies <c>NotExists</c>.
/// </summary>
public sealed record RuleCondition(string Field, RuleOperator Operator, string? Value = null, IReadOnlyList<string>? Values = null);

/// <summary>The outcome of one condition for one document (stored with each evaluation).</summary>
public sealed record ConditionResult(string Field, RuleOperator Operator, bool Matched, string? ActualValue);

/// <summary>The facts a rule sees for a document: the purchase order as processed and document-level facts.</summary>
public sealed record RuleFacts(
    PurchaseOrder PurchaseOrder,
    PurchaseOrderExtractionResultDto Extraction,
    double? MinOcrConfidence)
{
    public const string MinOcrConfidenceFact = "document.minOcrConfidence";
    public const string LineCountFact = "document.lineCount";
    public const string WarningCountFact = "document.warningCount";
    public const string ExtractionStatusFact = "document.extractionStatus";
    public const string ValidationOutcomeFact = "document.validationOutcome";

    public static IReadOnlyCollection<string> DocumentFacts { get; } =
        [MinOcrConfidenceFact, LineCountFact, WarningCountFact, ExtractionStatusFact, ValidationOutcomeFact];

    public static RuleFacts From(PurchaseOrderDto purchaseOrder, PurchaseOrderExtractionResultDto extraction)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        ArgumentNullException.ThrowIfNull(extraction);
        var confidences = (extraction.FieldStates ?? []).Select(state => state.OcrConfidence).OfType<double>().ToList();
        return new RuleFacts(PurchaseOrderExtractionJson.ToPurchaseOrder(purchaseOrder), extraction, confidences.Count > 0 ? confidences.Min() : null);
    }
}

/// <summary>Validates and evaluates rule conditions.</summary>
public static class RuleConditionEvaluator
{
    public const int MaxConditions = 20;

    /// <summary>Sign and decimal point only, as in the extraction contract: "1,000" is refused, never read as 1000.</summary>
    private const NumberStyles InvariantDecimal = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    private enum Kind
    {
        Text,
        Number,
        Date,
    }

    /// <exception cref="InvalidRequestException">A condition is not valid.</exception>
    public static void Validate(IReadOnlyList<RuleCondition>? conditions)
    {
        if (conditions is null || conditions.Count is 0 or > MaxConditions)
        {
            throw new InvalidRequestException($"A rule needs 1 to {MaxConditions} conditions.");
        }

        foreach (var condition in conditions)
        {
            var kind = KindOf(condition.Field)
                ?? throw new InvalidRequestException($"'{condition.Field}' is not a header or party field or a document fact.");
            if (!Enum.IsDefined(condition.Operator))
            {
                throw new InvalidRequestException($"'{condition.Field}': unknown operator.");
            }

            switch (condition.Operator)
            {
                case RuleOperator.Exists or RuleOperator.NotExists:
                    break;
                case RuleOperator.In or RuleOperator.NotIn:
                    if (condition.Values is not { Count: > 0 } values || values.Any(value => !Parses(kind, value)))
                    {
                        throw new InvalidRequestException($"'{condition.Field}': {condition.Operator} needs a non-empty list of valid values.");
                    }

                    break;
                case RuleOperator.Contains or RuleOperator.StartsWith when kind != Kind.Text:
                    throw new InvalidRequestException($"'{condition.Field}': {condition.Operator} applies to text fields only.");
                case RuleOperator.LessThan or RuleOperator.LessOrEqual or RuleOperator.GreaterThan or RuleOperator.GreaterOrEqual when kind == Kind.Text:
                    throw new InvalidRequestException($"'{condition.Field}': {condition.Operator} applies to numbers, amounts and dates only.");
                default:
                    if (condition.Value is null || !Parses(kind, condition.Value))
                    {
                        throw new InvalidRequestException(kind switch
                        {
                            Kind.Number => $"'{condition.Field}': value must be an invariant decimal such as 1000.00.",
                            Kind.Date => $"'{condition.Field}': value must be an ISO date such as 2026-01-31.",
                            _ => $"'{condition.Field}': value is required.",
                        });
                    }

                    break;
            }
        }
    }

    public static (bool Matched, IReadOnlyList<ConditionResult> Results) Evaluate(IReadOnlyList<RuleCondition> conditions, RuleFacts facts)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(facts);
        var results = conditions.Select(condition =>
        {
            var kind = KindOf(condition.Field) ?? Kind.Text;
            var actual = Actual(condition.Field, facts);
            return new ConditionResult(condition.Field, condition.Operator, Matches(condition, kind, actual), actual);
        }).ToList();
        return (results.Count > 0 && results.All(result => result.Matched), results);
    }

    private static bool Matches(RuleCondition condition, Kind kind, string? actual)
    {
        if (condition.Operator == RuleOperator.NotExists)
        {
            return actual is null;
        }

        if (actual is null)
        {
            return false;
        }

        return condition.Operator switch
        {
            RuleOperator.Exists => true,
            RuleOperator.Equals => Compare(kind, actual, condition.Value!) == 0,
            RuleOperator.NotEquals => Compare(kind, actual, condition.Value!) != 0,
            RuleOperator.Contains => actual.Contains(condition.Value!, StringComparison.OrdinalIgnoreCase),
            RuleOperator.StartsWith => actual.StartsWith(condition.Value!, StringComparison.OrdinalIgnoreCase),
            RuleOperator.In => condition.Values!.Any(value => Compare(kind, actual, value) == 0),
            RuleOperator.NotIn => condition.Values!.All(value => Compare(kind, actual, value) != 0),
            RuleOperator.LessThan => Compare(kind, actual, condition.Value!) < 0,
            RuleOperator.LessOrEqual => Compare(kind, actual, condition.Value!) <= 0,
            RuleOperator.GreaterThan => Compare(kind, actual, condition.Value!) > 0,
            RuleOperator.GreaterOrEqual => Compare(kind, actual, condition.Value!) >= 0,
            _ => false,
        };
    }

    private static int Compare(Kind kind, string actual, string expected) => kind switch
    {
        Kind.Number => decimal.Parse(actual, InvariantDecimal, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(expected, InvariantDecimal, CultureInfo.InvariantCulture)),
        Kind.Date => DateOnly.ParseExact(actual, "yyyy-MM-dd", CultureInfo.InvariantCulture).CompareTo(DateOnly.ParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
        _ => string.Compare(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase),
    };

    private static bool Parses(Kind kind, string value) => kind switch
    {
        Kind.Number => decimal.TryParse(value, InvariantDecimal, CultureInfo.InvariantCulture, out _),
        Kind.Date => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        _ => !string.IsNullOrWhiteSpace(value),
    };

    private static Kind? KindOf(string? field)
    {
        switch (field)
        {
            case RuleFacts.MinOcrConfidenceFact or RuleFacts.LineCountFact or RuleFacts.WarningCountFact:
                return Kind.Number;
            case RuleFacts.ExtractionStatusFact or RuleFacts.ValidationOutcomeFact:
                return Kind.Text;
        }

        if (!FieldPath.TryParse(field, out var path) || path.LineIndex is not null)
        {
            return null;
        }

        return path.Kind switch
        {
            FieldValueKind.Decimal or FieldValueKind.Money => Kind.Number,
            FieldValueKind.Date => Kind.Date,
            _ => Kind.Text,
        };
    }

    /// <summary>The comparable text of a field or fact: invariant decimal, ISO date or text; null when absent.</summary>
    private static string? Actual(string field, RuleFacts facts)
    {
        switch (field)
        {
            case RuleFacts.MinOcrConfidenceFact:
                return facts.MinOcrConfidence is { } confidence ? ((decimal)confidence).ToString(CultureInfo.InvariantCulture) : null;
            case RuleFacts.LineCountFact:
                return facts.PurchaseOrder.LineItems.Count.ToString(CultureInfo.InvariantCulture);
            case RuleFacts.WarningCountFact:
                return facts.Extraction.Warnings.Count.ToString(CultureInfo.InvariantCulture);
            case RuleFacts.ExtractionStatusFact:
                return facts.Extraction.Status.ToString();
            case RuleFacts.ValidationOutcomeFact:
                return facts.Extraction.Validation?.Outcome.ToString();
        }

        var value = PurchaseOrderFieldCatalog.GetValue(facts.PurchaseOrder, FieldPath.Parse(field));
        return value?.Kind switch
        {
            null => null,
            FieldValueKind.Money => value.Money!.AmountText,
            FieldValueKind.Decimal => value.Decimal!.Value.ToString(CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }
}

/// <summary>
/// Guard rails: conditions an automatic action needs in addition to the rule's own conditions. Auto-approve requires a
/// matched customer, a complete extraction in PendingReview, a customer PO number, no ambiguous, low-confidence or
/// rejected fields, no failed validation and no other approval of the same customer PO. Auto-reject requires a
/// matched customer and an open review. Neither acts on a corrected document (decision D6).
/// </summary>
public static class RuleGuards
{
    public const string CustomerNotMatched = "CustomerNotMatched";
    public const string NotPendingReview = "NotPendingReview";
    public const string ReviewClosed = "ReviewClosed";
    public const string CustomerPoNumberMissing = "CustomerPoNumberMissing";
    public const string UncertainFields = "UncertainFields";
    public const string ValidationFailed = "ValidationFailed";
    public const string DuplicatePurchaseOrder = "DuplicatePurchaseOrder";
    public const string DocumentCorrected = "DocumentCorrected";

    public static IReadOnlyList<string> Check(Domain.Workflow.RuleAction action, RuleGuardContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var failures = new List<string>();
        if (!context.CustomerMatched)
        {
            failures.Add(CustomerNotMatched);
        }

        if (context.IsCorrected)
        {
            failures.Add(DocumentCorrected);
        }

        if (action == Domain.Workflow.RuleAction.AutoReject)
        {
            if (context.ReviewStatus is not (Domain.Workflow.DocumentReviewStatus.PendingReview or Domain.Workflow.DocumentReviewStatus.NeedsCorrection))
            {
                failures.Add(ReviewClosed);
            }

            return failures;
        }

        if (context.ReviewStatus != Domain.Workflow.DocumentReviewStatus.PendingReview)
        {
            failures.Add(NotPendingReview);
        }

        if (string.IsNullOrEmpty(Domain.Customers.CustomerPoNumber.Normalize(context.Facts.PurchaseOrder.Header.PurchaseOrderNumber)))
        {
            failures.Add(CustomerPoNumberMissing);
        }

        if ((context.Facts.Extraction.FieldStates ?? []).Any(state => state.State is FieldExtractionState.Ambiguous or FieldExtractionState.LowConfidence or FieldExtractionState.Rejected))
        {
            failures.Add(UncertainFields);
        }

        if (context.Facts.Extraction.Validation?.Outcome == ValidationOutcome.Failed)
        {
            failures.Add(ValidationFailed);
        }

        if (context.DuplicateOfDocumentId is not null)
        {
            failures.Add(DuplicatePurchaseOrder);
        }

        return failures;
    }
}

public sealed record RuleGuardContext(
    RuleFacts Facts,
    bool CustomerMatched,
    Domain.Workflow.DocumentReviewStatus? ReviewStatus,
    bool IsCorrected,
    Guid? DuplicateOfDocumentId);
