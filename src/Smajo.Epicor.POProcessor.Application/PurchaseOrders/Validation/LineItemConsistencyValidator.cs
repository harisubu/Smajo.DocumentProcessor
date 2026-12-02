using System.Globalization;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Validation;

/// <summary>
/// Phase 6f: arithmetic consistency of the resolved purchase order. <b>Non-destructive</b>: it only reports
/// <see cref="ValidationIssue"/>s; it never changes values, candidates, raw text or evidence, and never corrects an OCR
/// misread (it may flag one as an inconsistency).
/// </summary>
/// <remarks>
/// <para>Checks, each only when all its inputs are resolved (a missing or ambiguous field is <see langword="null"/> in the
/// model) and its monetary inputs are comparable: all carry the same <b>printed</b> currency, or none prints one (they
/// are then compared as one unnamed document-local currency; no currency code is assigned or inherited). Two different
/// printed currencies give <c>Consistency.CurrencyMismatch</c>; printed and unlabelled amounts mixed give
/// <c>Consistency.NotChecked</c>. Line items never inherit the header currency, so a header amount whose currency came
/// from the document currency is "printed" here and is not compared with unlabelled line amounts:</para>
/// <list type="bullet">
/// <item><b>Line amount</b>: gross = quantity × unit price / pricing quantity; expected = gross − discount amount. A
/// line amount equal to the gross (printed before the discount) is also consistent. Without a printed pricing
/// quantity the check is not run (the model never assumes 1).</item>
/// <item><b>Discount</b>: with both a percentage and an amount, expected amount = gross × percentage / 100.</item>
/// <item><b>Tax</b>: with both a rate and an amount, expected tax = line amount × rate / 100 (the line's net amount, the
/// only basis the line establishes; the gross is also accepted when a discount is printed).</item>
/// <item><b>Subtotal</b>: with every line amount resolved, their sum equals the header subtotal (or the sum minus a
/// printed header discount). Freight, other charges and tax are added after the subtotal and are not part of it.</item>
/// </list>
/// <para>Tolerance: half a unit of the last printed decimal of the compared value (0.005 for "21.38"), which accepts any
/// rounding of the exact result. A check that cannot run because inputs are missing or ambiguous, or because the
/// currencies are not known to be the same, gives an <see cref="ValidationSeverity.Information"/> "not checked" note,
/// never an error. Warning-level issues make the extraction status <c>RequiresReview</c> (see the extractor).</para>
/// </remarks>
public sealed class LineItemConsistencyValidator : IPurchaseOrderValidator
{
    public const string LineAmountMismatch = "Consistency.LineAmountMismatch";
    public const string DiscountMismatch = "Consistency.DiscountMismatch";
    public const string TaxMismatch = "Consistency.TaxMismatch";
    public const string SubtotalMismatch = "Consistency.SubtotalMismatch";
    public const string CurrencyMismatch = "Consistency.CurrencyMismatch";
    public const string NotChecked = "Consistency.NotChecked";
    public const string ReleaseQuantityMismatch = "Consistency.ReleaseQuantityMismatch";

    public ValidationReport Validate(PurchaseOrder purchaseOrder, PurchaseOrderExtractionContext context)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        var issues = new List<ValidationIssue>();
        for (var index = 0; index < purchaseOrder.LineItems.Count; index++)
        {
            new Line(index, purchaseOrder.LineItems[index], issues).Validate();
            ValidateReleases(index, purchaseOrder.LineItems[index], issues);
        }

        ValidateSubtotal(purchaseOrder, issues);
        return new ValidationReport(issues);
    }

    private static void ValidateSubtotal(PurchaseOrder purchaseOrder, List<ValidationIssue> issues)
    {
        var subtotal = purchaseOrder.Header.Subtotal;
        var lines = purchaseOrder.LineItems;
        if (subtotal is null || lines.Count == 0)
        {
            return;
        }

        var field = PurchaseOrderFields.Subtotal;
        if (lines.Any(line => line.LineAmount is null))
        {
            issues.Add(Note(field, "Subtotal not checked: not every line amount is resolved."));
            return;
        }

        var amounts = lines.Select(line => line.LineAmount!).ToList();
        if (CurrencyProblem(amounts.Append(subtotal)) is { } problem)
        {
            issues.Add(problem.Conflict
                ? Issue(CurrencyMismatch, field, $"Subtotal not checked: the line amounts and the subtotal are in different currencies ({problem.Detail}).")
                : Note(field, $"Subtotal not checked: {problem.Detail}."));
            return;
        }

        var sum = amounts.Sum(amount => amount.Amount);
        var discount = purchaseOrder.Header.DiscountAmount;
        var discountApplies = discount is not null && discount.Currency == subtotal.Currency;
        if (Within(sum, subtotal) || (discountApplies && Within(sum - Math.Abs(discount!.Amount), subtotal)))
        {
            return;
        }

        issues.Add(Issue(SubtotalMismatch, field, string.Create(CultureInfo.InvariantCulture,
            $"The {lines.Count} line amounts sum to {sum}{Suffix(subtotal)}, but the subtotal is {subtotal.AmountText}{Suffix(subtotal)}.")));
    }

    /// <summary>Half a unit of the last decimal of <paramref name="actual"/>: any rounding of the exact value matches.</summary>
    private static bool Within(decimal expected, Money actual) =>
        Math.Abs(expected - actual.Amount) <= 0.5m / Pow10(actual.Amount.Scale);

    private static decimal Pow10(int scale)
    {
        var value = 1m;
        for (var index = 0; index < scale; index++)
        {
            value *= 10;
        }

        return value;
    }

    /// <summary>
    /// Null when the amounts can be compared: all carry the same printed currency, or <b>none</b> carries one (then they
    /// are compared as one unnamed document-local currency; no code is assigned). Otherwise why not: two different
    /// printed currencies (a conflict), or printed and unlabelled amounts mixed (compatibility not established).
    /// </summary>
    private static (bool Conflict, string Detail)? CurrencyProblem(IEnumerable<Money> amounts)
    {
        var list = amounts.ToList();
        var printed = list.Where(amount => amount.Currency is not null).Select(amount => amount.Currency!.Value).Distinct().ToList();
        if (printed.Count > 1)
        {
            return (true, string.Join(", ", printed));
        }

        if (printed.Count == 1 && list.Any(amount => amount.Currency is null))
        {
            return (false, $"{printed[0]} and unlabelled amounts are mixed, so their currencies are not known to be the same");
        }

        return null;
    }

    /// <summary>" EUR" for a printed currency, empty for the unnamed document-local currency.</summary>
    /// <summary>
    /// Track F: the release quantities of a line (including closed releases) add up to its ordered quantity. Checked only
    /// when the line quantity and every release quantity are resolved and every release unit is absent or equal to the line
    /// unit; otherwise a <see cref="NotChecked"/> note. A difference is <see cref="ReleaseQuantityMismatch"/> (review).
    /// </summary>
    private static void ValidateReleases(int index, PurchaseOrderLineItem line, List<ValidationIssue> issues)
    {
        if (line.Releases.Count == 0)
        {
            return;
        }

        var field = FieldPath.LineItem(index, "quantity");
        if (line.Quantity is not { } ordered || line.Releases.Any(release => release.Quantity is null))
        {
            issues.Add(Note(field, "Release quantities not checked: the line quantity or a release quantity was not resolved."));
            return;
        }

        if (line.Releases.Any(release => release.UnitOfMeasure is { } unit && line.UnitOfMeasure is { } lineUnit && !string.Equals(unit, lineUnit, StringComparison.OrdinalIgnoreCase)))
        {
            issues.Add(Note(field, "Release quantities not checked: a release is printed in a different unit than the line."));
            return;
        }

        var total = line.Releases.Sum(release => release.Quantity!.Value);
        if (total != ordered)
        {
            issues.Add(Issue(ReleaseQuantityMismatch, field,
                $"The {line.Releases.Count} release quantities add up to {Text(total)}, but the line quantity is {Text(ordered)}."));
        }
    }

    private static string Suffix(Money money) => money.Currency is { } currency ? " " + currency.Value : string.Empty;

    private static ValidationIssue Issue(string code, FieldPath field, string message) =>
        new(code, ValidationCategory.Business, ValidationSeverity.Warning, message, field);

    private static ValidationIssue Note(FieldPath field, string message) =>
        new(NotChecked, ValidationCategory.Business, ValidationSeverity.Information, message, field);

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The checks of one line item.</summary>
    private sealed class Line(int index, PurchaseOrderLineItem line, List<ValidationIssue> issues)
    {
        private string Name => line.LineNumber is { } number ? $"Line {number}" : $"Line item {index + 1}";

        private FieldPath Field(string property) => FieldPath.LineItem(index, property);

        /// <summary>Quantity × unit price / pricing quantity, when all three are resolved and the pricing quantity is positive.</summary>
        private decimal? Gross => line is { Quantity: { } quantity, UnitPrice: { } price, PricingQuantity: > 0 }
            ? quantity * price.Amount / line.PricingQuantity!.Value
            : null;

        private string GrossFormula => string.Create(CultureInfo.InvariantCulture,
            $"{line.Quantity} × {line.UnitPrice?.AmountText} / {line.PricingQuantity}");

        public void Validate()
        {
            ValidateLineAmount();
            ValidateDiscount();
            ValidateTax();
        }

        private void ValidateLineAmount()
        {
            if (line.LineAmount is not { } amount)
            {
                return;
            }

            var field = Field("lineAmount");
            if (Gross is not { } gross)
            {
                var reason = line.PricingQuantity is null && line.Quantity is not null && line.UnitPrice is not null
                    ? "no pricing quantity is printed (it is not assumed to be 1)"
                    : "the quantity, unit price or pricing quantity is missing or ambiguous";
                issues.Add(Note(field, $"{Name}: line amount not checked: {reason}."));
                return;
            }

            if (line.DiscountPercent is not null && line.DiscountAmount is null)
            {
                issues.Add(Note(field, $"{Name}: line amount not checked: a discount percentage without a discount amount does not establish the net amount."));
                return;
            }

            if (Currency(field, "line amount", line.UnitPrice, amount, line.DiscountAmount))
            {
                return;
            }

            var discount = line.DiscountAmount is { } printed ? Math.Abs(printed.Amount) : 0m;
            var net = gross - discount;
            if (Within(net, amount) || (line.DiscountAmount is not null && Within(gross, amount)))
            {
                return;
            }

            var formula = line.DiscountAmount is null ? GrossFormula : $"{GrossFormula} − {Text(discount)}";
            issues.Add(Issue(LineAmountMismatch, field, string.Create(CultureInfo.InvariantCulture,
                $"{Name}: expected line amount {Rounded(net, amount)} ({formula}), but the extracted line amount is {amount.AmountText}.")));
        }

        private void ValidateDiscount()
        {
            if (line.DiscountPercent is not { } percent || line.DiscountAmount is not { } discount)
            {
                return;
            }

            var field = Field("discountAmount");
            if (Gross is not { } gross)
            {
                issues.Add(Note(field, $"{Name}: discount not checked: the gross amount ({GrossFormula}) is not established."));
                return;
            }

            if (Currency(field, "discount", line.UnitPrice, discount))
            {
                return;
            }

            var expected = gross * percent / 100;
            if (!Within(expected, discount with { Amount = Math.Abs(discount.Amount) }))
            {
                issues.Add(Issue(DiscountMismatch, field, string.Create(CultureInfo.InvariantCulture,
                    $"{Name}: expected discount {Rounded(expected, discount)} ({Text(percent)} % of {Rounded(gross, discount)}), but the extracted discount is {discount.AmountText}.")));
            }
        }

        private void ValidateTax()
        {
            if (line.TaxRatePercent is not { } rate || line.TaxAmount is not { } tax)
            {
                return;
            }

            var field = Field("taxAmount");
            if (line.LineAmount is not { } basis)
            {
                issues.Add(Note(field, $"{Name}: tax not checked: no resolved line amount establishes the taxable amount."));
                return;
            }

            if (Currency(field, "tax", basis, tax))
            {
                return;
            }

            var expected = basis.Amount * rate / 100;
            var grossMatches = line.DiscountAmount is not null && Gross is { } gross && Within(gross * rate / 100, tax);
            if (!Within(expected, tax) && !grossMatches)
            {
                issues.Add(Issue(TaxMismatch, field, string.Create(CultureInfo.InvariantCulture,
                    $"{Name}: expected tax {Rounded(expected, tax)} ({Text(rate)} % of {basis.AmountText}), but the extracted tax is {tax.AmountText}.")));
            }
        }

        /// <summary>Reports why the amounts cannot be compared, if so; true when the check must not run.</summary>
        private bool Currency(FieldPath field, string check, params Money?[] amounts)
        {
            if (CurrencyProblem(amounts.OfType<Money>()) is not { } problem)
            {
                return false;
            }

            issues.Add(problem.Conflict
                ? Issue(CurrencyMismatch, field, $"{Name}: {check} not checked: the amounts are in different currencies ({problem.Detail}).")
                : Note(field, $"{Name}: {check} not checked: {problem.Detail}."));
            return true;
        }

        private static string Rounded(decimal value, Money like) =>
            Math.Round(value, like.Amount.Scale, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
    }
}
