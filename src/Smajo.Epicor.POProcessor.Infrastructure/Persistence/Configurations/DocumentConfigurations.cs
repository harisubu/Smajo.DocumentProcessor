using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class PurchaseOrderDocumentConfiguration : IEntityTypeConfiguration<PurchaseOrderDocumentEntity>
{
    private const string Table = "purchase_order_documents";

    public void Configure(EntityTypeBuilder<PurchaseOrderDocumentEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<CustomerMatchStatus>(Table, "customer_match_status");
            table.HasEnumCheck<DocumentProcessingStatus>(Table, "processing_status");
            table.HasEnumCheck<DocumentReviewStatus>(Table, "review_status");
            table.HasEnumCheck<DocumentIntegrationStatus>(Table, "integration_status");
            table.HasCheckConstraint($"ck_{Table}_correction_count", "correction_count >= 0");
            table.HasCheckConstraint(
                $"ck_{Table}_ocr_confidence",
                "(min_ocr_confidence IS NULL OR min_ocr_confidence BETWEEN 0 AND 1) AND (mean_ocr_confidence IS NULL OR mean_ocr_confidence BETWEEN 0 AND 1)");
        });
        builder.HasKey(document => document.Id);
        builder.Property(document => document.CustomerMatchStatus).HasEnumText();
        builder.Property(document => document.OriginalFileName).HasMaxLength(260);
        builder.Property(document => document.ProcessingStatus).HasEnumText();
        builder.Property(document => document.ProcessingErrorCode).HasMaxLength(100);
        builder.Property(document => document.ReviewStatus).HasEnumText();
        builder.Property(document => document.IntegrationStatus).HasEnumText();
        builder.Property(document => document.Version).IsXminConcurrencyToken();

        // Work lists and dashboard counts.
        builder.HasIndex(document => new { document.ReviewStatus, document.StatusChangedAt }).HasDatabaseName("ix_po_documents_review_status");
        builder.HasIndex(document => new { document.IntegrationStatus, document.StatusChangedAt }).HasDatabaseName("ix_po_documents_integration_status");
        builder.HasIndex(document => new { document.ProcessingStatus, document.UploadedAt }).HasDatabaseName("ix_po_documents_processing_status");
        builder.HasIndex(document => new { document.CustomerId, document.UploadedAt }).HasDatabaseName("ix_po_documents_customer");
        builder.HasIndex(document => document.UploadedAt).HasDatabaseName("ix_po_documents_uploaded_at");
        builder.HasIndex(document => document.StatusChangedAt).HasDatabaseName("ix_po_documents_status_changed_at");

        // Phase 1E contains-search on the file name (ILIKE %…%), served by a trigram index.
        builder.HasIndex(document => document.OriginalFileName, "ix_po_documents_file_name_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");

        builder.HasOne<CustomerEntity>().WithMany().HasForeignKey(document => document.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(document => document.UploadedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(document => document.ApprovedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(document => document.RejectedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ExtractionResultEntity>().WithMany().HasForeignKey(document => document.CurrentExtractionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DocumentFileConfiguration : IEntityTypeConfiguration<DocumentFileEntity>
{
    private const string Table = "document_files";

    public void Configure(EntityTypeBuilder<DocumentFileEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<DocumentFileKind>(Table, "kind");
            table.HasCheckConstraint($"ck_{Table}_sha256", "sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint($"ck_{Table}_size_bytes", "size_bytes >= 0");
        });
        builder.HasKey(file => file.Id);
        builder.Property(file => file.Kind).HasEnumText();
        builder.Property(file => file.StorageKey).HasMaxLength(500);
        builder.Property(file => file.Sha256).HasMaxLength(64).IsFixedLength();
        builder.Property(file => file.ContentType).HasMaxLength(100);

        builder.HasIndex(file => file.StorageKey).IsUnique();

        // Duplicate-upload detection by content.
        builder.HasIndex(file => new { file.Sha256, file.Kind }).HasDatabaseName("ix_document_files_sha256");

        // Exactly one original PDF per document; text extractions may exist per extraction run.
        builder.HasIndex(file => new { file.DocumentId, file.Kind })
            .IsUnique()
            .HasFilter("kind = 'OriginalPdf'")
            .HasDatabaseName("ux_document_files_original_pdf");
        builder.HasIndex(file => file.DocumentId).HasDatabaseName("ix_document_files_document_id");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(file => file.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProcessingJobConfiguration : IEntityTypeConfiguration<ProcessingJobEntity>
{
    private const string Table = "processing_jobs";

    public void Configure(EntityTypeBuilder<ProcessingJobEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<ProcessingJobStatus>(Table, "status");
            table.HasCheckConstraint($"ck_{Table}_attempt_count", "attempt_count >= 0");
        });
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).UseIdentityAlwaysColumn();
        builder.Property(job => job.Status).HasEnumText();
        builder.Property(job => job.LockedBy).HasMaxLength(200);
        builder.Property(job => job.LastErrorCode).HasMaxLength(100);

        // The Worker's claim query: pending jobs that are due, oldest first.
        builder.HasIndex(job => job.AvailableAt)
            .HasFilter("status = 'Pending'")
            .HasDatabaseName("ix_processing_jobs_pending");

        // At most one open job per document.
        builder.HasIndex(job => job.DocumentId)
            .IsUnique()
            .HasFilter("status IN ('Pending', 'Running')")
            .HasDatabaseName("ux_processing_jobs_open_per_document");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(job => job.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExtractionResultConfiguration : IEntityTypeConfiguration<ExtractionResultEntity>
{
    private const string Table = "extraction_results";

    public void Configure(EntityTypeBuilder<ExtractionResultEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<PurchaseOrderExtractionStatus>(Table, "extraction_status");
            table.HasEnumCheck<ValidationOutcome>(Table, "validation_outcome");
            table.HasCheckConstraint($"ck_{Table}_sequence", "sequence >= 1");
            table.HasCheckConstraint($"ck_{Table}_warning_count", "warning_count >= 0");
        });
        builder.HasKey(result => result.Id);
        builder.Property(result => result.Id).ValueGeneratedNever();
        builder.Property(result => result.ExtractionStatus).HasEnumText();
        builder.Property(result => result.Result).IsJson();
        builder.Property(result => result.EngineInfo).IsJson();
        builder.Property(result => result.ValidationOutcome).HasEnumText();
        builder.HasIndex(result => new { result.DocumentId, result.Sequence }).IsUnique();

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(result => result.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DocumentFileEntity>().WithMany().HasForeignKey(result => result.TextExtractionFileId).OnDelete(DeleteBehavior.Restrict);
    }
}
