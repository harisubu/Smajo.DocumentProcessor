using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

public sealed class RenderSizeCalculatorTests
{
    [Theory]
    [InlineData(595, 842, 300, 2479, 3508)] // A4 portrait
    [InlineData(842, 595, 300, 3508, 2479)] // A4 landscape
    [InlineData(612, 792, 300, 2550, 3300)] // US Letter
    [InlineData(595, 842, 150, 1239, 1754)]
    [InlineData(595, 842, 72, 595, 842)]
    public void WithinLimits_UsesTheConfiguredDpi(double width, double height, int dpi, int expectedWidth, int expectedHeight)
    {
        var size = RenderSizeCalculator.Calculate(width, height, new PageRenderingOptions { Dpi = dpi });

        Assert.Equal(expectedWidth, size.PixelWidth);
        Assert.Equal(expectedHeight, size.PixelHeight);
        Assert.Equal(dpi, size.Dpi, 9);
    }

    [Fact]
    public void WidthLimit_ReducesTheDpiProportionally()
    {
        var options = new PageRenderingOptions { MaxPageWidthPixels = 2000 };

        var size = RenderSizeCalculator.Calculate(595, 842, options);

        Assert.Equal(2000, size.PixelWidth);
        Assert.Equal(2000d / 595 * 72, size.Dpi, 6);
        Assert.Equal(Math.Floor(842 * size.Dpi / 72), size.PixelHeight);
    }

    [Fact]
    public void PixelLimit_KeepsTheBitmapWithinMaxPixelsPerPage()
    {
        var options = new PageRenderingOptions { MaxPixelsPerPage = 4_000_000 };

        var size = RenderSizeCalculator.Calculate(595, 842, options);

        Assert.True(size.PixelCount <= 4_000_000);
        Assert.True(size.Dpi is < 300 and >= 150);
    }

    [Fact]
    public void PageNeedingLessThanMinimumDpi_IsTooLarge()
    {
        var options = new PageRenderingOptions { MaxPageWidthPixels = 1000, MinimumDpi = 150 };

        var exception = Assert.Throws<OcrProcessingException>(() => RenderSizeCalculator.Calculate(595, 842, options));

        Assert.Equal(OcrErrorCode.PageTooLarge, exception.Error);
    }

    [Fact]
    public void ConfiguredDpiBelowMinimum_IsNotTreatedAsOversized()
    {
        var size = RenderSizeCalculator.Calculate(595, 842, new PageRenderingOptions { Dpi = 100, MinimumDpi = 150 });

        Assert.Equal(100, size.Dpi);
    }

    [Theory]
    [InlineData(0, 842)]
    [InlineData(595, -1)]
    [InlineData(double.NaN, 842)]
    public void NonPositivePageSize_IsRejected(double width, double height)
    {
        var exception = Assert.Throws<OcrProcessingException>(() => RenderSizeCalculator.Calculate(width, height, new PageRenderingOptions()));

        Assert.Equal(OcrErrorCode.RenderingFailed, exception.Error);
    }
}
