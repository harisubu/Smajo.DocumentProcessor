using System.Text.Json;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>Phase 1D rules that do not need a database: customer matching, PO-number keys, initial status, host parity.</summary>
public sealed class DocumentProcessingRulesTests
{
    private static readonly Guid CustomerA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid CustomerB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    [Fact]
    public void CustomerMatcher_MatchesBuyerByConfiguredField()
    {
        var order = OrderWithBuyer("Example Works GmbH", externalId: "V-100");

        var (status, customerId) = CustomerMatcher.Match(order, [Mapping(CustomerA, "buyer.name", CustomerMatchType.NormalizedText, "example  works, gmbh", 0)]);

        Assert.Equal(CustomerMatchStatus.Matched, status);
        Assert.Equal(CustomerA, customerId);
    }

    [Fact]
    public void CustomerMatcher_FirstMatchingPriorityDecides_AndTwoCustomersOnOneLevelAreAConflict()
    {
        var order = OrderWithBuyer("Example Works GmbH", externalId: "V-100");

        var strongFirst = CustomerMatcher.Match(order, [
            Mapping(CustomerA, "buyer.externalId", CustomerMatchType.Exact, "V-100", 0),
            Mapping(CustomerB, "buyer.name", CustomerMatchType.NormalizedText, "Example Works GmbH", 10)]);
        var conflict = CustomerMatcher.Match(order, [
            Mapping(CustomerA, "buyer.externalId", CustomerMatchType.Exact, "V-100", 0),
            Mapping(CustomerB, "buyer.name", CustomerMatchType.NormalizedText, "Example Works GmbH", 0)]);

        Assert.Equal((CustomerMatchStatus.Matched, CustomerA), (strongFirst.Status, strongFirst.CustomerId));
        Assert.Equal((CustomerMatchStatus.Conflict, (Guid?)null), (conflict.Status, conflict.CustomerId));
    }

    [Fact]
    public void CustomerMatcher_WithoutMatchOrValue_IsUnidentified_AndNeverGuesses()
    {
        var order = OrderWithBuyer(name: null, externalId: null);

        Assert.Equal(CustomerMatchStatus.Unidentified, CustomerMatcher.Match(order, [Mapping(CustomerA, "buyer.name", CustomerMatchType.NormalizedText, "Example", 0)]).Status);
        Assert.Equal(CustomerMatchStatus.Unidentified, CustomerMatcher.Match(order, []).Status);
        Assert.Equal(CustomerMatchStatus.Unidentified, CustomerMatcher.Match(null, [Mapping(CustomerA, "buyer.name", CustomerMatchType.NormalizedText, "Example", 0)]).Status);
        Assert.Equal(CustomerMatchStatus.Unidentified, CustomerMatcher.Match(order, [Mapping(CustomerA, "not.a.field", CustomerMatchType.Exact, "x", 0)]).Status);
    }

    [Theory]
    [InlineData("PL 123-456-78-90", "1234567890")]
    [InlineData("1234567890", "PL1234567890")]
    public void CustomerMatcher_TaxIdIgnoresSeparatorsAndCountryPrefix(string printed, string configured)
    {
        var order = new PurchaseOrder(new PurchaseOrderHeader { Buyer = new Party { TaxRegistrationId = printed } }, []);

        var (status, _) = CustomerMatcher.Match(order, [Mapping(CustomerA, "buyer.taxRegistrationId", CustomerMatchType.TaxId, configured, 0)]);

        Assert.Equal(CustomerMatchStatus.Matched, status);
    }

    [Theory]
    [InlineData(" po 1001 ", "PO1001")]
    [InlineData("PO-1001", "PO-1001")]
    [InlineData("0042", "0042")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void CustomerPoNumber_NormalizesConservatively(string? printed, string? expected) =>
        Assert.Equal(expected, CustomerPoNumber.Normalize(printed));

    [Theory]
    [InlineData(PurchaseOrderExtractionStatus.Completed, DocumentReviewStatus.PendingReview)]
    [InlineData(PurchaseOrderExtractionStatus.PartiallyCompleted, DocumentReviewStatus.NeedsCorrection)]
    [InlineData(PurchaseOrderExtractionStatus.RequiresReview, DocumentReviewStatus.NeedsCorrection)]
    [InlineData(PurchaseOrderExtractionStatus.Failed, DocumentReviewStatus.NeedsCorrection)]
    public void InitialReviewStatus_OnlyCompleteExtractionsGoStraightToReview(PurchaseOrderExtractionStatus extraction, DocumentReviewStatus expected) =>
        Assert.Equal(expected, DocumentProcessingService.InitialReviewStatus(extraction));

    [Fact]
    public void ApiAndWorker_UseTheSameExtractionSettings()
    {
        // The Worker now produces the persisted extraction; it must extract exactly like the API's endpoints.
        static string Section(string project) =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", project, "appsettings.json")))
                .RootElement.GetProperty("PurchaseOrderExtraction").GetRawText().ReplaceLineEndings().Replace(" ", string.Empty, StringComparison.Ordinal);

        Assert.Equal(Section("Smajo.Epicor.POProcessor.API"), Section("Smajo.Epicor.POProcessor.Worker"));
    }

    [Fact]
    public void StorageKeys_AreDerivedFromIdsOnly()
    {
        var documentId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        var extractionId = Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210");

        var original = DocumentStorageConventions.OriginalPdfKey(documentId, new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal("documents/2026/03/0123456789abcdef0123456789abcdef/original.pdf", original);
        Assert.Equal(
            "documents/2026/03/0123456789abcdef0123456789abcdef/text-fedcba9876543210fedcba9876543210.json.gz",
            DocumentStorageConventions.TextExtractionKey(original, extractionId));
    }

    private static PurchaseOrder OrderWithBuyer(string? name, string? externalId) =>
        new(new PurchaseOrderHeader { Buyer = name is null && externalId is null ? null : new Party { Name = name, ExternalId = externalId } }, []);

    private static CustomerMapping Mapping(Guid customer, string field, CustomerMatchType type, string value, int priority) =>
        new(customer, field, type, CustomerMatcher.Normalize(value, type)!, priority);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Smajo.Epicor.POProcessor.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
