using System.Text.Json;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>JSON contract of the purchase-order extraction result.</summary>
public sealed class PurchaseOrderSerializationTests
{
    [Fact]
    public void RoundTrip_PreservesTheCompleteResult()
    {
        var original = SyntheticPurchaseOrders.RequiresReviewResult();

        var json = PurchaseOrderExtractionJson.Serialize(original);
        var restored = PurchaseOrderExtractionJson.Deserialize(json);

        Assert.Equal(json, PurchaseOrderExtractionJson.Serialize(restored));
        Assert.Equal(original.Status, restored.Status);
        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.PurchaseOrder!.Header, restored.PurchaseOrder!.Header);
        Assert.Equal(original.Candidates.Select(candidate => (candidate.Id, candidate.Field, candidate.Value)), restored.Candidates.Select(candidate => (candidate.Id, candidate.Field, candidate.Value)));
        Assert.Equal(original.Candidates.SelectMany(candidate => candidate.Evidence), restored.Candidates.SelectMany(candidate => candidate.Evidence));
        Assert.Equal(original.Resolutions.Select(resolution => resolution.SelectedCandidateId), restored.Resolutions.Select(resolution => resolution.SelectedCandidateId));
    }

    [Fact]
    public void Json_UsesStableNamesEnumsDatesAndExactDecimals()
    {
        using var json = JsonDocument.Parse(PurchaseOrderExtractionJson.Serialize(SyntheticPurchaseOrders.RequiresReviewResult()));
        var root = json.RootElement;
        var header = root.GetProperty("purchaseOrder").GetProperty("header");

        Assert.Equal("RequiresReview", root.GetProperty("status").GetString());
        Assert.Equal("2026-11-24T09:00:00+00:00", root.GetProperty("startedAt").GetString());
        Assert.Equal("2026-03-15", header.GetProperty("orderDate").GetString());
        Assert.Equal("1375.00", header.GetProperty("grandTotal").GetProperty("amount").GetString()); // scale kept, exact
        Assert.Equal("EUR", header.GetProperty("grandTotal").GetProperty("currency").GetString());
        Assert.Equal("Unknown", header.GetProperty("documentType").GetString());
        Assert.Equal("2.500", root.GetProperty("purchaseOrder").GetProperty("lineItems")[0].GetProperty("quantity").GetString());
    }

    [Fact]
    public void Json_WritesNullsExplicitly()
    {
        using var json = JsonDocument.Parse(PurchaseOrderExtractionJson.Serialize(SyntheticPurchaseOrders.RequiresReviewResult()));
        var header = json.RootElement.GetProperty("purchaseOrder").GetProperty("header");

        Assert.Equal(JsonValueKind.Null, header.GetProperty("revisionNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, header.GetProperty("supplier").ValueKind);
        Assert.Equal(JsonValueKind.Null, header.GetProperty("currency").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("failure").ValueKind);
    }

    [Fact]
    public void Json_DescribesCandidatesEvidenceAndBothConfidences()
    {
        using var json = JsonDocument.Parse(PurchaseOrderExtractionJson.Serialize(SyntheticPurchaseOrders.RequiresReviewResult()));
        var candidates = json.RootElement.GetProperty("candidates").EnumerateArray().ToList();
        var poCandidates = candidates.Where(candidate => candidate.GetProperty("field").GetString() == "header.purchaseOrderNumber").ToList();

        Assert.Equal(2, poCandidates.Count);
        var digital = poCandidates[0];
        var scanned = poCandidates[1];
        Assert.Equal(0.9, digital.GetProperty("extractionConfidence").GetDouble());
        Assert.Equal(JsonValueKind.Null, scanned.GetProperty("extractionConfidence").ValueKind);

        var evidence = scanned.GetProperty("evidence")[0];
        Assert.Equal(2, evidence.GetProperty("pageNumber").GetInt32());
        Assert.Equal("PO-2026-00417", evidence.GetProperty("sourceText").GetString());
        Assert.Equal(["OCR"], evidence.GetProperty("extractionMethods").EnumerateArray().Select(method => method.GetString()));
        Assert.Equal(0.93, evidence.GetProperty("ocrConfidence").GetDouble());
        Assert.Equal(0, evidence.GetProperty("words")[0].GetProperty("wordIndex").GetInt32());
        Assert.True(evidence.GetProperty("boundingBox").GetProperty("width").GetDouble() > 0);

        var value = digital.GetProperty("value");
        Assert.Equal("Text", value.GetProperty("kind").GetString());
        Assert.Equal("PO-2026-00417", value.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, value.GetProperty("money").ValueKind);

        var resolution = json.RootElement.GetProperty("resolutions")[0];
        Assert.Equal("Resolved", resolution.GetProperty("outcome").GetString());
        Assert.Equal(digital.GetProperty("id").GetString(), resolution.GetProperty("selectedCandidateId").GetString());
        Assert.Equal(["Selected", "Rejected"], resolution.GetProperty("decisions").EnumerateArray().Select(decision => decision.GetProperty("status").GetString()));
    }

    [Theory]
    [InlineData(PurchaseOrderExtractionStatus.NotStarted)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress)]
    [InlineData(PurchaseOrderExtractionStatus.Failed)]
    public void UnfinishedAndFailedResults_RoundTrip(PurchaseOrderExtractionStatus status)
    {
        var result = PurchaseOrderExtractionResult.NotStarted(PurchaseOrderExtractionId.New());
        result = status switch
        {
            PurchaseOrderExtractionStatus.InProgress => result.Start(SyntheticPurchaseOrders.Started),
            PurchaseOrderExtractionStatus.Failed => result.Start(SyntheticPurchaseOrders.Started).Fail(new ExtractionFailure("Extraction.Failed", "Synthetic failure."), SyntheticPurchaseOrders.Finished),
            _ => result,
        };

        var restored = PurchaseOrderExtractionJson.Deserialize(PurchaseOrderExtractionJson.Serialize(result));

        Assert.Equal(status, restored.Status);
        Assert.Equal(result.Failure, restored.Failure);
        Assert.Null(restored.PurchaseOrder);
    }

    [Fact]
    public void Deserialisation_RevalidatesDomainInvariants()
    {
        var json = PurchaseOrderExtractionJson.Serialize(SyntheticPurchaseOrders.RequiresReviewResult());

        // Unknown field path, non-invariant decimal, invalid currency, inconsistent selected value.
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionJson.Deserialize(json.Replace("\"header.orderDate\"", "\"header.customerSpecific\"", StringComparison.Ordinal)));
        Assert.Throws<JsonException>(() => PurchaseOrderExtractionJson.Deserialize(json.Replace("\"1375.00\"", "\"1,375.00\"", StringComparison.Ordinal)));
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionJson.Deserialize(json.Replace("\"EUR\"", "\"EURO\"", StringComparison.Ordinal)));
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionJson.Deserialize(json.Replace("\"purchaseOrderNumber\":\"PO-2026-00417\"", "\"purchaseOrderNumber\":\"PO-X\"", StringComparison.Ordinal)));
    }
}
