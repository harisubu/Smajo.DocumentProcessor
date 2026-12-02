using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.API.Contracts;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Controllers;

/// <summary>
/// Document intake (Phase 1D): upload a customer PO PDF for asynchronous processing and follow its processing status.
/// The PDF is stored unchanged; OCR and extraction run in the Worker.
/// </summary>
[ApiController]
[Route(ApiRoutes.Documents)]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class DocumentIntakeController : ControllerBase
{
    private readonly DocumentIntakeService _intake;

    public DocumentIntakeController(DocumentIntakeService intake)
    {
        _intake = intake;
    }

    /// <summary>
    /// Uploads a PDF. Returns 202 with the document id; poll <c>GET /api/documents/{id}/processing</c>. A byte-identical
    /// earlier upload is reported in <c>duplicateOfDocumentIds</c> but not rejected.
    /// </summary>
    /// <param name="request">Multipart form with a single <c>file</c> field.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    [HttpPost]
    [Authorize(Policy = Permissions.DocumentsUpload)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<DocumentUploadResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<DocumentUploadResponse>> Upload([FromForm] ExtractTextRequest request, CancellationToken cancellationToken)
    {
        var file = request.File!;
        await using var content = file.OpenReadStream();
        var result = await _intake.UploadAsync(new DocumentUpload(file.FileName, file.ContentType, file.Length, content), cancellationToken);
        return AcceptedAtAction(nameof(GetProcessing), new { id = result.DocumentId }, DocumentUploadResponse.From(result));
    }

    /// <summary>The processing state of a document (Queued, Processing, Processed or ProcessingFailed).</summary>
    [HttpGet("{id:guid}/processing")]
    [Authorize(Policy = Permissions.DocumentsRead)]
    [ProducesResponseType<DocumentProcessingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentProcessingResponse>> GetProcessing(Guid id, CancellationToken cancellationToken) =>
        Ok(DocumentProcessingResponse.From(await _intake.GetProcessingStateAsync(id, cancellationToken)));
}
