using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentRetrievalIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_buyer_name_trgm",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "buyer_name")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_po_number_trgm",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "normalized_purchase_order_number")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_supplier_name_trgm",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "supplier_name")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_file_name_trgm",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "original_file_name")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_status_changed_at",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "status_changed_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_po_headers_buyer_name_trgm",
                schema: "po_processor",
                table: "purchase_order_headers");

            migrationBuilder.DropIndex(
                name: "ix_po_headers_po_number_trgm",
                schema: "po_processor",
                table: "purchase_order_headers");

            migrationBuilder.DropIndex(
                name: "ix_po_headers_supplier_name_trgm",
                schema: "po_processor",
                table: "purchase_order_headers");

            migrationBuilder.DropIndex(
                name: "ix_po_documents_file_name_trgm",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.DropIndex(
                name: "ix_po_documents_status_changed_at",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }
    }
}
