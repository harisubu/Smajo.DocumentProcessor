using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6d: optional line-item fields, only when printed: discount amount/percent, tax rate/amount, delivery date
/// (delivery-date column, or exactly one dated release) and the line's own currency. Synthetic PDFs (Helvetica 10 pt).
/// </summary>
public sealed class LineItemOptionalFieldTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    private static (double, double, string)[] EpicorHeader(double top = 100) =>
    [
        (20, top, "Line"), (51, top, "Part Number/Rev/Description"), (293, top, "Order Qty"), (385, top, "Unit Price"), (476, top, "Ext Price"),
    ];

    private static (double, double, string)[] EpicorRow(double top, string line = "1", string quantity = "12.00EA", string price = "2.00/1", string amount = "24.00") =>
    [
        (30, top, line), (51, top, "P-100"), (305, top, quantity), (390, top, price), (485, top, amount),
    ];

    private static (double, double, string)[] ReleaseHeader(double top) =>
    [
        (184, top, "Rel"), (228, top, "Due Date"), (296, top, "Quantity"), (402, top, "Tax"),
    ];

    // Discount and tax

    [Fact]
    public async Task DiscountAndTaxColumns_GivePrintedPercentagesAndAmounts()
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (200, 100, "Qty"), (240, 100, "Price"), (290, 100, "Disc %"), (345, 100, "VAT %"), (395, 100, "VAT"), (450, 100, "Amount"),
            (30, 120, "1"), (60, 120, "Bracket"), (205, 120, "10"), (240, 120, "2.50"), (295, 120, "10"), (350, 120, "19%"), (395, 120, "4.28"), (455, 120, "22.50"));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal(10m, line.DiscountPercent);
        Assert.Equal(19m, line.TaxRatePercent);
        Assert.Equal(new Money(4.28m), line.TaxAmount);
        Assert.Equal(new Money(22.50m), line.LineAmount);
        Assert.Null(line.DiscountAmount); // not printed: not calculated from the percentage
        Assert.Equal("19%", Selected(result, "taxRatePercent").RawText);
        Assert.Equal("lineItems.table.cell", Selected(result, "discountPercent").StrategyId.Value);
    }

    [Theory]
    [InlineData("5%", "5", null)]          // a "%" in the amount column makes it the percentage
    [InlineData("(5 %)", "5", null)]
    [InlineData("-1.25", null, "-1.25")]   // a negative discount amount keeps its sign
    [InlineData("1.25", null, "1.25")]
    public async Task DiscountColumn_IsAnAmountUnlessThePercentIsPrinted(string cell, string? percent, string? amount)
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (220, 100, "Qty"), (280, 100, "Price"), (350, 100, "Discount"), (450, 100, "Amount"),
            (30, 120, "1"), (60, 120, "Bracket"), (225, 120, "1"), (280, 120, "26.25"), (355, 120, cell), (455, 120, "25.00"));

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal(percent, line.DiscountPercent?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(amount, line.DiscountAmount?.AmountText);
    }

    [Fact]
    public async Task TaxColumnWithoutANumber_GivesNoTax()
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (220, 100, "Qty"), (280, 100, "Price"), (350, 100, "Tax"), (450, 100, "Amount"),
            (30, 120, "1"), (60, 120, "Bracket"), (225, 120, "1"), (280, 120, "25.00"), (355, 120, "Yes"), (455, 120, "25.00"));

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Null(line.TaxAmount);
        Assert.Null(line.TaxRatePercent);
        Assert.Empty(result.CandidatesFor(FieldPath.LineItem(0, "taxAmount")));
    }

    [Fact]
    public async Task NoDiscountOrTaxPrinted_LeavesThemEmpty()
    {
        var (result, _) = await RunAsync([.. EpicorHeader(), .. EpicorRow(118)]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Null(line.DiscountAmount);
        Assert.Null(line.DiscountPercent);
        Assert.Null(line.TaxAmount);
        Assert.Null(line.TaxRatePercent);
        Assert.Null(line.DeliveryDate);
    }

    [Fact]
    public async Task AmbiguousTaxAmount_StaysUnresolved_WithTheLineItemWarning()
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (220, 100, "Qty"), (280, 100, "Price"), (350, 100, "Tax Amount"), (450, 100, "Amount"),
            // No number proves the decimal separator (Track D), so "1,250" keeps both readings.
            (30, 120, "1"), (60, 120, "Machine"), (225, 120, "1"), (280, 120, "9000"), (355, 120, "1,250"), (455, 120, "9000"));

        var tax = FieldPath.LineItem(0, "taxAmount");
        Assert.Equal(2, result.CandidatesFor(tax).Count);
        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(tax)!.Outcome);
        Assert.Null(result.PurchaseOrder!.LineItems[0].TaxAmount);
        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.FieldAmbiguous" && warning.Field == tax);
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "Header.FieldAmbiguous");
    }

    // Delivery date

    [Theory]
    [InlineData("2026-04-02", "2026-04-02")]
    [InlineData("02.04.2026", "2026-04-02")]
    public async Task DeliveryDateColumn_GivesTheLineDate(string printed, string expected)
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (200, 100, "Qty"), (250, 100, "Price"), (320, 100, "Due Date"), (450, 100, "Amount"),
            (30, 120, "1"), (60, 120, "Bracket"), (205, 120, "4"), (250, 120, "2.50"), (320, 120, printed), (455, 120, "10.00"));

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.PurchaseOrder!.LineItems[0].DeliveryDate);
        Assert.Equal(printed, Selected(result, "deliveryDate").RawText);
    }

    [Fact]
    public async Task ExactlyOneDatedRelease_GivesTheDeliveryDate()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118),
            .. ReleaseHeader(140),
            (187, 155, "Closed"),
            (192, 168, "1"), (307, 168, "8.00EA"), (402, 168, "No"),                               // undated
            (192, 181, "2"), (226, 181, "2026-12-01"), (307, 181, "4.00EA"), (402, 181, "No"),     // dated
        ]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal(new DateOnly(2026, 12, 1), line.DeliveryDate);
        Assert.Equal(12.00m, line.Quantity); // the ordered quantity, not a release quantity
        var date = Selected(result, "deliveryDate");
        Assert.Equal("lineItems.table.release", date.StrategyId.Value);
        Assert.Equal(["2026-12-01"], date.Evidence[0].Words.Select(word => context.GetWord(word).Text));
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.MultipleReleaseDates");
    }

    [Fact]
    public async Task SeveralDatedReleases_GiveNoDeliveryDate_AndAWarning()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118),
            .. ReleaseHeader(140),
            (192, 155, "1"), (226, 155, "2026-11-02"), (307, 155, "8.00EA"), (402, 155, "No"),
            (192, 168, "2"), (226, 168, "2026-12-01"), (307, 168, "4.00EA"), (402, 168, "No"),
        ]);

        Assert.Null(result.PurchaseOrder!.LineItems[0].DeliveryDate);
        Assert.Empty(result.CandidatesFor(FieldPath.LineItem(0, "deliveryDate")));
        var warning = Assert.Single(result.Warnings, item => item.Code == "LineItems.MultipleReleaseDates");
        Assert.Equal(FieldPath.LineItem(0, "deliveryDate"), warning.Field);
        Assert.Equal(1, warning.PageNumber);
        Assert.Contains("their dates differ", warning.Message, StringComparison.Ordinal);

        // The release information is preserved in the row's provenance.
        var texts = result.LineItemRows[0].Regions.SelectMany(region => region.Words).Select(word => context.GetWord(word).Text).ToList();
        Assert.Contains("2026-11-02", texts);
        Assert.Contains("2026-12-01", texts);
    }

    [Fact]
    public async Task SeveralReleasesWithTheSameUnambiguousDate_GiveThatDate_WithEvidenceOnEveryRelease()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118),
            .. ReleaseHeader(140),
            (192, 155, "1"), (226, 155, "2026-12-01"), (307, 155, "8.00EA"), (402, 155, "No"),
            (192, 168, "2"), (226, 168, "2026-12-01"), (307, 168, "4.00EA"), (402, 168, "No"),
        ]);

        Assert.Equal(new DateOnly(2026, 12, 1), result.PurchaseOrder!.LineItems[0].DeliveryDate);
        var date = Selected(result, "deliveryDate");
        Assert.Equal("2026-12-01\n2026-12-01", date.RawText);
        Assert.Equal("lineItems.table.release", date.StrategyId.Value);
        Assert.Equal(["2026-12-01", "2026-12-01"], date.Evidence.SelectMany(evidence => evidence.Words).Select(word => context.GetWord(word).Text));
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.MultipleReleaseDates");
    }

    [Fact]
    public async Task SeveralReleasesWithTheSameAmbiguousDate_GiveNoDate_AndAWarning()
    {
        var (result, _) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118),
            .. ReleaseHeader(140),
            (192, 155, "1"), (226, 155, "11/4/2026"), (307, 155, "8.00EA"), (402, 155, "No"),
            (192, 168, "2"), (226, 168, "11/4/2026"), (307, 168, "4.00EA"), (402, 168, "No"),
        ]);

        Assert.Null(result.PurchaseOrder!.LineItems[0].DeliveryDate);
        Assert.Empty(result.CandidatesFor(FieldPath.LineItem(0, "deliveryDate"))); // not even per reading: no single release
        var warning = Assert.Single(result.Warnings, item => item.Code == "LineItems.MultipleReleaseDates");
        Assert.Contains("not all of them are unambiguous", warning.Message, StringComparison.Ordinal);
        // Track F: the release due dates are kept on the releases; "11/4/2026" is ambiguous and nothing on the document
        // proves the date order, so each release date requires review instead of being dropped.
        Assert.Equal(
            [FieldPath.Release(0, 0, "dueDate"), FieldPath.Release(0, 1, "dueDate")],
            result.Warnings.Where(item => item.Code == "LineItems.FieldAmbiguous").Select(item => item.Field));
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Equal([8.00m, 4.00m], result.PurchaseOrder.LineItems[0].Releases.Select(release => release.Quantity));
    }

    [Fact]
    public async Task AmbiguousReleaseDate_StaysUnresolved()
    {
        var (result, _) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118),
            .. ReleaseHeader(140),
            (192, 155, "1"), (226, 155, "11/4/2026"), (307, 155, "12.00EA"), (402, 155, "No"),
        ]);

        var date = FieldPath.LineItem(0, "deliveryDate");
        Assert.Equal(2, result.CandidatesFor(date).Count);
        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(date)!.Outcome);
        Assert.Null(result.PurchaseOrder!.LineItems[0].DeliveryDate);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
    }

    // Currency printed on the line

    [Fact]
    public async Task LineCurrencyColumn_AppliesToTheLine_ButACurrencyInTheCellWins()
    {
        var (result, _) = await RunAsync(
            (30, 100, "Pos"), (60, 100, "Description"), (200, 100, "Qty"), (250, 100, "Price"), (340, 100, "Curr"), (450, 100, "Amount"),
            (30, 120, "1"), (60, 120, "Bracket"), (205, 120, "4"), (250, 120, "2.50"), (340, 120, "EUR"), (455, 120, "10.00"),
            (30, 133, "2"), (60, 133, "Bolt"), (205, 133, "2"), (250, 133, "1.00 USD"), (340, 133, "EUR"), (455, 133, "2.00"));

        Assert.Equal(new Money(2.50m, CurrencyCode.Create("EUR")), result.PurchaseOrder!.LineItems[0].UnitPrice);
        Assert.Equal(new Money(10.00m, CurrencyCode.Create("EUR")), result.PurchaseOrder.LineItems[0].LineAmount);
        Assert.Equal("USD", result.PurchaseOrder.LineItems[1].UnitPrice!.Currency!.Value);
        Assert.Equal("EUR", result.PurchaseOrder.LineItems[1].LineAmount!.Currency!.Value);
        Assert.Null(result.PurchaseOrder.Header.Currency); // a line currency is not a document currency
    }

    public void Dispose() => _harness.Dispose();

    private static FieldCandidate Selected(PurchaseOrderExtractionResult result, string property) =>
        result.SelectedCandidateFor(FieldPath.LineItem(0, property)) ?? throw new InvalidOperationException($"No selected candidate for {property}.");

    private async Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunAsync(params (double X, double Top, string Text)[] lines) =>
        await _harness.RunAsync(HeaderTestHarness.Pdf(lines));
}
