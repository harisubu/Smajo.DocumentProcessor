using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6c: core line-item fields through the full extractor (strategies, resolver, assembler) on synthetic PDFs
/// (Helvetica 10 pt, positions in points from the top-left). Synthetic values only.
/// </summary>
public sealed class LineItemExtractionTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    private static (double, double, string)[] SimpleHeader(double top = 100) =>
    [
        (40, top, "Pos"), (80, top, "Item"), (160, top, "Description"), (360, top, "Qty"), (410, top, "Unit Price"), (500, top, "Amount"),
    ];

    private static (double, double, string)[] SimpleRow(double top, string number, string item, string description, string quantity, string price, string amount) =>
    [
        (40, top, number), (80, top, item), (160, top, description), (365, top, quantity), (410, top, price), (505, top, amount),
    ];

    /// <summary>The Epicor column layout: "Line | Part Number/Rev/Description | Order Qty | Unit Price | Ext Price".</summary>
    private static (double, double, string)[] EpicorHeader(double top = 100) =>
    [
        (20, top, "Line"), (51, top, "Part Number/Rev/Description"), (293, top, "Order Qty"), (385, top, "Unit Price"), (476, top, "Ext Price"),
    ];

    private static (double, double, string)[] EpicorRow(double top, string line, string part, string quantity, string price, string amount) =>
    [
        (30, top, line), (51, top, part), (305, top, quantity), (390, top, price), (485, top, amount),
    ];

    // Core fields

    [Fact]
    public async Task SimpleRow_GivesEveryPrintedField_WithRawTextAndCellEvidence()
    {
        var (result, context) = await RunAsync([.. SimpleHeader(), .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00")]);

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal("1", line.LineNumber);
        Assert.Equal("A-100", line.ItemCode);
        Assert.Equal("Steel bracket", line.Description);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(new Money(2.50m), line.UnitPrice);
        Assert.Equal(new Money(25.00m), line.LineAmount);
        Assert.Null(line.UnitOfMeasure);     // not printed: not invented
        Assert.Null(line.PricingQuantity);   // no "/n": not assumed to be 1
        Assert.Null(line.ItemRevision);
        Assert.Null(line.SupplierItemCode);
        // No line-item warning or ambiguity; the only warnings are the header's missing PO number and order date.
        Assert.All(result.Warnings, warning => Assert.Equal("Header.KeyFieldMissing", warning.Code));

        var amount = Selected(result, 0, "lineAmount");
        Assert.Equal("25.00", amount.RawText);
        Assert.Equal("lineItems.table.cell", amount.StrategyId.Value);
        Assert.Equal(["25.00"], Assert.Single(amount.Evidence).Words.Select(word => context.GetWord(word).Text));
        Assert.Equal(["Steel", "bracket"], Selected(result, 0, "description").Evidence.SelectMany(evidence => evidence.Words).Select(word => context.GetWord(word).Text));
    }

    [Theory]
    [InlineData("12.00EA", "12.00", "EA")]   // glued, as printed on Epicor forms
    [InlineData("3,00EA", "3.00", "EA")]     // decimal comma
    [InlineData("250PCS", "250", "PCS")]
    [InlineData("7", "7", null)]             // number only: no unit
    public async Task QuantityCell_IsSplitIntoQuantityAndUnit(string cell, string quantity, string? unit)
    {
        var (result, _) = await RunAsync([.. EpicorHeader(), .. EpicorRow(118, "1", "P-100", cell, "2.00/1", "10.00")]);

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal(quantity, line.Quantity!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(unit, line.UnitOfMeasure);
        Assert.Equal(cell, Selected(result, 0, "quantity").RawText);
    }

    [Fact]
    public async Task QuantityAndUnitAsTwoWords_AreBothRead()
    {
        var (result, _) = await RunAsync([.. EpicorHeader(), (30, 118, "1"), (51, 118, "P-100"), (300, 118, "12.00 EA"), (390, 118, "2.00/1"), (485, 118, "24.00")]);

        Assert.Equal(12.00m, result.PurchaseOrder!.LineItems[0].Quantity);
        Assert.Equal("EA", result.PurchaseOrder.LineItems[0].UnitOfMeasure);
    }

    [Fact]
    public async Task SeparateUnitColumn_IsReadWhenTheQuantityHasNoUnit()
    {
        var (result, _) = await RunAsync(
            (40, 100, "Pos"), (80, 100, "Description"), (300, 100, "Qty"), (350, 100, "UOM"), (420, 100, "Price"), (500, 100, "Amount"),
            (40, 120, "1"), (80, 120, "Bracket"), (305, 120, "4"), (350, 120, "PCS"), (420, 120, "3.00"), (505, 120, "12.00"));

        Assert.Equal(4m, result.PurchaseOrder!.LineItems[0].Quantity);
        Assert.Equal("PCS", result.PurchaseOrder.LineItems[0].UnitOfMeasure);
    }

    [Theory]
    [InlineData("45.00/1", "45.00", "1")]
    [InlineData("45.00/100", "45.00", "100")]
    [InlineData("14,25000/1", "14.25000", "1")]
    public async Task UnitPrice_KeepsItsPricingQuantity(string cell, string price, string per)
    {
        var (result, _) = await RunAsync([.. EpicorHeader(), .. EpicorRow(118, "1", "P-100", "2.00EA", cell, "90.00")]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal(price, line.UnitPrice!.AmountText);
        Assert.Equal(per, line.PricingQuantity!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(cell, Selected(result, 0, "pricingQuantity").RawText);
        Assert.Equal(cell, Selected(result, 0, "unitPrice").RawText);
    }

    [Fact]
    public async Task HyphenWrappedUnit_ContinuesWithTheWordDirectlyBelow()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118, "1", "P-100", "12,00EA-", "36,50000/1", "438,00"),
            (318, 128, "sqm"), (51, 131, "Carbon fabric"), (340, 131, "Each"),
        ]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal("EA-sqm", line.UnitOfMeasure);
        var unit = Selected(result, 0, "unitOfMeasure");
        Assert.Equal("lineItems.table.wrap", unit.StrategyId.Value);
        Assert.Equal("12,00EA-\nsqm", unit.RawText); // the printed lines are kept; the value is normalised
        Assert.Equal(["12,00EA-", "sqm"], unit.Evidence[0].Words.Select(word => context.GetWord(word).Text));
        Assert.Equal("Carbon fabric", line.Description); // "Each" (the unit description) is not part of it
    }

    // Item code, revision, description, supplier item

    [Fact]
    public async Task CombinedPartColumn_GivesItemCodeRevisionAndWrappedDescription()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118, "1", "P-100 / B", "5.00EA", "2.00/1", "10.00"),
            (51, 131, "Mounting bracket, steel,"),
            (51, 142, "zinc plated"),
        ]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal("P-100", line.ItemCode);
        Assert.Equal("B", line.ItemRevision);
        Assert.Equal("Mounting bracket, steel, zinc plated", line.Description);

        var description = Selected(result, 0, "description");
        Assert.Equal("Mounting bracket, steel,\nzinc plated", description.RawText); // the printed lines are kept
        Assert.Equal("lineItems.table.continuation", description.StrategyId.Value);
        Assert.Equal(5, Assert.Single(description.Evidence).Words.Count);
        Assert.Equal(["P-100"], Selected(result, 0, "itemCode").Evidence[0].Words.Select(word => context.GetWord(word).Text));
    }

    [Fact]
    public async Task SeparateRevisionAndSupplierPartColumns_AreRead()
    {
        var (result, _) = await RunAsync(
            (40, 100, "Line"), (80, 100, "Part No"), (150, 100, "Rev"), (190, 100, "Supplier Part"), (280, 100, "Description"), (430, 100, "Qty"), (500, 100, "Amount"),
            (40, 120, "1"), (80, 120, "P-100"), (150, 120, "C"), (190, 120, "SP-77"), (280, 120, "Bracket"), (435, 120, "2"), (505, 120, "8.00"));

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal("P-100", line.ItemCode);
        Assert.Equal("C", line.ItemRevision);
        Assert.Equal("SP-77", line.SupplierItemCode);
        Assert.Equal("Bracket", line.Description);
    }

    [Fact]
    public async Task SupplierPartLine_IsTheSupplierItemCode_NotDescription()
    {
        var (result, _) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118, "1", "P-100", "5.00EA", "2.00/1", "10.00"),
            (51, 131, "Mounting bracket"),
            (51, 142, "Supplier Part: SP-2207"),
        ]);

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal("SP-2207", line.SupplierItemCode);
        Assert.Equal("Mounting bracket", line.Description);
        Assert.Equal("lineItems.table.continuation", Selected(result, 0, "supplierItemCode").StrategyId.Value);
    }

    [Fact]
    public async Task DescriptionWrappedAcrossAPageBreak_HasEvidenceOnBothPages()
    {
        var (result, _) = await RunAsync(
            [.. SimpleHeader(), .. SimpleRow(120, "1", "A-100", "Long item description", "5", "4.00", "20.00"), (40, 780, "Continued on next page")],
            [.. SimpleHeader(), (160, 115, "continued on page two"), (400, 150, "Total: 20.00")]);

        var description = Selected(result, 0, "description");
        Assert.Equal("Long item description continued on page two", result.PurchaseOrder!.LineItems[0].Description);
        Assert.Equal([1, 2], description.Evidence.Select(evidence => evidence.PageNumber));
        Assert.Equal([1, 2], result.LineItemRows[0].Regions.Select(region => region.PageNumber));
    }

    // Currency

    [Fact]
    public async Task LineAmounts_DoNotInheritTheHeaderCurrency_ButKeepAPrintedOne()
    {
        var (result, _) = await RunAsync([
            (60, 60, "Currency: PLN"),
            .. SimpleHeader(),
            .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00"),
            (40, 133, "2"), (80, 133, "B-200"), (160, 133, "Bolt"), (365, 133, "4"), (410, 133, "1.25 EUR"), (505, 133, "5.00"),
            (400, 170, "Subtotal: 30.00"),
        ]);

        var header = result.PurchaseOrder!.Header;
        Assert.Equal("PLN", header.Currency!.Value);
        Assert.Equal("PLN", header.Subtotal!.Currency!.Value);          // header amounts inherit (Phase 5b)
        Assert.Null(result.PurchaseOrder.LineItems[0].UnitPrice!.Currency); // line amounts never do
        Assert.Null(result.PurchaseOrder.LineItems[0].LineAmount!.Currency);
        Assert.Equal("EUR", result.PurchaseOrder.LineItems[1].UnitPrice!.Currency!.Value); // printed in the cell
    }

    // Ambiguity

    [Fact]
    public async Task AmbiguousNumber_GivesOneCandidatePerReading_AndRequiresReview()
    {
        // No number of the document proves its decimal separator (Track D), so "1,500" stays ambiguous.
        var (result, _) = await RunAsync([.. SimpleHeader(), .. SimpleRow(120, "1", "A-100", "Bracket", "1,500", "3", "4500")]);

        var quantity = FieldPath.LineItem(0, "quantity");
        Assert.Equal([1500m, 1.500m], result.CandidatesFor(quantity).Select(candidate => candidate.Value.Decimal!.Value));
        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(quantity)!.Outcome);
        Assert.Null(result.PurchaseOrder!.LineItems[0].Quantity);
        Assert.Equal(4500m, result.PurchaseOrder.LineItems[0].LineAmount!.Amount); // unambiguous fields still resolve
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Contains(result.Warnings, warning => warning.Field == quantity && warning.Code == "LineItems.FieldAmbiguous");
    }

    [Fact]
    public async Task AmbiguousNumber_IsReadWithTheDecimalSeparatorProvenByTheDocument()
    {
        // Track D: "2.50" and "3,750.00" prove '.' as the decimal separator, so "1,500" is 1500 (the other reading is rejected).
        var (result, _) = await RunAsync([.. SimpleHeader(), .. SimpleRow(120, "1", "A-100", "Bracket", "1,500", "2.50", "3,750.00")]);

        var quantity = FieldPath.LineItem(0, "quantity");
        Assert.Equal(1500m, result.PurchaseOrder!.LineItems[0].Quantity);
        var resolution = result.ResolutionFor(quantity)!;
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        Assert.Single(resolution.Decisions, decision => decision.Status == CandidateDecisionStatus.Rejected);
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.FieldAmbiguous");
    }

    [Fact]
    public async Task AmbiguousItemColumn_GivesNoLineNumberOrItemCode_AndAWarning()
    {
        var (result, _) = await RunAsync(
            (80, 100, "Item"), (160, 100, "Description"), (360, 100, "Qty"), (500, 100, "Amount"),
            (80, 120, "10"), (160, 120, "Bracket"), (365, 120, "5"), (505, 120, "25.00"));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Null(line.LineNumber);
        Assert.Null(line.ItemCode);
        Assert.Equal("Bracket", line.Description);
        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.AmbiguousColumn");
    }

    [Fact]
    public async Task ItemColumnWithCodeValues_IsTheItemCode()
    {
        var (result, _) = await RunAsync(
            (80, 100, "Item #"), (200, 100, "Description"), (360, 100, "Qty"), (500, 100, "Amount"),
            (80, 120, "AB-1001"), (200, 120, "Bracket"), (365, 120, "5"), (505, 120, "25.00"),
            (80, 135, "AB-1002"), (200, 135, "Hinge"), (365, 135, "2"), (505, 135, "8.00"));

        Assert.Equal(["AB-1001", "AB-1002"], result.PurchaseOrder!.LineItems.Select(line => line.ItemCode));
        Assert.All(result.PurchaseOrder.LineItems, line => Assert.Null(line.LineNumber));
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.AmbiguousColumn");
    }

    [Fact]
    public async Task ItemColumnWithASequence_IsTheLineNumber()
    {
        var (result, _) = await RunAsync(
            (80, 100, "Item"), (200, 100, "Description"), (360, 100, "Qty"), (500, 100, "Amount"),
            (80, 120, "1"), (200, 120, "Bracket"), (365, 120, "5"), (505, 120, "25.00"),
            (80, 135, "2"), (200, 135, "Hinge"), (365, 135, "2"), (505, 135, "8.00"));

        Assert.Equal(["1", "2"], result.PurchaseOrder!.LineItems.Select(line => line.LineNumber));
        Assert.All(result.PurchaseOrder.LineItems, line => Assert.Null(line.ItemCode));
    }

    [Fact]
    public async Task CentredHeaders_LeftAlignedTextGoesToTheNearestHeader()
    {
        // "DESCRIPTION" is centred over a wide column; its left-aligned values start left of the midpoint between
        // "ITEM #" and "DESCRIPTION", but lie under no header and are nearest to "DESCRIPTION".
        var (result, _) = await RunAsync(
            (60, 100, "ITEM #"), (250, 100, "DESCRIPTION"), (400, 100, "QTY"), (500, 100, "TOTAL"),
            (40, 120, "AB-1001"), (150, 120, "Steel bracket"), (405, 120, "5"), (505, 120, "25.00"));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal("AB-1001", line.ItemCode);
        Assert.Equal("Steel bracket", line.Description);
    }

    [Theory]
    [InlineData(new[] { "[100200]" }, "ItemCode")]
    [InlineData(new[] { "AB-1", "AB-2" }, "ItemCode")]
    [InlineData(new[] { "1", "2", "3" }, "LineNumber")]
    [InlineData(new[] { "10", "20" }, "LineNumber")]
    [InlineData(new[] { "1." , "2." }, "LineNumber")]
    [InlineData(new[] { "10" }, null)]
    [InlineData(new[] { "4711", "4712" }, null)]
    [InlineData(new[] { "1", "3" }, null)]
    [InlineData(new[] { "1.1", "1.2" }, null)]
    [InlineData(new string[0], null)]
    public void ItemColumn_KindFromValues(string[] values, string? expected) =>
        Assert.Equal(expected, ItemColumnResolver.KindFromValues(values)?.ToString());

    [Fact]
    public async Task ShortHeader_UnlabelledPriceAndAmount_AreInferredFromArithmetic()
    {
        // "QTY | ITEM DESCRIPTION" with two right-aligned money columns that carry no header.
        var (result, _) = await RunAsync(
            (60, 100, "QTY"), (220, 100, "ITEM DESCRIPTION"),
            (70, 120, "4.00"), (200, 120, "EX-100 - Steel bracket"), (420, 120, "£12.50"), (520, 120, "£50.00"),
            (70, 135, "2.00"), (200, 135, "EX-200 - Hinge"), (426, 135, "£3.00"), (526, 135, "£6.00"),
            (70, 150, "1.00"), (200, 150, "Delivery"), (420, 150, "£10.00"), (520, 150, "£10.00"),
            (400, 200, "SUBTOTAL £66.00"));

        var lines = result.PurchaseOrder!.LineItems;
        Assert.Equal([4.00m, 2.00m, 1.00m], lines.Select(line => line.Quantity!.Value));
        Assert.Equal([12.50m, 3.00m, 10.00m], lines.Select(line => line.UnitPrice!.Amount));
        Assert.Equal([50.00m, 6.00m, 10.00m], lines.Select(line => line.LineAmount!.Amount));
        Assert.Equal(["Steel bracket", "Hinge", "Delivery"], lines.Select(line => line.Description));
        Assert.Equal(["EX-100", "EX-200", null], lines.Select(line => line.ItemCode)); // leading part code split off
        Assert.All(lines, line => Assert.Equal("GBP", line.UnitPrice!.Currency!.Value));
    }

    [Fact]
    public async Task ShortHeader_RowContradictingTheArithmetic_InfersNothing()
    {
        var (result, _) = await RunAsync(
            (60, 100, "QTY"), (220, 100, "ITEM DESCRIPTION"),
            (70, 120, "4.00"), (200, 120, "Steel bracket"), (420, 120, "12.50"), (520, 120, "50.00"),
            (70, 135, "2.00"), (200, 135, "Hinge"), (426, 135, "3.00"), (526, 135, "7.00"));

        Assert.Empty(result.PurchaseOrder?.LineItems ?? []);
        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.NoTable");
    }

    [Fact]
    public async Task ShortHeader_WithoutAmountColumns_IsNoTable()
    {
        var (result, _) = await RunAsync(
            (60, 100, "QTY"), (220, 100, "DESCRIPTION"),
            (70, 120, "4"), (200, 120, "Steel bracket"));

        Assert.Empty(result.PurchaseOrder?.LineItems ?? []);
        Assert.Contains(result.Warnings, warning => warning.Code == "LineItems.NoTable");
    }

    [Theory]
    [InlineData("EX100A - Steel bracket", "EX100A", "Steel bracket")]
    [InlineData("AB-1001 – Hinge, zinc plated", "AB-1001", "Hinge, zinc plated")]
    [InlineData("Steel bracket - zinc", null, "Steel bracket - zinc")] // no code: no digit
    [InlineData("M8 - Bolt", null, "M8 - Bolt")] // too short for a part code
    [InlineData("ex100a - Steel bracket", null, "ex100a - Steel bracket")] // not upper case
    [InlineData("EX100A Steel bracket", null, "EX100A Steel bracket")] // no dash separator
    [InlineData("Delivery", null, "Delivery")]
    public async Task DescriptionWithLeadingPartCode_IsSplit_WhenTheTableHasNoItemCodeColumn(string text, string? itemCode, string description)
    {
        var (result, _) = await RunAsync(
            (60, 100, "QTY"), (200, 100, "DESCRIPTION"), (420, 100, "PRICE"), (520, 100, "TOTAL"),
            (65, 120, "2.00"), (200, 120, text), (425, 120, "3.00"), (525, 120, "6.00"));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal(itemCode, line.ItemCode);
        Assert.Equal(description, line.Description);
    }

    [Fact]
    public async Task DescriptionWithLeadingPartCode_IsKept_WhenTheTableHasAnItemCodeColumn()
    {
        var (result, _) = await RunAsync(
            (60, 100, "Part No"), (200, 100, "Description"), (420, 100, "Qty"), (520, 100, "Amount"),
            (60, 120, "P-77"), (200, 120, "EX100A - Steel bracket"), (425, 120, "2"), (525, 120, "6.00"));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal("P-77", line.ItemCode);
        Assert.Equal("EX100A - Steel bracket", line.Description);
    }

    // Rows that are not line items, and rows without fields

    [Fact]
    public async Task ReleaseRowsAndTotals_AreNotLineItems_AndReleaseQuantitiesAreNotOrderedQuantities()
    {
        var (result, _) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118, "1", "P-100", "12.00EA", "2.00/1", "24.00"),
            (18, 133, "- Shipping Release Requirement -"),
            (184, 148, "Rel"), (228, 148, "Due Date"), (296, 148, "Quantity"), (402, 148, "Tax"),
            (192, 163, "1"), (226, 163, "11/4/2026"), (307, 163, "8.00EA"), (402, 163, "No"),
            (192, 176, "2"), (307, 176, "4.00EA"), (402, 176, "No"),
            (400, 220, "Total: 24.00"),
        ]);

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal(12.00m, line.Quantity);
        Assert.Null(line.DeliveryDate); // the single dated release (11/4/2026) is ambiguous, so the date stays unresolved
        Assert.Single(result.CandidatesFor(FieldPath.LineItem(0, "quantity")));
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Field.LineIndex is >= 1);
        Assert.Single(result.LineItemRows);
    }

    [Fact]
    public async Task RowWithoutResolvedFields_StaysVisible()
    {
        // Ambiguous Item column and only ambiguous numbers (no number proves the decimal separator): no field of the row resolves.
        var (result, _) = await RunAsync(
            (80, 100, "Item"), (160, 100, "Description"), (360, 100, "Qty"), (500, 100, "Amount"),
            (80, 120, "A1"), (160, 120, "Bracket"), (365, 120, "5"), (505, 120, "25"),
            (80, 133, "B2"), (365, 133, "1,500"), (505, 133, "2,250"));

        Assert.Equal(2, result.LineItemRows.Count);
        Assert.Equal(2, result.PurchaseOrder!.LineItems.Count);
        var second = result.PurchaseOrder.LineItems[1];
        Assert.Null(second.Quantity);
        Assert.Null(second.LineAmount);
        Assert.Equal(1, result.LineItemRows[1].Index);
        Assert.NotEmpty(result.LineItemRows[1].Regions[0].Words);
    }

    [Fact]
    public async Task DocumentWithoutTable_HasNoLineItems_AWarning_AndAnUnchangedStatus()
    {
        var (result, _) = await RunAsync((60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026"));

        Assert.Empty(result.PurchaseOrder!.LineItems);
        Assert.Empty(result.LineItemRows);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal("LineItems.NoTable", warning.Code);
    }

    // Row provenance and JSON

    [Fact]
    public async Task RowProvenance_CoversAllLinesOfTheRow_AndIsSeparateFromCandidates()
    {
        var (result, context) = await RunAsync([
            .. EpicorHeader(), .. EpicorRow(118, "1", "P-100", "12.00EA", "2.00/1", "24.00"),
            (51, 131, "Mounting bracket"),
            (184, 148, "Rel"), (228, 148, "Due Date"), (296, 148, "Quantity"), (402, 148, "Tax"),
            (192, 163, "1"), (307, 163, "12.00EA"), (402, 163, "No"),
        ]);

        var region = Assert.Single(Assert.Single(result.LineItemRows).Regions);
        var texts = region.Words.Select(word => context.GetWord(word).Text).ToList();
        Assert.Contains("Mounting", texts);
        Assert.Contains("Rel", texts);    // the release sub-table belongs to the row's region …
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Evidence.SelectMany(evidence => evidence.Words).Any(word => context.GetWord(word).Text == "Rel")); // … but not to any field
        Assert.NotNull(region.BoundingBox);
    }

    [Fact]
    public async Task JsonRoundTrip_KeepsLineItemsRowsAndTheNewFields()
    {
        var (result, _) = await RunAsync([.. EpicorHeader(), .. EpicorRow(118, "1", "P-100 / B", "12,00EA-", "36,50000/100", "4,38"), (318, 128, "sqm")]);

        var json = PurchaseOrderExtractionJson.Serialize(result);
        var restored = PurchaseOrderExtractionJson.Deserialize(json);

        Assert.Equal(json, PurchaseOrderExtractionJson.Serialize(restored));
        Assert.Equal(result.LineItemRows, restored.LineItemRows);
        Assert.Equal("B", restored.PurchaseOrder!.LineItems[0].ItemRevision);
        Assert.Equal(100m, restored.PurchaseOrder.LineItems[0].PricingQuantity);
        Assert.Contains("\"pricingQuantity\":\"100\"", json, StringComparison.Ordinal);
        Assert.Contains("\"itemRevision\":\"B\"", json, StringComparison.Ordinal);
        Assert.Contains("\"lineItemRows\":[{\"index\":0,\"regions\":[{\"pageNumber\":1,", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_RejectsRowsThatDoNotMatchTheLineItems()
    {
        var (result, _) = await RunAsync([.. SimpleHeader(), .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00")]);
        var row = result.LineItemRows[0];

        Assert.Throws<DomainException>(() => Restore(result, result.PurchaseOrder!, [new LineItemRow(1, row.Regions)])); // not numbered from 0
        Assert.Throws<DomainException>(() => Restore(result, new PurchaseOrder(result.PurchaseOrder!.Header), [row]));   // row without its line item
    }

    public void Dispose() => _harness.Dispose();

    private static FieldCandidate Selected(PurchaseOrderExtractionResult result, int line, string property) =>
        result.SelectedCandidateFor(FieldPath.LineItem(line, property)) ?? throw new InvalidOperationException($"No selected candidate for lineItems[{line}].{property}.");

    private static PurchaseOrderExtractionResult Restore(PurchaseOrderExtractionResult result, PurchaseOrder purchaseOrder, IReadOnlyList<LineItemRow> rows) =>
        PurchaseOrderExtractionResult.Restore(
            result.Id, result.DocumentId, result.Status, purchaseOrder, result.Candidates, result.Resolutions, result.Warnings,
            result.Validation, result.Failure, result.StartedAt, result.FinishedAt, rows);

    private async Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunAsync(params (double X, double Top, string Text)[] lines) =>
        await _harness.RunAsync(HeaderTestHarness.Pdf(lines));

    private async Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunAsync(params (double X, double Top, string Text)[][] pages) =>
        await _harness.RunAsync(HeaderTestHarness.Pdf(pages));
}
