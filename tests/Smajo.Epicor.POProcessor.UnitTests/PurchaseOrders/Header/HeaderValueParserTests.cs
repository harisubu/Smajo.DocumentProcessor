using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>Deterministic value interpretation used by the header strategies.</summary>
public sealed class HeaderValueParserTests
{
    [Theory]
    [InlineData("2026-03-15", 2026, 3, 15)]
    [InlineData("2026/03/15", 2026, 3, 15)]
    [InlineData("15.03.2026", 2026, 3, 15)]
    [InlineData("15.03.26", 2026, 3, 15)]
    [InlineData("15/03/2026", 2026, 3, 15)]
    [InlineData("03/15/2026", 2026, 3, 15)]
    [InlineData("15-03-2026", 2026, 3, 15)]
    [InlineData("15 March 2026", 2026, 3, 15)]
    [InlineData("15th March 2026", 2026, 3, 15)]
    [InlineData("15-Mar-2026", 2026, 3, 15)]
    [InlineData("March 15, 2026", 2026, 3, 15)]
    [InlineData("Sept 1 2026", 2026, 9, 1)]
    [InlineData("05/05/2026", 2026, 5, 5)]
    public void UnambiguousDates_HaveOneInterpretation(string text, int year, int month, int day)
    {
        Assert.Equal([new DateOnly(year, month, day)], HeaderValueParsers.Dates(text));
    }

    [Fact]
    public void DayMonthAmbiguity_ReturnsBothInterpretations()
    {
        Assert.Equal([new DateOnly(2026, 4, 3), new DateOnly(2026, 3, 4)], HeaderValueParsers.Dates("03/04/2026"));
    }

    [Theory]
    [InlineData("31.02.2026")]
    [InlineData("2026-02-30")]
    [InlineData("13/13/2026")]
    [InlineData("15 Smarch 2026")]
    [InlineData("4711")]
    [InlineData("")]
    public void InvalidDates_HaveNoInterpretation(string text)
    {
        Assert.Empty(HeaderValueParsers.Dates(text));
    }

    [Theory]
    [InlineData("1,375.00", "1375.00")]
    [InlineData("1.375,00", "1375.00")]
    [InlineData("1'375.00", "1375.00")]
    [InlineData("1,234,567.891", "1234567.891")]
    [InlineData("1375", "1375")]
    [InlineData("12.5", "12.5")]
    [InlineData("12,50", "12.50")]
    [InlineData("0,375", "0.375")]
    [InlineData("-40.00", "-40.00")]
    [InlineData("(40.00)", "-40.00")]
    [InlineData("40.00-", "-40.00")]
    [InlineData("€99.90", "99.90")]
    public void Amounts_AreExact(string text, string expected)
    {
        Assert.Equal([decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)], HeaderValueParsers.Amounts(text, out _));
        Assert.Equal(expected, HeaderValueParsers.Amounts(text, out _)[0].ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("1,375")]
    [InlineData("1.375")]
    public void ThousandsOrDecimals_IsAmbiguous(string text)
    {
        Assert.Equal([1375m, 1.375m], HeaderValueParsers.Amounts(text, out _));
    }

    [Theory]
    [InlineData("1,37,5.00")]
    [InlineData("abc")]
    [InlineData("12.5%")]
    [InlineData("1.2.3")]
    [InlineData("")]
    public void NonAmounts_AreRejected(string text)
    {
        Assert.Empty(HeaderValueParsers.Amounts(text, out _));
    }

    [Theory]
    [InlineData("PO-2026-00417", "PO-2026-00417")]
    [InlineData("#4711", "4711")]
    [InlineData("2026/118", "2026/118")]
    [InlineData("A1B2C3", "A1B2C3")]
    [InlineData("Box", null)]
    [InlineData("2026-03-15", null)] // a date is not an identifier
    [InlineData("12.50", null)] // a plain decimal is not an identifier
    [InlineData("PO-1!", null)]
    public void Identifiers(string text, string? expected)
    {
        Assert.Equal(expected, HeaderValueParsers.Identifier(text));
    }

    [Theory]
    [InlineData("Germany", "DE")]
    [InlineData("United States", "US")]
    [InlineData("USA", "US")]
    [InlineData("UK", "GB")]
    [InlineData("DEU", "DE")]
    [InlineData("DE", null)] // two-letter codes clash with state codes
    [InlineData("Sample City", null)]
    public void Countries(string text, string? code)
    {
        Assert.Equal(code, RegionalData.CountryCode(text));
    }

    [Theory]
    [InlineData("EUR", "EUR")]
    [InlineData("usd", "USD")]
    [InlineData("PCS", null)]
    [InlineData("QTY", null)]
    public void CurrencyCodes_AreTakenFromTheIsoList(string text, string? expected)
    {
        Assert.Equal(expected, RegionalData.Currency(text)?.Value);
    }
}
