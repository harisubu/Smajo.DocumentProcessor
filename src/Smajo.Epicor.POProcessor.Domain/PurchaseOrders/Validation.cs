using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>Which kind of rule produced a validation issue.</summary>
public enum ValidationCategory
{
    /// <summary>Form of a value: parseable amount, interpretable date, currency code format, representable quantity.</summary>
    Structural = 1,

    /// <summary>Business meaning: required fields, totals reconciliation, line consistency (rules defined in later phases).</summary>
    Business = 2,
}

public enum ValidationSeverity
{
    Information = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>Overall validation outcome derived from the issues.</summary>
public enum ValidationOutcome
{
    Passed = 1,
    PassedWithWarnings = 2,
    Failed = 3,
}

/// <summary>One finding of a validation rule.</summary>
public sealed record ValidationIssue
{
    public ValidationIssue(string code, ValidationCategory category, ValidationSeverity severity, string message, FieldPath? field = null)
    {
        if (!Enum.IsDefined(category) || !Enum.IsDefined(severity))
        {
            throw new DomainException("Unknown validation category or severity.");
        }

        var trimmed = Text.Required(code, nameof(code));
        if (!char.IsAsciiLetter(trimmed[0]) || !trimmed.All(character => char.IsAsciiLetterOrDigit(character) || character == '.'))
        {
            throw new DomainException("A validation code must start with a letter and contain only letters, digits and '.'.");
        }

        Code = trimmed;
        Category = category;
        Severity = severity;
        Message = Text.Required(message, nameof(message));
        Field = field;
    }

    /// <summary>Stable machine-readable code, for example <c>Business.PurchaseOrderNumberMissing</c>.</summary>
    public string Code { get; }

    public ValidationCategory Category { get; }

    public ValidationSeverity Severity { get; }

    public string Message { get; }

    /// <summary>The field concerned, when the issue relates to one field.</summary>
    public FieldPath? Field { get; }
}

/// <summary>
/// The result of validating a purchase order. Validation never changes extracted values or OCR/extraction confidence;
/// it only reports issues. Missing optional fields are not errors in themselves.
/// </summary>
public sealed record ValidationReport
{
    public ValidationReport(IReadOnlyList<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        if (issues.Any(issue => issue is null))
        {
            throw new DomainException("Validation issues must not be null.");
        }

        Issues = issues.ToList();
    }

    public static ValidationReport Empty { get; } = new([]);

    public IReadOnlyList<ValidationIssue> Issues { get; }

    public ValidationOutcome Outcome =>
        Issues.Any(issue => issue.Severity == ValidationSeverity.Error) ? ValidationOutcome.Failed
        : Issues.Any(issue => issue.Severity == ValidationSeverity.Warning) ? ValidationOutcome.PassedWithWarnings
        : ValidationOutcome.Passed;

    public IReadOnlyList<ValidationIssue> For(ValidationCategory category) => Issues.Where(issue => issue.Category == category).ToList();
}
