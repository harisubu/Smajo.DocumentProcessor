using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// The outcome of extracting text from an uploaded document.
/// </summary>
/// <param name="FileName">Sanitised file name for display.</param>
/// <param name="Document">The extracted pages, words, images and geometry (facts).</param>
/// <param name="Classification">Per-page and document-level content classification (interpretation).</param>
public sealed record DocumentTextExtractionResult(string FileName, ExtractedDocument Document, DocumentClassification Classification);
