using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Validation;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>
/// Track F: release schedules, the release-quantity check, revision date and shipping method. Synthetic content only.
/// </summary>
public sealed class BusinessScenarioTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Fact]
    public async Task ReleaseSchedules_AreExtractedPerLine_WhileTheLineDeliveryDateRulesAreUnchanged()
    {
        var (result, _) = await _harness.RunAsync(SyntheticEpicorForms.DiscountTax());
        var lines = result.PurchaseOrder!.LineItems;

        Assert.Equal([1, 2, 2], lines.Select(line => line.Releases.Count));
        var second = lines[1].Releases;
        Assert.Equal(["1", "2"], second.Select(release => release.ReleaseNumber));
        Assert.Equal([new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 18)], second.Select(release => release.DueDate));
        Assert.Equal([2.00m, 2.00m], second.Select(release => release.Quantity));
        Assert.All(second, release => Assert.Equal("EA", release.UnitOfMeasure));

        // Two different release dates: still no line delivery date, but both dates are now kept on their releases.
        Assert.Null(lines[1].DeliveryDate);
        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.MultipleReleaseDates");

        // The synthetic release quantities add up to each line quantity.
        Assert.DoesNotContain(result.Validation!.Issues, issue => issue.Code == LineItemConsistencyValidator.ReleaseQuantityMismatch);
        var evidence = Assert.Single(result.SelectedCandidateFor(FieldPath.Release(1, 1, "dueDate"))!.Evidence);
        Assert.Equal("12/18/2026", evidence.SourceText);
    }

    [Fact]
    public async Task ReleaseScheduleAcrossAPageBreak_KeepsItsReleasesInOrder()
    {
        var (result, _) = await _harness.RunAsync(SyntheticEpicorForms.MultiPage());

        var withTwo = Assert.Single(result.PurchaseOrder!.LineItems, line => line.Releases.Count == 2);
        Assert.Equal(["1", "2"], withTwo.Releases.Select(release => release.ReleaseNumber));
        Assert.Equal([new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10)], withTwo.Releases.Select(release => release.DueDate));
    }

    [Fact]
    public async Task ClosedRelease_KeepsItsStatus_AndCountsTowardsTheOrderedQuantity()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PO Number: 4711"), (60, 75, "Order Date: 5/23/2026"),
            (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
            (30, 118, "1"), (51, 118, "P-100"), (305, 118, "12.00EA"), (390, 118, "50.00/1"), (485, 118, "600.00"),
            (18, 135, "- Shipping Release Requirement -"),
            (184, 150, "Rel"), (228, 150, "Due Date"), (296, 150, "Quantity"), (402, 150, "Tax"),
            (184, 165, "Closed"),
            (192, 178, "1"), (307, 178, "10.00EA"), (402, 178, "No"),
            (192, 191, "2"), (226, 191, "4/6/2026"), (307, 191, "2.00EA"), (402, 191, "No")));

        var releases = Assert.Single(result.PurchaseOrder!.LineItems).Releases;
        Assert.Equal(2, releases.Count);
        Assert.Equal(("1", null, 10.00m, "Closed"), (releases[0].ReleaseNumber, releases[0].DueDate, releases[0].Quantity, releases[0].Status));
        Assert.Equal(("2", new DateOnly(2026, 4, 6), 2.00m, null), (releases[1].ReleaseNumber, releases[1].DueDate, releases[1].Quantity, releases[1].Status)); // month first, as proven by the order date
        Assert.DoesNotContain(result.Validation!.Issues, issue => issue.Code == LineItemConsistencyValidator.ReleaseQuantityMismatch);
        Assert.Equal(FieldExtractionState.Extracted, FieldStates.Derive(result).Single(state => state.Field == FieldPath.Release(0, 0, "status")).State);
    }

    [Theory]
    [InlineData("10", "2", "EA", "EA", LineItemConsistencyValidator.ReleaseQuantityMismatch)] // 10 + 2 ≠ 13
    [InlineData("10", "3", "EA", "KG", LineItemConsistencyValidator.NotChecked)] // different units
    [InlineData("10", null, "EA", "EA", LineItemConsistencyValidator.NotChecked)] // a release quantity unresolved
    public void ReleaseQuantities_AreCheckedAgainstTheOrderedQuantity(string first, string? second, string firstUnit, string secondUnit, string code)
    {
        var line = new PurchaseOrderLineItem
        {
            Quantity = 13m,
            UnitOfMeasure = "EA",
            Releases =
            [
                new PurchaseOrderRelease { ReleaseNumber = "1", Quantity = decimal.Parse(first, System.Globalization.CultureInfo.InvariantCulture), UnitOfMeasure = firstUnit },
                new PurchaseOrderRelease { ReleaseNumber = "2", Quantity = second is null ? null : decimal.Parse(second, System.Globalization.CultureInfo.InvariantCulture), UnitOfMeasure = secondUnit },
            ],
        };

        var issues = new LineItemConsistencyValidator().Validate(new PurchaseOrder(lineItems: [line]), null!).Issues;

        var issue = Assert.Single(issues, item => item.Field == FieldPath.LineItem(0, "quantity"));
        Assert.Equal(code, issue.Code);
    }

    [Theory]
    [InlineData("Ship Via:Ground Express", "Ground Express")] // glued to the label, continued to the end of its segment
    [InlineData("Shipping Method: Road transport", "Road transport")]
    public async Task ShippingMethod_IsTheWholePrintedValue(string line, string expected)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, line), (300, 115, "Order Date: 15.03.2026")));

        Assert.Equal(expected, result.PurchaseOrder!.Header.ShippingMethod);
        Assert.Equal(new DateOnly(2026, 3, 15), result.PurchaseOrder.Header.OrderDate); // the next label is not swallowed
    }

    [Fact]
    public async Task ChangeOrderRevisionDate_IsExtracted_AndNotMistakenForTheRevisionNumber()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "Change Order"), (60, 100, "PO Number: 4711"), (60, 115, "Revised: 23.10.2026"), (60, 130, "Order Date: 15.03.2026")));

        Assert.Equal(new DateOnly(2026, 10, 23), result.PurchaseOrder!.Header.RevisionDate);
        Assert.Null(result.PurchaseOrder.Header.RevisionNumber);
        Assert.Equal(PurchaseOrderDocumentType.ChangeOrder, result.PurchaseOrder.Header.DocumentType);
    }

    [Fact]
    public void ReleasePaths_RoundTripThroughTheJsonContract()
    {
        var path = FieldPath.Parse("lineItems[2].releases[1].dueDate");
        Assert.Equal((2, 1, FieldValueKind.Date), (path.LineIndex!.Value, path.ReleaseIndex!.Value, path.Kind));
        Assert.False(FieldPath.TryParse("lineItems[0].releases[0].unitPrice", out _)); // not a release field

        var purchaseOrder = PurchaseOrderFieldCatalog.SetValue(PurchaseOrder.Empty, path, FieldValue.FromDate(new DateOnly(2026, 6, 4)));
        Assert.Equal(3, purchaseOrder.LineItems.Count);
        Assert.Equal(2, purchaseOrder.LineItems[2].Releases.Count);
        Assert.Equal(FieldValue.FromDate(new DateOnly(2026, 6, 4)), PurchaseOrderFieldCatalog.GetValue(purchaseOrder, path));
    }

    public void Dispose() => _harness.Dispose();
}
