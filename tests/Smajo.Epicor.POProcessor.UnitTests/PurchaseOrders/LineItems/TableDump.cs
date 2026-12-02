using System.Diagnostics.CodeAnalysis;
using System.Text;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>A compact, readable rendering of a detected table, for assertions and test output.</summary>
internal static class TableDump
{
    public static string Describe(LineItemTable? table)
    {
        if (table is null)
        {
            return "(no table)";
        }

        var text = new StringBuilder();
        foreach (var line in table.Lines)
        {
            var row = line.RowIndex is { } index ? $" r{index}" : string.Empty;
            var cells = line.Cells.Count == 0 ? line.Text : string.Join(" | ", line.Cells.Select(cell => $"{cell.Column}:{cell.Text}"));
            text.AppendLine($"p{line.PageNumber} {line.Kind}{row}: {cells}");
        }

        foreach (var segment in table.Segments)
        {
            text.AppendLine($"segment p{segment.PageNumber} end={segment.EndReason}");
        }

        return text.ToString();
    }

    /// <summary>The kinds of the lines, as "Kind" or "Kind:rowIndex". Fails when no table was detected.</summary>
    public static IReadOnlyList<string> Kinds([NotNull] LineItemTable? table)
    {
        Assert.NotNull(table);
        return table.Lines.Select(line => line.RowIndex is { } index ? $"{line.Kind}:{index}" : line.Kind.ToString()).ToList();
    }
}
