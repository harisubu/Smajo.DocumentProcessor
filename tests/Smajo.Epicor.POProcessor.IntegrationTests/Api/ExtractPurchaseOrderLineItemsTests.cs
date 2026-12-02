using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Phase 6c end to end: line items of the sanitized Epicor fixtures through <c>POST /api/documents/extract-purchase-order</c>.
/// All values are the synthetic values of the replicas (see <c>tools/FixtureSanitizer</c>); descriptions are asserted by
/// structure only.
/// </summary>
public sealed class ExtractPurchaseOrderLineItemsTests : IClassFixture<ApiFactory>
{
    private const string Endpoint = "/api/documents/extract-purchase-order";

    private readonly ApiFactory _factory;

    public ExtractPurchaseOrderLineItemsTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    /// <summary>Line number, item code, quantity, unit, unit price, pricing quantity and line amount per line.</summary>
    public static TheoryData<string, string[][], string[]> Fixtures => new()
    {
        {
            "PurchaseOrder_380215_Sanitized.pdf",
            [
                ["1", "Hubco", "3.00", "EA", "14.25000", "1", "42.75"],
                ["2", "Vial", "2.00", "EA", "215.40000", "1", "430.80"],
            ],
            []
        },
        {
            "PurchaseOrder_380216_Sanitized.pdf",
            [
                ["1", "100-2001", "12.00", "EA-sqm", "36.50000", "1", "438.00"],
                ["2", "100-2002", "15.00", "EA-sqm", "28.20000", "1", "423.00"],
            ],
            []
        },
        {
            "POForm1_Sanitized.pdf",
            [
                ["1", "7001001", "16.00", "EA", "30.00", "1", "480.00"],
                ["2", "7001002", "15.00", "EA", "12.00", "1", "180.00"],
                ["3", "CD7001", "20.00", "EA", "14.50", "1", "290.00"],
            ],
            // Each line has exactly one dated release, "11/4/2026": ambiguous on its own, but the order date of the same
            // document fits only month first (Track C), so it is 4 November 2026 and nothing is left for review.
            []
        },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task EpicorLineItems_AreExtracted(string fixture, string[][] expected, string[] ambiguousFields)
    {
        using var json = await ExtractAsync(fixture);
        var root = json.RootElement;
        var lines = root.GetProperty("purchaseOrder").GetProperty("lineItems").EnumerateArray().ToList();

        Assert.Equal(ambiguousFields.Length == 0 ? "Completed" : "RequiresReview", root.GetProperty("status").GetString());
        Assert.Equal(
            ambiguousFields.Select(field => ("LineItems.FieldAmbiguous", field)),
            root.GetProperty("warnings").EnumerateArray().Select(warning => (warning.GetProperty("code").GetString()!, warning.GetProperty("field").GetString()!)));
        Assert.Equal(expected.Length, lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            string?[] actual =
            [
                line.GetProperty("lineNumber").GetString(), line.GetProperty("itemCode").GetString(), line.GetProperty("quantity").GetString(),
                line.GetProperty("unitOfMeasure").GetString(), line.GetProperty("unitPrice").GetProperty("amount").GetString(),
                line.GetProperty("pricingQuantity").GetString(), line.GetProperty("lineAmount").GetProperty("amount").GetString(),
            ];
            Assert.Equal(expected[index], actual);

            // No currency is printed in the line cells: none is inherited from the header (which is PLN on 380215/380216).
            Assert.Equal(JsonValueKind.Null, line.GetProperty("unitPrice").GetProperty("currency").ValueKind);
            Assert.Equal(JsonValueKind.Null, line.GetProperty("lineAmount").GetProperty("currency").ValueKind);
            Assert.Equal(JsonValueKind.Null, line.GetProperty("itemRevision").ValueKind);      // none printed
            Assert.Equal(JsonValueKind.Null, line.GetProperty("supplierItemCode").ValueKind);  // none printed
            // 380215/380216: undated releases; POForm1: "11/4/2026" read month first, as proven by its order date.
            Assert.Equal(fixture.StartsWith("POForm1", StringComparison.Ordinal) ? "2026-11-04" : null, line.GetProperty("deliveryDate").GetString());
            Assert.False(string.IsNullOrWhiteSpace(line.GetProperty("description").GetString()));

            // Quantity × unit price / pricing quantity = line amount on the synthetic values.
            var quantity = decimal.Parse(expected[index][2], System.Globalization.CultureInfo.InvariantCulture);
            var price = decimal.Parse(expected[index][4], System.Globalization.CultureInfo.InvariantCulture);
            var per = decimal.Parse(expected[index][5], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(decimal.Parse(expected[index][6], System.Globalization.CultureInfo.InvariantCulture), quantity * price / per);
        }

        // One provenance row per line item, independent of the candidates.
        var rows = root.GetProperty("lineItemRows").EnumerateArray().ToList();
        Assert.Equal(Enumerable.Range(0, lines.Count), rows.Select(row => row.GetProperty("index").GetInt32()));
        Assert.All(rows, row => Assert.All(row.GetProperty("regions").EnumerateArray(), region =>
        {
            Assert.NotEmpty(region.GetProperty("words").EnumerateArray());
            Assert.NotEqual(JsonValueKind.Null, region.GetProperty("boundingBox").ValueKind);
        }));
        Assert.Equal(ambiguousFields, root.GetProperty("resolutions").EnumerateArray().Where(item => item.GetProperty("outcome").GetString() == "Ambiguous").Select(item => item.GetProperty("field").GetString()!));
    }

    [Fact]
    public async Task Fixture380215_CandidatesKeepPrintedTextAndCellEvidence()
    {
        using var json = await ExtractAsync("PurchaseOrder_380215_Sanitized.pdf");
        var root = json.RootElement;

        // The printed cells, as rawText: glued quantity/unit, decimal comma, pricing quantity.
        Assert.Equal("3,00EA", Candidate(root, "lineItems[0].quantity").GetProperty("rawText").GetString());
        Assert.Equal("3,00EA", Candidate(root, "lineItems[0].unitOfMeasure").GetProperty("evidence")[0].GetProperty("sourceText").GetString());
        Assert.Equal("14,25000/1", Candidate(root, "lineItems[0].unitPrice").GetProperty("rawText").GetString());
        Assert.Equal("14,25000/1", Candidate(root, "lineItems[0].pricingQuantity").GetProperty("rawText").GetString());
        Assert.Equal("42,75", Candidate(root, "lineItems[0].lineAmount").GetProperty("rawText").GetString());
        Assert.All(root.GetProperty("candidates").EnumerateArray().Where(item => item.GetProperty("field").GetString()!.StartsWith("lineItems[", StringComparison.Ordinal)), candidate =>
        {
            Assert.StartsWith("lineItems.table.", candidate.GetProperty("strategyId").GetString(), StringComparison.Ordinal);
            var evidence = Assert.Single(candidate.GetProperty("evidence").EnumerateArray());
            Assert.Equal(1, evidence.GetProperty("pageNumber").GetInt32());
            Assert.NotEmpty(evidence.GetProperty("words").EnumerateArray());
            Assert.Equal(["PdfText"], evidence.GetProperty("extractionMethods").EnumerateArray().Select(method => method.GetString()));
        });

        // Line 2's description wraps over two printed lines: one candidate, both lines in rawText and evidence.
        var description = Candidate(root, "lineItems[1].description");
        Assert.Equal("lineItems.table.continuation", description.GetProperty("strategyId").GetString());
        Assert.Equal(2, description.GetProperty("rawText").GetString()!.Split('\n').Length);
        Assert.Equal(10, description.GetProperty("evidence")[0].GetProperty("words").GetArrayLength()); // 5 words on each line

        // The header still resolves as in Phase 5 (header currency PLN, header amounts inherit it).
        var header = root.GetProperty("purchaseOrder").GetProperty("header");
        Assert.Equal("PLN", header.GetProperty("currency").GetString());
        Assert.Equal("473.55", header.GetProperty("subtotal").GetProperty("amount").GetString());
    }

    [Fact]
    public async Task POForm1_ThirdLineIsOnPageTwo_AndReleaseQuantitiesAreNotOrderedQuantities()
    {
        using var json = await ExtractAsync("POForm1_Sanitized.pdf");
        var root = json.RootElement;

        var thirdRow = root.GetProperty("lineItemRows")[2];
        Assert.Equal([2], thirdRow.GetProperty("regions").EnumerateArray().Select(region => region.GetProperty("pageNumber").GetInt32()));
        Assert.Equal(2, Candidate(root, "lineItems[2].quantity").GetProperty("evidence")[0].GetProperty("pageNumber").GetInt32());

        // Line 1 prints 16.00 ordered and releases of 12.00 and 4.00: only the ordered quantity is a candidate.
        Assert.Equal(["16.00"], root.GetProperty("candidates").EnumerateArray()
            .Where(item => item.GetProperty("field").GetString() == "lineItems[0].quantity")
            .Select(item => item.GetProperty("value").GetProperty("decimal").GetString()));
    }

    [Fact]
    public async Task POForm1_DeliveryDate_ComesFromTheSingleDatedRelease_ReadInTheDocumentDateOrder()
    {
        using var json = await ExtractAsync("POForm1_Sanitized.pdf");
        var root = json.RootElement;

        // Line 1 has two releases (one undated, marked Closed) and one dated release; lines 2 and 3 one each.
        foreach (var (line, page) in new[] { (0, 1), (1, 1), (2, 2) })
        {
            var candidates = root.GetProperty("candidates").EnumerateArray()
                .Where(item => item.GetProperty("field").GetString() == $"lineItems[{line}].deliveryDate")
                .ToList();
            Assert.Equal(["2026-04-11", "2026-11-04"], candidates.Select(item => item.GetProperty("value").GetProperty("date").GetString()).Order());
            Assert.All(candidates, candidate =>
            {
                Assert.Equal("11/4/2026", candidate.GetProperty("rawText").GetString());
                Assert.Equal("lineItems.table.release", candidate.GetProperty("strategyId").GetString());
                Assert.Equal(page, candidate.GetProperty("evidence")[0].GetProperty("pageNumber").GetInt32());
            });

            // Track C: both readings stay as candidates; the day-first one is rejected with the proof as its reason.
            var resolution = Assert.Single(root.GetProperty("resolutions").EnumerateArray(), item => item.GetProperty("field").GetString() == $"lineItems[{line}].deliveryDate");
            Assert.Equal("Resolved", resolution.GetProperty("outcome").GetString());
            var rejected = Assert.Single(resolution.GetProperty("decisions").EnumerateArray(), decision => decision.GetProperty("status").GetString() == "Rejected");
            Assert.Contains("month first", rejected.GetProperty("reason").GetString(), StringComparison.Ordinal);
        }

        // Release quantities (12.00 + 4.00 for line 1) are never ordered quantities, discounts or taxes.
        Assert.DoesNotContain(root.GetProperty("candidates").EnumerateArray(), item =>
            item.GetProperty("field").GetString() is { } field && field.StartsWith("lineItems[", StringComparison.Ordinal) && (field.EndsWith(".discountAmount", StringComparison.Ordinal)
                || field.EndsWith(".taxAmount", StringComparison.Ordinal) || field.EndsWith(".taxRatePercent", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SyntheticDiscountTaxForm_OptionalFieldsInTheJson()
    {
        using var json = await ExtractAsync("SyntheticEpicor_DiscountTax.pdf");
        var root = json.RootElement;
        var lines = root.GetProperty("purchaseOrder").GetProperty("lineItems").EnumerateArray().ToList();

        Assert.Equal(["10", null, null], lines.Select(line => line.GetProperty("discountPercent").GetString()));
        Assert.Equal(["12.50", "5.00", null], lines.Select(line => line.GetProperty("discountAmount") is { ValueKind: JsonValueKind.Object } money ? money.GetProperty("amount").GetString() : null));
        Assert.Equal(["20", "20", "10"], lines.Select(line => line.GetProperty("taxRatePercent").GetString()));
        Assert.Equal(["22.50", "19.00", "30.00"], lines.Select(line => line.GetProperty("taxAmount").GetProperty("amount").GetString()));
        Assert.All(lines, line => Assert.Equal("EUR", line.GetProperty("lineAmount").GetProperty("currency").GetString()));
        Assert.Equal(["2026-11-20", null, "2026-12-15"], lines.Select(line => line.GetProperty("deliveryDate").GetString()));
        Assert.Equal(
            [("LineItems.MultipleReleaseDates", "lineItems[1].deliveryDate")],
            root.GetProperty("warnings").EnumerateArray().Select(warning => (warning.GetProperty("code").GetString()!, warning.GetProperty("field").GetString()!)));

        // Phase 6f: every line amount, discount, tax and the subtotal are checked (EUR printed on the lines): consistent.
        var validation = root.GetProperty("validation");
        Assert.Equal("Passed", validation.GetProperty("outcome").GetString());
        Assert.Empty(validation.GetProperty("issues").EnumerateArray());
    }

    /// <summary>
    /// Phase 6f closure: the Epicor lines print no currency, so they are checked as one document-local currency and are
    /// consistent. 380215/380216 print "zł" on the total, so their header subtotal carries PLN: it is not compared with the
    /// unlabelled lines (mixed). POForm1 prints "$" (ambiguous, no header currency): everything is unlabelled and checked.
    /// </summary>
    [Theory]
    [InlineData("PurchaseOrder_380215_Sanitized.pdf", true, "Completed")]
    [InlineData("PurchaseOrder_380216_Sanitized.pdf", true, "Completed")]
    [InlineData("POForm1_Sanitized.pdf", false, "Completed")] // release dates resolved by the document date order (Track C)
    public async Task EpicorFixtures_UnlabelledLines_AreCheckedAsOneDocumentCurrency(string fixture, bool subtotalMixed, string status)
    {
        using var json = await ExtractAsync(fixture);
        var root = json.RootElement;
        var validation = root.GetProperty("validation");

        Assert.Equal("Passed", validation.GetProperty("outcome").GetString());
        Assert.Equal(status, root.GetProperty("status").GetString());
        var issues = validation.GetProperty("issues").EnumerateArray().ToList();
        Assert.Equal(subtotalMixed ? new[] { "header.subtotal" } : Array.Empty<string>(), issues.Select(issue => issue.GetProperty("field").GetString()));
        Assert.All(issues, issue =>
        {
            Assert.Equal("Consistency.NotChecked", issue.GetProperty("code").GetString());
            Assert.Equal("Information", issue.GetProperty("severity").GetString());
            Assert.Contains("PLN and unlabelled amounts are mixed", issue.GetProperty("message").GetString(), StringComparison.Ordinal);
        });
        Assert.All(root.GetProperty("purchaseOrder").GetProperty("lineItems").EnumerateArray(),
            line => Assert.Equal(JsonValueKind.Null, line.GetProperty("lineAmount").GetProperty("currency").ValueKind)); // no currency assigned
    }

    [Fact]
    public async Task SyntheticMultiPageForm_RowsDescriptionsAndReleasesAcrossPages()
    {
        using var json = await ExtractAsync("SyntheticEpicor_MultiPage.pdf");
        var root = json.RootElement;

        Assert.Equal("Completed", root.GetProperty("status").GetString());
        Assert.Equal(
            ["1", "1,2,3", "3"],
            root.GetProperty("lineItemRows").EnumerateArray().Select(row => string.Join(',', row.GetProperty("regions").EnumerateArray().Select(region => region.GetProperty("pageNumber").GetInt32()))));
        Assert.Equal("Cover plate, aluminium, anodised, black", root.GetProperty("purchaseOrder").GetProperty("lineItems")[1].GetProperty("description").GetString());
        Assert.Equal([1, 2], Candidate(root, "lineItems[1].description").GetProperty("evidence").EnumerateArray().Select(evidence => evidence.GetProperty("pageNumber").GetInt32()));
        Assert.Equal([2, 3], Candidate(root, "lineItems[1].deliveryDate").GetProperty("evidence").EnumerateArray().Select(evidence => evidence.GetProperty("pageNumber").GetInt32()));
        Assert.Equal(["2026-12-01", "2026-12-10", "2026-12-20"], root.GetProperty("purchaseOrder").GetProperty("lineItems").EnumerateArray().Select(line => line.GetProperty("deliveryDate").GetString()));
    }

    private static JsonElement Candidate(JsonElement root, string field) =>
        Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == field);

    private async Task<JsonDocument> ExtractAsync(string fixture)
    {
        using var client = _factory.CreateClient();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture), CancellationToken);
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "document.pdf" } };

        using var response = await client.PostAsync(Endpoint, form, CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));
    }
}
