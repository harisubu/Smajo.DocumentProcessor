using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6b: table-header detection, column modelling and row segmentation on synthetic PDFs (Helvetica 10 pt,
/// positions in points from the top-left) and synthetic OCR words. No values are interpreted.
/// </summary>
public sealed class LineItemTableDetectorTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    /// <summary>"Pos | Item | Description | Qty | Unit Price | Amount" at the given baseline.</summary>
    private static (double, double, string)[] SimpleHeader(double top) =>
    [
        (40, top, "Pos"), (80, top, "Item"), (160, top, "Description"), (360, top, "Qty"), (410, top, "Unit Price"), (500, top, "Amount"),
    ];

    private static (double, double, string)[] SimpleRow(double top, string number, string item, string description, string quantity, string price, string amount) =>
    [
        (40, top, number), (80, top, item), (160, top, description), (365, top, quantity), (410, top, price), (505, top, amount),
    ];

    // Detection

    [Fact]
    public async Task SimpleTable_IsDetectedWithItsColumns()
    {
        var table = await DetectAsync([.. SimpleHeader(100), .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00")]);

        var header = Assert.Single(table!.Headers);
        Assert.Equal(["LineNumber", "ItemCode", "Description", "Quantity", "UnitPrice", "LineAmount"], header.Columns.Select(column => column.ToString()));
        Assert.False(header.IsRepeat);
        Assert.Equal(double.NegativeInfinity, header.Columns[0].LowerBound);
        Assert.Equal(double.PositiveInfinity, header.Columns[^1].UpperBound);
        Assert.All(header.Columns.Skip(1), column => Assert.Equal(column.LowerBound, header.Columns[column.Index - 1].UpperBound));
        Assert.All(header.Columns.Skip(1), column =>
            Assert.Equal((header.Columns[column.Index - 1].Right + column.Left) / 2, column.LowerBound, 6)); // midpoints between headers
    }

    [Theory]
    [InlineData("Rel", "Due Date", "Quantity", "Tax")]                      // a release header alone has no identifying column
    [InlineData("Line", "Description", "Remarks", "Notes")]                 // no quantity or amount column
    [InlineData("Line", "Qty", "Remarks", "Notes")]                         // two unmatched words
    [InlineData("Vendor:", "Ship", "To:", "Phone:")]                        // header block labels, not columns
    public async Task LinesThatAreNotLineItemHeaders_GiveNoTable(string a, string b, string c, string d)
    {
        Assert.Null(await DetectAsync((40, 100, a), (160, 100, b), (300, 100, c), (420, 100, d), (40, 120, "1"), (160, 120, "Example"), (300, 120, "5")));
    }

    [Fact]
    public async Task HeaderWithDigits_IsNotAHeader()
    {
        Assert.Null(await DetectAsync((40, 100, "Pos 1"), (160, 100, "Item 2"), (300, 100, "Qty 3"), (420, 100, "Price 4")));
    }

    [Fact]
    public async Task DocumentWithoutTable_GivesNoTable()
    {
        Assert.Null(await DetectAsync((60, 60, "PURCHASE ORDER"), (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026"), (330, 400, "Total: 25.00")));
    }

    [Fact]
    public async Task CombinedSlashHeader_IsOneColumnWithSeveralKinds()
    {
        var table = await DetectAsync(
            (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
            (30, 118, "1"), (51, 118, "P-100"), (305, 118, "5.00EA"), (390, 118, "2.00/1"), (485, 118, "10.00"));

        Assert.Equal(["LineNumber", "ItemCode/Revision/Description", "Quantity", "UnitPrice", "LineAmount"], table!.Headers[0].Columns.Select(column => column.ToString()));
        Assert.Equal(["1", "P-100", "5.00EA", "2.00/1", "10.00"], table.Rows[0].Anchor.Cells.Select(cell => cell.Text));
    }

    [Fact]
    public async Task WrappedTwoLineHeader_IsReadAsStackedColumns()
    {
        var table = await DetectAsync(
            (40, 100, "Line"), (80, 100, "Item"), (160, 100, "Description"), (360, 100, "Order"), (420, 100, "Unit"), (490, 100, "Ext"),
            (360, 110, "Qty"), (420, 110, "Price"), (490, 110, "Amount"),
            (40, 130, "1"), (80, 130, "A-100"), (160, 130, "Steel bracket"), (365, 130, "10"), (420, 130, "2.50"), (495, 130, "25.00"));

        var header = Assert.Single(table!.Headers);
        Assert.Equal(2, header.Lines.Count);
        Assert.Equal(["LineNumber", "ItemCode", "Description", "Quantity", "UnitPrice", "LineAmount"], header.Columns.Select(column => column.ToString()));
        Assert.Equal(["Header", "Header", "RowStart:0"], TableDump.Kinds(table));
    }

    // Columns

    [Fact]
    public async Task RightAlignedNumberWiderThanItsHeader_StaysInItsColumn()
    {
        // The amount starts left of the Price|Amount midpoint but lies under the "Amount" header.
        const double amountRight = 470 + (6 * 5.56) + 2.78; // "Amount" at 470, Helvetica 10 pt
        var value = "12,345,678.90";
        var valueX = amountRight - ((10 * 5.56) + (2 * 2.78) + 2.78);
        var table = await DetectAsync(
            (40, 100, "Pos"), (80, 100, "Description"), (300, 100, "Qty"), (400, 100, "Price"), (470, 100, "Amount"),
            (40, 120, "1"), (80, 120, "Machine"), (305, 120, "1"), (400, 120, "12,345.00"), (valueX, 120, value));

        var amount = table!.Rows[0].Anchor.CellOf(TableColumnKind.LineAmount)!;
        Assert.Equal(value, amount.Text);
        Assert.True(amount.Words[0].Left < table.Headers[0].Columns[^1].LowerBound); // left of the boundary, still Amount
    }

    [Fact]
    public async Task LongDescription_PastTheColumnBoundary_StaysOneCell()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100), .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00"),
            (160, 133, "with zinc coating and a description long enough to run past 360"),
        ]);

        var continuation = table!.Rows[0].Lines[1];
        var cell = Assert.Single(continuation.Cells);
        Assert.True(cell.Column.Has(TableColumnKind.Description));
        Assert.EndsWith("past 360", cell.Text, StringComparison.Ordinal); // a number inside a description is not split off
    }

    // Rows

    [Fact]
    public async Task Rows_StartAtLineNumbers_AndWrappedLinesContinueThem()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            (160, 133, "with zinc coating"),
            (160, 146, "and drilled holes"),
            .. SimpleRow(159, "2", "B-200", "Hex bolt M8", "100", "0.10", "10.00"),
        ]);

        Assert.Equal(["Header", "RowStart:0", "Continuation:0", "Continuation:0", "RowStart:1"], TableDump.Kinds(table));
        Assert.Equal([0, 1], table.Rows.Select(row => row.Index));
        Assert.Equal(3, table.Rows[0].Lines.Count);
        Assert.Equal(["LineNumber", "ItemCode", "Description", "Quantity", "UnitPrice", "LineAmount"], table.Rows[1].Anchor.Cells.Select(cell => cell.Column.ToString()));
    }

    [Fact]
    public async Task WithoutLineNumberColumn_RowsStartAtAnItemWithAQuantity()
    {
        var table = await DetectAsync(
            (80, 100, "Item"), (160, 100, "Description"), (360, 100, "Qty"), (500, 100, "Amount"),
            (80, 120, "A-100"), (160, 120, "Steel bracket"), (365, 120, "10"), (505, 120, "25.00"),
            (160, 133, "with zinc coating"),
            (80, 146, "B-200"), (160, 146, "Hex bolt"), (365, 146, "100"), (505, 146, "10.00"));

        Assert.Equal(["Header", "RowStart:0", "Continuation:0", "RowStart:1"], TableDump.Kinds(table));
    }

    [Fact]
    public async Task NumberedFreightRow_IsALineItem_NotATotal()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            .. SimpleRow(133, "2", "FRT", "Freight", "1", "15.00", "15.00"),
            (400, 170, "Subtotal: 40.00"),
        ]);

        Assert.Equal(["Header", "RowStart:0", "RowStart:1", "Totals"], TableDump.Kinds(table));
    }

    [Fact]
    public async Task TaxWordInADescription_DoesNotEndTheTable()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            (160, 133, "Tax exempt item"),
            .. SimpleRow(146, "2", "B-200", "Hex bolt", "100", "0.10", "10.00"),
        ]);

        Assert.Equal(["Header", "RowStart:0", "Continuation:0", "RowStart:1"], TableDump.Kinds(table));
    }

    // Boundaries

    [Theory]
    [InlineData("Subtotal: 35.00")]
    [InlineData("Total: 35.00")]
    [InlineData("Tax Subtotal: 0.00")]
    [InlineData("Freight 5.00")]
    public async Task TotalsLine_EndsTheTable(string totals)
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            (400, 150, totals),
            (160, 165, "Text below the totals"),
        ]);

        Assert.Equal(["Header", "RowStart:0", "Totals"], TableDump.Kinds(table));
        var segment = Assert.Single(table.Segments);
        Assert.Equal(TableEndReason.Totals, segment.EndReason);
    }

    [Fact]
    public async Task LargeGap_EndsTheTable_SoAFooterIsNotARow()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            (40, 780, "Form 001 - printed by the ERP system"),
        ]);

        Assert.Equal(["Header", "RowStart:0"], TableDump.Kinds(table));
        Assert.Equal(TableEndReason.Gap, Assert.Single(table.Segments).EndReason);
    }

    [Fact]
    public async Task EpicorLayout_RepeatedHeadersSeparatorsAndReleases()
    {
        (double, double, string)[] Header(double top) =>
        [
            (20, top, "Line"), (51, top, "Part Number/Rev/Description"), (293, top, "Order Qty"), (385, top, "Unit Price"), (476, top, "Ext Price"),
        ];

        (double, double, string)[] Block(double top, string line) =>
        [
            .. Header(top),
            (30, top + 18, line), (51, top + 18, "P-" + line), (305, top + 18, "5.00EA"), (390, top + 18, "2.00/1"), (485, top + 18, "10.00"),
            (51, top + 31, "Example part description"), (333, top + 31, "Each"),
            (18, top + 45, "- Shipping Release Requirement -"),
            (184, top + 61, "Rel"), (228, top + 61, "Due Date"), (296, top + 61, "Quantity"), (402, top + 61, "Tax"),
            (187, top + 76, "Closed"),
            (192, top + 91, "1"), (226, top + 91, "11/9/2025"), (307, top + 91, "3.00EA"), (402, top + 91, "No"),
            (192, top + 106, "2"), (307, top + 106, "2.00EA"), (402, top + 106, "No"),
        ];

        var table = await DetectAsync([.. Block(100, "1"), .. Block(240, "2"), (400, 400, "Total: 20.00")]);

        string[] row(int index) =>
        [
            "RowStart:" + index, "Continuation:" + index, "Separator:" + index, "ReleaseHeader:" + index,
            "ReleaseContinuation:" + index, "ReleaseRow:" + index, "ReleaseRow:" + index,
        ];
        Assert.Equal(["Header", .. row(0), "RepeatedHeader", .. row(1), "Totals"], TableDump.Kinds(table));
        Assert.Equal([false, true], table.Headers.Select(header => header.IsRepeat));

        var release = Assert.Single(table.Rows[0].Releases);
        Assert.Equal(["ReleaseNumber", "ReleaseDueDate", "ReleaseQuantity", "ReleaseTax"], release.Columns.Select(column => column.ToString()));
        Assert.Equal(["1", "11/9/2025", "3.00EA", "No"], release.Lines[1].Cells.Select(cell => cell.Text));
        Assert.Equal(["ReleaseNumber", "ReleaseQuantity", "ReleaseTax"], release.Lines[2].Cells.Select(cell => cell.Column.ToString())); // no due date
        Assert.Single(table.Rows[0].Notes); // the separator
    }

    [Fact]
    public async Task SeparatorOfDashes_IsASeparator()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
            (40, 133, "------------------------------"),
            (160, 146, "Delivery note for this line"),
        ]);

        Assert.Equal(["Header", "RowStart:0", "Separator:0", "Note:0"], TableDump.Kinds(table));
    }

    [Fact]
    public async Task LineBeforeTheFirstRow_IsUnassigned()
    {
        var table = await DetectAsync([.. SimpleHeader(100), (160, 113, "All prices net"), .. SimpleRow(126, "1", "A-100", "Bracket", "10", "2.50", "25.00")]);

        Assert.Equal(["Header", "Unassigned", "RowStart:0"], TableDump.Kinds(table));
    }

    // "Item" (D4): decided by the other columns, otherwise ambiguous

    [Theory]
    [InlineData("Pos", "Item", "Description", "ItemCode")]       // explicit line number: Item is the item code
    [InlineData("Item", "Material", "Description", "LineNumber")] // explicit item code: Item is the position
    [InlineData("Item", "Description", "Remarks", "Item")]        // no evidence: stays ambiguous
    [InlineData("Line", "Item", "Part Number", "Item")]           // both explicit: stays ambiguous
    public async Task ItemColumn_IsResolvedOnlyFromTheHeaderStructure(string first, string second, string third, string expectedItemKind)
    {
        var table = await DetectAsync(
            (40, 100, first), (110, 100, second), (200, 100, third), (360, 100, "Qty"), (500, 100, "Amount"),
            (40, 120, "10"), (110, 120, "A-100"), (200, 120, "Bracket"), (365, 120, "5"), (505, 120, "25.00"));

        var item = Assert.Single(table!.Headers[0].Columns, column => column.HeaderWords.Any(word => word.Text == "Item"));
        Assert.Equal(expectedItemKind, item.ToString());
        Assert.Single(table.Rows); // the row is still found: an ambiguous Item column is identifying
    }

    // Release statuses (D5)

    [Fact]
    public async Task StatusDirectlyAboveARelease_IsAttachedToIt_OtherwiseItIsANote()
    {
        (double, double, string)[] Releases(double top, params (double Dy, double X, string Text)[] lines) =>
        [
            (184, top, "Rel"), (228, top, "Due Date"), (296, top, "Quantity"), (402, top, "Tax"),
            .. lines.Select(line => (line.X, top + line.Dy, line.Text)),
        ];

        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00"),
            (18, 135, "- Shipping Release Requirement -"),
            .. Releases(150,
                (15, 187, "Closed"), (30, 192, "1"), (30, 307, "6.00EA"), (30, 402, "No"),     // status, then release 1
                (42, 307, "sqm"),                                                                 // wraps release 1
                (57, 192, "2"), (57, 307, "4.00EA"), (57, 402, "No"),                             // release 2
                (72, 187, "Closed")),                                                             // nothing follows
        ]);

        var release = Assert.Single(table!.Rows[0].Releases);
        Assert.Equal(2, release.Entries.Count);
        Assert.Equal(["Closed"], release.Entries[0].Statuses.Select(line => line.Text));
        Assert.Equal(["sqm"], release.Entries[0].Continuations.Select(line => line.Text));
        Assert.Empty(release.Entries[1].Statuses);
        Assert.Equal(["Closed"], release.Notes.Select(line => line.Text)); // kept as an unattached note
    }

    [Fact]
    public async Task StatusSeparatedFromTheNextReleaseByAnotherLine_IsANote()
    {
        var table = await DetectAsync([
            .. SimpleHeader(100),
            .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00"),
            (184, 140, "Rel"), (228, 140, "Due Date"), (296, 140, "Quantity"), (402, 140, "Tax"),
            (187, 155, "Closed"),
            (307, 168, "partial"),
            (192, 181, "1"), (307, 181, "10.00EA"), (402, 181, "No"),
        ]);

        var release = Assert.Single(table!.Rows[0].Releases);
        Assert.Empty(Assert.Single(release.Entries).Statuses);
        Assert.Equal(["Closed", "partial"], release.Notes.Select(line => line.Text));
    }

    // Pages

    [Fact]
    public async Task MultiPageTable_ResumesAtTheNextHeader_AndARowContinuesAcrossTheBreak()
    {
        (double, double, string)[] Letterhead() => [(40, 40, "Example Buyer Ltd"), (40, 60, "PO Number: 4711"), (40, 75, "Page 2 of 2")];

        var table = await DetectAsync(
            [
                .. SimpleHeader(100),
                .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"),
                .. SimpleRow(133, "2", "B-200", "Long item description", "5", "4.00", "20.00"),
                (40, 780, "Continued on next page"),
            ],
            [
                .. Letterhead(),
                .. SimpleHeader(100),
                (160, 115, "that continues on page two"),
                .. SimpleRow(130, "3", "C-300", "Washer", "50", "0.20", "10.00"),
                (400, 160, "Total: 55.00"),
            ]);

        Assert.Equal(
            ["Header", "RowStart:0", "RowStart:1", "RepeatedHeader", "Continuation:1", "RowStart:2", "Totals"],
            TableDump.Kinds(table));
        Assert.Equal(["1", "1,2", "2"], table.Rows.Select(row => string.Join(',', row.Pages)));
        Assert.Equal(
            ["1:Gap", "2:Totals"],
            table.Segments.Select(segment => $"{segment.PageNumber}:{segment.EndReason}"));
        Assert.DoesNotContain(table.Lines, line => line.Text.Contains("Example Buyer", StringComparison.Ordinal)); // letterhead is outside
    }

    [Fact]
    public async Task AfterTotals_NoRowContinuesOnTheNextPage()
    {
        var table = await DetectAsync(
            [.. SimpleHeader(100), .. SimpleRow(120, "1", "A-100", "Bracket", "10", "2.50", "25.00"), (400, 150, "Total: 25.00")],
            [.. SimpleHeader(100), (160, 115, "Terms and notes printed under a header")]);

        Assert.Equal(["Header", "RowStart:0", "Totals", "RepeatedHeader", "Unassigned"], TableDump.Kinds(table));
    }

    // OCR

    [Fact]
    public async Task OcrWords_GiveTheSameStructure()
    {
        var page = OcrWords.Page(
            1, ExtractionMethod.Ocr,
            (40, 100, "Pos", 0.95), (90, 100, "Item", 0.95), (170, 100, "Description", 0.93), (360, 100, "Qty", 0.96),
            (410, 100, "Unit Price", 0.94), (500, 100, "Amount", 0.95),
            (40, 120, "1", 0.97), (90, 120, "A-100", 0.88), (170, 120, "Steel bracket", 0.9), (362, 120, "10", 0.97), (410, 120, "2.50", 0.9), (505, 120, "25.00", 0.91),
            (170, 133, "with zinc coating", 0.85),
            (40, 146, "2", 0.97), (90, 146, "B-200", 0.9), (170, 146, "Hex bolt", 0.9), (362, 146, "100", 0.95), (410, 146, "0.10", 0.9), (505, 146, "10.00", 0.9),
            (400, 180, "Subtotal: 35.00", 0.9));

        var (_, context) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.Ocr));
        var table = LineItemTableDetector.Detect(context);

        Assert.Equal(["Header", "RowStart:0", "Continuation:0", "RowStart:1", "Totals"], TableDump.Kinds(table));
        Assert.All(table.Rows.SelectMany(row => row.Lines).SelectMany(line => line.Line.Words), word => Assert.Equal(ExtractionMethod.Ocr, word.Word.ExtractionMethod));
    }

    // Word references (row provenance input for Phase 6c)

    [Fact]
    public async Task RowWords_ReferenceThePageWordList()
    {
        var (_, context) = await _harness.RunAsync(HeaderTestHarness.Pdf([
            .. SimpleHeader(100), .. SimpleRow(120, "1", "A-100", "Steel bracket", "10", "2.50", "25.00"), (160, 133, "with zinc coating"),
        ]));
        var table = LineItemTableDetector.Detect(context)!;

        var words = table.Rows[0].Lines.SelectMany(line => line.Line.Words).ToList();
        Assert.Equal(10, words.Count);
        Assert.All(words, word => Assert.Same(word.Word, context.GetPage(1).Words[word.Index]));
    }

    public void Dispose() => _harness.Dispose();

    private async Task<LineItemTable?> DetectAsync(params (double X, double Top, string Text)[] lines)
    {
        var (_, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(lines));
        return LineItemTableDetector.Detect(context);
    }

    private async Task<LineItemTable?> DetectAsync(params (double X, double Top, string Text)[][] pages)
    {
        var (_, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(pages));
        return LineItemTableDetector.Detect(context);
    }
}
