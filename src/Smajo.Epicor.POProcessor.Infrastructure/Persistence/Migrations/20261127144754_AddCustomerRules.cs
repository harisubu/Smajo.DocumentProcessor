using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "approved_by",
                schema: "po_processor",
                table: "approved_snapshots",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "customer_rules",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    mode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_rules", x => x.id);
                    table.CheckConstraint("ck_customer_rules_action", "action IN ('AutoApprove', 'AutoReject')");
                    table.CheckConstraint("ck_customer_rules_mode", "mode IN ('Active', 'Shadow')");
                    table.CheckConstraint("ck_customer_rules_name", "btrim(name) <> ''");
                    table.ForeignKey(
                        name: "fk_customer_rules_created_by",
                        column: x => x.created_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_rules_customer_id",
                        column: x => x.customer_id,
                        principalSchema: "po_processor",
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_rules_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "customer_rule_versions",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    conditions = table.Column<string>(type: "jsonb", nullable: false),
                    reject_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    effective_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_rule_versions", x => x.id);
                    table.CheckConstraint("ck_customer_rule_versions_effective_period", "effective_to IS NULL OR effective_to > effective_from");
                    table.CheckConstraint("ck_customer_rule_versions_version_number", "version_number >= 1");
                    table.ForeignKey(
                        name: "fk_customer_rule_versions_created_by",
                        column: x => x.created_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_rule_versions_rule_id",
                        column: x => x.rule_id,
                        principalSchema: "po_processor",
                        principalTable: "customer_rules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rule_evaluations",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    mode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    condition_results = table.Column<string>(type: "jsonb", nullable: false),
                    guard_failures = table.Column<string[]>(type: "text[]", nullable: false),
                    evaluated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rule_evaluations", x => x.id);
                    table.CheckConstraint("ck_rule_evaluations_action", "action IN ('AutoApprove', 'AutoReject')");
                    table.CheckConstraint("ck_rule_evaluations_mode", "mode IN ('Active', 'Shadow')");
                    table.CheckConstraint("ck_rule_evaluations_outcome", "outcome IN ('Applied', 'ShadowMatched', 'NotMatched', 'BlockedByGuard', 'Superseded')");
                    table.ForeignKey(
                        name: "fk_rule_evaluations_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rule_evaluations_rule_id",
                        column: x => x.rule_id,
                        principalSchema: "po_processor",
                        principalTable: "customer_rules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rule_evaluations_rule_version_id",
                        column: x => x.rule_version_id,
                        principalSchema: "po_processor",
                        principalTable: "customer_rule_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_status_transitions_rule_version_id",
                schema: "po_processor",
                table: "document_status_transitions",
                column: "rule_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_approved_snapshots_approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "approved_by_rule_version_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_approved_snapshots_approver",
                schema: "po_processor",
                table: "approved_snapshots",
                sql: "(approved_by IS NULL) <> (approved_by_rule_version_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_customer_rule_versions_created_by",
                schema: "po_processor",
                table: "customer_rule_versions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_customer_rule_versions_rule_id_version_number",
                schema: "po_processor",
                table: "customer_rule_versions",
                columns: new[] { "rule_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_rules_created_by",
                schema: "po_processor",
                table: "customer_rules",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_customer_rules_customer",
                schema: "po_processor",
                table: "customer_rules",
                columns: new[] { "customer_id", "is_enabled", "priority" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_rules_updated_by",
                schema: "po_processor",
                table: "customer_rules",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_rule_evaluations_document",
                schema: "po_processor",
                table: "rule_evaluations",
                columns: new[] { "document_id", "evaluated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_rule_evaluations_rule",
                schema: "po_processor",
                table: "rule_evaluations",
                columns: new[] { "rule_id", "evaluated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_rule_evaluations_rule_version_id",
                schema: "po_processor",
                table: "rule_evaluations",
                column: "rule_version_id");

            migrationBuilder.AddForeignKey(
                name: "fk_approved_snapshots_approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "approved_by_rule_version_id",
                principalSchema: "po_processor",
                principalTable: "customer_rule_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_document_status_transitions_rule_version_id",
                schema: "po_processor",
                table: "document_status_transitions",
                column: "rule_version_id",
                principalSchema: "po_processor",
                principalTable: "customer_rule_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written: rule versions and evaluations are immutable history (same function as AddDocumentReviewPlatform).
            foreach (var table in new[] { "customer_rule_versions", "rule_evaluations" })
            {
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{table}_append_only BEFORE UPDATE OR DELETE ON po_processor.{table} " +
                    "FOR EACH ROW EXECUTE FUNCTION po_processor.reject_modification();");
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{table}_no_truncate BEFORE TRUNCATE ON po_processor.{table} " +
                    "FOR EACH STATEMENT EXECUTE FUNCTION po_processor.reject_modification();");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_approved_snapshots_approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots");

            migrationBuilder.DropForeignKey(
                name: "fk_document_status_transitions_rule_version_id",
                schema: "po_processor",
                table: "document_status_transitions");

            migrationBuilder.DropTable(
                name: "rule_evaluations",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "customer_rule_versions",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "customer_rules",
                schema: "po_processor");

            migrationBuilder.DropIndex(
                name: "ix_document_status_transitions_rule_version_id",
                schema: "po_processor",
                table: "document_status_transitions");

            migrationBuilder.DropIndex(
                name: "ix_approved_snapshots_approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_approved_snapshots_approver",
                schema: "po_processor",
                table: "approved_snapshots");

            migrationBuilder.DropColumn(
                name: "approved_by_rule_version_id",
                schema: "po_processor",
                table: "approved_snapshots");

            migrationBuilder.AlterColumn<Guid>(
                name: "approved_by",
                schema: "po_processor",
                table: "approved_snapshots",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
