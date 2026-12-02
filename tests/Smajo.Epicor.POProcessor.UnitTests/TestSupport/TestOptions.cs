using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Documents;

namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

internal static class TestOptions
{
    public static IOptions<DocumentProcessingOptions> DocumentProcessing(Action<DocumentProcessingOptions>? configure = null)
    {
        var options = new DocumentProcessingOptions
        {
            AllowedExtensions = [.. DocumentProcessingOptions.DefaultAllowedExtensions],
            AllowedContentTypes = [.. DocumentProcessingOptions.DefaultAllowedContentTypes],
        };

        configure?.Invoke(options);
        return Options.Create(options);
    }
}
