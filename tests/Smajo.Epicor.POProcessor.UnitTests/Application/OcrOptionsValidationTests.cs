using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>Rendering and OCR options are bound and validated at startup; shipped settings match the defaults.</summary>
public sealed class OcrOptionsValidationTests
{
    [Fact]
    public void Defaults_AreValid()
    {
        var rendering = Resolve<PageRenderingOptions>([]);
        var ocr = Resolve<OcrProcessingOptions>([]);

        Assert.Equal(300, rendering.Dpi);
        Assert.Equal(RasterPixelFormat.Gray8, rendering.PixelFormat);
        Assert.True(ocr.Enabled);
        Assert.Equal([PageContentType.ImageBased, PageContentType.MixedContent], ocr.PageContentTypes);
    }

    [Fact]
    public void ConfiguredValues_AreBound()
    {
        var rendering = Resolve<PageRenderingOptions>(new() { ["PdfRendering:Dpi"] = "200", ["PdfRendering:PixelFormat"] = "Bgra32" });
        var ocr = Resolve<OcrProcessingOptions>(new() { ["Ocr:PageContentTypes:0"] = "Unknown", ["Ocr:MaxConcurrentPages"] = "4" });

        Assert.Equal(200, rendering.Dpi);
        Assert.Equal(RasterPixelFormat.Bgra32, rendering.PixelFormat);
        Assert.Equal([PageContentType.Unknown], ocr.PageContentTypes);
        Assert.Equal(4, ocr.MaxConcurrentPages);
    }

    [Theory]
    [InlineData("PdfRendering:Dpi", "50")]
    [InlineData("PdfRendering:Dpi", "5000")]
    [InlineData("PdfRendering:MinimumDpi", "400")] // above Dpi
    [InlineData("PdfRendering:MaxPageWidthPixels", "0")]
    [InlineData("PdfRendering:MaxPageHeightPixels", "40000")]
    [InlineData("PdfRendering:MaxPixelsPerPage", "0")]
    [InlineData("PdfRendering:MaxPixelsPerDocument", "1000")] // below MaxPixelsPerPage
    [InlineData("PdfRendering:RenderTimeoutSeconds", "0")]
    public void InvalidRenderingValues_AreRejected(string key, string value)
    {
        Assert.Throws<OptionsValidationException>(() => Resolve<PageRenderingOptions>(new() { [key] = value }));
    }

    [Theory]
    [InlineData("Ocr:PageContentTypes:0", "TextBased")]
    [InlineData("Ocr:MinimumWordConfidence", "1.5")]
    [InlineData("Ocr:MaxConcurrentPages", "0")]
    [InlineData("Ocr:DuplicateMinimumOverlapRatio", "0")]
    [InlineData("Ocr:DuplicateMinimumTextSimilarity", "1.1")]
    [InlineData("Ocr:PageSizeTolerancePoints", "-1")]
    public void InvalidOcrValues_AreRejected(string key, string value)
    {
        Assert.Throws<OptionsValidationException>(() => Resolve<OcrProcessingOptions>(new() { [key] = value }));
    }

    [Theory]
    [InlineData("Smajo.Epicor.POProcessor.API")]
    [InlineData("Smajo.Epicor.POProcessor.Worker")]
    public void ShippedAppSettings_MatchTheDefaults(string project)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", project, "appsettings.json")));
        var rendering = json.RootElement.GetProperty("PdfRendering");
        var ocr = json.RootElement.GetProperty("Ocr");
        var tesseract = json.RootElement.GetProperty("Tesseract");

        Assert.Equal(PageRenderingOptions.DefaultDpi, rendering.GetProperty("Dpi").GetInt32());
        Assert.Equal(PageRenderingOptions.DefaultMinimumDpi, rendering.GetProperty("MinimumDpi").GetInt32());
        Assert.Equal(PageRenderingOptions.DefaultMaxPixelsPerPage, rendering.GetProperty("MaxPixelsPerPage").GetInt64());
        Assert.Equal(PageRenderingOptions.DefaultMaxPixelsPerDocument, rendering.GetProperty("MaxPixelsPerDocument").GetInt64());
        Assert.Equal(PageRenderingOptions.DefaultRenderTimeoutSeconds, rendering.GetProperty("RenderTimeoutSeconds").GetInt32());
        Assert.Equal(OcrProcessingOptions.DefaultMaxConcurrentPages, ocr.GetProperty("MaxConcurrentPages").GetInt32());
        Assert.Equal(OcrProcessingOptions.DefaultDuplicateMinimumOverlapRatio, ocr.GetProperty("DuplicateMinimumOverlapRatio").GetDouble());
        Assert.Equal(OcrProcessingOptions.DefaultDuplicateMinimumTextSimilarity, ocr.GetProperty("DuplicateMinimumTextSimilarity").GetDouble());
        Assert.Equal("eng", tesseract.GetProperty("Languages").GetString());
        Assert.Equal("tessdata", tesseract.GetProperty("DataPath").GetString());
    }

    private static T Resolve<T>(Dictionary<string, string?> values)
        where T : class
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddApplication(configuration).BuildServiceProvider();
        return services.GetRequiredService<IOptions<T>>().Value;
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
