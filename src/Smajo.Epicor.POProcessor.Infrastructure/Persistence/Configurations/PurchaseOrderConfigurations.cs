using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Configurations;

internal sealed class PurchaseOrderHeaderConfiguration : IEntityTypeConfiguration<PurchaseOrderHeaderEntity>
{
    private const string Table = "purchase_order_headers";
    private const int CurrencyLength = 3;

    public void Configure(EntityTypeBuilder<PurchaseOrderHeaderEntity> builder)
    {
        builder.ToTable(Table, table => table.HasEnumCheck<PurchaseOrderDocumentType>(Table, "document_type"));
        builder.HasKey(header => header.DocumentId);
        builder.Property(header => header.DocumentId).ValueGeneratedNever();
        builder.Property(header => header.PurchaseOrderNumber).HasMaxLength(100);
        builder.Property(header => header.NormalizedPurchaseOrderNumber).HasMaxLength(100);
        builder.Property(header => header.RevisionNumber).HasMaxLength(100);
        builder.Property(header => header.DocumentType).HasEnumText();
        builder.Property(header => header.Currency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.Supplier).IsJson();
        builder.Property(header => header.Buyer).IsJson();
        builder.Property(header => header.BuyerContact).IsJson();
        builder.Property(header => header.BuyerName).HasMaxLength(500);
        builder.Property(header => header.SupplierName).HasMaxLength(500);
        builder.Property(header => header.BillToAddress).IsJson();
        builder.Property(header => header.ShipToAddress).IsJson();
        builder.Property(header => header.DeliveryAddress).IsJson();

        builder.Property(header => header.SubtotalAmount).IsExactNumeric();
        builder.Property(header => header.SubtotalCurrency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.DiscountAmount).IsExactNumeric();
        builder.Property(header => header.DiscountCurrency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.TaxAmount).IsExactNumeric();
        builder.Property(header => header.TaxCurrency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.FreightAmount).IsExactNumeric();
        builder.Property(header => header.FreightCurrency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.OtherChargesAmount).IsExactNumeric();
        builder.Property(header => header.OtherChargesCurrency).HasMaxLength(CurrencyLength);
        builder.Property(header => header.GrandTotalAmount).IsExactNumeric();
        builder.Property(header => header.GrandTotalCurrency).HasMaxLength(CurrencyLength);

        // Search and duplicate detection (customer PO number), list filters.
        builder.HasIndex(header => header.NormalizedPurchaseOrderNumber).HasDatabaseName("ix_po_headers_normalized_po_number");
        builder.HasIndex(header => header.OrderDate).HasDatabaseName("ix_po_headers_order_date");
        builder.HasIndex(header => header.BuyerName).HasDatabaseName("ix_po_headers_buyer_name");

        // Phase 1E contains-search (ILIKE %…%) on PO number, buyer and supplier, served by trigram indexes.
        builder.HasIndex(header => header.NormalizedPurchaseOrderNumber, "ix_po_headers_po_number_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(header => header.BuyerName, "ix_po_headers_buyer_name_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(header => header.SupplierName, "ix_po_headers_supplier_name_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");

        builder.HasOne<PurchaseOrderDocumentEntity>().WithOne().HasForeignKey<PurchaseOrderHeaderEntity>(header => header.DocumentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ExtractionResultEntity>().WithMany().HasForeignKey(header => header.BaselineExtractionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PurchaseOrderLineConfiguration : IEntityTypeConfiguration<PurchaseOrderLineEntity>
{
    private const string Table = "purchase_order_lines";
    private const int CurrencyLength = 3;

    public void Configure(EntityTypeBuilder<PurchaseOrderLineEntity> builder)
    {
        builder.ToTable(Table, table => table.HasCheckConstraint($"ck_{Table}_line_index", "line_index >= 0"));
        builder.HasKey(line => line.Id);
        builder.Property(line => line.LineNumber).HasMaxLength(50);
        builder.Property(line => line.ItemCode).HasMaxLength(200);
        builder.Property(line => line.ItemRevision).HasMaxLength(50);
        builder.Property(line => line.SupplierItemCode).HasMaxLength(200);
        builder.Property(line => line.UnitOfMeasure).HasMaxLength(50);
        builder.Property(line => line.Quantity).IsExactNumeric();
        builder.Property(line => line.UnitPriceAmount).IsExactNumeric();
        builder.Property(line => line.UnitPriceCurrency).HasMaxLength(CurrencyLength);
        builder.Property(line => line.PricingQuantity).IsExactNumeric();
        builder.Property(line => line.DiscountAmount).IsExactNumeric();
        builder.Property(line => line.DiscountCurrency).HasMaxLength(CurrencyLength);
        builder.Property(line => line.DiscountPercent).IsExactNumeric();
        builder.Property(line => line.TaxRatePercent).IsExactNumeric();
        builder.Property(line => line.TaxAmount).IsExactNumeric();
        builder.Property(line => line.TaxCurrency).HasMaxLength(CurrencyLength);
        builder.Property(line => line.LineAmount).IsExactNumeric();
        builder.Property(line => line.LineAmountCurrency).HasMaxLength(CurrencyLength);
        builder.Property(line => line.References).IsJson();
        builder.Property(line => line.Releases).IsJson();

        builder.HasIndex(line => new { line.DocumentId, line.LineIndex }).IsUnique();
        builder.HasOne<PurchaseOrderDocumentEntity>().WithMany().HasForeignKey(line => line.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}
