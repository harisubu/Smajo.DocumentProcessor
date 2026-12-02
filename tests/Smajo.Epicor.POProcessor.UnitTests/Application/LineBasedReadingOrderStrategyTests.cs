using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

public sealed class LineBasedReadingOrderStrategyTests
{
    private const double WordHeight = 10;

    private readonly LineBasedReadingOrderStrategy _strategy = new();

    [Fact]
    public void Arrange_NoWords_ReturnsEmptyResult()
    {
        var result = _strategy.Arrange([]);

        Assert.Empty(result.Words);
        Assert.Equal(string.Empty, result.Text);
    }

    [Fact]
    public void Arrange_ShuffledWords_OrdersTopToBottomThenLeftToRight()
    {
        var words = new[]
        {
            Word("third", x: 10, y: 100),
            Word("second", x: 34, y: 200),
            Word("first", x: 10, y: 200),
        };

        var result = _strategy.Arrange(words);

        Assert.Equal("first second\nthird", result.Text);
        Assert.Equal(["first", "second", "third"], result.Words.Select(word => word.Text));
    }

    [Fact]
    public void Arrange_SlightBaselineDifference_KeepsWordsOnOneLine()
    {
        var words = new[] { Word("Qty", x: 10, y: 200), Word("5", x: 40, y: 202) };

        var result = _strategy.Arrange(words);

        Assert.Equal("Qty 5", result.Text);
    }

    [Fact]
    public void Arrange_LargeHorizontalGap_SeparatesWithTab()
    {
        var words = new[] { Word("Description", x: 10, y: 200, width: 60), Word("Amount", x: 400, y: 200) };

        var result = _strategy.Arrange(words);

        Assert.Equal("Description\tAmount", result.Text);
    }

    [Fact]
    public void Arrange_PreservesOriginalCoordinates()
    {
        var original = Word("PO", x: 12.34, y: 567.89);

        var result = _strategy.Arrange([original]);

        Assert.Same(original, Assert.Single(result.Words));
    }

    private static ExtractedWord Word(string text, double x, double y, double width = 20) =>
        new(text, x, y, width, WordHeight);
}
