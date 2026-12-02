using Smajo.Epicor.POProcessor.Application.Exceptions;

namespace Smajo.Epicor.POProcessor.Application.Dashboard;

// Phase 1G-1 dashboard. Workload counts describe the current state (archived documents excluded); trends cover a
// period of whole UTC days. OCR confidence is the lowest field confidence of a document; documents read from the PDF
// text layer have none and are counted as "not applicable" (risk R9).

/// <summary>Current workload.</summary>
public sealed record DashboardSummary(
    DateTimeOffset GeneratedAt,
    int AwaitingReview,
    int NeedsCorrection,
    int AwaitingAction,
    int Approved,
    int Rejected,
    int Corrected,
    int InProcessing,
    int ProcessingFailed,
    int IntegrationFailed,
    PendingByAge PendingByAge,
    DateTimeOffset? OldestPendingSince);

/// <summary>Documents awaiting action (PendingReview, NeedsCorrection) by time since their last status change.</summary>
public sealed record PendingByAge(int UnderOneDay, int OneToThreeDays, int ThreeToSevenDays, int OverSevenDays);

public sealed record DailyCount(DateOnly Day, int Count);

public sealed record DailyDecisions(DateOnly Day, int Approved, int Rejected, int AutoApproved, int AutoRejected);

/// <summary>Documents uploaded in the period per customer; <c>CustomerId</c> null is "Unassigned".</summary>
public sealed record CustomerVolume(Guid? CustomerId, string CustomerName, int Uploaded, int Approved, int Rejected, int AwaitingAction);

/// <summary>Processed documents of the period by lowest OCR confidence; <c>NotApplicable</c> = PDF text, no OCR.</summary>
public sealed record OcrConfidenceDistribution(int Below50, int From50To70, int From70To90, int From90, int NotApplicable);

public sealed record DashboardTrends(
    DateOnly From,
    DateOnly To,
    int Uploaded,
    IReadOnlyList<DailyCount> UploadsByDay,
    IReadOnlyList<DailyDecisions> DecisionsByDay,
    IReadOnlyList<CustomerVolume> ByCustomer,
    OcrConfidenceDistribution OcrConfidence);

public interface IDashboardQueries
{
    Task<DashboardSummary> GetSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Trends for <c>[from, to)</c> (UTC instants of whole days).</summary>
    Task<DashboardTrends> GetTrendsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}

public sealed class DashboardService
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;

    private readonly IDashboardQueries _queries;
    private readonly TimeProvider _timeProvider;

    public DashboardService(IDashboardQueries queries, TimeProvider timeProvider)
    {
        _queries = queries;
        _timeProvider = timeProvider;
    }

    public Task<DashboardSummary> GetSummaryAsync(CancellationToken cancellationToken) =>
        _queries.GetSummaryAsync(_timeProvider.GetUtcNow(), cancellationToken);

    /// <summary>The last <paramref name="days"/> UTC days including today, or the inclusive range <paramref name="from"/>–<paramref name="to"/>.</summary>
    public Task<DashboardTrends> GetTrendsAsync(DateOnly? from, DateOnly? to, int? days, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var last = to ?? today;
        var first = from ?? last.AddDays(-((days ?? DefaultDays) - 1));
        if (days is < 1 or > MaxDays || first > last || last.DayNumber - first.DayNumber + 1 > MaxDays)
        {
            throw new InvalidRequestException($"The period must cover 1 to {MaxDays} days (from ≤ to).");
        }

        return _queries.GetTrendsAsync(Start(first), Start(last.AddDays(1)), cancellationToken);
    }

    private static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
