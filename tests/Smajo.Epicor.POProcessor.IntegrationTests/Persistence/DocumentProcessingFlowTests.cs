using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Persistence;

/// <summary>
/// REQUIRES A POSTGRESQL INSTANCE (Phase 1D upload → queue → processing → persistence, end to end). Skipped unless
/// <see cref="PostgreSqlMigrationTests.ConnectionStringVariable"/> is set. Uses synthetic fixtures only; the processing
/// step runs the Worker's <see cref="DocumentProcessingService"/> inside the test host.
/// </summary>
[Trait("Category", "PostgreSQL")]
[Collection(PostgreSqlCollection.Name)]
public sealed class DocumentProcessingFlowTests : IAsyncLifetime
{
    private const string BootstrapUser = "bootstrap-admin";
    private const string BootstrapPassword = "Bootstrap-Password-For-Tests-1";
    private const string Fixture = "SyntheticEpicor_MultiPage.pdf";

    private readonly string? _connectionString = Environment.GetEnvironmentVariable(PostgreSqlMigrationTests.ConnectionStringVariable);
    private ApiFactory? _factory;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private ApiFactory Factory => _factory ?? throw new InvalidOperationException("Not initialised.");

    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            return;
        }

        await using (var context = CreateContext())
        {
            await context.Database.MigrateAsync(CancellationToken);
        }

        _factory = new ApiFactory();
        _factory.Settings["ConnectionStrings:POProcessorDatabase"] = _connectionString;
        _factory.Settings["Authentication:BootstrapAdministrator:UserName"] = BootstrapUser;
        _factory.Settings["Authentication:BootstrapAdministrator:Email"] = "bootstrap-admin@example.invalid";
        _factory.Settings["Authentication:BootstrapAdministrator:Password"] = BootstrapPassword;
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task Upload_Process_PersistsOriginalsCurrentValuesHistoryAndAudit()
    {
        SkipWithoutDatabase();
        using var client = await SignedInClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);

        // Upload: 202, queued, nothing processed yet.
        using var upload = await client.PostAsync("/api/documents", PdfContent(bytes), CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);
        var accepted = await upload.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        var documentId = accepted.GetProperty("documentId").GetGuid();
        Assert.Equal("Queued", accepted.GetProperty("processingStatus").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), accepted.GetProperty("sha256").GetString());
        Assert.Equal($"/api/documents/{documentId}/processing", upload.Headers.Location!.AbsolutePath);

        await ProcessUntilDoneAsync(documentId);

        // Polling endpoint.
        var state = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/processing", CancellationToken);
        Assert.Equal("Processed", state.GetProperty("processingStatus").GetString());
        var reviewStatus = state.GetProperty("reviewStatus").GetString();
        Assert.Contains(reviewStatus, new[] { "PendingReview", "NeedsCorrection" });

        await using var context = CreateContext();
        var document = await context.Documents.AsNoTracking().SingleAsync(row => row.Id == documentId, CancellationToken);
        var extraction = await context.ExtractionResults.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, CancellationToken);
        var files = await context.DocumentFiles.AsNoTracking().Where(row => row.DocumentId == documentId).ToListAsync(CancellationToken);
        var header = await context.PurchaseOrderHeaders.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, CancellationToken);
        var lines = await context.PurchaseOrderLines.AsNoTracking().Where(row => row.DocumentId == documentId).OrderBy(row => row.LineIndex).ToListAsync(CancellationToken);

        // The aggregate points at its first, immutable extraction; its evidence carries the real document id.
        Assert.Equal(extraction.Id, document.CurrentExtractionId);
        Assert.Equal(1, extraction.Sequence);
        using var json = JsonDocument.Parse(extraction.Result);
        Assert.Equal(documentId, json.RootElement.GetProperty("documentId").GetGuid());
        var candidates = json.RootElement.GetProperty("candidates").EnumerateArray().ToList();
        Assert.NotEmpty(candidates);
        Assert.All(candidates.SelectMany(candidate => candidate.GetProperty("evidence").EnumerateArray()),
            evidence => Assert.Equal(documentId, evidence.GetProperty("documentId").GetGuid()));

        // Current values equal the extraction's purchase order (decimal scale preserved through numeric).
        var purchaseOrder = json.RootElement.GetProperty("purchaseOrder");
        Assert.Equal(purchaseOrder.GetProperty("header").GetProperty("purchaseOrderNumber").GetString(), header.PurchaseOrderNumber);
        Assert.Equal(CustomerPoNumber.Normalize(header.PurchaseOrderNumber), header.NormalizedPurchaseOrderNumber);
        var lineItems = purchaseOrder.GetProperty("lineItems").EnumerateArray().ToList();
        Assert.Equal(lineItems.Count, lines.Count);
        Assert.NotEmpty(lines);
        for (var index = 0; index < lines.Count; index++)
        {
            Assert.Equal(index, lines[index].LineIndex);
            Assert.Equal(StringOrNull(lineItems[index], "quantity"), lines[index].Quantity?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(lineItems[index].GetProperty("unitPrice").ValueKind == JsonValueKind.Null ? null : lineItems[index].GetProperty("unitPrice").GetProperty("amount").GetString(),
                lines[index].UnitPriceAmount?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // Originals: the stored PDF is byte-identical and read-only; the text extraction resolves the evidence words.
        var original = files.Single(file => file.Kind == DocumentFileKind.OriginalPdf);
        var text = files.Single(file => file.Kind == DocumentFileKind.TextExtraction);
        Assert.Equal(text.Id, extraction.TextExtractionFileId);
        var originalPath = Path.Combine(Factory.DocumentStoragePath, original.StorageKey);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(originalPath, CancellationToken));
        Assert.True(File.GetAttributes(originalPath).HasFlag(FileAttributes.ReadOnly));
        await using (var stream = File.OpenRead(Path.Combine(Factory.DocumentStoragePath, text.StorageKey)))
        {
            Assert.Equal(text.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, CancellationToken)));
            stream.Position = 0;
            var textExtraction = await DocumentStorageConventions.ReadTextExtractionAsync(stream, CancellationToken);
            Assert.NotNull(textExtraction);
            Assert.Equal(text.PageCount, textExtraction.PageCount);
            var evidence = candidates.First().GetProperty("evidence")[0];
            var word = evidence.GetProperty("words")[0];
            var page = textExtraction.Pages[word.GetProperty("pageNumber").GetInt32() - 1];
            Assert.Contains(page.Words[word.GetProperty("wordIndex").GetInt32()].Text, evidence.GetProperty("sourceText").GetString(), StringComparison.Ordinal);
        }

        // History and audit.
        var transitions = await context.StatusTransitions.AsNoTracking().Where(row => row.DocumentId == documentId).ToListAsync(CancellationToken);
        Assert.Contains(transitions, row => row.StatusKind == WorkflowStatusKind.Processing && row.ToStatus == "Processed" && row.ActorType == ActorType.System);
        Assert.Contains(transitions, row => row.StatusKind == WorkflowStatusKind.Review && row.ToStatus == reviewStatus && row.FromStatus == null);
        var audit = await context.AuditEvents.AsNoTracking().Where(row => row.DocumentId == documentId).Select(row => row.EventType).ToListAsync(CancellationToken);
        Assert.Contains("Document.Uploaded", audit);
        Assert.Contains("Document.Processed", audit);
        Assert.Equal(ProcessingJobStatus.Succeeded, (await context.ProcessingJobs.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, CancellationToken)).Status);
    }

    [Fact]
    public async Task DuplicateUpload_IsAcceptedAndLinked_AndCustomerMappingIdentifiesTheCustomer()
    {
        SkipWithoutDatabase();
        using var client = await SignedInClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);
        using var first = await client.PostAsync("/api/documents", PdfContent(bytes), CancellationToken);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("documentId").GetGuid();
        await ProcessUntilDoneAsync(firstId);

        // Configure a mapping on a field the first extraction resolved (synthetic data), then upload the same PDF again.
        await using var context = CreateContext();
        var header = await context.PurchaseOrderHeaders.AsNoTracking().SingleAsync(row => row.DocumentId == firstId, CancellationToken);
        var (sourceField, value) = header.BuyerName is { } buyer ? ("buyer.name", buyer) : ("header.purchaseOrderNumber", header.PurchaseOrderNumber!);
        var customer = new CustomerEntity { Id = Guid.CreateVersion7(), Code = $"C-{Guid.NewGuid():N}"[..20], Name = "Synthetic Customer", CreatedAt = DateTimeOffset.UtcNow };
        context.Customers.Add(customer);
        context.CustomerIdentificationMappings.Add(new CustomerIdentificationMappingEntity
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customer.Id,
            SourceField = sourceField,
            MatchType = CustomerMatchType.NormalizedText,
            MatchValue = value,
            NormalizedMatchValue = CustomerMatcher.Normalize(value, CustomerMatchType.NormalizedText)!,
            Priority = 0,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync(CancellationToken);

        using var second = await client.PostAsync("/api/documents", PdfContent(bytes), CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var secondJson = await second.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        var secondId = secondJson.GetProperty("documentId").GetGuid();
        Assert.Contains(firstId, secondJson.GetProperty("duplicateOfDocumentIds").EnumerateArray().Select(id => id.GetGuid()));
        await ProcessUntilDoneAsync(secondId);

        var processed = await context.Documents.AsNoTracking().SingleAsync(row => row.Id == secondId, CancellationToken);
        Assert.Equal(CustomerMatchStatus.Matched, processed.CustomerMatchStatus);
        Assert.Equal(customer.Id, processed.CustomerId);
        Assert.Contains("Document.DuplicateDetected",
            await context.AuditEvents.AsNoTracking().Where(row => row.DocumentId == secondId).Select(row => row.EventType).ToListAsync(CancellationToken));

        // Leave the shared database neutral for later runs.
        await context.CustomerIdentificationMappings.Where(row => row.CustomerId == customer.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsEnabled, false), CancellationToken);
    }

    [Fact]
    public async Task InvalidFiles_AreRejectedAtUpload_OrFailProcessingPermanently()
    {
        SkipWithoutDatabase();
        using var client = await SignedInClientAsync();

        // Not a PDF: rejected before anything is stored.
        var filesBefore = StoredFileCount();
        using var notPdf = await client.PostAsync("/api/documents", PdfContent("plain text, not a PDF"u8.ToArray()), CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, notPdf.StatusCode);
        Assert.Equal(filesBefore, StoredFileCount());

        // A PDF signature with corrupt content: accepted, then processing fails permanently (no retry).
        using var corrupt = await client.PostAsync("/api/documents", PdfContent(TestPdfFactory.Corrupted()), CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, corrupt.StatusCode);
        var documentId = (await corrupt.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("documentId").GetGuid();
        await ProcessUntilDoneAsync(documentId);

        var state = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/processing", CancellationToken);
        Assert.Equal("ProcessingFailed", state.GetProperty("processingStatus").GetString());
        Assert.Equal("InvalidPdf", state.GetProperty("processingErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("reviewStatus").ValueKind);

        await using var context = CreateContext();
        var job = await context.ProcessingJobs.AsNoTracking().SingleAsync(row => row.DocumentId == documentId, CancellationToken);
        Assert.Equal(ProcessingJobStatus.Failed, job.Status);
        Assert.Equal(1, job.AttemptCount);
        Assert.Contains("Document.ProcessingFailed",
            await context.AuditEvents.AsNoTracking().Where(row => row.DocumentId == documentId).Select(row => row.EventType).ToListAsync(CancellationToken));
    }

    [Fact]
    public async Task Viewer_CannotUpload()
    {
        SkipWithoutDatabase();
        using var viewer = Factory.CreateClientWithRoles(Smajo.Epicor.POProcessor.Domain.Identity.Roles.Viewer);

        using var response = await viewer.PostAsync("/api/documents", PdfContent(TestPdfFactory.SamplePurchaseOrder()), CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ProcessedDocument_IsRetrievableForReview()
    {
        SkipWithoutDatabase();
        using var client = await SignedInClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);
        using var upload = await client.PostAsync("/api/documents", PdfContent(bytes), CancellationToken);
        var documentId = (await upload.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("documentId").GetGuid();
        await ProcessUntilDoneAsync(documentId);

        // List: filter, search by file name, paging.
        var list = await client.GetFromJsonAsync<JsonElement>(
            "/api/documents?processingStatus=Processed&search=synthetic-upload&sort=UploadedAt&direction=Descending&pageSize=100", CancellationToken);
        Assert.Contains(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("documentId").GetGuid() == documentId);
        Assert.True(list.GetProperty("totalCount").GetInt32() >= 1);
        using (var badPage = await client.GetAsync("/api/documents?pageSize=1000", CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badPage.StatusCode);
        }

        // Detail: ETag, allowed actions of an Administrator, conditional GET.
        using var detailResponse = await client.GetAsync($"/api/documents/{documentId}", CancellationToken);
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        var etag = detailResponse.Headers.ETag!.Tag;
        var detail = await detailResponse.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal(etag, detail.GetProperty("eTag").GetString());
        var actions = detail.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()).ToList();
        Assert.Contains("correct", actions);
        Assert.Contains("reject", actions);
        Assert.Equal(bytes.Length, detail.GetProperty("originalFile").GetProperty("sizeBytes").GetInt64());
        var extractionId = detail.GetProperty("currentExtraction").GetProperty("extractionId").GetGuid();
        using (var conditional = new HttpRequestMessage(HttpMethod.Get, $"/api/documents/{documentId}"))
        {
            conditional.Headers.IfNoneMatch.Add(new(etag));
            using var notModified = await client.SendAsync(conditional, CancellationToken);
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        }

        // Original PDF, byte-identical.
        using (var file = await client.GetAsync($"/api/documents/{documentId}/file", CancellationToken))
        {
            Assert.Equal("application/pdf", file.Content.Headers.ContentType!.MediaType);
            Assert.Equal(bytes, await file.Content.ReadAsByteArrayAsync(CancellationToken));
        }

        // Pages and page-filtered text.
        var pages = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/pages", CancellationToken);
        var pageCount = pages.GetProperty("pageCount").GetInt32();
        Assert.True(pageCount >= 1);
        Assert.Equal(pageCount, pages.GetProperty("pages").GetArrayLength());
        var text = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/text?page=1", CancellationToken);
        Assert.Equal(1, text.GetProperty("text").GetProperty("pages").GetArrayLength());
        using (var badText = await client.GetAsync($"/api/documents/{documentId}/text?page={pageCount + 1}", CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badText.StatusCode);
        }

        // Original extraction and current purchase order with per-field information.
        var extraction = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/extraction", CancellationToken);
        Assert.Equal(extractionId, extraction.GetProperty("extractionId").GetGuid());
        Assert.Equal(extractionId, extraction.GetProperty("result").GetProperty("id").GetGuid());

        var purchaseOrder = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/purchase-order", CancellationToken);
        var poNumber = StringOrNull(purchaseOrder.GetProperty("purchaseOrder").GetProperty("header"), "purchaseOrderNumber");
        var poField = purchaseOrder.GetProperty("fields").EnumerateArray().Single(field => field.GetProperty("field").GetString() == "header.purchaseOrderNumber");
        Assert.Equal(poNumber is null ? "None" : "Extraction", poField.GetProperty("source").GetString());
        if (poNumber is not null)
        {
            Assert.Equal(poNumber, poField.GetProperty("value").GetProperty("text").GetString());
            Assert.Equal(poNumber, poField.GetProperty("originalValue").GetProperty("text").GetString());
        }

        var lineCount = purchaseOrder.GetProperty("purchaseOrder").GetProperty("lineItems").GetArrayLength();
        Assert.Equal(lineCount > 0, purchaseOrder.GetProperty("fields").EnumerateArray().Any(field => field.GetProperty("lineIndex").ValueKind == JsonValueKind.Number));

        // Candidates of a field; unknown field paths are rejected.
        var candidates = await client.GetFromJsonAsync<JsonElement>(
            $"/api/documents/{documentId}/fields/{Uri.EscapeDataString("header.purchaseOrderNumber")}/candidates", CancellationToken);
        Assert.Equal(poField.GetProperty("candidateCount").GetInt32(), candidates.GetProperty("candidates").GetArrayLength());
        using (var unknownField = await client.GetAsync($"/api/documents/{documentId}/fields/header.unknown/candidates", CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
        }

        // A Viewer can read everything but is offered no review action; unknown documents are 404.
        using var viewer = Factory.CreateClientWithRoles(Smajo.Epicor.POProcessor.Domain.Identity.Roles.Viewer);
        var viewerDetail = await viewer.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}", CancellationToken);
        Assert.Equal(0, viewerDetail.GetProperty("allowedActions").GetArrayLength());
        using var missing = await viewer.GetAsync($"/api/documents/{Guid.NewGuid()}/purchase-order", CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ReviewWorkflow_CorrectAssignApprove_EnforcesConcurrencyFourEyesAndDuplicateKey()
    {
        SkipWithoutDatabase();
        using var corrector = await SignedInClientAsync();
        using var approver = await ApproverClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);
        var poNumber = $"SYN-{Guid.NewGuid():N}"[..16].ToUpperInvariant(); // invented, unique per run
        var customerId = await AddSyntheticCustomerAsync();

        var first = await UploadAndProcessAsync(corrector, bytes);
        var etag = await ETagAsync(corrector, first);

        // Commands need If-Match (428) and a comment (400).
        var correction = new { comment = "Synthetic correction", corrections = new[] { new { field = "header.purchaseOrderNumber", value = TextValue(poNumber) } } };
        using (var noETag = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{first}/corrections", null, correction))
        {
            Assert.Equal(HttpStatusCode.PreconditionRequired, noETag.StatusCode);
        }

        using (var noComment = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{first}/corrections", etag, new { corrections = correction.corrections }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);
        }

        // D12: line items are read-only.
        var lineCorrection = new { comment = "Synthetic correction", corrections = new[] { new { field = "lineItems[0].description", value = TextValue("Synthetic") } } };
        using (var lineRefused = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{first}/corrections", etag, lineCorrection))
        {
            Assert.Equal(HttpStatusCode.BadRequest, lineRefused.StatusCode);
            Assert.Equal("LineItemsReadOnly", (await lineRefused.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("errorCode").GetString());
        }

        // Correct the PO number, assign the customer; a stale ETag is refused (412).
        using var corrected = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{first}/corrections", etag, correction);
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        var afterCorrection = await corrected.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal("PendingReview", afterCorrection.GetProperty("reviewStatus").GetString());
        Assert.True(afterCorrection.GetProperty("isCorrected").GetBoolean());
        Assert.NotEqual(etag, corrected.Headers.ETag!.Tag);
        using (var stale = await SendAsync(corrector, HttpMethod.Put, $"/api/documents/{first}/party", etag, new { customerId, comment = "Synthetic assignment" }))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using var assigned = await SendAsync(corrector, HttpMethod.Put, $"/api/documents/{first}/party", corrected.Headers.ETag!.Tag, new { customerId, comment = "Synthetic assignment" });
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var afterAssignment = await assigned.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal("ManuallyAssigned", afterAssignment.GetProperty("customerMatchStatus").GetString());
        Assert.Contains(afterAssignment.GetProperty("actionBlockers").EnumerateArray(), blocker => blocker.GetProperty("code").GetString() == "FourEyesApproval");

        // Four-eyes: the corrector cannot approve (403); another approver can.
        using (var ownApproval = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{first}/approve", assigned.Headers.ETag!.Tag, new { }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, ownApproval.StatusCode);
        }

        using var approved = await SendAsync(approver, HttpMethod.Post, $"/api/documents/{first}/approve", assigned.Headers.ETag!.Tag, new { comment = "Synthetic approval" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", (await approved.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("reviewStatus").GetString());
        using (var rejectApproved = await SendAsync(approver, HttpMethod.Post, $"/api/documents/{first}/reject", approved.Headers.ETag!.Tag, new { comment = "Too late" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, rejectApproved.StatusCode);
        }

        // The same customer PO cannot be approved twice.
        var second = await UploadAndProcessAsync(corrector, bytes);
        using var secondCorrected = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{second}/corrections", await ETagAsync(corrector, second), correction);
        using var secondAssigned = await SendAsync(corrector, HttpMethod.Put, $"/api/documents/{second}/party", secondCorrected.Headers.ETag!.Tag, new { customerId, comment = "Synthetic assignment" });
        using (var duplicate = await SendAsync(approver, HttpMethod.Post, $"/api/documents/{second}/approve", secondAssigned.Headers.ETag!.Tag, new { }))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            var problem = await duplicate.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
            Assert.Equal("DuplicatePurchaseOrder", problem.GetProperty("errorCode").GetString());
            Assert.Equal(first, problem.GetProperty("relatedDocumentId").GetGuid());
        }

        // Rejection by the corrector stays allowed.
        using var rejected = await SendAsync(corrector, HttpMethod.Post, $"/api/documents/{second}/reject", secondAssigned.Headers.ETag!.Tag, new { comment = "Synthetic duplicate" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        // History, audit and the per-field view reflect the workflow.
        var corrections = await corrector.GetFromJsonAsync<JsonElement>($"/api/documents/{first}/corrections", CancellationToken);
        var entry = Assert.Single(corrections.EnumerateArray());
        Assert.Equal("header.purchaseOrderNumber", entry.GetProperty("field").GetString());
        Assert.Equal(poNumber, entry.GetProperty("correctedValue").GetProperty("text").GetString());
        var history = await corrector.GetFromJsonAsync<JsonElement>($"/api/documents/{first}/history", CancellationToken);
        Assert.Equal(["ProcessingCompleted", "ProcessingCompleted", "Correct", "Approve"], history.EnumerateArray().Select(item => item.GetProperty("action").GetString()));
        var audit = await corrector.GetFromJsonAsync<JsonElement>($"/api/audit-events?documentId={first}&pageSize=200", CancellationToken);
        var events = audit.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("eventType").GetString()).ToList();
        Assert.Contains("Document.Corrected", events);
        Assert.Contains("Document.CustomerAssigned", events);
        Assert.Contains("Document.Approved", events);
        var purchaseOrder = await corrector.GetFromJsonAsync<JsonElement>($"/api/documents/{first}/purchase-order", CancellationToken);
        var poField = purchaseOrder.GetProperty("fields").EnumerateArray().Single(field => field.GetProperty("field").GetString() == "header.purchaseOrderNumber");
        Assert.Equal("Correction", poField.GetProperty("source").GetString());
        Assert.Equal(poNumber, poField.GetProperty("value").GetProperty("text").GetString());
        Assert.True(poField.GetProperty("isEditable").GetBoolean());
        Assert.All(
            purchaseOrder.GetProperty("fields").EnumerateArray().Where(field => field.GetProperty("lineIndex").ValueKind == JsonValueKind.Number),
            field => Assert.False(field.GetProperty("isEditable").GetBoolean()));

        await using var context = CreateContext();
        var snapshot = await context.ApprovedSnapshots.AsNoTracking().SingleAsync(row => row.DocumentId == first, CancellationToken);
        Assert.Equal($"customer:{customerId:D}", snapshot.CustomerKey);
        Assert.Equal(poNumber, snapshot.NormalizedCustomerPoNumber);
        Assert.False(await context.ApprovedSnapshots.AnyAsync(row => row.DocumentId == second, CancellationToken));
    }

    [Fact]
    public async Task CustomerMaster_AndDashboard()
    {
        SkipWithoutDatabase();
        using var admin = await SignedInClientAsync();
        using var viewer = Factory.CreateClientWithRoles(Smajo.Epicor.POProcessor.Domain.Identity.Roles.Viewer);
        var code = $"SYN-{Guid.NewGuid():N}"[..20];

        // Customers: Administrators create and change, everybody reads; codes are unique.
        using var created = await admin.PostAsJsonAsync("/api/customers", new { code, name = "Synthetic Dashboard Customer" }, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = await created.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        var customerId = customer.GetProperty("id").GetGuid();
        using (var duplicate = await admin.PostAsJsonAsync("/api/customers", new { code, name = "Again" }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }

        using (var forbidden = await viewer.PostAsJsonAsync("/api/customers", new { code = code + "V", name = "Viewer" }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        var list = await viewer.GetFromJsonAsync<JsonElement>($"/api/customers?search={code}", CancellationToken);
        Assert.Equal(customerId, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // Mappings: header/party fields only; enable/disable.
        using (var lineMapping = await admin.PostAsJsonAsync($"/api/customers/{customerId}/mappings", new { sourceField = "lineItems[0].itemCode", matchType = "Exact", matchValue = "X", priority = 0 }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, lineMapping.StatusCode);
        }

        using var mapped = await admin.PostAsJsonAsync($"/api/customers/{customerId}/mappings", new { sourceField = "buyer.name", matchType = "NormalizedText", matchValue = $"Synthetic Buyer {code}", priority = 5 }, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var mappingId = Assert.Single((await mapped.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("mappings").EnumerateArray()).GetProperty("id").GetGuid();
        using var disabled = await admin.PutAsJsonAsync($"/api/customers/{customerId}/mappings/{mappingId}", new { priority = 5, isEnabled = false }, CancellationToken);
        Assert.False(Assert.Single((await disabled.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("mappings").EnumerateArray()).GetProperty("isEnabled").GetBoolean());

        // Update with If-Match: stale → 412, current → 200.
        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}", "\"1\"", new { name = "Renamed", isActive = true }))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using var renamed = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}", disabled.Headers.ETag!.Tag, new { name = "Synthetic Renamed Customer", isActive = true });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Synthetic Renamed Customer", (await renamed.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("name").GetString());

        // Dashboard: a freshly processed document is counted.
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);
        await UploadAndProcessAsync(admin, bytes);
        var summary = await viewer.GetFromJsonAsync<JsonElement>("/api/dashboard/summary", CancellationToken);
        Assert.True(summary.GetProperty("awaitingAction").GetInt32() >= 1);
        Assert.Equal(
            summary.GetProperty("awaitingAction").GetInt32(),
            summary.GetProperty("pendingByAge").EnumerateObject().Sum(bucket => bucket.Value.GetInt32()));
        var trends = await viewer.GetFromJsonAsync<JsonElement>("/api/dashboard/trends?days=7", CancellationToken);
        Assert.True(trends.GetProperty("uploaded").GetInt32() >= 1);
        Assert.Contains(trends.GetProperty("uploadsByDay").EnumerateArray(), day => day.GetProperty("day").GetString() == DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(trends.GetProperty("uploaded").GetInt32(), trends.GetProperty("byCustomer").EnumerateArray().Sum(item => item.GetProperty("uploaded").GetInt32()));
        Assert.True(trends.GetProperty("ocrConfidence").GetProperty("notApplicable").GetInt32() >= 1);
        using var badPeriod = await viewer.GetAsync("/api/dashboard/trends?days=0", CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, badPeriod.StatusCode);
    }

    [Fact]
    public async Task CustomerRules_ShadowThenActive_AutoApproveWithGuardRailsAndVersions()
    {
        SkipWithoutDatabase();
        using var admin = await SignedInClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);

        // A customer identified by an Exact mapping on a field the synthetic fixture resolves.
        var baseline = await UploadAndProcessAsync(admin, bytes);
        string sourceField;
        string value;
        await using (var context = CreateContext())
        {
            var header = await context.PurchaseOrderHeaders.AsNoTracking().SingleAsync(row => row.DocumentId == baseline, CancellationToken);
            (sourceField, value) = header.BuyerName is { } buyer ? ("buyer.name", buyer) : ("header.purchaseOrderNumber", header.PurchaseOrderNumber!);
            var normalized = CustomerMatcher.Normalize(value, CustomerMatchType.Exact);
            await context.CustomerIdentificationMappings
                .Where(row => row.SourceField == sourceField && row.MatchType == CustomerMatchType.Exact && row.NormalizedMatchValue == normalized)
                .ExecuteDeleteAsync(CancellationToken); // leftover of an earlier run on the shared test database
        }

        using var created = await admin.PostAsJsonAsync("/api/customers", new { code = $"R-{Guid.NewGuid():N}"[..20], name = "Synthetic Rule Customer" }, CancellationToken);
        var customerId = (await created.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("id").GetGuid();
        using (var mapping = await admin.PostAsJsonAsync($"/api/customers/{customerId}/mappings", new { sourceField, matchType = "Exact", matchValue = value, priority = -100 }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, mapping.StatusCode);
        }

        // Invalid rules are refused.
        var exists = new[] { new { field = "header.purchaseOrderNumber", @operator = "Exists" } };
        using (var noConditions = await admin.PostAsJsonAsync("/api/rules", new { customerId, name = "Empty", action = "AutoApprove", conditions = Array.Empty<object>() }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noConditions.StatusCode);
        }

        using (var noReason = await admin.PostAsJsonAsync("/api/rules", new { customerId, name = "Reject", action = "AutoReject", conditions = exists }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        }

        // Shadow rule: evaluated and recorded, the document stays in manual review.
        using var ruleResponse = await admin.PostAsJsonAsync("/api/rules", new { customerId, name = "Synthetic auto-approve", action = "AutoApprove", conditions = exists }, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, ruleResponse.StatusCode);
        var rule = await ruleResponse.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        var ruleId = rule.GetProperty("id").GetGuid();
        Assert.Equal("Shadow", rule.GetProperty("mode").GetString());

        var shadowed = await UploadAndProcessAsync(admin, bytes);
        var shadowEvaluation = Assert.Single((await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{shadowed}/rule-evaluations", CancellationToken)).GetProperty("items").EnumerateArray());
        Assert.Equal("ShadowMatched", shadowEvaluation.GetProperty("outcome").GetString());
        Assert.Equal("PendingReview", (await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{shadowed}", CancellationToken)).GetProperty("reviewStatus").GetString());

        // Dry run sees the customer's processed documents.
        using var simulation = await admin.PostAsync($"/api/rules/{ruleId}/simulate?days=1", null, CancellationToken);
        var simulated = await simulation.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.True(simulated.GetProperty("evaluated").GetInt32() >= 1);
        Assert.True(simulated.GetProperty("wouldApply").GetInt32() >= 1);

        // Active: the next document is approved by the rule (no user), with snapshot and history.
        using var activated = await SendAsync(admin, HttpMethod.Put, $"/api/rules/{ruleId}", ruleResponse.Headers.ETag!.Tag, new { name = "Synthetic auto-approve", mode = "Active", priority = 100, isEnabled = true });
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        var approved = await UploadAndProcessAsync(admin, bytes);
        var approvedDetail = await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{approved}", CancellationToken);
        Assert.Equal("Approved", approvedDetail.GetProperty("reviewStatus").GetString());
        Assert.Equal(JsonValueKind.Null, approvedDetail.GetProperty("approvedBy").ValueKind);
        var history = await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{approved}/history", CancellationToken);
        var autoApproval = history.EnumerateArray().Single(item => item.GetProperty("action").GetString() == "AutoApprove");
        Assert.Equal("Rule", autoApproval.GetProperty("actorType").GetString());
        await using (var context = CreateContext())
        {
            var snapshot = await context.ApprovedSnapshots.AsNoTracking().SingleAsync(row => row.DocumentId == approved, CancellationToken);
            Assert.Null(snapshot.ApprovedBy);
            Assert.NotNull(snapshot.ApprovedByRuleVersionId);
        }

        // Guard rail: the same customer PO again is not auto-approved.
        var duplicate = await UploadAndProcessAsync(admin, bytes);
        var blocked = Assert.Single((await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{duplicate}/rule-evaluations", CancellationToken)).GetProperty("items").EnumerateArray());
        Assert.Equal("BlockedByGuard", blocked.GetProperty("outcome").GetString());
        Assert.Contains("DuplicatePurchaseOrder", blocked.GetProperty("guardFailures").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal("PendingReview", (await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{duplicate}", CancellationToken)).GetProperty("reviewStatus").GetString());

        // A new version replaces the conditions; the old version stays in the history.
        using var versioned = await admin.PostAsJsonAsync(
            $"/api/rules/{ruleId}/versions",
            new { conditions = new[] { new { field = "header.purchaseOrderNumber", @operator = "Equals", value = "SYN-NEVER-MATCHES" } }, comment = "Narrowed" },
            CancellationToken);
        Assert.Equal(2, (await versioned.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("versions").GetArrayLength());
        var notMatched = await UploadAndProcessAsync(admin, bytes);
        var evaluation = Assert.Single((await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{notMatched}/rule-evaluations", CancellationToken)).GetProperty("items").EnumerateArray());
        Assert.Equal("NotMatched", evaluation.GetProperty("outcome").GetString());
        Assert.Equal(2, evaluation.GetProperty("versionNumber").GetInt32());

        // Leave the shared database neutral: no active rule or mapping for later runs.
        await using (var context = CreateContext())
        {
            await context.CustomerRules.Where(row => row.Id == ruleId).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsEnabled, false), CancellationToken);
            await context.CustomerIdentificationMappings.Where(row => row.CustomerId == customerId).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsEnabled, false), CancellationToken);
        }
    }

    [Fact]
    public async Task SalesOrderIntegration_OutboxOnApproval_FailsWithoutEpicorReference_ThenRetriesToSuccess()
    {
        SkipWithoutDatabase();
        Factory.Settings["Integration:Enabled"] = "true";
        using var admin = await SignedInClientAsync();
        using var approver = await ApproverClientAsync();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", Fixture), CancellationToken);
        var poNumber = $"SYN-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var customerId = await AddSyntheticCustomerAsync(); // no Epicor reference yet

        // Approve (corrected PO number, assigned customer, second user for four-eyes): the outbox job is written.
        var documentId = await UploadAndProcessAsync(admin, bytes);
        using var corrected = await SendAsync(admin, HttpMethod.Post, $"/api/documents/{documentId}/corrections", await ETagAsync(admin, documentId),
            new { comment = "Synthetic correction", corrections = new[] { new { field = "header.purchaseOrderNumber", value = TextValue(poNumber) } } });
        using var assigned = await SendAsync(admin, HttpMethod.Put, $"/api/documents/{documentId}/party", corrected.Headers.ETag!.Tag, new { customerId, comment = "Synthetic assignment" });
        using var approved = await SendAsync(approver, HttpMethod.Post, $"/api/documents/{documentId}/approve", assigned.Headers.ETag!.Tag, new { });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("IntegrationPending", (await approved.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("integrationStatus").GetString());

        // First attempt: the customer has no Epicor reference → permanent failure, review status untouched.
        var job = await IntegrateUntilSettledAsync(admin, documentId);
        Assert.Equal("Failed", job.GetProperty("status").GetString());
        Assert.Equal("CustomerEpicorReferenceMissing", job.GetProperty("lastErrorCode").GetString());
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}", CancellationToken);
        Assert.Equal("IntegrationFailed", detail.GetProperty("integrationStatus").GetString());
        Assert.Equal("Approved", detail.GetProperty("reviewStatus").GetString());

        // Only Administrators retry; after the reference is maintained the retry succeeds with the NoOp reference.
        var jobId = job.GetProperty("id").GetInt64();
        using (var viewerRetry = await Factory.CreateClientWithRoles(Smajo.Epicor.POProcessor.Domain.Identity.Roles.Viewer).PostAsync($"/api/integration/jobs/{jobId}/retry", null, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerRetry.StatusCode);
        }

        var customer = await admin.GetFromJsonAsync<JsonElement>($"/api/customers/{customerId}", CancellationToken);
        using (var maintained = await admin.PutAsJsonAsync($"/api/customers/{customerId}", new { name = customer.GetProperty("name").GetString(), isActive = true, epicorCompany = "EX01", epicorCustId = "SYNTH01" }, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, maintained.StatusCode);
        }

        using var retried = await admin.PostAsync($"/api/integration/jobs/{jobId}/retry", null, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.Equal("Pending", (await retried.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("status").GetString());
        using (var secondRetry = await admin.PostAsync($"/api/integration/jobs/{jobId}/retry", null, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, secondRetry.StatusCode); // only Failed jobs
        }

        job = await IntegrateUntilSettledAsync(admin, documentId);
        Assert.Equal("Succeeded", job.GetProperty("status").GetString());
        Assert.StartsWith("noop:", job.GetProperty("externalId").GetString(), StringComparison.Ordinal);
        var full = await admin.GetFromJsonAsync<JsonElement>($"/api/integration/jobs/{jobId}", CancellationToken);
        Assert.Equal(["PermanentFailure", "Succeeded"], full.GetProperty("attempts").EnumerateArray().Select(attempt => attempt.GetProperty("outcome").GetString()));
        detail = await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}", CancellationToken);
        Assert.Equal("Integrated", detail.GetProperty("integrationStatus").GetString());
        Assert.Equal("Approved", detail.GetProperty("reviewStatus").GetString());

        var history = await admin.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/history", CancellationToken);
        Assert.Equal(
            ["IntegrationRequested", "IntegrationFailed", "IntegrationRetried", "IntegrationSucceeded"],
            history.EnumerateArray().Where(item => item.GetProperty("statusKind").GetString() == "Integration").Select(item => item.GetProperty("action").GetString()));
    }

    /// <summary>Runs the Worker's integration step until the document's job is no longer pending or running.</summary>
    private async Task<JsonElement> IntegrateUntilSettledAsync(HttpClient client, Guid documentId)
    {
        for (var round = 0; round < 20; round++)
        {
            await using (var scope = Factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<Smajo.Epicor.POProcessor.Application.Integration.IntegrationProcessingService>().ProcessNextAsync("integration-test", CancellationToken);
            }

            var jobs = await client.GetFromJsonAsync<JsonElement>($"/api/documents/{documentId}/integration", CancellationToken);
            var job = Assert.Single(jobs.GetProperty("items").EnumerateArray());
            if (job.GetProperty("status").GetString() is "Succeeded" or "Failed")
            {
                return job;
            }
        }

        Assert.Fail("The integration job did not settle.");
        return default;
    }

    private async Task<Guid> UploadAndProcessAsync(HttpClient client, byte[] bytes)
    {
        using var upload = await client.PostAsync("/api/documents", PdfContent(bytes), CancellationToken);
        var documentId = (await upload.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("documentId").GetGuid();
        await ProcessUntilDoneAsync(documentId);
        return documentId;
    }

    private static async Task<string> ETagAsync(HttpClient client, Guid documentId)
    {
        using var response = await client.GetAsync($"/api/documents/{documentId}", CancellationToken);
        return response.Headers.ETag!.Tag;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? etag, object body)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        return client.SendAsync(request, CancellationToken);
    }

    private static object TextValue(string text) =>
        new { kind = "Text", text, date = (string?)null, @decimal = (string?)null, money = (object?)null, currency = (string?)null, address = (object?)null, documentType = (string?)null };

    /// <summary>A second, synthetic Approver account (real row, so foreign keys hold) with a test token.</summary>
    private async Task<HttpClient> ApproverClientAsync()
    {
        var userId = Guid.CreateVersion7();
        var name = $"approver-{userId:N}";
        await using (var context = CreateContext())
        {
            context.Users.Add(new UserEntity
            {
                Id = userId,
                UserName = name,
                NormalizedUserName = name.ToUpperInvariant(),
                Email = $"{name}@example.invalid",
                NormalizedEmail = $"{name}@example.invalid".ToUpperInvariant(),
                DisplayName = "Synthetic Approver",
                PasswordHash = "not-a-login-account",
                SecurityStamp = Guid.NewGuid(),
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync(CancellationToken);
        }

        var client = Factory.CreateAnonymousClient(handleCookies: false);
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(userId, Smajo.Epicor.POProcessor.Domain.Identity.Roles.Approver));
        return client;
    }

    private async Task<Guid> AddSyntheticCustomerAsync()
    {
        await using var context = CreateContext();
        var customer = new CustomerEntity { Id = Guid.CreateVersion7(), Code = $"S-{Guid.NewGuid():N}"[..20], Name = "Synthetic Review Customer", CreatedAt = DateTimeOffset.UtcNow };
        context.Customers.Add(customer);
        await context.SaveChangesAsync(CancellationToken);
        return customer.Id;
    }

    /// <summary>Runs the Worker's processing step until the given document has left the queue.</summary>
    private async Task ProcessUntilDoneAsync(Guid documentId)
    {
        for (var round = 0; round < 50; round++)
        {
            await using (var scope = Factory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<DocumentProcessingService>().ProcessNextAsync("integration-test", CancellationToken);
            }

            await using var context = CreateContext();
            var status = await context.Documents.AsNoTracking().Where(row => row.Id == documentId).Select(row => row.ProcessingStatus).SingleAsync(CancellationToken);
            if (status is DocumentProcessingStatus.Processed or DocumentProcessingStatus.ProcessingFailed)
            {
                return;
            }
        }

        Assert.Fail("The document was not processed.");
    }

    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = Factory.CreateAnonymousClient(handleCookies: false);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { login = BootstrapUser, password = BootstrapPassword }, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("accessToken").GetString());
        return client;
    }

    private int StoredFileCount() =>
        Directory.Exists(Factory.DocumentStoragePath) ? Directory.GetFiles(Factory.DocumentStoragePath, "*", SearchOption.AllDirectories).Length : 0;

    private void SkipWithoutDatabase() =>
        Assert.SkipWhen(_factory is null, $"Set {PostgreSqlMigrationTests.ConnectionStringVariable} to a disposable PostgreSQL database to run this test.");

    private POProcessorDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<POProcessorDbContext>();
        DatabaseConfiguration.Configure(builder, _connectionString!);
        return new POProcessorDbContext(builder.Options);
    }

    private static string? StringOrNull(JsonElement element, string property) =>
        element.GetProperty(property).ValueKind == JsonValueKind.Null ? null : element.GetProperty(property).GetString();

    private static MultipartFormDataContent PdfContent(byte[] bytes)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new("application/pdf");
        return new MultipartFormDataContent { { file, "file", "synthetic-upload.pdf" } };
    }
}
