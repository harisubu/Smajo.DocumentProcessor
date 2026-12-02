using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence;

/// <summary>
/// The PostgreSQL database context. Entity configurations live under <c>Persistence/Configurations</c> and are picked
/// up automatically; all identifiers are snake_case (<see cref="ModelConventions.ApplySnakeCaseNames"/>).
/// </summary>
/// <remarks>
/// Three data layers (Phase 1B): immutable originals (<c>document_files</c>, <c>extraction_results</c>), current
/// purchase-order values (<c>purchase_order_headers</c>, <c>purchase_order_lines</c>) and append-only history
/// (<c>purchase_order_corrections</c>, <c>document_status_transitions</c>, <c>audit_events</c>). Original PDF files are
/// never stored in the database; they belong on the document file store.
/// </remarks>
public sealed class POProcessorDbContext : DbContext
{
    public DbSet<UserEntity> Users => Set<UserEntity>();

    public DbSet<RoleEntity> Roles => Set<RoleEntity>();

    public DbSet<UserRoleEntity> UserRoles => Set<UserRoleEntity>();

    public DbSet<RefreshTokenEntity> RefreshTokens => Set<RefreshTokenEntity>();

    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();

    public DbSet<CustomerIdentificationMappingEntity> CustomerIdentificationMappings => Set<CustomerIdentificationMappingEntity>();

    public DbSet<PurchaseOrderDocumentEntity> Documents => Set<PurchaseOrderDocumentEntity>();

    public DbSet<DocumentFileEntity> DocumentFiles => Set<DocumentFileEntity>();

    public DbSet<ProcessingJobEntity> ProcessingJobs => Set<ProcessingJobEntity>();

    public DbSet<ExtractionResultEntity> ExtractionResults => Set<ExtractionResultEntity>();

    public DbSet<PurchaseOrderHeaderEntity> PurchaseOrderHeaders => Set<PurchaseOrderHeaderEntity>();

    public DbSet<PurchaseOrderLineEntity> PurchaseOrderLines => Set<PurchaseOrderLineEntity>();

    public DbSet<PurchaseOrderCorrectionEntity> Corrections => Set<PurchaseOrderCorrectionEntity>();

    public DbSet<DocumentStatusTransitionEntity> StatusTransitions => Set<DocumentStatusTransitionEntity>();

    public DbSet<ApprovedSnapshotEntity> ApprovedSnapshots => Set<ApprovedSnapshotEntity>();

    public DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();

    public DbSet<CustomerRuleEntity> CustomerRules => Set<CustomerRuleEntity>();

    public DbSet<CustomerRuleVersionEntity> CustomerRuleVersions => Set<CustomerRuleVersionEntity>();

    public DbSet<RuleEvaluationEntity> RuleEvaluations => Set<RuleEvaluationEntity>();

    public DbSet<IntegrationJobEntity> IntegrationJobs => Set<IntegrationJobEntity>();

    public DbSet<IntegrationAttemptEntity> IntegrationAttempts => Set<IntegrationAttemptEntity>();

    /// <summary>PostgreSQL schema that holds all application tables.</summary>
    public const string Schema = "po_processor";

    /// <summary>Name of the EF Core migrations history table.</summary>
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public POProcessorDbContext(DbContextOptions<POProcessorDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("pg_trgm"); // trigram indexes for the Phase 1E document search
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(POProcessorDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
        ModelConventions.ApplySnakeCaseNames(modelBuilder);
    }
}
