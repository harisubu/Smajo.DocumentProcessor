using System.ComponentModel.DataAnnotations;

namespace Smajo.Epicor.POProcessor.API.Contracts;

/// <summary>
/// Multipart form request for <c>POST /api/documents/extract-text</c>.
/// </summary>
public sealed class ExtractTextRequest
{
    /// <summary>The PDF document to extract text from (form field name <c>file</c>).</summary>
    [Required]
    public IFormFile? File { get; set; }
}
