using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.Application.Documents.Serialization;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Document processing endpoints. Stateless extraction (nothing is stored) for Administrators and Approvers
/// (permission <see cref="Permissions.DocumentsExtract"/>).
/// </summary>
[ApiController]
[Route(ApiRoutes.Documents)]
[Produces("application/json")]
[Authorize(Policy = Permissions.DocumentsExtract)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class DocumentsController : ControllerBase
{
    private readonly IDocumentTextExtractionService _extractionService;
    private readonly IPurchaseOrderExtractor _purchaseOrderExtractor;
    private readonly TimeProvider _timeProvider;

    public DocumentsController(
        IDocumentTextExtractionService extractionService,
        IPurchaseOrderExtractor purchaseOrderExtractor,
        TimeProvider timeProvider)
    {
        _extractionService = extractionService;
        _purchaseOrderExtractor = purchaseOrderExtractor;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Extracts the text and word coordinates from every page of a PDF: the embedded text layer, plus local OCR for
    /// scanned (image-based) and mixed-content pages.
    /// </summary>
   
    /// <param name="request">Multipart form with a single <c>file</c> field.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    [HttpPost(ApiRoutes.ExtractText)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<ExtractTextResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ExtractTextResponse>> ExtractText(
        [FromForm] ExtractTextRequest request,
        CancellationToken cancellationToken)
    {
        // [ApiController] has already rejected requests without a file (400).
        var file = request.File!;

        await using var content = file.OpenReadStream();
        var upload = new DocumentUpload(file.FileName, file.ContentType, file.Length, content);

        var result = await _extractionService.ExtractTextAsync(upload, cancellationToken);
        return Ok(result.ToResponse());
    }

    /// <summary>
    /// Extracts a purchase order (header, Phase 5; line items, Phase 6) from a PDF and returns the structured extraction
    /// result: status, purchase order with line items, line-item row provenance, candidates with word-level evidence,
    /// field resolutions, warnings and the consistency validation report.
    /// </summary>
   
    /// <param name="request">Multipart form with a single <c>file</c> field.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    [HttpPost(ApiRoutes.ExtractPurchaseOrder)]
    [AllowAnonymous]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<PurchaseOrderExtractionResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PurchaseOrderExtractionResultDto>> ExtractPurchaseOrder(
        [FromForm] ExtractTextRequest request,
        CancellationToken cancellationToken)
    {
        // [ApiController] has already rejected requests without a file (400).
        var file = request.File!;

        await using var content = file.OpenReadStream();
        var upload = new DocumentUpload(file.FileName, file.ContentType, file.Length, content);

        var extraction = await _extractionService.ExtractTextAsync(upload, cancellationToken);
        var context = PurchaseOrderExtractionContext.FromExtraction(extraction, documentId: null, _timeProvider);
        var result = await _purchaseOrderExtractor.ExtractAsync(context, cancellationToken);

        // Serialised with the Phase 4 contract options rather than the MVC defaults, so this body is byte-for-byte the
        // documented PurchaseOrderExtractionJson format.
        return new JsonResult(PurchaseOrderExtractionJson.ToDto(result), PurchaseOrderExtractionJson.Options);
    }
}

