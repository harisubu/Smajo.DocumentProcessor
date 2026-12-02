using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class CustomerRuleConfiguration : IEntityTypeConfiguration<CustomerRuleEntity>
{
    private const string Table = "customer_rules";

    public void Configure(EntityTypeBuilder<CustomerRuleEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<RuleAction>(Table, "action");
            table.HasEnumCheck<RuleMode>(Table, "mode");
            table.HasCheckConstraint($"ck_{Table}_name", "btrim(name) <> ''");
        });
        builder.HasKey(rule => rule.Id);
        builder.Property(rule => rule.Name).HasMaxLength(200);
        builder.Property(rule => rule.Action).HasEnumText();
        builder.Property(rule => rule.Mode).HasEnumText();
        builder.Property(rule => rule.Version).IsXminConcurrencyToken();

        // Rule selection at processing time.
        builder.HasIndex(rule => new { rule.CustomerId, rule.IsEnabled, rule.Priority }).HasDatabaseName("ix_customer_rules_customer");

        builder.HasOne<CustomerEntity>().WithMany().HasForeignKey(rule => rule.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(rule => rule.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(rule => rule.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CustomerRuleVersionConfiguration : IEntityTypeConfiguration<CustomerRuleVersionEntity>
{
    private const string Table = "customer_rule_versions";

    public void Configure(EntityTypeBuilder<CustomerRuleVersionEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint($"ck_{Table}_version_number", "version_number >= 1");
            table.HasCheckConstraint($"ck_{Table}_effective_period", "effective_to IS NULL OR effective_to > effective_from");
        });
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Conditions).IsJson();
        builder.Property(version => version.RejectReason).HasMaxLength(2000);
        builder.Property(version => version.Comment).HasMaxLength(2000);

        builder.HasIndex(version => new { version.RuleId, version.VersionNumber }).IsUnique();

        builder.HasOne<CustomerRuleEntity>().WithMany().HasForeignKey(version => version.RuleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(version => version.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RuleEvaluationConfiguration : IEntityTypeConfiguration<RuleEvaluationEntity>
{
    private const string Table = "rule_evaluations";

    public void Configure(EntityTypeBuilder<RuleEvaluationEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<RuleAction>(Table, "action");
            table.HasEnumCheck<RuleMode>(Table, "mode");
            table.HasEnumCheck<RuleEvaluationOutcome>(Table, "outcome");
        });
        builder.HasKey(evaluation => evaluation.Id);
        builder.Property(evaluation => evaluation.Id).UseIdentityAlwaysColumn();
        builder.Property(evaluation => evaluation.Action).HasEnumText();
        builder.Property(evaluation => evaluation.Mode).HasEnumText();
        builder.Property(evaluation => evaluation.Outcome).HasEnumText();
        builder.Property(evaluation => evaluation.ConditionResults).IsJson();

        builder.HasIndex(evaluation => new { evaluation.DocumentId, evaluation.EvaluatedAt }).HasDatabaseName("ix_rule_evaluations_document");
        builder.HasIndex(evaluation => new { evaluation.RuleId, evaluation.EvaluatedAt }).HasDatabaseName("ix_rule_evaluations_rule");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(evaluation => evaluation.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerRuleEntity>().WithMany().HasForeignKey(evaluation => evaluation.RuleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerRuleVersionEntity>().WithMany().HasForeignKey(evaluation => evaluation.RuleVersionId).OnDelete(DeleteBehavior.Restrict);
    }
}
