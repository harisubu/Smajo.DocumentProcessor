using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesOrderIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_document_status_transitions_action",
                schema: "po_processor",
                table: "document_status_transitions");

            migrationBuilder.CreateTable(
                name: "integration_jobs",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    last_error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    external_display_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_jobs", x => x.id);
                    table.CheckConstraint("ck_integration_jobs_attempt_count", "attempt_count >= 0");
                    table.CheckConstraint("ck_integration_jobs_status", "status IN ('Pending', 'Running', 'Succeeded', 'Failed')");
                    table.CheckConstraint("ck_integration_jobs_succeeded_reference", "status <> 'Succeeded' OR external_id IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_integration_jobs_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_jobs_snapshot_id",
                        column: x => x.snapshot_id,
                        principalSchema: "po_processor",
                        principalTable: "approved_snapshots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_attempts",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    job_id = table.Column<long>(type: "bigint", nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_attempts", x => x.id);
                    table.CheckConstraint("ck_integration_attempts_attempt_number", "attempt_number >= 1");
                    table.CheckConstraint("ck_integration_attempts_outcome", "outcome IN ('Succeeded', 'TransientFailure', 'PermanentFailure')");
                    table.ForeignKey(
                        name: "fk_integration_attempts_job_id",
                        column: x => x.job_id,
                        principalSchema: "po_processor",
                        principalTable: "integration_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_status_transitions_action",
                schema: "po_processor",
                table: "document_status_transitions",
                sql: "action IN ('ProcessingCompleted', 'ProcessingFailed', 'RequestCorrection', 'Correct', 'Approve', 'Reject', 'AutoApprove', 'AutoReject', 'IntegrationRequested', 'IntegrationSucceeded', 'IntegrationFailed', 'IntegrationRetried')");

            migrationBuilder.CreateIndex(
                name: "ix_integration_attempts_job",
                schema: "po_processor",
                table: "integration_attempts",
                columns: new[] { "job_id", "attempt_number" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_jobs_document",
                schema: "po_processor",
                table: "integration_jobs",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_jobs_due",
                schema: "po_processor",
                table: "integration_jobs",
                columns: new[] { "status", "available_at" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_jobs_snapshot_id",
                schema: "po_processor",
                table: "integration_jobs",
                column: "snapshot_id");

            migrationBuilder.CreateIndex(
                name: "ux_integration_jobs_idempotency_key",
                schema: "po_processor",
                table: "integration_jobs",
                column: "idempotency_key",
                unique: true);

            // Hand-written: integration attempts are immutable history (same function as AddDocumentReviewPlatform).
            migrationBuilder.Sql(
                "CREATE TRIGGER trg_integration_attempts_append_only BEFORE UPDATE OR DELETE ON po_processor.integration_attempts " +
                "FOR EACH ROW EXECUTE FUNCTION po_processor.reject_modification();");
            migrationBuilder.Sql(
                "CREATE TRIGGER trg_integration_attempts_no_truncate BEFORE TRUNCATE ON po_processor.integration_attempts " +
                "FOR EACH STATEMENT EXECUTE FUNCTION po_processor.reject_modification();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "integration_attempts",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "integration_jobs",
                schema: "po_processor");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_status_transitions_action",
                schema: "po_processor",
                table: "document_status_transitions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_status_transitions_action",
                schema: "po_processor",
                table: "document_status_transitions",
                sql: "action IN ('ProcessingCompleted', 'ProcessingFailed', 'RequestCorrection', 'Correct', 'Approve', 'Reject', 'AutoApprove', 'AutoReject')");
        }
    }
}
