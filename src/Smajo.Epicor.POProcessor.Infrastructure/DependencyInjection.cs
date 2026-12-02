using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Infrastructure.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence;
using Smajo.Epicor.POProcessor.Infrastructure.Storage;

namespace Smajo.Epicor.POProcessor.Infrastructure;

/// <summary>
/// Registers Infrastructure-layer services (PDF extraction, PDF rendering, OCR, temporary storage, PostgreSQL).
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds infrastructure adapters. The PostgreSQL connection string is resolved when a
    /// <see cref="POProcessorDbContext"/> is first requested, so PDF extraction works without a database.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<TemporaryStorageOptions>()
            .Bind(configuration.GetSection(TemporaryStorageOptions.SectionName));

        services.AddSingleton<ITemporaryFileStore, FileSystemTemporaryFileStore>();
        services.AddSingleton<IPdfTextExtractor, PdfPigTextExtractor>();

        // Local rendering (PDFium) and OCR (Tesseract). Native files and language data are validated at startup
        // when Ocr:Enabled is true; nothing is downloaded at runtime.
        services.AddSingleton<OcrEnvironmentValidator>();
        services.AddSingleton<IValidateOptions<PdfiumOptions>>(provider => provider.GetRequiredService<OcrEnvironmentValidator>());
        services.AddSingleton<IValidateOptions<TesseractOptions>>(provider => provider.GetRequiredService<OcrEnvironmentValidator>());
        services.AddOptions<PdfiumOptions>().Bind(configuration.GetSection(PdfiumOptions.SectionName)).ValidateOnStart();
        services.AddOptions<TesseractOptions>().Bind(configuration.GetSection(TesseractOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IPdfPageRenderer, PdfiumPageRenderer>();
        services.AddSingleton<IOcrEngine, TesseractOcrEngine>();

        services.AddDbContext<POProcessorDbContext>((serviceProvider, builder) =>
        {
            var connectionString = DatabaseConfiguration.GetRequiredConnectionString(
                serviceProvider.GetRequiredService<IConfiguration>());
            DatabaseConfiguration.Configure(builder, connectionString);
        });

        // Persistence ports (scoped: one DbContext and one unit of work per request or job).
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IAuditWriter, EfAuditWriter>();
        services.AddScoped<IUserStore, EfUserStore>();
        services.AddScoped<IRefreshTokenStore, EfRefreshTokenStore>();

        // Phase 1D: permanent document files (outside PostgreSQL), document persistence and the processing queue.
        services.AddOptions<DocumentStorageOptions>().Bind(configuration.GetSection(DocumentStorageOptions.SectionName));
        services.AddSingleton<IDocumentFileStore, FileSystemDocumentFileStore>();
        services.AddScoped<IDocumentStore, EfDocumentStore>();
        services.AddScoped<IProcessingJobQueue, EfProcessingJobQueue>();
        services.AddScoped<Application.Documents.Retrieval.IDocumentQueries, EfDocumentQueries>();
        services.AddScoped<Application.Documents.Review.IReviewStore, EfReviewStore>();
        services.AddScoped<Application.Documents.Review.IReviewHistoryQueries, EfReviewHistoryQueries>();
        services.AddScoped<Application.Customers.ICustomerStore, EfCustomerStore>();
        services.AddScoped<Application.Dashboard.IDashboardQueries, EfDashboardQueries>();
        services.AddScoped<Application.Rules.IRuleStore, EfRuleStore>();
        services.AddScoped<Application.Integration.IIntegrationStore, EfIntegrationStore>();
        services.AddSingleton<Application.Integration.ISalesOrderGateway, Integration.NoOpSalesOrderGateway>();

        return services;
    }
}
