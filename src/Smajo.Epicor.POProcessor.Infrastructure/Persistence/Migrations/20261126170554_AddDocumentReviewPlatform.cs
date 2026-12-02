using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentReviewPlatform : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "po_processor");

            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_roles = table.Column<string[]>(type: "text[]", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    data = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_events", x => x.id);
                    table.CheckConstraint("ck_audit_events_actor_type", "actor_type IN ('User', 'System', 'Rule')");
                });

            migrationBuilder.CreateTable(
                name: "customers",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    epicor_company = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    epicor_cust_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    epicor_cust_num = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roles",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    normalized_user_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    normalized_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    security_stamp = table.Column<Guid>(type: "uuid", nullable: false),
                    failed_login_count = table.Column<int>(type: "integer", nullable: false),
                    lockout_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                    table.CheckConstraint("ck_users_failed_login_count", "failed_login_count >= 0");
                });

            migrationBuilder.CreateTable(
                name: "customer_identification_mappings",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_field = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    match_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    match_value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    normalized_match_value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_identification_mappings", x => x.id);
                    table.CheckConstraint("ck_customer_identification_mappings_match_type", "match_type IN ('Exact', 'NormalizedText', 'TaxId', 'EmailDomain')");
                    table.CheckConstraint("ck_customer_identification_mappings_normalized_match_value", "btrim(normalized_match_value) <> ''");
                    table.ForeignKey(
                        name: "fk_customer_identification_mappings_customer_id",
                        column: x => x.customer_id,
                        principalSchema: "po_processor",
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refresh_tokens",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    family_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    replaced_by_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_refresh_tokens", x => x.id);
                    table.CheckConstraint("ck_refresh_tokens_token_hash", "token_hash ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_refresh_tokens_replaced_by_id",
                        column: x => x.replaced_by_id,
                        principalSchema: "po_processor",
                        principalTable: "refresh_tokens",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_refresh_tokens_user_id",
                        column: x => x.user_id,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_roles",
                schema: "po_processor",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<short>(type: "smallint", nullable: false),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    assigned_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_roles", x => new { x.user_id, x.role_id });
                    table.ForeignKey(
                        name: "fk_user_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "po_processor",
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_roles_user_id",
                        column: x => x.user_id,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "approved_snapshots",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order = table.Column<string>(type: "jsonb", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_key = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    customer_po_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    normalized_customer_po_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approved_snapshots", x => x.id);
                    table.CheckConstraint("ck_approved_snapshots_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_approved_snapshots_customer_key", "customer_key ~ '^(customer|unmapped):.+'");
                    table.CheckConstraint("ck_approved_snapshots_customer_po_number", "btrim(normalized_customer_po_number) <> ''");
                    table.ForeignKey(
                        name: "fk_approved_snapshots_approved_by",
                        column: x => x.approved_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approved_snapshots_customer_id",
                        column: x => x.customer_id,
                        principalSchema: "po_processor",
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "document_files",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    storage_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    page_count = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_files", x => x.id);
                    table.CheckConstraint("ck_document_files_kind", "kind IN ('OriginalPdf', 'TextExtraction')");
                    table.CheckConstraint("ck_document_files_sha256", "sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_document_files_size_bytes", "size_bytes >= 0");
                });

            migrationBuilder.CreateTable(
                name: "document_status_transitions",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status_kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    from_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    to_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    actor_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_status_transitions", x => x.id);
                    table.CheckConstraint("ck_document_status_transitions_action", "action IN ('ProcessingCompleted', 'ProcessingFailed', 'RequestCorrection', 'Correct', 'Approve', 'Reject', 'AutoApprove', 'AutoReject')");
                    table.CheckConstraint("ck_document_status_transitions_actor_type", "actor_type IN ('User', 'System', 'Rule')");
                    table.CheckConstraint("ck_document_status_transitions_comment_required", "action NOT IN ('Reject', 'RequestCorrection', 'Correct') OR (comment IS NOT NULL AND btrim(comment) <> '')");
                    table.CheckConstraint("ck_document_status_transitions_status_kind", "status_kind IN ('Processing', 'Review', 'Integration')");
                    table.CheckConstraint("ck_document_status_transitions_user_actor", "actor_type <> 'User' OR actor_user_id IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_document_status_transitions_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "extraction_results",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    extraction_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    result = table.Column<string>(type: "jsonb", nullable: false),
                    text_extraction_file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    engine_info = table.Column<string>(type: "jsonb", nullable: true),
                    validation_outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    warning_count = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_extraction_results", x => x.id);
                    table.CheckConstraint("ck_extraction_results_extraction_status", "extraction_status IN ('NotStarted', 'InProgress', 'Completed', 'PartiallyCompleted', 'Failed', 'RequiresReview')");
                    table.CheckConstraint("ck_extraction_results_sequence", "sequence >= 1");
                    table.CheckConstraint("ck_extraction_results_validation_outcome", "validation_outcome IN ('Passed', 'PassedWithWarnings', 'Failed')");
                    table.CheckConstraint("ck_extraction_results_warning_count", "warning_count >= 0");
                    table.ForeignKey(
                        name: "fk_extraction_results_text_extraction_file_id",
                        column: x => x.text_extraction_file_id,
                        principalSchema: "po_processor",
                        principalTable: "document_files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_documents",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_match_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    original_file_name = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processing_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    processing_error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    review_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    integration_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    current_extraction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_corrected = table.Column<bool>(type: "boolean", nullable: false),
                    correction_count = table.Column<int>(type: "integer", nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    rejected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rejected_by = table.Column<Guid>(type: "uuid", nullable: true),
                    status_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    min_ocr_confidence = table.Column<double>(type: "double precision", nullable: true),
                    mean_ocr_confidence = table.Column<double>(type: "double precision", nullable: true),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_documents", x => x.id);
                    table.CheckConstraint("ck_purchase_order_documents_correction_count", "correction_count >= 0");
                    table.CheckConstraint("ck_purchase_order_documents_customer_match_status", "customer_match_status IN ('Pending', 'Matched', 'Unidentified', 'Conflict', 'ManuallyAssigned')");
                    table.CheckConstraint("ck_purchase_order_documents_integration_status", "integration_status IN ('NotRequested', 'IntegrationPending', 'IntegrationInProgress', 'IntegrationFailed', 'Integrated')");
                    table.CheckConstraint("ck_purchase_order_documents_ocr_confidence", "(min_ocr_confidence IS NULL OR min_ocr_confidence BETWEEN 0 AND 1) AND (mean_ocr_confidence IS NULL OR mean_ocr_confidence BETWEEN 0 AND 1)");
                    table.CheckConstraint("ck_purchase_order_documents_processing_status", "processing_status IN ('Uploaded', 'Queued', 'Processing', 'Processed', 'ProcessingFailed')");
                    table.CheckConstraint("ck_purchase_order_documents_review_status", "review_status IN ('PendingReview', 'NeedsCorrection', 'Approved', 'Rejected')");
                    table.ForeignKey(
                        name: "fk_purchase_order_documents_approved_by",
                        column: x => x.approved_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_documents_current_extraction_id",
                        column: x => x.current_extraction_id,
                        principalSchema: "po_processor",
                        principalTable: "extraction_results",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_documents_customer_id",
                        column: x => x.customer_id,
                        principalSchema: "po_processor",
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_documents_rejected_by",
                        column: x => x.rejected_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_documents_uploaded_by",
                        column: x => x.uploaded_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "processing_jobs",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_processing_jobs", x => x.id);
                    table.CheckConstraint("ck_processing_jobs_attempt_count", "attempt_count >= 0");
                    table.CheckConstraint("ck_processing_jobs_status", "status IN ('Pending', 'Running', 'Succeeded', 'Failed')");
                    table.ForeignKey(
                        name: "fk_processing_jobs_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_corrections",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correction_batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field_path = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    line_index = table.Column<int>(type: "integer", nullable: true),
                    original_value = table.Column<string>(type: "jsonb", nullable: true),
                    previous_value = table.Column<string>(type: "jsonb", nullable: true),
                    corrected_value = table.Column<string>(type: "jsonb", nullable: true),
                    source_candidate_id = table.Column<Guid>(type: "uuid", nullable: true),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    corrected_by = table.Column<Guid>(type: "uuid", nullable: false),
                    corrected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_corrections", x => x.id);
                    table.CheckConstraint("ck_purchase_order_corrections_comment", "btrim(comment) <> ''");
                    table.CheckConstraint("ck_purchase_order_corrections_line_index", "line_index IS NULL OR line_index >= 0");
                    table.ForeignKey(
                        name: "fk_purchase_order_corrections_corrected_by",
                        column: x => x.corrected_by,
                        principalSchema: "po_processor",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_corrections_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_headers",
                schema: "po_processor",
                columns: table => new
                {
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    baseline_extraction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    normalized_purchase_order_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    order_date = table.Column<DateOnly>(type: "date", nullable: true),
                    revision_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    revision_date = table.Column<DateOnly>(type: "date", nullable: true),
                    document_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    supplier = table.Column<string>(type: "jsonb", nullable: true),
                    buyer = table.Column<string>(type: "jsonb", nullable: true),
                    buyer_contact = table.Column<string>(type: "jsonb", nullable: true),
                    buyer_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    supplier_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    bill_to_address = table.Column<string>(type: "jsonb", nullable: true),
                    ship_to_address = table.Column<string>(type: "jsonb", nullable: true),
                    delivery_address = table.Column<string>(type: "jsonb", nullable: true),
                    payment_terms = table.Column<string>(type: "text", nullable: true),
                    delivery_terms = table.Column<string>(type: "text", nullable: true),
                    shipping_method = table.Column<string>(type: "text", nullable: true),
                    requested_delivery_date = table.Column<DateOnly>(type: "date", nullable: true),
                    expected_delivery_date = table.Column<DateOnly>(type: "date", nullable: true),
                    subtotal_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    subtotal_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    discount_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    discount_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    tax_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    tax_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    freight_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    freight_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    other_charges_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    other_charges_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    grand_total_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    grand_total_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    remarks = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_headers", x => x.document_id);
                    table.CheckConstraint("ck_purchase_order_headers_document_type", "document_type IN ('Unknown', 'PurchaseOrder', 'ChangeOrder', 'BlanketOrder', 'Cancellation', 'Unsupported')");
                    table.ForeignKey(
                        name: "fk_purchase_order_headers_baseline_extraction_id",
                        column: x => x.baseline_extraction_id,
                        principalSchema: "po_processor",
                        principalTable: "extraction_results",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_order_headers_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_lines",
                schema: "po_processor",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_index = table.Column<int>(type: "integer", nullable: false),
                    line_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    item_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    item_revision = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    supplier_item_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    description = table.Column<string>(type: "text", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric", nullable: true),
                    unit_of_measure = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    unit_price_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    unit_price_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    pricing_quantity = table.Column<decimal>(type: "numeric", nullable: true),
                    discount_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    discount_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    discount_percent = table.Column<decimal>(type: "numeric", nullable: true),
                    tax_rate_percent = table.Column<decimal>(type: "numeric", nullable: true),
                    tax_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    tax_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    line_amount = table.Column<decimal>(type: "numeric", nullable: true),
                    line_amount_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    delivery_date = table.Column<DateOnly>(type: "date", nullable: true),
                    references = table.Column<string>(type: "jsonb", nullable: false),
                    releases = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_lines", x => x.id);
                    table.CheckConstraint("ck_purchase_order_lines_line_index", "line_index >= 0");
                    table.ForeignKey(
                        name: "fk_purchase_order_lines_document_id",
                        column: x => x.document_id,
                        principalSchema: "po_processor",
                        principalTable: "purchase_order_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "po_processor",
                table: "roles",
                columns: new[] { "id", "name" },
                values: new object[,]
                {
                    { (short)1, "Administrator" },
                    { (short)2, "Approver" },
                    { (short)3, "Viewer" }
                });

            migrationBuilder.CreateIndex(
                name: "ix_approved_snapshots_approved_by",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_approved_snapshots_customer_id",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ux_approved_snapshots_customer_po",
                schema: "po_processor",
                table: "approved_snapshots",
                columns: new[] { "customer_key", "normalized_customer_po_number" },
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ux_approved_snapshots_document",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "document_id",
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_actor",
                schema: "po_processor",
                table: "audit_events",
                columns: new[] { "actor_user_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_document",
                schema: "po_processor",
                table: "audit_events",
                columns: new[] { "document_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_entity",
                schema: "po_processor",
                table: "audit_events",
                columns: new[] { "entity_type", "entity_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_occurred_at",
                schema: "po_processor",
                table: "audit_events",
                column: "occurred_at");

            migrationBuilder.CreateIndex(
                name: "ix_customer_mappings_customer_id",
                schema: "po_processor",
                table: "customer_identification_mappings",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ux_customer_mappings_source_value",
                schema: "po_processor",
                table: "customer_identification_mappings",
                columns: new[] { "source_field", "match_type", "normalized_match_value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customers_code",
                schema: "po_processor",
                table: "customers",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_customers_epicor_customer",
                schema: "po_processor",
                table: "customers",
                column: "epicor_cust_id",
                unique: true,
                filter: "epicor_cust_id IS NOT NULL AND epicor_company IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_customers_epicor_customer_company",
                schema: "po_processor",
                table: "customers",
                columns: new[] { "epicor_company", "epicor_cust_id" },
                unique: true,
                filter: "epicor_cust_id IS NOT NULL AND epicor_company IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_document_files_document_id",
                schema: "po_processor",
                table: "document_files",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_files_sha256",
                schema: "po_processor",
                table: "document_files",
                columns: new[] { "sha256", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_document_files_storage_key",
                schema: "po_processor",
                table: "document_files",
                column: "storage_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_document_files_original_pdf",
                schema: "po_processor",
                table: "document_files",
                columns: new[] { "document_id", "kind" },
                unique: true,
                filter: "kind = 'OriginalPdf'");

            migrationBuilder.CreateIndex(
                name: "ix_document_status_transitions_actor_user_id",
                schema: "po_processor",
                table: "document_status_transitions",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_status_transitions_action",
                schema: "po_processor",
                table: "document_status_transitions",
                columns: new[] { "action", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_status_transitions_document",
                schema: "po_processor",
                table: "document_status_transitions",
                columns: new[] { "document_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_extraction_results_document_id_sequence",
                schema: "po_processor",
                table: "extraction_results",
                columns: new[] { "document_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_extraction_results_text_extraction_file_id",
                schema: "po_processor",
                table: "extraction_results",
                column: "text_extraction_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_processing_jobs_pending",
                schema: "po_processor",
                table: "processing_jobs",
                column: "available_at",
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ux_processing_jobs_open_per_document",
                schema: "po_processor",
                table: "processing_jobs",
                column: "document_id",
                unique: true,
                filter: "status IN ('Pending', 'Running')");

            migrationBuilder.CreateIndex(
                name: "ix_po_corrections_batch",
                schema: "po_processor",
                table: "purchase_order_corrections",
                column: "correction_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_po_corrections_document_field",
                schema: "po_processor",
                table: "purchase_order_corrections",
                columns: new[] { "document_id", "field_path", "corrected_at" });

            migrationBuilder.CreateIndex(
                name: "ix_po_corrections_document_user",
                schema: "po_processor",
                table: "purchase_order_corrections",
                columns: new[] { "document_id", "corrected_by" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_corrections_corrected_by",
                schema: "po_processor",
                table: "purchase_order_corrections",
                column: "corrected_by");

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_customer",
                schema: "po_processor",
                table: "purchase_order_documents",
                columns: new[] { "customer_id", "uploaded_at" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_integration_status",
                schema: "po_processor",
                table: "purchase_order_documents",
                columns: new[] { "integration_status", "status_changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_processing_status",
                schema: "po_processor",
                table: "purchase_order_documents",
                columns: new[] { "processing_status", "uploaded_at" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_review_status",
                schema: "po_processor",
                table: "purchase_order_documents",
                columns: new[] { "review_status", "status_changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_po_documents_uploaded_at",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "uploaded_at");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_documents_approved_by",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_documents_current_extraction_id",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "current_extraction_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_documents_rejected_by",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "rejected_by");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_documents_uploaded_by",
                schema: "po_processor",
                table: "purchase_order_documents",
                column: "uploaded_by");

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_buyer_name",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "buyer_name");

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_normalized_po_number",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "normalized_purchase_order_number");

            migrationBuilder.CreateIndex(
                name: "ix_po_headers_order_date",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "order_date");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_headers_baseline_extraction_id",
                schema: "po_processor",
                table: "purchase_order_headers",
                column: "baseline_extraction_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_lines_document_id_line_index",
                schema: "po_processor",
                table: "purchase_order_lines",
                columns: new[] { "document_id", "line_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_family_id",
                schema: "po_processor",
                table: "refresh_tokens",
                column: "family_id");

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_replaced_by_id",
                schema: "po_processor",
                table: "refresh_tokens",
                column: "replaced_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_token_hash",
                schema: "po_processor",
                table: "refresh_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_user_id",
                schema: "po_processor",
                table: "refresh_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_roles_name",
                schema: "po_processor",
                table: "roles",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_roles_role_id",
                schema: "po_processor",
                table: "user_roles",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_normalized_email",
                schema: "po_processor",
                table: "users",
                column: "normalized_email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_normalized_user_name",
                schema: "po_processor",
                table: "users",
                column: "normalized_user_name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_approved_snapshots_document_id",
                schema: "po_processor",
                table: "approved_snapshots",
                column: "document_id",
                principalSchema: "po_processor",
                principalTable: "purchase_order_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_document_files_document_id",
                schema: "po_processor",
                table: "document_files",
                column: "document_id",
                principalSchema: "po_processor",
                principalTable: "purchase_order_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_document_status_transitions_document_id",
                schema: "po_processor",
                table: "document_status_transitions",
                column: "document_id",
                principalSchema: "po_processor",
                principalTable: "purchase_order_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_extraction_results_document_id",
                schema: "po_processor",
                table: "extraction_results",
                column: "document_id",
                principalSchema: "po_processor",
                principalTable: "purchase_order_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written: immutable originals and append-only history are enforced by the database itself, not
            // only by the application. UPDATE, DELETE and TRUNCATE are rejected; approved snapshots may only be
            // deactivated (is_active true -> false, every other column unchanged).
            migrationBuilder.Sql(RejectModificationFunction);
            migrationBuilder.Sql(GuardApprovedSnapshotFunction);
            foreach (var table in AppendOnlyTables)
            {
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{table}_append_only BEFORE UPDATE OR DELETE ON po_processor.{table} " +
                    "FOR EACH ROW EXECUTE FUNCTION po_processor.reject_modification();");
                migrationBuilder.Sql(
                    $"CREATE TRIGGER trg_{table}_no_truncate BEFORE TRUNCATE ON po_processor.{table} " +
                    "FOR EACH STATEMENT EXECUTE FUNCTION po_processor.reject_modification();");
            }

            migrationBuilder.Sql(
                "CREATE TRIGGER trg_approved_snapshots_guard BEFORE UPDATE OR DELETE ON po_processor.approved_snapshots " +
                "FOR EACH ROW EXECUTE FUNCTION po_processor.guard_approved_snapshot();");
            migrationBuilder.Sql(
                "CREATE TRIGGER trg_approved_snapshots_no_truncate BEFORE TRUNCATE ON po_processor.approved_snapshots " +
                "FOR EACH STATEMENT EXECUTE FUNCTION po_processor.reject_modification();");
        }

        /// <summary>Tables whose rows can never change once written.</summary>
        private static readonly string[] AppendOnlyTables =
        [
            "document_files",
            "extraction_results",
            "purchase_order_corrections",
            "document_status_transitions",
            "audit_events",
        ];

        private const string RejectModificationFunction = """
            CREATE FUNCTION po_processor.reject_modification() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'po_processor.% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP
                    USING ERRCODE = 'restrict_violation';
            END;
            $$;
            """;

        private const string GuardApprovedSnapshotFunction = """
            CREATE FUNCTION po_processor.guard_approved_snapshot() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'UPDATE' AND OLD.is_active AND NOT NEW.is_active
                   AND (to_jsonb(NEW) - 'is_active') = (to_jsonb(OLD) - 'is_active') THEN
                    RETURN NEW;
                END IF;
                RAISE EXCEPTION 'po_processor.approved_snapshots: only deactivation (is_active true -> false) is allowed; % rejected', TG_OP
                    USING ERRCODE = 'restrict_violation';
            END;
            $$;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_purchase_order_documents_approved_by",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.DropForeignKey(
                name: "fk_purchase_order_documents_rejected_by",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.DropForeignKey(
                name: "fk_purchase_order_documents_uploaded_by",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.DropForeignKey(
                name: "fk_purchase_order_documents_customer_id",
                schema: "po_processor",
                table: "purchase_order_documents");

            migrationBuilder.DropForeignKey(
                name: "fk_document_files_document_id",
                schema: "po_processor",
                table: "document_files");

            migrationBuilder.DropForeignKey(
                name: "fk_extraction_results_document_id",
                schema: "po_processor",
                table: "extraction_results");

            migrationBuilder.DropTable(
                name: "approved_snapshots",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "audit_events",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "customer_identification_mappings",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "document_status_transitions",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "processing_jobs",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "purchase_order_corrections",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "purchase_order_headers",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "purchase_order_lines",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "refresh_tokens",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "user_roles",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "roles",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "users",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "customers",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "purchase_order_documents",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "extraction_results",
                schema: "po_processor");

            migrationBuilder.DropTable(
                name: "document_files",
                schema: "po_processor");

            // Dropping the tables dropped their triggers; the functions go last.
            migrationBuilder.Sql("DROP FUNCTION po_processor.guard_approved_snapshot();");
            migrationBuilder.Sql("DROP FUNCTION po_processor.reject_modification();");
        }
    }
}
