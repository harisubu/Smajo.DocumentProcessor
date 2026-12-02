using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application;
using Smajo.Epicor.POProcessor.Application.Classification;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>
/// The classification thresholds are configuration, validated at startup, and the shipped appsettings match the
/// documented defaults.
/// </summary>
public sealed class PageClassificationOptionsTests
{
    [Fact]
    public void ConfiguredValues_AreBound()
    {
        var options = Resolve(new()
        {
            ["PageClassification:MinimumWordCount"] = "5",
            ["PageClassification:MinimumCharacterCount"] = "40",
            ["PageClassification:MixedContentMinimumCharacterCount"] = "150",
            ["PageClassification:SignificantImageCoverageRatio"] = "0.2",
            ["PageClassification:FullPageImageCoverageRatio"] = "0.8",
        });

        Assert.Equal(5, options.MinimumWordCount);
        Assert.Equal(40, options.MinimumCharacterCount);
        Assert.Equal(150, options.MixedContentMinimumCharacterCount);
        Assert.Equal(0.2, options.SignificantImageCoverageRatio);
        Assert.Equal(0.8, options.FullPageImageCoverageRatio);
    }

    [Theory]
    [InlineData("MinimumWordCount", "0")]
    [InlineData("MinimumCharacterCount", "0")]
    [InlineData("MixedContentMinimumCharacterCount", "5")] // below MinimumCharacterCount (20)
    [InlineData("SignificantImageCoverageRatio", "0")]
    [InlineData("SignificantImageCoverageRatio", "0.8")] // not below the full-page ratio (0.7)
    [InlineData("FullPageImageCoverageRatio", "1.5")]
    public void InvalidValues_AreRejected(string key, string value)
    {
        Assert.Throws<OptionsValidationException>(() => Resolve(new() { [$"PageClassification:{key}"] = value }));
    }

    [Theory]
    [InlineData("Smajo.Epicor.POProcessor.API")]
    [InlineData("Smajo.Epicor.POProcessor.Worker")]
    public void ShippedAppSettings_MatchDocumentedDefaults(string project)
    {
        var path = Path.Combine(RepositoryRoot(), "src", project, "appsettings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var section = json.RootElement.GetProperty("PageClassification");

        Assert.Equal(PageClassificationOptions.DefaultMinimumWordCount, section.GetProperty("MinimumWordCount").GetInt32());
        Assert.Equal(PageClassificationOptions.DefaultMinimumCharacterCount, section.GetProperty("MinimumCharacterCount").GetInt32());
        Assert.Equal(PageClassificationOptions.DefaultMixedContentMinimumCharacterCount, section.GetProperty("MixedContentMinimumCharacterCount").GetInt32());
        Assert.Equal(PageClassificationOptions.DefaultSignificantImageCoverageRatio, section.GetProperty("SignificantImageCoverageRatio").GetDouble());
        Assert.Equal(PageClassificationOptions.DefaultFullPageImageCoverageRatio, section.GetProperty("FullPageImageCoverageRatio").GetDouble());
    }

    private static PageClassificationOptions Resolve(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddApplication(configuration).BuildServiceProvider();
        return services.GetRequiredService<IOptions<PageClassificationOptions>>().Value;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Smajo.Epicor.POProcessor.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
