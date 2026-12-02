using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Phase 6a regression on the Epicor purchase orders through <c>POST /api/documents/extract-text</c>: the "Order Qty"
/// cell (quantity and unit drawn as two touching runs, unit first) is extracted as printed ("16.00EA"), not in
/// PdfPig's letter-chaining order ("E00.61A"). Only quantity tokens, prices and word counts are asserted; no names,
/// addresses or other party data.
/// </summary>
/// <remarks>
/// Committed fixtures: the sanitized layout replicas <c>PurchaseOrder_380215_Sanitized.pdf</c>,
/// <c>PurchaseOrder_380216_Sanitized.pdf</c> (decimal comma, wrapped unit "EA-" / "sqm") and
/// <c>POForm1_Sanitized.pdf</c> (two pages, decimal point, several releases per line), which keep every letter's
/// position and the original drawing order (<c>tools/FixtureSanitizer</c>). The unredacted originals are tested only
/// locally (<see cref="LocalFixtures"/>, skipped otherwise). Each line prints its quantity twice: in the line row (the
/// corrected cell) and in its release row (already correct before).
/// </remarks>
public sealed partial class EpicorTextRunOrderTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-text";

    // Synthetic quantities of the sanitized replicas (line row, then its releases).
    private static readonly int[] Form380215Words = [153];
    private static readonly string[][] Form380215Quantities = [["3,00EA", "3,00EA", "2,00EA", "2,00EA"]];
    private static readonly int[] Form380216Words = [161];
    private static readonly string[][] Form380216Quantities = [["12,00EA-", "12,00EA-", "15,00EA-", "15,00EA-"]];
    private static readonly int[] POForm1Words = [118, 74];
    private static readonly string[][] POForm1Quantities = [["16.00EA", "12.00EA", "4.00EA", "15.00EA", "15.00EA"], ["20.00EA", "20.00EA"]];

    private readonly ApiFactory _factory;

    public EpicorTextRunOrderTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public static TheoryData<string, int[], string[][]> Samples => new()
    {
        { "PurchaseOrder_380215_Sanitized.pdf", Form380215Words, Form380215Quantities },
        { "PurchaseOrder_380216_Sanitized.pdf", Form380216Words, Form380216Quantities },
        { "POForm1_Sanitized.pdf", POForm1Words, POForm1Quantities },
    };

    /// <summary>The unredacted originals (local only) and their replicas: expectations are taken from the replica.</summary>
    public static TheoryData<string, string> LocalOriginals => new()
    {
        { "Purchase Order_380215.pdf", "PurchaseOrder_380215_Sanitized.pdf" },
        { "Purchase Order_380216.pdf", "PurchaseOrder_380216_Sanitized.pdf" },
        { "POForm1.pdf", "POForm1_Sanitized.pdf" },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task OrderQuantityCells_AreExtractedAsPrinted(string fixture, int[] wordCounts, string[][] quantities) =>
        AssertQuantityCells(await ExtractPagesAsync(FixturePath(fixture)), wordCounts, quantities);

    /// <summary>
    /// The original gives the same words as its replica, with a correctly ordered quantity token at exactly the word
    /// positions where the replica has one (no original values are written into the test).
    /// </summary>
    [Theory]
    [MemberData(nameof(LocalOriginals))]
    public async Task LocalOriginal_OrderQuantityCells_AreExtractedLikeTheReplica(string fileName, string replica)
    {
        var original = await ExtractPagesAsync(LocalFixtures.Require(fileName));
        var sanitized = await ExtractPagesAsync(FixturePath(replica));

        Assert.Equal(sanitized.Count, original.Count);
        for (var index = 0; index < original.Count; index++)
        {
            var words = Words(original[index]);
            Assert.Equal(Words(sanitized[index]).Count, words.Count);
            Assert.Equal(QuantityPositions(Words(sanitized[index])), QuantityPositions(words));
            Assert.NotEmpty(QuantityPositions(words));
            Assert.DoesNotContain(words, text => ScrambledQuantity().IsMatch(text));
        }
    }

    private static List<int> QuantityPositions(List<string> words) =>
        words.Select((text, index) => (text, index)).Where(item => QuantityWithUnit().IsMatch(item.text)).Select(item => item.index).ToList();

    private static void AssertQuantityCells(List<JsonElement> pages, int[] wordCounts, string[][] quantities)
    {
        Assert.Equal(wordCounts.Length, pages.Count);
        for (var index = 0; index < pages.Count; index++)
        {
            var words = Words(pages[index]);
            Assert.Equal(wordCounts[index], words.Count); // the correction changes text only, never which words exist
            Assert.Equal(quantities[index], words.Where(text => QuantityWithUnit().IsMatch(text)));
            Assert.DoesNotContain(words, text => ScrambledQuantity().IsMatch(text));
        }
    }

    [Theory]
    [InlineData("PurchaseOrder_380215_Sanitized.pdf")]
    [InlineData("PurchaseOrder_380216_Sanitized.pdf")]
    [InlineData("POForm1_Sanitized.pdf")]
    public async Task OtherNumericCells_AreUnchanged(string fixture)
    {
        var words = (await ExtractPagesAsync(FixturePath(fixture))).SelectMany(Words).ToList();

        // Unit prices with their pricing quantity and the header values glued to their labels keep PdfPig's text.
        Assert.Contains(words, text => UnitPrice().IsMatch(text));
        Assert.All(words.Where(text => UnitPrice().IsMatch(text)), text => Assert.EndsWith("/1", text, StringComparison.Ordinal));
        Assert.Contains(words, text => text.StartsWith("Date:", StringComparison.Ordinal));
        Assert.Contains(words, text => text.StartsWith("Freight:", StringComparison.Ordinal));
    }

    private static string FixturePath(string fixture) => Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture);

    private async Task<List<JsonElement>> ExtractPagesAsync(string path)
    {
        using var client = _factory.CreateClient();
        var bytes = await File.ReadAllBytesAsync(path, CancellationToken);
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "document.pdf" } };

        using var response = await client.PostAsync(Endpoint, form, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));
        Assert.Equal("PdfText", json.RootElement.GetProperty("extractionMethod").GetString());
        return json.RootElement.GetProperty("pages").EnumerateArray().Select(page => page.Clone()).ToList();
    }

    private static List<string> Words(JsonElement page) =>
        page.GetProperty("words").EnumerateArray().Select(word => word.GetProperty("text").GetString()!).ToList();

    /// <summary>A quantity with its unit glued on, as printed: "16.00EA", "3,00EA", "12,00EA-".</summary>
    [GeneratedRegex(@"^\d+[.,]\d+EA-?$")]
    private static partial Regex QuantityWithUnit();

    /// <summary>The pre-fix chaining order: "E", the quantity digits reversed, "A" ("E00.61A", "E00,21A-").</summary>
    [GeneratedRegex(@"^E[\d.,]+A-?$")]
    private static partial Regex ScrambledQuantity();

    /// <summary>A unit price with its pricing quantity: "14,25000/1", "30.00/1".</summary>
    [GeneratedRegex(@"^\d+[.,]\d+/\d+$")]
    private static partial Regex UnitPrice();
}
