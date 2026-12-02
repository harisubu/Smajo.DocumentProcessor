using System.Runtime.InteropServices;
using System.Text;

namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>
/// Encodes file-system paths for the Tesseract C API.
/// </summary>
/// <remarks>
/// <para>
/// The bundled Windows build of Tesseract 5.5 opens language data through narrow (<c>char*</c>) C file APIs, which
/// interpret the path in the process ANSI code page, not UTF-8. This was verified: a data path containing "ä" passed
/// as UTF-8 fails to initialise on code page 1252. Paths are therefore encoded in the ANSI code page; when that is not
/// possible (characters outside the code page), the Windows 8.3 short path is used if it is pure ASCII. Otherwise the
/// path cannot be used and startup validation rejects it with a clear message.
/// </para>
/// <para>On non-Windows systems the C runtime uses UTF-8 paths, so UTF-8 is used.</para>
/// </remarks>
internal static partial class TesseractPath
{
    private const int Utf8CodePage = 65001;

    /// <summary>The null-terminated native encoding of <paramref name="path"/>, or null when Tesseract cannot open it.</summary>
    public static byte[]? Encode(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (path.All(char.IsAscii))
        {
            return Encoding.ASCII.GetBytes(path + '\0');
        }

        if (!OperatingSystem.IsWindows())
        {
            return Encoding.UTF8.GetBytes(path + '\0');
        }

        var codePage = GetACP();
        if (codePage == Utf8CodePage)
        {
            return Encoding.UTF8.GetBytes(path + '\0');
        }

        try
        {
            var ansi = CodePagesEncodingProvider.Instance.GetEncoding((int)codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (ansi is not null)
            {
                return ansi.GetBytes(path + '\0');
            }
        }
        catch (EncoderFallbackException)
        {
            // Some characters do not exist in the ANSI code page; try the short (8.3) path below.
        }

        var shortPath = ShortPath(path);
        return shortPath is not null && shortPath.All(char.IsAscii) ? Encoding.ASCII.GetBytes(shortPath + '\0') : null;
    }

    private static string? ShortPath(string path)
    {
        var buffer = new char[1024];
        var length = GetShortPathNameW(path, buffer, (uint)buffer.Length);
        return length is > 0 and < 1024 ? new string(buffer, 0, (int)length) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetACP();

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetShortPathNameW(string longPath, [Out] char[] shortPath, uint bufferLength);
}
