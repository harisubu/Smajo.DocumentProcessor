using System.Text;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

public sealed class PdfUploadValidatorTests
{
    private const long MaxFileSize = 1_000;

    private readonly PdfUploadValidator _validator =
        new(TestOptions.DocumentProcessing(options => options.MaxFileSizeBytes = MaxFileSize));

    [Theory]
    [InlineData("order.pdf", "application/pdf")]
    [InlineData("ORDER.PDF", "APPLICATION/PDF")]
    [InlineData("order.pdf", "application/pdf; charset=binary")]
    public void ValidateMetadata_AcceptablePdf_ReturnsFileName(string fileName, string contentType)
    {
        var name = _validator.ValidateMetadata(Upload(fileName, contentType, length: 10));

        Assert.Equal(fileName, name);
    }

    [Theory]
    [InlineData("order.docx", DocumentValidationError.UnsupportedFileExtension)]
    [InlineData("order", DocumentValidationError.UnsupportedFileExtension)]
    [InlineData("order.pdf.exe", DocumentValidationError.UnsupportedFileExtension)]
    [InlineData("", DocumentValidationError.MissingFileName)]
    [InlineData("   ", DocumentValidationError.MissingFileName)]
    public void ValidateMetadata_BadFileName_Throws(string fileName, DocumentValidationError expected)
    {
        var exception = Assert.Throws<DocumentValidationException>(
            () => _validator.ValidateMetadata(Upload(fileName, "application/pdf", length: 10)));

        Assert.Equal(expected, exception.Error);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/octet-stream")]
    [InlineData("")]
    [InlineData(null)]
    public void ValidateMetadata_UnsupportedContentType_Throws(string? contentType)
    {
        var exception = Assert.Throws<DocumentValidationException>(
            () => _validator.ValidateMetadata(Upload("order.pdf", contentType, length: 10)));

        Assert.Equal(DocumentValidationError.UnsupportedContentType, exception.Error);
    }

    [Fact]
    public void ValidateMetadata_EmptyFile_Throws()
    {
        var exception = Assert.Throws<DocumentValidationException>(
            () => _validator.ValidateMetadata(Upload("order.pdf", "application/pdf", length: 0)));

        Assert.Equal(DocumentValidationError.EmptyFile, exception.Error);
    }

    [Fact]
    public void ValidateMetadata_TooLarge_Throws()
    {
        var exception = Assert.Throws<DocumentValidationException>(
            () => _validator.ValidateMetadata(Upload("order.pdf", "application/pdf", length: MaxFileSize + 1)));

        Assert.Equal(DocumentValidationError.FileTooLarge, exception.Error);
    }

    [Theory]
    [InlineData("%PDF-1.7\n")]
    [InlineData("\r\n  junk before header %PDF-1.4")]
    public void ValidateSignature_PdfHeaderWithinWindow_Passes(string header)
    {
        _validator.ValidateSignature(Encoding.ASCII.GetBytes(header));
    }

    [Fact]
    public void ValidateSignature_HeaderBeyondWindow_Throws()
    {
        var bytes = Encoding.ASCII.GetBytes(new string(' ', PdfUploadValidator.SignatureSearchWindowBytes) + "%PDF-1.7");

        var exception = Assert.Throws<DocumentValidationException>(() => _validator.ValidateSignature(bytes));

        Assert.Equal(DocumentValidationError.InvalidFileSignature, exception.Error);
    }

    [Fact]
    public void ValidateSignature_NotAPdf_Throws()
    {
        var exception = Assert.Throws<DocumentValidationException>(
            () => _validator.ValidateSignature("PK\u0003\u0004 zip archive"u8));

        Assert.Equal(DocumentValidationError.InvalidFileSignature, exception.Error);
    }

    [Fact]
    public void ValidateSignature_NoBytes_ThrowsEmptyFile()
    {
        var exception = Assert.Throws<DocumentValidationException>(() => _validator.ValidateSignature([]));

        Assert.Equal(DocumentValidationError.EmptyFile, exception.Error);
    }

    [Theory]
    [InlineData(@"C:\Users\someone\Desktop\order.pdf", "order.pdf")]
    [InlineData("../../etc/order.pdf", "order.pdf")]
    [InlineData("ord\u0000er\r\n.pdf", "order.pdf")]
    [InlineData("  order.pdf  ", "order.pdf")]
    public void SanitizeFileName_RemovesPathsAndControlCharacters(string input, string expected)
    {
        Assert.Equal(expected, _validator.SanitizeFileName(input));
    }

    [Fact]
    public void SanitizeFileName_VeryLongName_IsTruncated()
    {
        var name = _validator.SanitizeFileName(new string('a', 1_000) + ".pdf");

        Assert.Equal(PdfUploadValidator.MaxFileNameLength, name.Length);
    }

    private static DocumentUpload Upload(string fileName, string? contentType, long length) =>
        new(fileName, contentType, length, Stream.Null);
}
