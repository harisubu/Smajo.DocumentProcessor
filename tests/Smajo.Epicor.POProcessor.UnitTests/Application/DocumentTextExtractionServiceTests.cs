using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;
using Smajo.Epicor.POProcessor.Infrastructure.Storage;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>
/// Exercises the full use case with the real PdfPig extractor and file-system temporary storage.
/// </summary>
public sealed class DocumentTextExtractionServiceTests : IDisposable
{
    private const string PdfContentType = "application/pdf";

    private readonly TemporaryDirectory _storage = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExtractTextAsync_ValidPdf_ReturnsResultAndDeletesTemporaryFile()
    {
        var service = CreateService();

        var result = await service.ExtractTextAsync(Upload("order.pdf", TestPdfFactory.SamplePurchaseOrder()), CancellationToken);

        Assert.Equal("order.pdf", result.FileName);
        Assert.Equal(1, result.Document.PageCount);
        Assert.Contains("TEST-0001", result.Document.Pages[0].Text);
        Assert.Empty(_storage.Files());
    }

    [Fact]
    public async Task ExtractTextAsync_NonPdfContentWithPdfName_ThrowsAndDeletesTemporaryFile()
    {
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<DocumentValidationException>(
            () => service.ExtractTextAsync(Upload("order.pdf", TestPdfFactory.NotAPdf()), CancellationToken));

        Assert.Equal(DocumentValidationError.InvalidFileSignature, exception.Error);
        Assert.Empty(_storage.Files());
    }

    [Fact]
    public async Task ExtractTextAsync_CorruptedPdf_ThrowsAndDeletesTemporaryFile()
    {
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => service.ExtractTextAsync(Upload("order.pdf", TestPdfFactory.Corrupted()), CancellationToken));

        Assert.Equal(PdfExtractionError.InvalidPdf, exception.Error);
        Assert.Empty(_storage.Files());
    }

    [Fact]
    public async Task ExtractTextAsync_ContentLargerThanDeclared_EnforcesActualSize()
    {
        var pdf = TestPdfFactory.SamplePurchaseOrder();
        var service = CreateService(options => options.MaxFileSizeBytes = pdf.Length - 1);

        // The declared length lies: it claims to be within the limit.
        var upload = new DocumentUpload("order.pdf", PdfContentType, Length: 10, new MemoryStream(pdf));

        var exception = await Assert.ThrowsAsync<DocumentValidationException>(
            () => service.ExtractTextAsync(upload, CancellationToken));

        Assert.Equal(DocumentValidationError.FileTooLarge, exception.Error);
        Assert.Empty(_storage.Files());
    }

    [Fact]
    public async Task ExtractTextAsync_ExtractionExceedsTimeLimit_ThrowsProcessingTimeout()
    {
        var service = CreateService(options => options.ProcessingTimeoutSeconds = 1, new NeverCompletingExtractor());

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => service.ExtractTextAsync(Upload("order.pdf", TestPdfFactory.SamplePurchaseOrder()), CancellationToken));

        Assert.Equal(PdfExtractionError.ProcessingTimeout, exception.Error);
        Assert.Empty(_storage.Files());
    }

    [Fact]
    public async Task ExtractTextAsync_CallerCancels_ThrowsOperationCanceledAndDeletesTemporaryFile()
    {
        using var cancellation = new CancellationTokenSource();
        var service = CreateService(extractor: new NeverCompletingExtractor(onStarted: cancellation.Cancel));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExtractTextAsync(Upload("order.pdf", TestPdfFactory.SamplePurchaseOrder()), cancellation.Token));

        Assert.Empty(_storage.Files());
    }

    public void Dispose() => _storage.Dispose();

    private static DocumentUpload Upload(string fileName, byte[] content) =>
        new(fileName, PdfContentType, content.Length, new MemoryStream(content));

    private DocumentTextExtractionService CreateService(
        Action<DocumentProcessingOptions>? configure = null,
        IPdfTextExtractor? extractor = null)
    {
        var options = TestOptions.DocumentProcessing(configure);
        var store = new FileSystemTemporaryFileStore(
            Options.Create(new TemporaryStorageOptions { RootPath = _storage.Path }),
            NullLogger<FileSystemTemporaryFileStore>.Instance);

        extractor ??= TestComponents.CreateExtractor(configure);

        return new DocumentTextExtractionService(
            new PdfUploadValidator(options),
            store,
            extractor,
            TestComponents.CreateClassifier(),
            TestComponents.NoOcr,
            options,
            NullLogger<DocumentTextExtractionService>.Instance);
    }

    /// <summary>Simulates a long-running extraction that only ends when cancelled.</summary>
    private sealed class NeverCompletingExtractor(Action? onStarted = null) : IPdfTextExtractor
    {
        public async Task<ExtractedDocument> ExtractAsync(string filePath, CancellationToken cancellationToken)
        {
            onStarted?.Invoke();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
