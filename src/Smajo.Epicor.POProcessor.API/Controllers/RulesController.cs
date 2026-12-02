using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.Rules;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Customer rules (Phase 1G-2, Administrators): auto-approve / auto-reject per customer with declarative conditions,
/// versions with effective periods, shadow mode and dry runs. Rules run once, right after processing, and only for
/// documents whose customer was identified; guard rails stop every automatic action on uncertain data.
/// </summary>
[ApiController]
[Route("api/rules")]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class RulesController : ControllerBase
{
    private readonly RuleAdministrationService _rules;

    public RulesController(RuleAdministrationService rules)
    {
        _rules = rules;
    }

    [HttpGet]
    [Authorize(Policy = Permissions.RulesManage)]
    [ProducesResponseType<PagedResult<RuleSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<RuleSummary>>> List([FromQuery] Guid? customerId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _rules.ListAsync(customerId, page, pageSize, cancellationToken));

    /// <summary>A rule with all its versions.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.RulesManage)]
    [ProducesResponseType<RuleDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RuleDetail>> Get(Guid id, CancellationToken cancellationToken) =>
        WithETag(await _rules.GetAsync(id, cancellationToken));

    /// <summary>
    /// Creates a rule and its version 1. Default mode is <c>Shadow</c> (evaluated and recorded, never acting);
    /// switch to <c>Active</c> after checking evaluations or a simulation.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.RulesManage)]
    [Consumes("application/json")]
    [ProducesResponseType<RuleDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<RuleDetail>> Create([FromBody] RuleInput request, CancellationToken cancellationToken)
    {
        var rule = await _rules.CreateAsync(request, cancellationToken);
        Response.Headers.ETag = rule.ETag;
        return CreatedAtAction(nameof(Get), new { id = rule.Id }, rule);
    }

    /// <summary>Changes name, mode (Active/Shadow), priority or enabled flag. Optional <c>If-Match</c> (412).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.RulesManage)]
    [Consumes("application/json")]
    [ProducesResponseType<RuleDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<ActionResult<RuleDetail>> Update(Guid id, [FromBody] RuleUpdate request, CancellationToken cancellationToken) =>
        WithETag(await _rules.UpdateAsync(id, ExpectedVersion(), request, cancellationToken));

    /// <summary>Adds a new version (conditions, rejection reason, effective period). Earlier versions stay unchanged.</summary>
    [HttpPost("{id:guid}/versions")]
    [Authorize(Policy = Permissions.RulesManage)]
    [Consumes("application/json")]
    [ProducesResponseType<RuleDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RuleDetail>> AddVersion(Guid id, [FromBody] RuleVersionInput request, CancellationToken cancellationToken) =>
        WithETag(await _rules.AddVersionAsync(id, request, cancellationToken));

    /// <summary>
    /// Dry run of a version (default: the latest) over the customer's documents processed in the last <c>days</c>
    /// (default 30, at most 500 documents), with their values at processing time. Nothing is changed.
    /// </summary>
    [HttpPost("{id:guid}/simulate")]
    [Authorize(Policy = Permissions.RulesManage)]
    [ProducesResponseType<RuleSimulation>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RuleSimulation>> Simulate(Guid id, [FromQuery] Guid? versionId, [FromQuery] int? days, CancellationToken cancellationToken) =>
        Ok(await _rules.SimulateAsync(id, versionId, days, cancellationToken));

    /// <summary>Recorded evaluations of the rule (newest first).</summary>
    [HttpGet("{id:guid}/evaluations")]
    [Authorize(Policy = Permissions.RulesManage)]
    [ProducesResponseType<PagedResult<RuleEvaluationView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<RuleEvaluationView>>> RuleEvaluations(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _rules.GetEvaluationsAsync(id, null, page, pageSize, cancellationToken));

    /// <summary>How the customer rules decided on a document (every role).</summary>
    [HttpGet("/api/documents/{documentId:guid}/rule-evaluations")]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<PagedResult<RuleEvaluationView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<RuleEvaluationView>>> DocumentEvaluations(Guid documentId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _rules.GetEvaluationsAsync(null, documentId, page, pageSize, cancellationToken));

    private ActionResult<RuleDetail> WithETag(RuleDetail rule)
    {
        Response.Headers.ETag = rule.ETag;
        return Ok(rule);
    }

    private uint? ExpectedVersion()
    {
        var header = Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
        {
            return null;
        }

        return uint.TryParse(header.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : throw new ConcurrencyConflictException();
    }
}
