using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6b table structure on the Epicor purchase orders: the committed fixtures (the sanitized replicas of 380215,
/// 380216 and POForm1) and, locally only, the unredacted originals. Only structure, column kinds and the quantity and
/// amount tokens are asserted; no descriptions, names or other document text.
/// </summary>
public sealed class LineItemTableFixtureTests : IDisposable
{
    private static readonly string[] Form380215 =
    [
        "Header", "RowStart:0", "Continuation:0", "Separator:0", "ReleaseHeader:0", "ReleaseRow:0",
        "RepeatedHeader", "RowStart:1", "Continuation:1", "Continuation:1", "Separator:1", "ReleaseHeader:1", "ReleaseRow:1",
        "Totals",
    ];

    private static readonly string[] Form380216 =
    [
        "Header", "RowStart:0", "Continuation:0", "Separator:0", "ReleaseHeader:0", "ReleaseRow:0", "ReleaseContinuation:0",
        "RepeatedHeader", "RowStart:1", "Continuation:1", "Separator:1", "ReleaseHeader:1", "ReleaseRow:1", "ReleaseContinuation:1",
        "Totals",
    ];

    private static readonly string[] POForm1 =
    [
        "Header", "RowStart:0", "Continuation:0", "Separator:0", "ReleaseHeader:0", "ReleaseContinuation:0", "ReleaseRow:0", "ReleaseRow:0",
        "RepeatedHeader", "RowStart:1", "Continuation:1", "Separator:1", "ReleaseHeader:1", "ReleaseRow:1",
        "RepeatedHeader", "RowStart:2", "Continuation:2", "Separator:2", "ReleaseHeader:2", "ReleaseRow:2",
        "Totals",
    ];

    private readonly HeaderTestHarness _harness = new();

    public static TheoryData<string, string[], string[]> Committed => new()
    {
        { "PurchaseOrder_380215_Sanitized.pdf", Form380215, ["1:Totals"] },
        { "PurchaseOrder_380216_Sanitized.pdf", Form380216, ["1:Totals"] },
        { "POForm1_Sanitized.pdf", POForm1, ["1:Gap", "2:Totals"] },
    };

    public static TheoryData<string, string[], string[]> LocalOriginals => new()
    {
        { "Purchase Order_380215.pdf", Form380215, ["1:Totals"] },
        { "Purchase Order_380216.pdf", Form380216, ["1:Totals"] },
        { "POForm1.pdf", POForm1, ["1:Gap", "2:Totals"] },
    };

    [Theory]
    [MemberData(nameof(Committed))]
    public async Task EpicorTables_AreSegmentedIntoRowsReleasesAndTotals(string fixture, string[] kinds, string[] segments) =>
        AssertStructure(await DetectAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)), kinds, segments);

    [Theory]
    [MemberData(nameof(LocalOriginals))]
    public async Task LocalOriginal_EpicorTables_AreSegmentedLikeTheirReplicas(string fileName, string[] kinds, string[] segments) =>
        AssertStructure(await DetectAsync(LocalFixtures.Require(fileName)), kinds, segments);

    [Fact]
    public async Task EpicorHeader_DefinesFiveColumnsWithTheCombinedPartColumn()
    {
        var table = (await DetectAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "PurchaseOrder_380215_Sanitized.pdf")))!;

        var header = table.Headers[0];
        Assert.Equal(
            ["LineNumber", "ItemCode/Revision/Description", "Quantity", "UnitPrice", "LineAmount"],
            header.Columns.Select(column => column.ToString()));
        Assert.Equal([false, true], table.Headers.Select(item => item.IsRepeat));
        Assert.All(table.Rows, row => Assert.Single(row.Releases));
        Assert.Equal(
            ["ReleaseNumber", "ReleaseDueDate", "ReleaseQuantity", "ReleaseTax"],
            table.Rows[0].Releases[0].Columns.Select(column => column.ToString()));
    }

    [Fact]
    public async Task EpicorAnchors_HaveOneCellPerColumn_WithTheQuantityAndAmountTokens()
    {
        var table = (await DetectAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "POForm1_Sanitized.pdf")))!;

        Assert.Equal(3, table.Rows.Count);
        Assert.All(table.Rows, row => Assert.Equal(
            ["LineNumber", "ItemCode/Revision/Description", "Quantity", "UnitPrice", "LineAmount"],
            row.Anchor.Cells.Select(cell => cell.Column.ToString())));
        Assert.Equal(["1", "2", "3"], table.Rows.Select(row => row.Anchor.CellOf(TableColumnKind.LineNumber)!.Text));
        Assert.Equal(["16.00EA", "15.00EA", "20.00EA"], table.Rows.Select(row => row.Anchor.CellOf(TableColumnKind.Quantity)!.Text));
        Assert.Equal(["30.00/1", "12.00/1", "14.50/1"], table.Rows.Select(row => row.Anchor.CellOf(TableColumnKind.UnitPrice)!.Text));
        Assert.Equal(["480.00", "180.00", "290.00"], table.Rows.Select(row => row.Anchor.CellOf(TableColumnKind.LineAmount)!.Text));

        // Every continuation keeps the description in the part column; the unit description sits in the quantity column.
        Assert.All(table.Rows.SelectMany(row => row.Lines.Skip(1)), line =>
            Assert.Equal(["ItemCode/Revision/Description", "Quantity"], line.Cells.Select(cell => cell.Column.ToString())));

        // Rows keep their page: the third row is on page 2, after the page-2 header.
        Assert.Equal(["1", "1", "2"], table.Rows.Select(row => string.Join(',', row.Pages)));
        Assert.Equal([2, 1, 1], table.Rows.Select(row => row.Releases[0].Lines.Count(line => line.Kind == TableLineKind.ReleaseRow)));

        // "Closed" is printed directly above release 1 of the first line, in the release-number column (D5).
        var firstReleases = table.Rows[0].Releases[0];
        Assert.Equal(["Closed"], firstReleases.Entries[0].Statuses.Select(line => line.Text));
        Assert.Empty(firstReleases.Entries[1].Statuses);
        Assert.Empty(firstReleases.Notes);
    }

    public void Dispose() => _harness.Dispose();

    private static void AssertStructure(LineItemTable? table, string[] kinds, string[] segments)
    {
        Assert.NotNull(table);
        Assert.Equal(kinds, TableDump.Kinds(table));
        Assert.Equal(segments, table.Segments.Select(segment => $"{segment.PageNumber}:{segment.EndReason}"));
        Assert.DoesNotContain(table.Lines, line => line.Kind == TableLineKind.Unassigned);
    }

    private async Task<LineItemTable?> DetectAsync(string path)
    {
        var (_, context) = await _harness.RunAsync(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        return LineItemTableDetector.Detect(context);
    }
}
