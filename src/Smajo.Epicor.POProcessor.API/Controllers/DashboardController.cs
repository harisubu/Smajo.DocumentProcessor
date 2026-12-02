using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Dashboard;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>Dashboard figures (Phase 1G-1, every role). Days are UTC calendar days.</summary>
[ApiController]
[Route("api/dashboard")]
[Authorize(Policy = Permissions.DashboardRead)]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class DashboardController : ControllerBase
{
    private readonly DashboardService _dashboard;

    public DashboardController(DashboardService dashboard)
    {
        _dashboard = dashboard;
    }

    /// <summary>
    /// Current workload: awaiting review, needs correction, approved, rejected, corrected, in processing, processing
    /// and integration failures, and documents awaiting action by age.
    /// </summary>
    [HttpGet("summary")]
    [ProducesResponseType<DashboardSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardSummary>> Summary(CancellationToken cancellationToken) =>
        Ok(await _dashboard.GetSummaryAsync(cancellationToken));

    /// <summary>
    /// Trends of a period (default: the last 30 days including today; or <c>from</c>/<c>to</c>, inclusive, max 366
    /// days): uploads per day, decisions per day (manual and automatic), volume per customer incl. "Unassigned", and
    /// the OCR-confidence distribution incl. "not applicable" (PDF text).
    /// </summary>
    [HttpGet("trends")]
    [ProducesResponseType<DashboardTrends>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DashboardTrends>> Trends([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? days, CancellationToken cancellationToken) =>
        Ok(await _dashboard.GetTrendsAsync(from, to, days, cancellationToken));
}
