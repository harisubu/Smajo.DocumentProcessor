using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class IntegrationJobConfiguration : IEntityTypeConfiguration<IntegrationJobEntity>
{
    private const string Table = "integration_jobs";

    public void Configure(EntityTypeBuilder<IntegrationJobEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<IntegrationJobStatus>(Table, "status");
            table.HasCheckConstraint($"ck_{Table}_attempt_count", "attempt_count >= 0");
            table.HasCheckConstraint($"ck_{Table}_succeeded_reference", "status <> 'Succeeded' OR external_id IS NOT NULL");
        });
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).UseIdentityAlwaysColumn();
        builder.Property(job => job.TargetKind).HasMaxLength(50);
        builder.Property(job => job.IdempotencyKey).HasMaxLength(200);
        builder.Property(job => job.Status).HasEnumText();
        builder.Property(job => job.LockedBy).HasMaxLength(200);
        builder.Property(job => job.LastErrorCode).HasMaxLength(100);
        builder.Property(job => job.LastErrorMessage).HasMaxLength(1000);
        builder.Property(job => job.ExternalId).HasMaxLength(200);
        builder.Property(job => job.ExternalDisplayNumber).HasMaxLength(100);
        builder.Property(job => job.Version).IsXminConcurrencyToken();

        // The same approval is never queued twice.
        builder.HasIndex(job => job.IdempotencyKey).IsUnique().HasDatabaseName("ux_integration_jobs_idempotency_key");

        // Claiming due jobs and monitoring.
        builder.HasIndex(job => new { job.Status, job.AvailableAt }).HasDatabaseName("ix_integration_jobs_due");
        builder.HasIndex(job => job.DocumentId).HasDatabaseName("ix_integration_jobs_document");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(job => job.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApprovedSnapshotEntity>().WithMany().HasForeignKey(job => job.SnapshotId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class IntegrationAttemptConfiguration : IEntityTypeConfiguration<IntegrationAttemptEntity>
{
    private const string Table = "integration_attempts";

    public void Configure(EntityTypeBuilder<IntegrationAttemptEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<IntegrationAttemptOutcome>(Table, "outcome");
            table.HasCheckConstraint($"ck_{Table}_attempt_number", "attempt_number >= 1");
        });
        builder.HasKey(attempt => attempt.Id);
        builder.Property(attempt => attempt.Id).UseIdentityAlwaysColumn();
        builder.Property(attempt => attempt.Outcome).HasEnumText();
        builder.Property(attempt => attempt.ErrorCode).HasMaxLength(100);
        builder.Property(attempt => attempt.ErrorMessage).HasMaxLength(1000);
        builder.Property(attempt => attempt.ExternalId).HasMaxLength(200);

        builder.HasIndex(attempt => new { attempt.JobId, attempt.AttemptNumber }).HasDatabaseName("ix_integration_attempts_job");

        builder.HasOne<IntegrationJobEntity>().WithMany().HasForeignKey(attempt => attempt.JobId).OnDelete(DeleteBehavior.Restrict);
    }
}
