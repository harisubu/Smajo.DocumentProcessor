using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.Integration;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Sales Order integration monitoring (Phase 1H, every role) and manual retry of failed jobs (Administrators). Jobs are
/// written by approvals when <c>Integration:Enabled</c> is set and sent by the Worker; no Epicor connectivity yet.
/// </summary>
[ApiController]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class IntegrationController : ControllerBase
{
    private readonly IntegrationService _integration;

    public IntegrationController(IntegrationService integration)
    {
        _integration = integration;
    }

    /// <summary>Integration jobs, newest first; filter by <c>status</c> (Pending, Running, Succeeded, Failed).</summary>
    [HttpGet("api/integration/jobs")]
    [Authorize(Policy = Permissions.IntegrationRead)]
    [ProducesResponseType<PagedResult<IntegrationJobView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<IntegrationJobView>>> List(
        [FromQuery] IntegrationJobStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _integration.ListAsync(status, null, page, pageSize, cancellationToken));

    /// <summary>A job with all its attempts.</summary>
    [HttpGet("api/integration/jobs/{id:long}")]
    [Authorize(Policy = Permissions.IntegrationRead)]
    [ProducesResponseType<IntegrationJobView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IntegrationJobView>> Get(long id, CancellationToken cancellationToken) =>
        Ok(await _integration.GetAsync(id, cancellationToken));

    /// <summary>Queues a failed job again with a fresh set of attempts (for example after the customer's Epicor reference was maintained).</summary>
    [HttpPost("api/integration/jobs/{id:long}/retry")]
    [Authorize(Policy = Permissions.IntegrationRetry)]
    [ProducesResponseType<IntegrationJobView>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IntegrationJobView>> Retry(long id, CancellationToken cancellationToken) =>
        Ok(await _integration.RetryAsync(id, cancellationToken));

    /// <summary>The integration jobs of a document (normally one per approval), newest first.</summary>
    [HttpGet("api/documents/{documentId:guid}/integration")]
    [Authorize(Policy = Permissions.IntegrationRead)]
    [ProducesResponseType<PagedResult<IntegrationJobView>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<IntegrationJobView>>> DocumentJobs(Guid documentId, CancellationToken cancellationToken) =>
        Ok(await _integration.ListAsync(null, documentId, 1, IntegrationService.MaxPageSize, cancellationToken));
}
