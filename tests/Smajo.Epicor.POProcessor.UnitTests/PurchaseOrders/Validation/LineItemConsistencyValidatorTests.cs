using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Validation;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Validation;

/// <summary>
/// Phase 6f: arithmetic consistency checks on resolved purchase orders (synthetic values). The validator only reports;
/// it never changes the purchase order.
/// </summary>
public sealed class LineItemConsistencyValidatorTests
{
    private static readonly CurrencyCode Eur = CurrencyCode.Create("EUR");
    private static readonly CurrencyCode Usd = CurrencyCode.Create("USD");

    private static Money M(decimal amount, CurrencyCode? currency = null) => new(amount, currency ?? Eur);

    private static PurchaseOrderLineItem Line(decimal? quantity = 10.00m, decimal? price = 12.50m, decimal? per = 1m, decimal? amount = 125.00m) => new()
    {
        LineNumber = "1",
        Quantity = quantity,
        UnitPrice = price is { } p ? M(p) : null,
        PricingQuantity = per,
        LineAmount = amount is { } a ? M(a) : null,
    };

    private static ValidationReport Validate(params PurchaseOrderLineItem[] lines) => Validate(new PurchaseOrderHeader(), lines);

    private static ValidationReport Validate(PurchaseOrderHeader header, params PurchaseOrderLineItem[] lines) =>
        new LineItemConsistencyValidator().Validate(new PurchaseOrder(header, lines), null!);

    private static IReadOnlyList<string> Codes(ValidationReport report, ValidationSeverity severity = ValidationSeverity.Warning) =>
        report.Issues.Where(issue => issue.Severity == severity).Select(issue => issue.Code).ToList();

    // Line amount

    [Fact]
    public void CorrectLineAmount_HasNoIssue()
    {
        var report = Validate(Line());

        Assert.Empty(report.Issues);
        Assert.Equal(ValidationOutcome.Passed, report.Outcome);
    }

    [Fact]
    public void IncorrectLineAmount_IsReportedWithExpectedAndExtractedValues()
    {
        var report = Validate(Line(amount: 120.00m));

        var issue = Assert.Single(report.Issues);
        Assert.Equal(LineItemConsistencyValidator.LineAmountMismatch, issue.Code);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);
        Assert.Equal(ValidationCategory.Business, issue.Category);
        Assert.Equal(FieldPath.LineItem(0, "lineAmount"), issue.Field);
        Assert.Equal("Line 1: expected line amount 125.00 (10.00 × 12.50 / 1), but the extracted line amount is 120.00.", issue.Message);
        Assert.Equal(ValidationOutcome.PassedWithWarnings, report.Outcome);
    }

    [Theory]
    [InlineData(250, 45.00, 100, 112.50, true)]    // 250 × 45.00 / 100
    [InlineData(250, 45.00, 100, 11250.00, false)] // the denominator is not ignored
    [InlineData(3, 14.25000, 1, 42.75, true)]
    public void PricingQuantity_IsTheDenominator(decimal quantity, decimal price, decimal per, decimal amount, bool consistent)
    {
        var report = Validate(Line(quantity, price, per, amount));

        Assert.Equal(consistent ? Array.Empty<string>() : [LineItemConsistencyValidator.LineAmountMismatch], Codes(report));
    }

    [Fact]
    public void WithoutAPrintedPricingQuantity_TheLineAmountIsNotChecked()
    {
        var report = Validate(Line(per: null, amount: 999.00m));

        Assert.Empty(Codes(report));
        var note = Assert.Single(report.Issues);
        Assert.Equal(LineItemConsistencyValidator.NotChecked, note.Code);
        Assert.Equal(ValidationSeverity.Information, note.Severity);
        Assert.Contains("no pricing quantity is printed", note.Message, StringComparison.Ordinal);
        Assert.Equal(ValidationOutcome.Passed, report.Outcome);
    }

    [Theory]
    [InlineData(null, 12.50, 1.0)]  // quantity missing or ambiguous (unresolved)
    [InlineData(10.00, null, 1.0)]  // unit price missing or ambiguous
    public void MissingOrAmbiguousInputs_GiveANoteNotAnError(double? quantity, double? price, double? per)
    {
        var report = Validate(Line((decimal?)quantity, (decimal?)price, (decimal?)per, 1.00m));

        Assert.Empty(Codes(report));
        Assert.Equal([LineItemConsistencyValidator.NotChecked], Codes(report, ValidationSeverity.Information));
    }

    [Fact]
    public void LineWithoutLineAmount_IsNotChecked_Silently()
    {
        Assert.Empty(Validate(Line(amount: null)).Issues);
    }

    // Discount

    [Fact]
    public void ConsistentDiscountPercentageAndAmount_HaveNoIssue()
    {
        var line = Line(amount: 112.50m) with { DiscountPercent = 10m, DiscountAmount = M(12.50m) };

        Assert.Empty(Validate(line).Issues);
    }

    [Fact]
    public void InconsistentDiscount_IsReported()
    {
        var line = Line(amount: 110.00m) with { DiscountPercent = 10m, DiscountAmount = M(15.00m) };

        var report = Validate(line);

        var issue = Assert.Single(report.Issues);
        Assert.Equal(LineItemConsistencyValidator.DiscountMismatch, issue.Code);
        Assert.Contains("expected discount 12.50 (10 % of 125.00", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LineAmountBeforeTheDiscount_IsAlsoConsistent()
    {
        var line = Line(amount: 125.00m) with { DiscountAmount = M(5.00m) }; // printed gross, discount separate

        Assert.Empty(Validate(line).Issues);
    }

    [Fact]
    public void DiscountPercentageWithoutAmount_DoesNotEstablishTheNetAmount()
    {
        var line = Line(amount: 112.50m) with { DiscountPercent = 10m };

        var report = Validate(line);

        Assert.Empty(Codes(report));
        Assert.Contains("discount percentage without a discount amount", Assert.Single(report.Issues).Message, StringComparison.Ordinal);
    }

    // Tax

    [Theory]
    [InlineData(20, 22.50, true)]
    [InlineData(20, 19.00, false)]
    [InlineData(19, 21.38, true)]   // 21.375 rounded half up
    [InlineData(19, 21.37, true)]   // 21.375 rounded half to even / down
    [InlineData(19, 21.39, false)]  // beyond half a cent
    public void TaxRateAndAmount_AreCheckedAgainstTheLineAmount_WithRoundingTolerance(decimal rate, decimal tax, bool consistent)
    {
        var line = Line(amount: 112.50m, quantity: 9.00m) with { TaxRatePercent = rate, TaxAmount = M(tax) };

        var report = Validate(line);

        Assert.Equal(consistent ? Array.Empty<string>() : [LineItemConsistencyValidator.TaxMismatch], Codes(report));
    }

    [Fact]
    public void TaxWithoutLineAmount_IsNotChecked()
    {
        var line = Line(amount: null) with { TaxRatePercent = 20m, TaxAmount = M(22.50m) };

        var report = Validate(line);

        Assert.Empty(Codes(report));
        Assert.Contains("tax not checked", Assert.Single(report.Issues).Message, StringComparison.Ordinal);
    }

    // Currency

    // Unlabelled amounts: one unnamed document-local currency (Phase 6f closure)

    private static PurchaseOrderLineItem Unlabelled(decimal amount = 125.00m) =>
        new() { LineNumber = "1", Quantity = 10.00m, UnitPrice = new Money(12.50m), PricingQuantity = 1m, LineAmount = new Money(amount) };

    [Fact]
    public void UnlabelledConsistentLine_IsCheckedAndPasses()
    {
        Assert.Empty(Validate(Unlabelled()).Issues);
    }

    [Fact]
    public void UnlabelledIncorrectLine_IsReported_WithoutInventingACurrency()
    {
        var line = Unlabelled(999.00m);

        var issue = Assert.Single(Validate(line).Issues);

        Assert.Equal(LineItemConsistencyValidator.LineAmountMismatch, issue.Code);
        Assert.Equal("Line 1: expected line amount 125.00 (10.00 × 12.50 / 1), but the extracted line amount is 999.00.", issue.Message);
        Assert.Null(line.LineAmount!.Currency); // nothing was assigned to the model
    }

    [Fact]
    public void UnlabelledDiscountAndTax_AreChecked()
    {
        var consistent = Unlabelled(112.50m) with { DiscountPercent = 10m, DiscountAmount = new Money(12.50m), TaxRatePercent = 20m, TaxAmount = new Money(22.50m) };
        var wrong = consistent with { DiscountAmount = new Money(10.00m), TaxAmount = new Money(20.00m) };

        Assert.Empty(Validate(consistent).Issues);
        Assert.Equal(
            [LineItemConsistencyValidator.LineAmountMismatch, LineItemConsistencyValidator.DiscountMismatch, LineItemConsistencyValidator.TaxMismatch],
            Codes(Validate(wrong)));
    }

    [Fact]
    public void UnlabelledSubtotal_IsComparedWithUnlabelledLines()
    {
        var lines = new[] { Unlabelled(), Unlabelled() with { LineNumber = "2" } };

        Assert.Empty(Validate(new PurchaseOrderHeader { Subtotal = new Money(250.00m) }, lines).Issues);
        var issue = Assert.Single(Validate(new PurchaseOrderHeader { Subtotal = new Money(260.00m) }, lines).Issues);
        Assert.Equal(LineItemConsistencyValidator.SubtotalMismatch, issue.Code);
        Assert.Equal("The 2 line amounts sum to 250.00, but the subtotal is 260.00.", issue.Message);
    }

    [Fact]
    public void MixedPrintedAndUnlabelledAmounts_AreNotChecked()
    {
        var line = Unlabelled() with { LineAmount = M(999.00m) }; // EUR printed on the amount only

        var report = Validate(line);

        Assert.Empty(Codes(report));
        var note = Assert.Single(report.Issues);
        Assert.Equal(LineItemConsistencyValidator.NotChecked, note.Code);
        Assert.Contains("EUR and unlabelled amounts are mixed", note.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConflictingPrintedCurrencies_AreAMismatch_EvenWithUnlabelledAmounts()
    {
        var line = Unlabelled() with { UnitPrice = M(12.50m, Usd), LineAmount = M(125.00m), DiscountAmount = new Money(0m) };

        var issue = Assert.Single(Validate(line).Issues);
        Assert.Equal(LineItemConsistencyValidator.CurrencyMismatch, issue.Code);
    }

    [Fact]
    public void DifferentCurrencies_AreReportedAndNotCompared()
    {
        var line = Line() with { LineAmount = M(125.00m, Usd) };

        var issue = Assert.Single(Validate(line).Issues);
        Assert.Equal(LineItemConsistencyValidator.CurrencyMismatch, issue.Code);
        Assert.Contains("EUR, USD", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HeaderCurrencyIsNotInheritedByLinesForValidation()
    {
        // The header subtotal carries the document currency (EUR); the lines print none: the line itself is checked as
        // document-local, but the subtotal is not compared with it (EUR and unlabelled are mixed).
        var header = new PurchaseOrderHeader { Currency = Eur, Subtotal = M(125.00m) };

        var report = Validate(header, Unlabelled());

        Assert.Empty(Codes(report));
        var note = Assert.Single(report.Issues);
        Assert.Equal(PurchaseOrderFields.Subtotal, note.Field);
        Assert.Equal(LineItemConsistencyValidator.NotChecked, note.Code);
    }

    // Subtotal

    [Fact]
    public void SubtotalEqualToTheLineSum_HasNoIssue()
    {
        Assert.Empty(Validate(new PurchaseOrderHeader { Subtotal = M(250.00m) }, Line(), Line() with { LineNumber = "2" }).Issues);
    }

    [Fact]
    public void SubtotalMismatch_IsReported()
    {
        var report = Validate(new PurchaseOrderHeader { Subtotal = M(260.00m) }, Line(), Line() with { LineNumber = "2" });

        var issue = Assert.Single(report.Issues);
        Assert.Equal(LineItemConsistencyValidator.SubtotalMismatch, issue.Code);
        Assert.Equal(PurchaseOrderFields.Subtotal, issue.Field);
        Assert.Equal("The 2 line amounts sum to 250.00 EUR, but the subtotal is 260.00 EUR.", issue.Message);
    }

    [Fact]
    public void SubtotalAfterAPrintedHeaderDiscount_IsConsistent()
    {
        var header = new PurchaseOrderHeader { Subtotal = M(240.00m), DiscountAmount = M(10.00m) };

        Assert.Empty(Validate(header, Line(), Line() with { LineNumber = "2" }).Issues);
    }

    [Fact]
    public void SubtotalWithAnUnresolvedLineAmount_IsNotChecked()
    {
        var report = Validate(new PurchaseOrderHeader { Subtotal = M(999.00m) }, Line(), Line(amount: null) with { LineNumber = "2" });

        Assert.Empty(Codes(report));
        Assert.Contains("not every line amount is resolved", Assert.Single(report.Issues).Message, StringComparison.Ordinal);
    }

    // Non-destructive

    [Fact]
    public void Validation_DoesNotChangeThePurchaseOrder()
    {
        var line = Line(amount: 120.00m) with { DiscountPercent = 10m, DiscountAmount = M(15.00m), TaxRatePercent = 20m, TaxAmount = M(1.00m) };
        var purchaseOrder = new PurchaseOrder(new PurchaseOrderHeader { Subtotal = M(1.00m) }, [line]);
        var before = purchaseOrder.LineItems[0];

        var report = new LineItemConsistencyValidator().Validate(purchaseOrder, null!);

        Assert.Equal(4, Codes(report).Count);
        Assert.Same(before, purchaseOrder.LineItems[0]);
        Assert.Equal(120.00m, purchaseOrder.LineItems[0].LineAmount!.Amount);
        Assert.Equal(15.00m, purchaseOrder.LineItems[0].DiscountAmount!.Amount);
    }
}
