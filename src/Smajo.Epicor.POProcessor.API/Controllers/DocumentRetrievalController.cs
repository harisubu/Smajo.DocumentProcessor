using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Document retrieval for the review UI (Phase 1E): search and paging, detail with allowed actions and ETag, the
/// original PDF, pages and text of the stored text extraction, the original extraction, the current purchase order
/// with per-field review information, and the candidates of a field. All endpoints are read-only (every role).
/// </summary>
[ApiController]
[Route(ApiRoutes.Documents)]
[Authorize(Policy = Permissions.DocumentsRead)]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class DocumentRetrievalController : ControllerBase
{
    private readonly DocumentRetrievalService _retrieval;

    public DocumentRetrievalController(DocumentRetrievalService retrieval)
    {
        _retrieval = retrieval;
    }

    /// <summary>Searches, filters, sorts and pages the documents (archived documents only with <c>includeArchived</c>).</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<DocumentListItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<DocumentListItem>>> List([FromQuery] DocumentListRequest request, CancellationToken cancellationToken) =>
        Ok(await _retrieval.SearchAsync(request.ToQuery(), cancellationToken));

    /// <summary>
    /// The document with statuses, header summary, stored file, current extraction and the review actions the current
    /// user may perform (<c>allowedActions</c>, <c>actionBlockers</c>). The <c>ETag</c> header is required in
    /// <c>If-Match</c> by later commands; <c>If-None-Match</c> returns 304 when nothing changed.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<DocumentDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentDetail>> Get(Guid id, CancellationToken cancellationToken)
    {
        var detail = await _retrieval.GetDetailAsync(id, cancellationToken);
        return WithETag(detail, detail.ETag);
    }

    /// <summary>
    /// Streams the original PDF unchanged (range requests supported). Displayed inline unless <c>download=true</c>.
    /// </summary>
    [HttpGet("{id:guid}/file")]
    [Produces(MediaTypeNames.Application.Pdf, "application/problem+json")]
    [ProducesResponseType<FileStreamResult>(StatusCodes.Status200OK, MediaTypeNames.Application.Pdf)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFile(Guid id, [FromQuery] bool download, CancellationToken cancellationToken)
    {
        var file = await _retrieval.OpenOriginalPdfAsync(id, cancellationToken);
        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.ContentDisposition = new ContentDispositionHeaderValue(download ? "attachment" : "inline")
        {
            FileNameStar = file.FileName,
        }.ToString();

        // The SHA-256 of the immutable file is a perfect strong validator.
        return File(file.Content, file.ContentType, lastModified: null, entityTag: new EntityTagHeaderValue($"\"{file.Sha256}\""), enableRangeProcessing: true);
    }

    /// <summary>Page list of the stored text extraction (size, rotation, method, word count, classification, OCR status).</summary>
    [HttpGet("{id:guid}/pages")]
    [ProducesResponseType<DocumentPages>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentPages>> GetPages(Guid id, CancellationToken cancellationToken) =>
        Ok(await _retrieval.GetPagesAsync(id, cancellationToken));

    /// <summary>
    /// The stored text extraction (words with coordinates) the evidence refers to; <c>page</c> (repeatable) limits it
    /// to some pages, which keeps responses small for long documents.
    /// </summary>
    [HttpGet("{id:guid}/text")]
    [ProducesResponseType<DocumentText>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentText>> GetText(Guid id, [FromQuery(Name = "page")] int[]? page, CancellationToken cancellationToken) =>
        Ok(await _retrieval.GetTextAsync(id, page, cancellationToken));

    /// <summary>
    /// The original extraction run (never changed by corrections): metadata, engine information and the extraction
    /// result in the documented <c>PurchaseOrderExtractionJson</c> format.
    /// </summary>
    [HttpGet("{id:guid}/extraction")]
    [ProducesResponseType<DocumentExtraction>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentExtraction>> GetExtraction(Guid id, CancellationToken cancellationToken) =>
        new JsonResult(await _retrieval.GetExtractionAsync(id, cancellationToken), PurchaseOrderExtractionJson.Options);

    /// <summary>
    /// The current purchase order (after corrections) and, per field, current and original value, value source,
    /// extraction state, OCR confidence and evidence. Carries the document <c>ETag</c>.
    /// </summary>
    [HttpGet("{id:guid}/purchase-order")]
    [ProducesResponseType<CurrentPurchaseOrder>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CurrentPurchaseOrder>> GetPurchaseOrder(Guid id, CancellationToken cancellationToken)
    {
        var purchaseOrder = await _retrieval.GetPurchaseOrderAsync(id, cancellationToken);
        return WithETag(purchaseOrder, purchaseOrder.ETag);
    }

    /// <summary>
    /// All candidates of one field (for example <c>header.orderDate</c> or <c>lineItems[0].quantity</c>, URL-encoded)
    /// with their decision, evidence and confidences; used to resolve ambiguous fields.
    /// </summary>
    [HttpGet("{id:guid}/fields/{fieldPath}/candidates")]
    [ProducesResponseType<FieldCandidates>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FieldCandidates>> GetCandidates(Guid id, string fieldPath, CancellationToken cancellationToken) =>
        Ok(await _retrieval.GetCandidatesAsync(id, fieldPath, cancellationToken));

    private ActionResult WithETag<T>(T body, string etag)
    {
        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "private, no-cache";
        var ifNoneMatch = Request.GetTypedHeaders().IfNoneMatch;
        if (ifNoneMatch.Any(tag => tag.Tag.Equals(etag, StringComparison.Ordinal)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return Ok(body);
    }
}
