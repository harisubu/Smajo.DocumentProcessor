using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Native;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;

namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>
/// Startup validation of the local OCR deployment. When <c>Ocr:Enabled</c> is true the host refuses to start unless
/// the PDFium and Tesseract native libraries and every configured <c>.traineddata</c> file are present.
/// Only file existence is checked here; loading happens on first use.
/// </summary>
internal sealed partial class OcrEnvironmentValidator : IValidateOptions<TesseractOptions>, IValidateOptions<PdfiumOptions>
{
    private readonly IOptions<OcrProcessingOptions> _ocrOptions;

    public OcrEnvironmentValidator(IOptions<OcrProcessingOptions> ocrOptions)
    {
        _ocrOptions = ocrOptions;
    }

    public ValidateOptionsResult Validate(string? name, TesseractOptions options)
    {
        if (!_ocrOptions.Value.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Languages) || !LanguagePattern().IsMatch(options.Languages))
        {
            failures.Add("Tesseract:Languages must be one or more language codes (letters, digits, '_') joined by '+', for example 'eng' or 'eng+deu'.");
        }
        else if (string.IsNullOrWhiteSpace(options.DataPath) || !Directory.Exists(options.ResolvedDataPath))
        {
            failures.Add("Tesseract:DataPath does not point to an existing directory. Install the language data locally and set Tesseract:DataPath (or Tesseract__DataPath).");
        }
        else if (TesseractPath.Encode(options.ResolvedDataPath) is null)
        {
            failures.Add("Tesseract:DataPath contains characters that the Tesseract native library cannot open on this system (outside the Windows ANSI code page, and no ASCII 8.3 short name is available). Use a path with ASCII characters only.");
        }
        else
        {
            foreach (var language in options.LanguageCodes)
            {
                if (!File.Exists(Path.Combine(options.ResolvedDataPath, $"{language}.traineddata")))
                {
                    failures.Add($"Tesseract language data '{language}.traineddata' is missing from Tesseract:DataPath. Language files are never downloaded automatically.");
                }
            }
        }

        if (!Enum.IsDefined(options.PageSegmentationMode))
        {
            failures.Add("Tesseract:PageSegmentationMode must be Auto, SingleColumn, SingleBlock or SparseText.");
        }

        if (options.PageTimeoutSeconds <= 0)
        {
            failures.Add("Tesseract:PageTimeoutSeconds must be positive.");
        }

        foreach (var file in new[] { TesseractOptions.LibraryFileName, TesseractOptions.LeptonicaFileName })
        {
            if (NativeLibraryLocator.Find(file, options.NativeLibraryPath) is null)
            {
                failures.Add($"The Tesseract native library '{file}' was not found (Tesseract:NativeLibraryPath).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    public ValidateOptionsResult Validate(string? name, PdfiumOptions options)
    {
        if (!_ocrOptions.Value.Enabled || NativeLibraryLocator.Find(PdfiumOptions.LibraryFileName, options.NativeLibraryPath) is not null)
        {
            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail($"The PDFium native library '{PdfiumOptions.LibraryFileName}' was not found (Pdfium:NativeLibraryPath).");
    }

    [GeneratedRegex("^[A-Za-z0-9_]+(\\+[A-Za-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();
}
