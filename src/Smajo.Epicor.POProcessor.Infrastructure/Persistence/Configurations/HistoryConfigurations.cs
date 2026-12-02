using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class PurchaseOrderCorrectionConfiguration : IEntityTypeConfiguration<PurchaseOrderCorrectionEntity>
{
    private const string Table = "purchase_order_corrections";

    public void Configure(EntityTypeBuilder<PurchaseOrderCorrectionEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            // Every correction requires a comment (also enforced by the application).
            table.HasCheckConstraint($"ck_{Table}_comment", "btrim(comment) <> ''");
            table.HasCheckConstraint($"ck_{Table}_line_index", "line_index IS NULL OR line_index >= 0");
        });
        builder.HasKey(correction => correction.Id);
        builder.Property(correction => correction.Id).UseIdentityAlwaysColumn();
        builder.Property(correction => correction.FieldPath).HasMaxLength(200);
        builder.Property(correction => correction.OriginalValue).IsJson();
        builder.Property(correction => correction.PreviousValue).IsJson();
        builder.Property(correction => correction.CorrectedValue).IsJson();
        builder.Property(correction => correction.Comment).HasMaxLength(2000);

        builder.HasIndex(correction => new { correction.DocumentId, correction.FieldPath, correction.CorrectedAt }).HasDatabaseName("ix_po_corrections_document_field");
        builder.HasIndex(correction => correction.CorrectionBatchId).HasDatabaseName("ix_po_corrections_batch");

        // Four-eyes check: "has this user corrected this document?".
        builder.HasIndex(correction => new { correction.DocumentId, correction.CorrectedBy }).HasDatabaseName("ix_po_corrections_document_user");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(correction => correction.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(correction => correction.CorrectedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DocumentStatusTransitionConfiguration : IEntityTypeConfiguration<DocumentStatusTransitionEntity>
{
    private const string Table = "document_status_transitions";

    public void Configure(EntityTypeBuilder<DocumentStatusTransitionEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<WorkflowStatusKind>(Table, "status_kind");
            table.HasEnumCheck<WorkflowAction>(Table, "action");
            table.HasEnumCheck<ActorType>(Table, "actor_type");

            // Reject, request-correction and correction require a comment; approval comments are optional.
            table.HasCheckConstraint(
                $"ck_{Table}_comment_required",
                "action NOT IN ('Reject', 'RequestCorrection', 'Correct') OR (comment IS NOT NULL AND btrim(comment) <> '')");

            // A user action names the user.
            table.HasCheckConstraint($"ck_{Table}_user_actor", "actor_type <> 'User' OR actor_user_id IS NOT NULL");
        });
        builder.HasKey(transition => transition.Id);
        builder.Property(transition => transition.Id).UseIdentityAlwaysColumn();
        builder.Property(transition => transition.StatusKind).HasEnumText();
        builder.Property(transition => transition.FromStatus).HasMaxLength(40);
        builder.Property(transition => transition.ToStatus).HasMaxLength(40);
        builder.Property(transition => transition.Action).HasEnumText();
        builder.Property(transition => transition.Comment).HasMaxLength(2000);
        builder.Property(transition => transition.ActorType).HasEnumText();

        builder.HasIndex(transition => new { transition.DocumentId, transition.OccurredAt }).HasDatabaseName("ix_status_transitions_document");

        // Approval vs rejection trends.
        builder.HasIndex(transition => new { transition.Action, transition.OccurredAt }).HasDatabaseName("ix_status_transitions_action");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(transition => transition.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(transition => transition.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerRuleVersionEntity>().WithMany().HasForeignKey(transition => transition.RuleVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ApprovedSnapshotConfiguration : IEntityTypeConfiguration<ApprovedSnapshotEntity>
{
    private const string Table = "approved_snapshots";

    public void Configure(EntityTypeBuilder<ApprovedSnapshotEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint($"ck_{Table}_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint($"ck_{Table}_customer_po_number", "btrim(normalized_customer_po_number) <> ''");
            table.HasCheckConstraint($"ck_{Table}_customer_key", "customer_key ~ '^(customer|unmapped):.+'");
            table.HasCheckConstraint($"ck_{Table}_approver", "(approved_by IS NULL) <> (approved_by_rule_version_id IS NULL)");
        });
        builder.HasKey(snapshot => snapshot.Id);
        builder.Property(snapshot => snapshot.PurchaseOrder).IsJson();
        builder.Property(snapshot => snapshot.CustomerKey).HasMaxLength(600);
        builder.Property(snapshot => snapshot.CustomerPoNumber).HasMaxLength(100);
        builder.Property(snapshot => snapshot.NormalizedCustomerPoNumber).HasMaxLength(100);
        builder.Property(snapshot => snapshot.ContentHash).HasMaxLength(64).IsFixedLength();

        // Duplicate Sales Order protection: one active approval per customer + customer PO number.
        builder.HasIndex(snapshot => new { snapshot.CustomerKey, snapshot.NormalizedCustomerPoNumber })
            .IsUnique()
            .HasFilter("is_active")
            .HasDatabaseName("ux_approved_snapshots_customer_po");

        // One active approval per document.
        builder.HasIndex(snapshot => snapshot.DocumentId)
            .IsUnique()
            .HasFilter("is_active")
            .HasDatabaseName("ux_approved_snapshots_document");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(snapshot => snapshot.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerEntity>().WithMany().HasForeignKey(snapshot => snapshot.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(snapshot => snapshot.ApprovedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerRuleVersionEntity>().WithMany().HasForeignKey(snapshot => snapshot.ApprovedByRuleVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEventEntity>
{
    private const string Table = "audit_events";

    public void Configure(EntityTypeBuilder<AuditEventEntity> builder)
    {
        // No foreign keys: audit history must survive independently of the current data.
        builder.ToTable(Table, table => table.HasEnumCheck<ActorType>(Table, "actor_type"));
        builder.HasKey(audit => audit.Id);
        builder.Property(audit => audit.Id).UseIdentityAlwaysColumn();
        builder.Property(audit => audit.ActorType).HasEnumText();
        builder.Property(audit => audit.EventType).HasMaxLength(100);
        builder.Property(audit => audit.EntityType).HasMaxLength(100);
        builder.Property(audit => audit.EntityId).HasMaxLength(100);
        builder.Property(audit => audit.CorrelationId).HasMaxLength(100);
        builder.Property(audit => audit.Data).IsJson();

        builder.HasIndex(audit => new { audit.DocumentId, audit.OccurredAt }).HasDatabaseName("ix_audit_events_document");
        builder.HasIndex(audit => new { audit.EntityType, audit.EntityId, audit.OccurredAt }).HasDatabaseName("ix_audit_events_entity");
        builder.HasIndex(audit => audit.OccurredAt).HasDatabaseName("ix_audit_events_occurred_at");
        builder.HasIndex(audit => new { audit.ActorUserId, audit.OccurredAt }).HasDatabaseName("ix_audit_events_actor");
    }
}
