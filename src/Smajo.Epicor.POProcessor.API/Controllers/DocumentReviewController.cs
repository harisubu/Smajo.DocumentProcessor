using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.Documents.Review;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Review workflow (Phase 1F): corrections, request correction, approve, reject, manual customer assignment, and the
/// correction, status and audit history. Every command requires the document's ETag in <c>If-Match</c> (428 without,
/// 412 when the document changed) and returns the updated document detail with its new ETag.
/// </summary>
[ApiController]
[Route(ApiRoutes.Documents)]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class DocumentReviewController : ControllerBase
{
    private readonly ReviewService _review;
    private readonly ReviewHistoryService _history;
    private readonly DocumentRetrievalService _retrieval;

    public DocumentReviewController(ReviewService review, ReviewHistoryService history, DocumentRetrievalService retrieval)
    {
        _review = review;
        _history = history;
        _retrieval = retrieval;
    }

    /// <summary>
    /// Corrects one or more fields (mandatory comment): by <c>value</c> (null clears the field) or by choosing a
    /// <c>candidateId</c>. Header and party fields only; line items are read-only (D12). The document returns to PendingReview.
    /// </summary>
    [HttpPost("{id:guid}/corrections")]
    [Authorize(Policy = Permissions.DocumentsCorrect)]
    [Consumes("application/json")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<DocumentDetail>> Correct(Guid id, [FromBody] CorrectionBatchRequest request, CancellationToken cancellationToken)
    {
        await _review.CorrectAsync(id, ExpectedVersion(), request.ToInputs(), request.Comment, cancellationToken);
        return await DetailAsync(id, cancellationToken);
    }

    /// <summary>Sends a PendingReview document back for correction (mandatory comment).</summary>
    [HttpPost("{id:guid}/request-correction")]
    [Authorize(Policy = Permissions.DocumentsApprove)]
    [Consumes("application/json")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<DocumentDetail>> RequestCorrection(Guid id, [FromBody] ReviewCommentRequest request, CancellationToken cancellationToken)
    {
        await _review.RequestCorrectionAsync(id, ExpectedVersion(), request.Comment, cancellationToken);
        return await DetailAsync(id, cancellationToken);
    }

    /// <summary>
    /// Approves a PendingReview document (optional comment) and freezes the approved snapshot. 409 when the customer
    /// PO number is missing or ambiguous or the same customer PO is already approved (<c>relatedDocumentId</c>); 403
    /// under four-eyes when the user corrected the document.
    /// </summary>
    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = Permissions.DocumentsApprove)]
    [Consumes("application/json")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<DocumentDetail>> Approve(Guid id, [FromBody] ReviewCommentRequest? request, CancellationToken cancellationToken)
    {
        await _review.ApproveAsync(id, ExpectedVersion(), request?.Comment, cancellationToken);
        return await DetailAsync(id, cancellationToken);
    }

    /// <summary>Rejects a PendingReview or NeedsCorrection document (mandatory comment).</summary>
    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = Permissions.DocumentsReject)]
    [Consumes("application/json")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<DocumentDetail>> Reject(Guid id, [FromBody] ReviewCommentRequest request, CancellationToken cancellationToken)
    {
        await _review.RejectAsync(id, ExpectedVersion(), request.Comment, cancellationToken);
        return await DetailAsync(id, cancellationToken);
    }

    /// <summary>Assigns the customer manually (mandatory comment) while the document is under review.</summary>
    [HttpPut("{id:guid}/party")]
    [Authorize(Policy = Permissions.DocumentsCorrect)]
    [Consumes("application/json")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    public async Task<ActionResult<DocumentDetail>> AssignParty(Guid id, [FromBody] AssignCustomerRequest request, CancellationToken cancellationToken)
    {
        await _review.AssignCustomerAsync(id, ExpectedVersion(), request.CustomerId, request.Comment, cancellationToken);
        return await DetailAsync(id, cancellationToken);
    }

    /// <summary>Every recorded correction (original, previous and corrected value, comment, user, time), oldest first.</summary>
    [HttpGet("{id:guid}/corrections")]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<IReadOnlyList<CorrectionEntry>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<CorrectionEntry>>> GetCorrections(Guid id, CancellationToken cancellationToken) =>
        Ok(await _history.GetCorrectionsAsync(id, cancellationToken));

    /// <summary>Status history of all dimensions (processing, review, integration), oldest first.</summary>
    [HttpGet("{id:guid}/history")]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<IReadOnlyList<StatusTransitionEntry>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<StatusTransitionEntry>>> GetHistory(Guid id, CancellationToken cancellationToken) =>
        Ok(await _history.GetTransitionsAsync(id, cancellationToken));

    /// <summary>Audit events of the document, newest first (paged).</summary>
    [HttpGet("{id:guid}/audit")]
    [Authorize(Policy = Permissions.AuditRead)]
    [ProducesResponseType<PagedResult<AuditEventView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AuditEventView>>> GetAudit(Guid id, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _history.GetAuditEventsAsync(new AuditEventQuery { DocumentId = id, Page = page, PageSize = pageSize }, cancellationToken));

    /// <summary>All audit events, newest first, filtered and paged.</summary>
    [HttpGet("/api/audit-events")]
    [Authorize(Policy = Permissions.AuditRead)]
    [ProducesResponseType<PagedResult<AuditEventView>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AuditEventView>>> ListAuditEvents([FromQuery] AuditEventListRequest request, CancellationToken cancellationToken) =>
        Ok(await _history.GetAuditEventsAsync(request.ToQuery(), cancellationToken));

    private async Task<ActionResult<DocumentDetail>> DetailAsync(Guid id, CancellationToken cancellationToken)
    {
        var detail = await _retrieval.GetDetailAsync(id, cancellationToken);
        Response.Headers.ETag = detail.ETag;
        return Ok(detail);
    }

    /// <summary>Parses <c>If-Match: "123"</c> (or weak <c>W/"123"</c>); missing → null (428), malformed → 412.</summary>
    private uint? ExpectedVersion()
    {
        var header = Request.Headers.IfMatch.ToString().Trim();
        if (header.Length == 0)
        {
            return null;
        }

        if (header.StartsWith("W/", StringComparison.Ordinal))
        {
            header = header[2..];
        }

        return uint.TryParse(header.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : throw new ConcurrencyConflictException();
    }
}
