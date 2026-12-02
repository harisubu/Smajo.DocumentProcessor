using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<CustomerEntity>
{
    public void Configure(EntityTypeBuilder<CustomerEntity> builder)
    {
        builder.ToTable("customers");
        builder.HasKey(customer => customer.Id);
        builder.Property(customer => customer.Code).HasMaxLength(50);
        builder.Property(customer => customer.Name).HasMaxLength(300);
        builder.Property(customer => customer.EpicorCompany).HasMaxLength(50);
        builder.Property(customer => customer.EpicorCustId).HasMaxLength(50);
        builder.Property(customer => customer.Version).IsXminConcurrencyToken();
        builder.HasIndex(customer => customer.Code).IsUnique();

        // One local customer per Epicor customer: per company when a company is set, otherwise globally. Two partial
        // indexes instead of NULLS NOT DISTINCT, which would require PostgreSQL 15.
        builder.HasIndex(customer => new { customer.EpicorCompany, customer.EpicorCustId })
            .IsUnique()
            .HasFilter("epicor_cust_id IS NOT NULL AND epicor_company IS NOT NULL")
            .HasDatabaseName("ux_customers_epicor_customer_company");
        builder.HasIndex(customer => customer.EpicorCustId)
            .IsUnique()
            .HasFilter("epicor_cust_id IS NOT NULL AND epicor_company IS NULL")
            .HasDatabaseName("ux_customers_epicor_customer");
    }
}

internal sealed class CustomerIdentificationMappingConfiguration : IEntityTypeConfiguration<CustomerIdentificationMappingEntity>
{
    private const string Table = "customer_identification_mappings";

    public void Configure(EntityTypeBuilder<CustomerIdentificationMappingEntity> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasEnumCheck<CustomerMatchType>(Table, "match_type");
            table.HasCheckConstraint($"ck_{Table}_normalized_match_value", "btrim(normalized_match_value) <> ''");
        });
        builder.HasKey(mapping => mapping.Id);
        builder.Property(mapping => mapping.SourceField).HasMaxLength(200);
        builder.Property(mapping => mapping.MatchType).HasEnumText();
        builder.Property(mapping => mapping.MatchValue).HasMaxLength(500);
        builder.Property(mapping => mapping.NormalizedMatchValue).HasMaxLength(500);

        // A value may identify only one customer for a given field and match type.
        builder.HasIndex(mapping => new { mapping.SourceField, mapping.MatchType, mapping.NormalizedMatchValue })
            .IsUnique()
            .HasDatabaseName("ux_customer_mappings_source_value");
        builder.HasIndex(mapping => mapping.CustomerId).HasDatabaseName("ix_customer_mappings_customer_id");
        builder.HasOne<CustomerEntity>().WithMany().HasForeignKey(mapping => mapping.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}
