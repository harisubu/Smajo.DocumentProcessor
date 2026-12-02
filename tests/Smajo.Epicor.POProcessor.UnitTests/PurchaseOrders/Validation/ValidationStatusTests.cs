using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Validation;

/// <summary>
/// Phase 6f closure: how consistency validation affects the extraction status. Warning-level issues raise Completed and
/// PartiallyCompleted to RequiresReview; Information notes never change the status; nothing but the status and the
/// validation report changes.
/// </summary>
public sealed class ValidationStatusTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    public static TheoryData<PurchaseOrderExtractionStatus, ValidationSeverity?, PurchaseOrderExtractionStatus> Transitions => new()
    {
        { PurchaseOrderExtractionStatus.Completed, null, PurchaseOrderExtractionStatus.Completed },
        { PurchaseOrderExtractionStatus.Completed, ValidationSeverity.Information, PurchaseOrderExtractionStatus.Completed },
        { PurchaseOrderExtractionStatus.Completed, ValidationSeverity.Warning, PurchaseOrderExtractionStatus.RequiresReview },
        { PurchaseOrderExtractionStatus.Completed, ValidationSeverity.Error, PurchaseOrderExtractionStatus.RequiresReview },
        { PurchaseOrderExtractionStatus.PartiallyCompleted, ValidationSeverity.Information, PurchaseOrderExtractionStatus.PartiallyCompleted },
        { PurchaseOrderExtractionStatus.PartiallyCompleted, ValidationSeverity.Warning, PurchaseOrderExtractionStatus.RequiresReview },
        { PurchaseOrderExtractionStatus.RequiresReview, ValidationSeverity.Information, PurchaseOrderExtractionStatus.RequiresReview },
        { PurchaseOrderExtractionStatus.RequiresReview, ValidationSeverity.Warning, PurchaseOrderExtractionStatus.RequiresReview },
        { PurchaseOrderExtractionStatus.Failed, ValidationSeverity.Warning, PurchaseOrderExtractionStatus.Failed }, // never overwritten
    };

    [Theory]
    [MemberData(nameof(Transitions))]
    public void StatusTransition(PurchaseOrderExtractionStatus status, ValidationSeverity? severity, PurchaseOrderExtractionStatus expected)
    {
        var report = severity is { } level
            ? new ValidationReport([new ValidationIssue("Consistency.Example", ValidationCategory.Business, level, "Example.")])
            : ValidationReport.Empty;

        Assert.Equal(expected, PurchaseOrderHeaderExtractor.WithValidation(status, report));
        Assert.Equal(status, PurchaseOrderHeaderExtractor.WithValidation(status, null));
    }

    private static (double, double, string)[] Document(string amount, bool withHeader = true, string orderDate = "15.03.2026") =>
    [
        .. (withHeader ? new[] { (60.0, 60.0, "PO Number: 4711"), (60.0, 75.0, "Order Date: " + orderDate) } : []),
        (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
        (30, 118, "1"), (51, 118, "P-100"), (305, 118, "10.00EA"), (390, 118, "12.50/1"), (485, 118, amount),
    ];

    [Fact]
    public async Task ConsistentDocument_StaysCompleted()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Document("125.00")));

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        Assert.Equal(ValidationOutcome.Passed, result.Validation!.Outcome);
    }

    [Fact]
    public async Task MismatchInACompletedDocument_RequiresReview_AndChangesNothingElse()
    {
        var (consistent, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Document("125.00")));
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Document("120.00")));

        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Equal("Consistency.LineAmountMismatch", Assert.Single(result.Validation!.Issues).Code);

        // Non-destructive: the extracted value, its candidate, raw text and evidence are as printed; resolutions, rows and
        // warnings are those of the consistent document.
        var amount = result.SelectedCandidateFor(FieldPath.LineItem(0, "lineAmount"))!;
        Assert.Equal(120.00m, result.PurchaseOrder!.LineItems[0].LineAmount!.Amount);
        Assert.Equal("120.00", amount.RawText);
        Assert.Equal(consistent.Candidates.Count, result.Candidates.Count);
        Assert.Equal(consistent.Resolutions.Select(item => (item.Field, item.Outcome)), result.Resolutions.Select(item => (item.Field, item.Outcome)));
        Assert.Equal(consistent.LineItemRows.Count, result.LineItemRows.Count);
        Assert.Equal(consistent.Warnings.Select(item => item.Code), result.Warnings.Select(item => item.Code));
    }

    [Fact]
    public async Task MismatchInAPartiallyCompletedDocument_RequiresReview_AndKeepsTheKeyFieldWarnings()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Document("120.00", withHeader: false)));

        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Equal(2, result.Warnings.Count(warning => warning.Code == "Header.KeyFieldMissing"));
    }

    [Fact]
    public async Task MismatchInADocumentThatAlreadyRequiresReview_StaysRequiresReview()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Document("120.00", orderDate: "03/04/2026"))); // ambiguous date

        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Contains(result.Warnings, warning => warning.Code == "Header.FieldAmbiguous");
        Assert.Contains(result.Validation!.Issues, issue => issue.Code == "Consistency.LineAmountMismatch");
    }

    [Fact]
    public async Task AmbiguousLineInput_IsNotAMismatch()
    {
        // "1,500EA" is ambiguous (1500 or 1.5) and no number proves the decimal separator (Track D): the quantity stays
        // unresolved, so the line amount is not checked.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PO Number: 4711"), (60, 75, "Order Date: 15.03.2026"),
            (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
            (30, 118, "1"), (51, 118, "P-100"), (305, 118, "1,500EA"), (390, 118, "13/1"), (485, 118, "999")));

        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.FieldAmbiguous");
        Assert.DoesNotContain(result.Validation!.Issues, issue => issue.Severity != ValidationSeverity.Information);
    }

    [Fact]
    public async Task NotCheckedNotesOnly_DoNotChangeTheStatus()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PO Number: 4711"), (60, 75, "Order Date: 15.03.2026"),
            (40, 100, "Pos"), (80, 100, "Description"), (300, 100, "Qty"), (400, 100, "Price"), (500, 100, "Amount"),
            (40, 120, "1"), (80, 120, "Bracket"), (305, 120, "10"), (400, 120, "12.50"), (505, 120, "999.00"))); // no pricing quantity

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        Assert.All(result.Validation!.Issues, issue => Assert.Equal(ValidationSeverity.Information, issue.Severity));
        Assert.NotEmpty(result.Validation.Issues);
    }

    public void Dispose() => _harness.Dispose();
}
