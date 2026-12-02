using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

/// <summary>
/// Hosts the API in memory. No PostgreSQL server is required: nothing in the extraction path touches the database.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public ApiFactory()
        : this(maxFileSizeBytes: null)
    {
    }

    internal ApiFactory(long? maxFileSizeBytes)
    {
        MaxFileSizeBytes = maxFileSizeBytes;
        var root = Path.Combine(Path.GetTempPath(), "Smajo.Epicor.POProcessor.IntegrationTests", Guid.NewGuid().ToString("N"));
        TemporaryStoragePath = Path.Combine(root, "temp");
        DocumentStoragePath = Path.Combine(root, "documents");
    }

    /// <summary>Isolated temporary-file directory, so tests can assert that uploads are cleaned up.</summary>
    public string TemporaryStoragePath { get; }

    /// <summary>Isolated permanent document store (Phase 1D), removed when the factory is disposed.</summary>
    public string DocumentStoragePath { get; }

    private long? MaxFileSizeBytes { get; }

    public string[] TemporaryFiles() =>
        Directory.Exists(TemporaryStoragePath) ? Directory.GetFiles(TemporaryStoragePath) : [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("TemporaryStorage:RootPath", TemporaryStoragePath);
        builder.UseSetting("DocumentStorage:RootPath", DocumentStoragePath);

        if (MaxFileSizeBytes is { } maxFileSizeBytes)
        {
            builder.UseSetting("DocumentProcessing:MaxFileSizeBytes", maxFileSizeBytes.ToString(CultureInfo.InvariantCulture));
        }

        // The API validates OCR language data at startup. With local test data the real engine is used; without it
        // OCR is disabled so the non-OCR tests can still run (OCR tests skip themselves with a reason).
        if (OcrTestEnvironment.TessDataPath is { } tessData)
        {
            builder.UseSetting("Tesseract:DataPath", tessData);
        }
        else
        {
            builder.UseSetting("Ocr:Enabled", "false");
        }

        // Phase 1C: a fixed test-only signing key, so tests can mint access tokens; generous auth rate limit.
        builder.UseSetting("Authentication:Jwt:SigningKey", TestTokens.SigningKey);
        builder.UseSetting("RateLimiting:Auth:PermitLimit", "10000");

        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }

    /// <summary>Additional configuration overrides applied last.</summary>
    internal Dictionary<string, string> Settings { get; } = [];

    /// <summary>
    /// Every endpoint requires authentication since Phase 1C. <see cref="WebApplicationFactory{TEntryPoint}.CreateClient()"/>
    /// therefore sends a token of a synthetic Administrator, so the extraction tests stay unchanged. Use
    /// <see cref="CreateAnonymousClient"/> or <see cref="CreateClientWithRoles"/> to test authorisation.
    /// </summary>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        if (!_suppressDefaultToken)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Guid.NewGuid(), Smajo.Epicor.POProcessor.Domain.Identity.Roles.Administrator));
        }
    }

    private bool _suppressDefaultToken;

    /// <summary>
    /// A client without credentials (HTTPS base address, so Secure cookies are kept). With
    /// <paramref name="handleCookies"/> false the test manages the refresh cookie itself.
    /// </summary>
    public HttpClient CreateAnonymousClient(bool handleCookies = true)
    {
        _suppressDefaultToken = true;
        try
        {
            return CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = handleCookies });
        }
        finally
        {
            _suppressDefaultToken = false;
        }
    }

    /// <summary>A client with a token of a synthetic user holding <paramref name="roles"/>.</summary>
    public HttpClient CreateClientWithRoles(params string[] roles)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Guid.NewGuid(), roles));
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(TemporaryStoragePath))
        {
            Directory.Delete(TemporaryStoragePath, recursive: true);
        }

        // Stored documents are read-only by design; clear the attribute so the test store can be removed.
        if (Directory.Exists(DocumentStoragePath))
        {
            foreach (var file in Directory.EnumerateFiles(DocumentStoragePath, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(DocumentStoragePath, recursive: true);
        }
    }
}
