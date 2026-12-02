using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Dashboard;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>
/// Dashboard aggregations as parameterised SQL (one round trip per figure group). Status enums are stored as their
/// names (text), days are UTC calendar days.
/// </summary>
internal sealed class EfDashboardQueries : IDashboardQueries
{
    private readonly POProcessorDbContext _context;

    public EfDashboardQueries(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<DashboardSummary> GetSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var oneDay = now.AddDays(-1);
        var threeDays = now.AddDays(-3);
        var sevenDays = now.AddDays(-7);
        var row = await _context.Database.SqlQuery<SummaryRow>($"""
            SELECT
                count(*) FILTER (WHERE review_status = 'PendingReview')::int AS "AwaitingReview",
                count(*) FILTER (WHERE review_status = 'NeedsCorrection')::int AS "NeedsCorrection",
                count(*) FILTER (WHERE review_status = 'Approved')::int AS "Approved",
                count(*) FILTER (WHERE review_status = 'Rejected')::int AS "Rejected",
                count(*) FILTER (WHERE is_corrected)::int AS "Corrected",
                count(*) FILTER (WHERE processing_status IN ('Uploaded', 'Queued', 'Processing'))::int AS "InProcessing",
                count(*) FILTER (WHERE processing_status = 'ProcessingFailed')::int AS "ProcessingFailed",
                count(*) FILTER (WHERE integration_status = 'IntegrationFailed')::int AS "IntegrationFailed",
                count(*) FILTER (WHERE review_status IN ('PendingReview', 'NeedsCorrection') AND status_changed_at > {oneDay})::int AS "UnderOneDay",
                count(*) FILTER (WHERE review_status IN ('PendingReview', 'NeedsCorrection') AND status_changed_at <= {oneDay} AND status_changed_at > {threeDays})::int AS "OneToThreeDays",
                count(*) FILTER (WHERE review_status IN ('PendingReview', 'NeedsCorrection') AND status_changed_at <= {threeDays} AND status_changed_at > {sevenDays})::int AS "ThreeToSevenDays",
                count(*) FILTER (WHERE review_status IN ('PendingReview', 'NeedsCorrection') AND status_changed_at <= {sevenDays})::int AS "OverSevenDays",
                min(status_changed_at) FILTER (WHERE review_status IN ('PendingReview', 'NeedsCorrection')) AS "OldestPendingSince"
            FROM po_processor.purchase_order_documents
            WHERE archived_at IS NULL
            """).SingleAsync(cancellationToken);

        return new DashboardSummary(
            now,
            row.AwaitingReview,
            row.NeedsCorrection,
            row.AwaitingReview + row.NeedsCorrection,
            row.Approved,
            row.Rejected,
            row.Corrected,
            row.InProcessing,
            row.ProcessingFailed,
            row.IntegrationFailed,
            new PendingByAge(row.UnderOneDay, row.OneToThreeDays, row.ThreeToSevenDays, row.OverSevenDays),
            row.OldestPendingSince);
    }

    public async Task<DashboardTrends> GetTrendsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var uploads = await _context.Database.SqlQuery<DayCountRow>($"""
            SELECT (uploaded_at AT TIME ZONE 'UTC')::date AS "Day", count(*)::int AS "Count"
            FROM po_processor.purchase_order_documents
            WHERE uploaded_at >= {from} AND uploaded_at < {to} AND archived_at IS NULL
            GROUP BY 1 ORDER BY 1
            """).ToListAsync(cancellationToken);

        var decisions = await _context.Database.SqlQuery<DecisionRow>($"""
            SELECT (occurred_at AT TIME ZONE 'UTC')::date AS "Day",
                count(*) FILTER (WHERE action = 'Approve')::int AS "Approved",
                count(*) FILTER (WHERE action = 'Reject')::int AS "Rejected",
                count(*) FILTER (WHERE action = 'AutoApprove')::int AS "AutoApproved",
                count(*) FILTER (WHERE action = 'AutoReject')::int AS "AutoRejected"
            FROM po_processor.document_status_transitions
            WHERE status_kind = 'Review' AND action IN ('Approve', 'Reject', 'AutoApprove', 'AutoReject')
                AND occurred_at >= {from} AND occurred_at < {to}
            GROUP BY 1 ORDER BY 1
            """).ToListAsync(cancellationToken);

        var customers = await _context.Database.SqlQuery<CustomerRow>($"""
            SELECT d.customer_id AS "CustomerId", c.name AS "CustomerName",
                count(*)::int AS "Uploaded",
                count(*) FILTER (WHERE d.review_status = 'Approved')::int AS "Approved",
                count(*) FILTER (WHERE d.review_status = 'Rejected')::int AS "Rejected",
                count(*) FILTER (WHERE d.review_status IN ('PendingReview', 'NeedsCorrection'))::int AS "AwaitingAction"
            FROM po_processor.purchase_order_documents d
            LEFT JOIN po_processor.customers c ON c.id = d.customer_id
            WHERE d.uploaded_at >= {from} AND d.uploaded_at < {to} AND d.archived_at IS NULL
            GROUP BY d.customer_id, c.name
            ORDER BY count(*) DESC, c.name
            """).ToListAsync(cancellationToken);

        var ocr = await _context.Database.SqlQuery<OcrRow>($"""
            SELECT
                count(*) FILTER (WHERE min_ocr_confidence < 0.5)::int AS "Below50",
                count(*) FILTER (WHERE min_ocr_confidence >= 0.5 AND min_ocr_confidence < 0.7)::int AS "From50To70",
                count(*) FILTER (WHERE min_ocr_confidence >= 0.7 AND min_ocr_confidence < 0.9)::int AS "From70To90",
                count(*) FILTER (WHERE min_ocr_confidence >= 0.9)::int AS "From90",
                count(*) FILTER (WHERE min_ocr_confidence IS NULL)::int AS "NotApplicable"
            FROM po_processor.purchase_order_documents
            WHERE processing_status = 'Processed' AND uploaded_at >= {from} AND uploaded_at < {to} AND archived_at IS NULL
            """).SingleAsync(cancellationToken);

        return new DashboardTrends(
            DateOnly.FromDateTime(from.UtcDateTime),
            DateOnly.FromDateTime(to.UtcDateTime).AddDays(-1),
            uploads.Sum(day => day.Count),
            uploads.Select(day => new DailyCount(day.Day, day.Count)).ToList(),
            decisions.Select(day => new DailyDecisions(day.Day, day.Approved, day.Rejected, day.AutoApproved, day.AutoRejected)).ToList(),
            customers.Select(item => new CustomerVolume(item.CustomerId, item.CustomerId is null ? "Unassigned" : item.CustomerName ?? "Unknown", item.Uploaded, item.Approved, item.Rejected, item.AwaitingAction)).ToList(),
            new OcrConfidenceDistribution(ocr.Below50, ocr.From50To70, ocr.From70To90, ocr.From90, ocr.NotApplicable));
    }

    // SqlQuery maps result columns to these properties by name.
    private sealed class SummaryRow
    {
        public int AwaitingReview { get; set; }

        public int NeedsCorrection { get; set; }

        public int Approved { get; set; }

        public int Rejected { get; set; }

        public int Corrected { get; set; }

        public int InProcessing { get; set; }

        public int ProcessingFailed { get; set; }

        public int IntegrationFailed { get; set; }

        public int UnderOneDay { get; set; }

        public int OneToThreeDays { get; set; }

        public int ThreeToSevenDays { get; set; }

        public int OverSevenDays { get; set; }

        public DateTimeOffset? OldestPendingSince { get; set; }
    }

    private sealed class DayCountRow
    {
        public DateOnly Day { get; set; }

        public int Count { get; set; }
    }

    private sealed class DecisionRow
    {
        public DateOnly Day { get; set; }

        public int Approved { get; set; }

        public int Rejected { get; set; }

        public int AutoApproved { get; set; }

        public int AutoRejected { get; set; }
    }

    private sealed class CustomerRow
    {
        public Guid? CustomerId { get; set; }

        public string? CustomerName { get; set; }

        public int Uploaded { get; set; }

        public int Approved { get; set; }

        public int Rejected { get; set; }

        public int AwaitingAction { get; set; }
    }

    private sealed class OcrRow
    {
        public int Below50 { get; set; }

        public int From50To70 { get; set; }

        public int From70To90 { get; set; }

        public int From90 { get; set; }

        public int NotApplicable { get; set; }
    }
}
