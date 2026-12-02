using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Classifies the content of a single extracted page from its words, images and vector graphics.
/// </summary>
/// <remarks>
/// Implementations work on the normalised extraction model only. They must not depend on a PDF library, so the
/// same classifier can run on any extractor's output.
/// </remarks>
public interface IPdfPageClassifier
{
    /// <summary>Classifies <paramref name="page"/>; the result carries the rule applied and the evidence used.</summary>
    PageClassification Classify(ExtractedPage page);
}
