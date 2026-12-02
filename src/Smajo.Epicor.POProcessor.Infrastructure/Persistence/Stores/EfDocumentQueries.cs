using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IDocumentQueries"/> (untracked reads).</summary>
internal sealed class EfDocumentQueries : IDocumentQueries
{
    private const char LikeEscape = '\\';

    private readonly POProcessorDbContext _context;

    public EfDocumentQueries(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<DocumentListItem>> SearchAsync(DocumentSearchQuery query, CancellationToken cancellationToken)
    {
        var rows = Joined();

        if (!query.IncludeArchived)
        {
            rows = rows.Where(row => row.Document.ArchivedAt == null);
        }

        if (query.ProcessingStatuses.Count > 0)
        {
            var statuses = query.ProcessingStatuses.ToList();
            rows = rows.Where(row => statuses.Contains(row.Document.ProcessingStatus));
        }

        if (query.ReviewStatuses.Count > 0)
        {
            var statuses = query.ReviewStatuses.Select(status => (DocumentReviewStatus?)status).ToList();
            rows = rows.Where(row => statuses.Contains(row.Document.ReviewStatus));
        }

        if (query.IntegrationStatuses.Count > 0)
        {
            var statuses = query.IntegrationStatuses.ToList();
            rows = rows.Where(row => statuses.Contains(row.Document.IntegrationStatus));
        }

        if (query.CustomerMatchStatuses.Count > 0)
        {
            var statuses = query.CustomerMatchStatuses.ToList();
            rows = rows.Where(row => statuses.Contains(row.Document.CustomerMatchStatus));
        }

        if (query.CustomerId is { } customerId)
        {
            rows = rows.Where(row => row.Document.CustomerId == customerId);
        }

        if (query.UploadedFrom is { } uploadedFrom)
        {
            rows = rows.Where(row => row.Document.UploadedAt >= uploadedFrom);
        }

        if (query.UploadedTo is { } uploadedTo)
        {
            rows = rows.Where(row => row.Document.UploadedAt < uploadedTo);
        }

        if (query.OrderDateFrom is { } orderDateFrom)
        {
            rows = rows.Where(row => row.Header != null && row.Header.OrderDate >= orderDateFrom);
        }

        if (query.OrderDateTo is { } orderDateTo)
        {
            rows = rows.Where(row => row.Header != null && row.Header.OrderDate <= orderDateTo);
        }

        if (query.IsCorrected is { } isCorrected)
        {
            rows = rows.Where(row => row.Document.IsCorrected == isCorrected);
        }

        if (query.OcrConfidenceBelow is { } threshold)
        {
            rows = rows.Where(row => row.Document.MinOcrConfidence < threshold);
        }

        if (query.Search is { } search)
        {
            // Trigram GIN indexes (migration AddDocumentRetrievalIndexes) serve these contains-searches.
            var pattern = "%" + EscapeLike(search) + "%";
            var normalizedPattern = CustomerPoNumber.Normalize(search) is { Length: > 0 } normalized ? "%" + EscapeLike(normalized) + "%" : pattern;
            rows = rows.Where(row =>
                EF.Functions.ILike(row.Document.OriginalFileName, pattern, LikeEscape.ToString())
                || (row.Header != null && (EF.Functions.ILike(row.Header.NormalizedPurchaseOrderNumber!, normalizedPattern, LikeEscape.ToString())
                    || EF.Functions.ILike(row.Header.BuyerName!, pattern, LikeEscape.ToString())
                    || EF.Functions.ILike(row.Header.SupplierName!, pattern, LikeEscape.ToString())))
                || (row.Customer != null && EF.Functions.ILike(row.Customer.Name, pattern, LikeEscape.ToString())));
        }

        var total = await rows.CountAsync(cancellationToken);
        var projected = Project(rows);
        var ascending = query.Direction == SortDirection.Ascending;
        var ordered = query.Sort switch
        {
            DocumentSortField.StatusChangedAt => ascending ? projected.OrderBy(row => row.StatusChangedAt) : projected.OrderByDescending(row => row.StatusChangedAt),
            DocumentSortField.PurchaseOrderNumber => ascending ? projected.OrderBy(row => row.PurchaseOrderNumber) : projected.OrderByDescending(row => row.PurchaseOrderNumber),
            DocumentSortField.OrderDate => ascending ? projected.OrderBy(row => row.OrderDate) : projected.OrderByDescending(row => row.OrderDate),
            DocumentSortField.BuyerName => ascending ? projected.OrderBy(row => row.BuyerName) : projected.OrderByDescending(row => row.BuyerName),
            DocumentSortField.FileName => ascending ? projected.OrderBy(row => row.FileName) : projected.OrderByDescending(row => row.FileName),
            DocumentSortField.MinOcrConfidence => ascending ? projected.OrderBy(row => row.MinOcrConfidence) : projected.OrderByDescending(row => row.MinOcrConfidence),
            _ => ascending ? projected.OrderBy(row => row.UploadedAt) : projected.OrderByDescending(row => row.UploadedAt),
        };

        // Id (UUID v7, time-ordered) as tie-breaker keeps paging stable.
        var page = await ordered.ThenBy(row => row.DocumentId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<DocumentListItem>(page.Select(ToListItem).ToList(), query.Page, query.PageSize, total);
    }

    public async Task<DocumentRecord?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var row = await Project(Joined().Where(item => item.Document.Id == documentId)).FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var original = await _context.DocumentFiles.AsNoTracking()
            .Where(file => file.DocumentId == documentId && file.Kind == DocumentFileKind.OriginalPdf)
            .OrderBy(file => file.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        ExtractionSummary? extraction = null;
        if (row.CurrentExtractionId is { } extractionId)
        {
            extraction = await _context.ExtractionResults.AsNoTracking()
                .Where(result => result.Id == extractionId)
                .Select(result => new ExtractionSummary(result.Id, result.Sequence, result.ExtractionStatus, result.ValidationOutcome, result.WarningCount, result.CreatedAt))
                .FirstOrDefaultAsync(cancellationToken);
        }

        var userIds = new[] { row.UploadedBy, row.ApprovedBy, row.RejectedBy }.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _context.Users.AsNoTracking().Where(user => userIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        UserReference? User(Guid? id) => id is { } value ? new UserReference(value, names.GetValueOrDefault(value)) : null;

        return new DocumentRecord(
            ToListItem(row),
            row.ProcessingErrorCode,
            row.MeanOcrConfidence,
            User(row.UploadedBy),
            User(row.ApprovedBy),
            row.ApprovedAt,
            User(row.RejectedBy),
            row.RejectedAt,
            original is null ? null : new DocumentFileInfo(original.Id, original.ContentType, original.SizeBytes, original.Sha256, original.PageCount, original.CreatedAt),
            original?.StorageKey,
            extraction,
            row.Version);
    }

    public Task<bool> HasCorrectedAsync(Guid documentId, Guid userId, CancellationToken cancellationToken) =>
        _context.Corrections.AsNoTracking().AnyAsync(correction => correction.DocumentId == documentId && correction.CorrectedBy == userId, cancellationToken);

    public Task<StoredExtraction?> GetCurrentExtractionAsync(Guid documentId, CancellationToken cancellationToken) =>
        (from document in _context.Documents.AsNoTracking()
         join result in _context.ExtractionResults.AsNoTracking() on document.CurrentExtractionId equals (Guid?)result.Id
         join file in _context.DocumentFiles.AsNoTracking() on result.TextExtractionFileId equals (Guid?)file.Id into files
         from file in files.DefaultIfEmpty()
         where document.Id == documentId
         select new StoredExtraction(
             new ExtractionSummary(result.Id, result.Sequence, result.ExtractionStatus, result.ValidationOutcome, result.WarningCount, result.CreatedAt),
             result.StartedAt,
             result.FinishedAt,
             result.Result,
             result.EngineInfo,
             file == null ? null : file.StorageKey))
        .FirstOrDefaultAsync(cancellationToken);

    public async Task<CurrentPurchaseOrderRecord?> GetCurrentPurchaseOrderAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var header = await _context.PurchaseOrderHeaders.AsNoTracking().FirstOrDefaultAsync(item => item.DocumentId == documentId, cancellationToken);
        if (header is null)
        {
            return null;
        }

        var lines = await _context.PurchaseOrderLines.AsNoTracking()
            .Where(line => line.DocumentId == documentId)
            .OrderBy(line => line.LineIndex)
            .ToListAsync(cancellationToken);
        var updatedAt = lines.Select(line => line.UpdatedAt).Append(header.UpdatedAt).Max();
        return new CurrentPurchaseOrderRecord(header.BaselineExtractionId, updatedAt, CurrentValuesProjection.ToDto(header, lines));
    }

    public async Task<IReadOnlyList<CorrectionRecord>> GetLatestCorrectionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var corrections = await _context.Corrections.AsNoTracking()
            .Where(correction => correction.DocumentId == documentId)
            .OrderBy(correction => correction.CorrectedAt)
            .ThenBy(correction => correction.Id)
            .Select(correction => new CorrectionRecord(correction.FieldPath, correction.CorrectedBy, correction.CorrectedAt, correction.Comment, correction.SourceCandidateId))
            .ToListAsync(cancellationToken);
        return corrections.GroupBy(correction => correction.FieldPath, StringComparer.Ordinal).Select(group => group.Last()).ToList();
    }

    private IQueryable<JoinedRow> Joined() =>
        from document in _context.Documents.AsNoTracking()
        join header in _context.PurchaseOrderHeaders.AsNoTracking() on document.Id equals header.DocumentId into headers
        from header in headers.DefaultIfEmpty()
        join customer in _context.Customers.AsNoTracking() on document.CustomerId equals (Guid?)customer.Id into customers
        from customer in customers.DefaultIfEmpty()
        select new JoinedRow { Document = document, Header = header, Customer = customer };

    private IQueryable<ListRow> Project(IQueryable<JoinedRow> rows) =>
        rows.Select(row => new ListRow
        {
            DocumentId = row.Document.Id,
            FileName = row.Document.OriginalFileName,
            ProcessingStatus = row.Document.ProcessingStatus,
            ProcessingErrorCode = row.Document.ProcessingErrorCode,
            ReviewStatus = row.Document.ReviewStatus,
            IntegrationStatus = row.Document.IntegrationStatus,
            CustomerMatchStatus = row.Document.CustomerMatchStatus,
            CustomerId = row.Document.CustomerId,
            CustomerName = row.Customer == null ? null : row.Customer.Name,
            PurchaseOrderNumber = row.Header == null ? null : row.Header.PurchaseOrderNumber,
            OrderDate = row.Header == null ? null : row.Header.OrderDate,
            BuyerName = row.Header == null ? null : row.Header.BuyerName,
            SupplierName = row.Header == null ? null : row.Header.SupplierName,
            Currency = row.Header == null ? null : row.Header.Currency,
            GrandTotalAmount = row.Header == null ? null : row.Header.GrandTotalAmount,
            GrandTotalCurrency = row.Header == null ? null : row.Header.GrandTotalCurrency,
            LineCount = _context.PurchaseOrderLines.Count(line => line.DocumentId == row.Document.Id),
            IsCorrected = row.Document.IsCorrected,
            CorrectionCount = row.Document.CorrectionCount,
            MinOcrConfidence = row.Document.MinOcrConfidence,
            MeanOcrConfidence = row.Document.MeanOcrConfidence,
            UploadedBy = row.Document.UploadedBy,
            UploadedAt = row.Document.UploadedAt,
            ProcessedAt = row.Document.ProcessedAt,
            StatusChangedAt = row.Document.StatusChangedAt,
            ApprovedBy = row.Document.ApprovedBy,
            ApprovedAt = row.Document.ApprovedAt,
            RejectedBy = row.Document.RejectedBy,
            RejectedAt = row.Document.RejectedAt,
            IsArchived = row.Document.ArchivedAt != null,
            CurrentExtractionId = row.Document.CurrentExtractionId,
            Version = row.Document.Version,
        });

    private static DocumentListItem ToListItem(ListRow row) => new(
        row.DocumentId, row.FileName, row.ProcessingStatus, row.ReviewStatus, row.IntegrationStatus, row.CustomerMatchStatus,
        row.CustomerId, row.CustomerName, row.PurchaseOrderNumber, row.OrderDate, row.BuyerName, row.SupplierName, row.Currency,
        row.GrandTotalAmount?.ToString(CultureInfo.InvariantCulture), row.GrandTotalCurrency, row.LineCount, row.IsCorrected,
        row.CorrectionCount, row.MinOcrConfidence, row.UploadedAt, row.ProcessedAt, row.StatusChangedAt, row.IsArchived);

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private sealed class JoinedRow
    {
        public required PurchaseOrderDocumentEntity Document { get; init; }

        public PurchaseOrderHeaderEntity? Header { get; init; }

        public CustomerEntity? Customer { get; init; }
    }

    private sealed class ListRow
    {
        public Guid DocumentId { get; init; }

        public string FileName { get; init; } = string.Empty;

        public DocumentProcessingStatus ProcessingStatus { get; init; }

        public string? ProcessingErrorCode { get; init; }

        public DocumentReviewStatus? ReviewStatus { get; init; }

        public DocumentIntegrationStatus IntegrationStatus { get; init; }

        public CustomerMatchStatus CustomerMatchStatus { get; init; }

        public Guid? CustomerId { get; init; }

        public string? CustomerName { get; init; }

        public string? PurchaseOrderNumber { get; init; }

        public DateOnly? OrderDate { get; init; }

        public string? BuyerName { get; init; }

        public string? SupplierName { get; init; }

        public string? Currency { get; init; }

        public decimal? GrandTotalAmount { get; init; }

        public string? GrandTotalCurrency { get; init; }

        public int LineCount { get; init; }

        public bool IsCorrected { get; init; }

        public int CorrectionCount { get; init; }

        public double? MinOcrConfidence { get; init; }

        public double? MeanOcrConfidence { get; init; }

        public Guid? UploadedBy { get; init; }

        public DateTimeOffset UploadedAt { get; init; }

        public DateTimeOffset? ProcessedAt { get; init; }

        public DateTimeOffset StatusChangedAt { get; init; }

        public Guid? ApprovedBy { get; init; }

        public DateTimeOffset? ApprovedAt { get; init; }

        public Guid? RejectedBy { get; init; }

        public DateTimeOffset? RejectedAt { get; init; }

        public bool IsArchived { get; init; }

        public Guid? CurrentExtractionId { get; init; }

        public uint Version { get; init; }
    }
}

/// <summary>
/// Maps the current-values tables back to the extraction contract (<see cref="PurchaseOrderDto"/>), the inverse of
/// <see cref="PurchaseOrderProjection"/>. Decimals are written with their stored scale.
/// </summary>
internal static class CurrentValuesProjection
{
    private static readonly JsonSerializerOptions JsonOptions = PurchaseOrderExtractionJson.Options;

    public static PurchaseOrderDto ToDto(PurchaseOrderHeaderEntity header, IReadOnlyList<PurchaseOrderLineEntity> lines) => new(
        new PurchaseOrderHeaderDto(
            header.PurchaseOrderNumber,
            header.OrderDate,
            header.RevisionNumber,
            header.DocumentType,
            header.Currency,
            Json<PartyDto>(header.Supplier),
            Json<PartyDto>(header.Buyer),
            Json<PartyDto>(header.BuyerContact),
            Json<PostalAddressDto>(header.BillToAddress),
            Json<PostalAddressDto>(header.ShipToAddress),
            Json<PostalAddressDto>(header.DeliveryAddress),
            header.PaymentTerms,
            header.DeliveryTerms,
            header.RequestedDeliveryDate,
            header.ExpectedDeliveryDate,
            Money(header.SubtotalAmount, header.SubtotalCurrency),
            Money(header.DiscountAmount, header.DiscountCurrency),
            Money(header.TaxAmount, header.TaxCurrency),
            Money(header.FreightAmount, header.FreightCurrency),
            Money(header.OtherChargesAmount, header.OtherChargesCurrency),
            Money(header.GrandTotalAmount, header.GrandTotalCurrency),
            header.Remarks,
            header.RevisionDate,
            header.ShippingMethod),
        lines.Select(line => new PurchaseOrderLineItemDto(
            line.LineNumber,
            line.ItemCode,
            line.ItemRevision,
            line.SupplierItemCode,
            line.Description,
            Text(line.Quantity),
            line.UnitOfMeasure,
            Money(line.UnitPriceAmount, line.UnitPriceCurrency),
            Text(line.PricingQuantity),
            Money(line.DiscountAmount, line.DiscountCurrency),
            Text(line.DiscountPercent),
            Text(line.TaxRatePercent),
            Money(line.TaxAmount, line.TaxCurrency),
            Money(line.LineAmount, line.LineAmountCurrency),
            line.DeliveryDate,
            Json<List<LineItemReferenceDto>>(line.References) ?? [],
            Json<List<PurchaseOrderReleaseDto>>(line.Releases) ?? [])).ToList());

    private static T? Json<T>(string? json)
        where T : class =>
        json is null ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);

    private static MoneyDto? Money(decimal? amount, string? currency) => amount is { } value ? new MoneyDto(Text(value)!, currency) : null;

    private static string? Text(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);
}
