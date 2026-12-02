using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IDocumentStore"/>.</summary>
internal sealed class EfDocumentStore : IDocumentStore
{
    private readonly POProcessorDbContext _context;

    public EfDocumentStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public void AddUploaded(NewDocument document)
    {
        _context.Documents.Add(new PurchaseOrderDocumentEntity
        {
            Id = document.DocumentId,
            CustomerMatchStatus = CustomerMatchStatus.Pending,
            OriginalFileName = document.OriginalFileName,
            UploadedBy = document.UploadedBy,
            UploadedAt = document.UploadedAt,
            ProcessingStatus = DocumentProcessingStatus.Queued,
            IntegrationStatus = DocumentIntegrationStatus.NotRequested,
            StatusChangedAt = document.UploadedAt,
        });
        _context.DocumentFiles.Add(ToEntity(document.DocumentId, document.OriginalPdf));
        _context.ProcessingJobs.Add(new ProcessingJobEntity
        {
            DocumentId = document.DocumentId,
            Status = ProcessingJobStatus.Pending,
            AvailableAt = document.UploadedAt,
            CreatedAt = document.UploadedAt,
        });
    }

    public async Task<IReadOnlyList<Guid>> FindByOriginalSha256Async(string sha256, CancellationToken cancellationToken) =>
        await (from file in _context.DocumentFiles.AsNoTracking()
               join document in _context.Documents.AsNoTracking() on file.DocumentId equals document.Id
               where file.Kind == DocumentFileKind.OriginalPdf && file.Sha256 == sha256 && document.ArchivedAt == null
               orderby document.UploadedAt
               select document.Id).ToListAsync(cancellationToken);

    public Task<DocumentProcessingState?> GetProcessingStateAsync(Guid documentId, CancellationToken cancellationToken) =>
        _context.Documents.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(document => new DocumentProcessingState(
                document.Id,
                document.OriginalFileName,
                document.ProcessingStatus,
                document.ProcessingErrorCode,
                document.ReviewStatus,
                document.IntegrationStatus,
                document.CustomerMatchStatus,
                document.UploadedAt,
                document.ProcessedAt,
                _context.ProcessingJobs.Where(job => job.DocumentId == document.Id).Sum(job => job.AttemptCount)))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<int> NextExtractionSequenceAsync(Guid documentId, CancellationToken cancellationToken) =>
        (await _context.ExtractionResults.Where(result => result.DocumentId == documentId).MaxAsync(result => (int?)result.Sequence, cancellationToken) ?? 0) + 1;

    public async Task<IReadOnlyList<CustomerMapping>> GetCustomerMappingsAsync(CancellationToken cancellationToken) =>
        await (from mapping in _context.CustomerIdentificationMappings.AsNoTracking()
               join customer in _context.Customers.AsNoTracking() on mapping.CustomerId equals customer.Id
               where mapping.IsEnabled && customer.IsActive
               orderby mapping.Priority
               select new CustomerMapping(mapping.CustomerId, mapping.SourceField, mapping.MatchType, mapping.NormalizedMatchValue, mapping.Priority))
            .ToListAsync(cancellationToken);

    public async Task StageProcessedAsync(ProcessedDocument processed, int extractionSequence, CancellationToken cancellationToken)
    {
        var document = await LoadDocumentAsync(processed.DocumentId, cancellationToken);
        if (await _context.PurchaseOrderHeaders.AnyAsync(header => header.DocumentId == processed.DocumentId, cancellationToken))
        {
            // Reprocessing with existing current values (and possibly corrections) is a later, explicit feature.
            throw new InvalidOperationException("The document already has current purchase-order values.");
        }

        _context.DocumentFiles.Add(ToEntity(processed.DocumentId, processed.TextExtraction));
        _context.ExtractionResults.Add(new ExtractionResultEntity
        {
            Id = processed.ExtractionId,
            DocumentId = processed.DocumentId,
            Sequence = extractionSequence,
            ExtractionStatus = processed.ExtractionStatus,
            Result = processed.ExtractionJson,
            TextExtractionFileId = processed.TextExtraction.Id,
            EngineInfo = processed.EngineInfoJson,
            ValidationOutcome = processed.ValidationOutcome,
            WarningCount = processed.WarningCount,
            StartedAt = processed.Extraction.StartedAt,
            FinishedAt = processed.Extraction.FinishedAt,
            CreatedAt = processed.ProcessedAt,
        });

        var purchaseOrder = processed.Extraction.PurchaseOrder;
        _context.PurchaseOrderHeaders.Add(PurchaseOrderProjection.ToHeader(processed.DocumentId, processed.ExtractionId, purchaseOrder?.Header, processed.ProcessedAt));
        foreach (var (line, index) in (purchaseOrder?.LineItems ?? []).Select((line, index) => (line, index)))
        {
            _context.PurchaseOrderLines.Add(PurchaseOrderProjection.ToLine(processed.DocumentId, index, line, processed.ProcessedAt));
        }

        document.ProcessingStatus = DocumentProcessingStatus.Processed;
        document.ProcessingErrorCode = null;
        document.ProcessedAt = processed.ProcessedAt;
        document.ReviewStatus = processed.InitialReviewStatus;
        document.CurrentExtractionId = processed.ExtractionId;
        document.CustomerMatchStatus = processed.CustomerMatchStatus;
        document.CustomerId = processed.CustomerId;
        document.MinOcrConfidence = processed.MinOcrConfidence;
        document.MeanOcrConfidence = processed.MeanOcrConfidence;
        document.StatusChangedAt = processed.ProcessedAt;

        AddTransition(processed.DocumentId, WorkflowStatusKind.Processing, nameof(DocumentProcessingStatus.Processing), nameof(DocumentProcessingStatus.Processed), WorkflowAction.ProcessingCompleted, processed.ProcessedAt);
        AddTransition(processed.DocumentId, WorkflowStatusKind.Review, null, processed.InitialReviewStatus.ToString(), WorkflowAction.ProcessingCompleted, processed.ProcessedAt);

        var job = await LoadJobAsync(processed.JobId, cancellationToken);
        job.Status = ProcessingJobStatus.Succeeded;
        job.FinishedAt = processed.ProcessedAt;
        job.LockedBy = null;
        job.LockedUntil = null;
        job.LastErrorCode = null;
    }

    public async Task StageFailedAsync(long jobId, Guid documentId, string errorCode, DateTimeOffset failedAt, CancellationToken cancellationToken)
    {
        var document = await LoadDocumentAsync(documentId, cancellationToken);
        document.ProcessingStatus = DocumentProcessingStatus.ProcessingFailed;
        document.ProcessingErrorCode = errorCode;
        document.StatusChangedAt = failedAt;
        AddTransition(documentId, WorkflowStatusKind.Processing, nameof(DocumentProcessingStatus.Processing), nameof(DocumentProcessingStatus.ProcessingFailed), WorkflowAction.ProcessingFailed, failedAt);

        var job = await LoadJobAsync(jobId, cancellationToken);
        job.Status = ProcessingJobStatus.Failed;
        job.FinishedAt = failedAt;
        job.LastErrorCode = errorCode;
        job.LockedBy = null;
        job.LockedUntil = null;
    }

    public async Task StageRetryAsync(long jobId, Guid documentId, string errorCode, DateTimeOffset retryAt, CancellationToken cancellationToken)
    {
        var document = await LoadDocumentAsync(documentId, cancellationToken);
        document.ProcessingStatus = DocumentProcessingStatus.Queued;
        document.ProcessingErrorCode = errorCode;

        var job = await LoadJobAsync(jobId, cancellationToken);
        job.Status = ProcessingJobStatus.Pending;
        job.AvailableAt = retryAt;
        job.LastErrorCode = errorCode;
        job.LockedBy = null;
        job.LockedUntil = null;
    }

    private void AddTransition(Guid documentId, WorkflowStatusKind kind, string? from, string to, WorkflowAction action, DateTimeOffset at) =>
        _context.StatusTransitions.Add(new DocumentStatusTransitionEntity
        {
            DocumentId = documentId,
            StatusKind = kind,
            FromStatus = from,
            ToStatus = to,
            Action = action,
            ActorType = ActorType.System,
            OccurredAt = at,
        });

    private async Task<PurchaseOrderDocumentEntity> LoadDocumentAsync(Guid documentId, CancellationToken cancellationToken) =>
        await _context.Documents.FirstOrDefaultAsync(document => document.Id == documentId, cancellationToken)
        ?? throw new InvalidOperationException("The document does not exist.");

    private async Task<ProcessingJobEntity> LoadJobAsync(long jobId, CancellationToken cancellationToken) =>
        await _context.ProcessingJobs.FirstOrDefaultAsync(job => job.Id == jobId, cancellationToken)
        ?? throw new InvalidOperationException("The processing job does not exist.");

    private static DocumentFileEntity ToEntity(Guid documentId, StoredDocumentFile file) => new()
    {
        Id = file.Id,
        DocumentId = documentId,
        Kind = file.Kind,
        StorageKey = file.StorageKey,
        Sha256 = file.Sha256,
        SizeBytes = file.SizeBytes,
        ContentType = file.ContentType,
        PageCount = file.PageCount,
        CreatedAt = file.CreatedAt,
    };
}

/// <summary>
/// Maps the extraction's <see cref="PurchaseOrderDto"/> (the documented JSON contract) to the current-values tables.
/// Decimals are parsed from their invariant strings, so the printed scale is kept exactly.
/// </summary>
internal static class PurchaseOrderProjection
{
    private static readonly JsonSerializerOptions JsonOptions = PurchaseOrderExtractionJson.Options;

    public static PurchaseOrderHeaderEntity ToHeader(Guid documentId, Guid extractionId, PurchaseOrderHeaderDto? header, DateTimeOffset now) => new()
    {
        DocumentId = documentId,
        BaselineExtractionId = extractionId,
        PurchaseOrderNumber = header?.PurchaseOrderNumber,
        NormalizedPurchaseOrderNumber = CustomerPoNumber.Normalize(header?.PurchaseOrderNumber),
        OrderDate = header?.OrderDate,
        RevisionNumber = header?.RevisionNumber,
        RevisionDate = header?.RevisionDate,
        DocumentType = header?.DocumentType ?? Domain.PurchaseOrders.PurchaseOrderDocumentType.Unknown,
        Currency = header?.Currency,
        Supplier = Json(header?.Supplier),
        Buyer = Json(header?.Buyer),
        BuyerContact = Json(header?.BuyerContact),
        BuyerName = header?.Buyer?.Name,
        SupplierName = header?.Supplier?.Name,
        BillToAddress = Json(header?.BillToAddress),
        ShipToAddress = Json(header?.ShipToAddress),
        DeliveryAddress = Json(header?.DeliveryAddress),
        PaymentTerms = header?.PaymentTerms,
        DeliveryTerms = header?.DeliveryTerms,
        ShippingMethod = header?.ShippingMethod,
        RequestedDeliveryDate = header?.RequestedDeliveryDate,
        ExpectedDeliveryDate = header?.ExpectedDeliveryDate,
        SubtotalAmount = Amount(header?.Subtotal),
        SubtotalCurrency = header?.Subtotal?.Currency,
        DiscountAmount = Amount(header?.DiscountAmount),
        DiscountCurrency = header?.DiscountAmount?.Currency,
        TaxAmount = Amount(header?.TaxAmount),
        TaxCurrency = header?.TaxAmount?.Currency,
        FreightAmount = Amount(header?.FreightAmount),
        FreightCurrency = header?.FreightAmount?.Currency,
        OtherChargesAmount = Amount(header?.OtherCharges),
        OtherChargesCurrency = header?.OtherCharges?.Currency,
        GrandTotalAmount = Amount(header?.GrandTotal),
        GrandTotalCurrency = header?.GrandTotal?.Currency,
        Remarks = header?.Remarks,
        UpdatedAt = now,
    };

    public static PurchaseOrderLineEntity ToLine(Guid documentId, int index, PurchaseOrderLineItemDto line, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        DocumentId = documentId,
        LineIndex = index,
        LineNumber = line.LineNumber,
        ItemCode = line.ItemCode,
        ItemRevision = line.ItemRevision,
        SupplierItemCode = line.SupplierItemCode,
        Description = line.Description,
        Quantity = Decimal(line.Quantity),
        UnitOfMeasure = line.UnitOfMeasure,
        UnitPriceAmount = Amount(line.UnitPrice),
        UnitPriceCurrency = line.UnitPrice?.Currency,
        PricingQuantity = Decimal(line.PricingQuantity),
        DiscountAmount = Amount(line.DiscountAmount),
        DiscountCurrency = line.DiscountAmount?.Currency,
        DiscountPercent = Decimal(line.DiscountPercent),
        TaxRatePercent = Decimal(line.TaxRatePercent),
        TaxAmount = Amount(line.TaxAmount),
        TaxCurrency = line.TaxAmount?.Currency,
        LineAmount = Amount(line.LineAmount),
        LineAmountCurrency = line.LineAmount?.Currency,
        DeliveryDate = line.DeliveryDate,
        References = JsonSerializer.Serialize(line.References ?? [], JsonOptions),
        Releases = JsonSerializer.Serialize(line.Releases ?? [], JsonOptions),
        UpdatedAt = now,
    };

    private static string? Json<T>(T? value)
        where T : class =>
        value is null ? null : JsonSerializer.Serialize(value, JsonOptions);

    private static decimal? Amount(MoneyDto? money) => Decimal(money?.Amount);

    private static decimal? Decimal(string? value) =>
        value is null ? null : decimal.Parse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}
