using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Classification;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Validation;
using Smajo.Epicor.POProcessor.Application.Rendering;
using Smajo.Epicor.POProcessor.Domain.Classification;

namespace Smajo.Epicor.POProcessor.Application;

/// <summary>
/// Registers Application-layer services.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds application services and binds <see cref="DocumentProcessingOptions"/>.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<DocumentProcessingOptions>()
            .Bind(configuration.GetSection(DocumentProcessingOptions.SectionName))
            .PostConfigure(options =>
            {
                if (options.AllowedExtensions.Length == 0)
                {
                    options.AllowedExtensions = [.. DocumentProcessingOptions.DefaultAllowedExtensions];
                }

                if (options.AllowedContentTypes.Length == 0)
                {
                    options.AllowedContentTypes = [.. DocumentProcessingOptions.DefaultAllowedContentTypes];
                }
            })
            .Validate(options => options.MaxFileSizeBytes > 0, "DocumentProcessing:MaxFileSizeBytes must be positive.")
            .Validate(options => options.MaxPageCount > 0, "DocumentProcessing:MaxPageCount must be positive.")
            .Validate(options => options.ProcessingTimeoutSeconds > 0, "DocumentProcessing:ProcessingTimeoutSeconds must be positive.")
            .ValidateOnStart();

        services
            .AddOptions<PageClassificationOptions>()
            .Bind(configuration.GetSection(PageClassificationOptions.SectionName))
            .Validate(options => options.MinimumWordCount >= 1, "PageClassification:MinimumWordCount must be at least 1.")
            .Validate(options => options.MinimumCharacterCount >= 1, "PageClassification:MinimumCharacterCount must be at least 1.")
            .Validate(
                options => options.MixedContentMinimumCharacterCount >= options.MinimumCharacterCount,
                "PageClassification:MixedContentMinimumCharacterCount must be at least MinimumCharacterCount.")
            .Validate(
                options => options.SignificantImageCoverageRatio is > 0 and <= 1 && options.FullPageImageCoverageRatio is > 0 and <= 1,
                "PageClassification coverage ratios must be within (0, 1].")
            .Validate(
                options => options.SignificantImageCoverageRatio < options.FullPageImageCoverageRatio,
                "PageClassification:SignificantImageCoverageRatio must be less than FullPageImageCoverageRatio.")
            .ValidateOnStart();

        AddOcrPipeline(services, configuration);
        AddHeaderExtraction(services, configuration);

        // Phase 1D: background processing of stored documents (used by the Worker).
        services
            .AddOptions<Documents.Processing.ProcessingQueueOptions>()
            .Bind(configuration.GetSection(Documents.Processing.ProcessingQueueOptions.SectionName))
            .Validate(options => options.PollIntervalSeconds is >= 1 and <= 3600, "ProcessingQueue:PollIntervalSeconds must be between 1 and 3600.")
            .Validate(options => options.LeaseMinutes is >= 1 and <= 1440, "ProcessingQueue:LeaseMinutes must be between 1 and 1440.")
            .Validate(options => options.MaxAttempts is >= 1 and <= 20, "ProcessingQueue:MaxAttempts must be between 1 and 20.")
            .Validate(options => options.RetryDelaySeconds is >= 1 and <= 3600, "ProcessingQueue:RetryDelaySeconds must be between 1 and 3600.")
            .ValidateOnStart();
        // Phase 1H: Sales Order integration (the API and the rule engine queue jobs on approval; the Worker sends them).
        services
            .AddOptions<Integration.IntegrationOptions>()
            .Bind(configuration.GetSection(Integration.IntegrationOptions.SectionName))
            .Validate(options => options.Target == Integration.IntegrationOptions.NoOpTarget, "Integration:Target must be NoOp (no other target exists before Epicor connectivity).")
            .Validate(options => options.PollIntervalSeconds is >= 1 and <= 3600, "Integration:PollIntervalSeconds must be between 1 and 3600.")
            .Validate(options => options.LeaseMinutes is >= 1 and <= 1440, "Integration:LeaseMinutes must be between 1 and 1440.")
            .Validate(options => options.MaxAttempts is >= 1 and <= 20, "Integration:MaxAttempts must be between 1 and 20.")
            .Validate(options => options.RetryDelaySeconds is >= 1 and <= 86400, "Integration:RetryDelaySeconds must be between 1 and 86400.")
            .ValidateOnStart();
        services.AddScoped<Integration.IntegrationProcessingService>();
        services.AddScoped<Rules.RuleEngine>();
        services.AddScoped<Documents.Processing.DocumentProcessingService>();

        services.AddSingleton<PdfUploadValidator>();
        services.AddSingleton<IReadingOrderStrategy, LineBasedReadingOrderStrategy>();
        services.AddSingleton<ICoordinateNormalizer, PageCoordinateNormalizer>();
        services.AddSingleton<PageContentEvidenceCalculator>();
        services.AddSingleton<IPdfPageClassifier, RuleBasedPageClassifier>();
        services.AddScoped<IDocumentTextExtractionService, DocumentTextExtractionService>();

        return services;
    }

    /// <summary>
    /// Phase 1C account management (registration, login, refresh, user administration). Called only by hosts that
    /// provide <see cref="Abstractions.ICurrentUser"/>, <see cref="Identity.IPasswordHasher"/> and
    /// <see cref="Identity.IAccessTokenIssuer"/> (the API); the Worker does not need it.
    /// </summary>
    public static IServiceCollection AddAccountManagement(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<Identity.AccountSecurityOptions>()
            .Bind(configuration.GetSection(Identity.AccountSecurityOptions.SectionName))
            .Validate(options => options.AccessTokenLifetimeMinutes is >= 1 and <= 60, "Authentication:AccessTokenLifetimeMinutes must be between 1 and 60.")
            .Validate(options => options.RefreshTokenLifetimeDays is >= 1 and <= 90, "Authentication:RefreshTokenLifetimeDays must be between 1 and 90.")
            .Validate(options => options.MaxFailedLoginAttempts is >= 1 and <= 100, "Authentication:MaxFailedLoginAttempts must be between 1 and 100.")
            .Validate(options => options.LockoutMinutes is >= 1 and <= 1440, "Authentication:LockoutMinutes must be between 1 and 1440.")
            .Validate(options => options.MinimumPasswordLength is >= 8 and <= 128, "Authentication:MinimumPasswordLength must be between 8 and 128.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<Identity.AuthenticationService>();
        services.AddScoped<Identity.UserAdministrationService>();
        services.AddScoped<Identity.AdministratorBootstrapService>();

        // Phase 1D: document upload (needs the current user, so API only).
        services.AddScoped<Documents.Processing.DocumentIntakeService>();

        // Phase 1E: document retrieval for the review UI (allowed actions depend on the current user and workflow settings).
        services.AddOptions<Documents.Retrieval.WorkflowOptions>().Bind(configuration.GetSection(Documents.Retrieval.WorkflowOptions.SectionName));
        services.AddScoped<Documents.Retrieval.DocumentRetrievalService>();

        // Phase 1F: review commands and history.
        services.AddScoped<Documents.Review.ReviewService>();
        services.AddScoped<Documents.Review.ReviewHistoryService>();

        // Phase 1G-1: customer master and dashboard.
        services.AddScoped<Customers.CustomerAdministrationService>();
        services.AddScoped<Dashboard.DashboardService>();
        services.AddScoped<Rules.RuleAdministrationService>();
        services.AddScoped<Integration.IntegrationService>();
        return services;
    }

    /// <summary>
    /// Phase 5 purchase-order header extraction: deterministic label/layout strategies, the header resolver and the
    /// extractor, used by <c>POST /api/documents/extract-purchase-order</c>. No validators are registered (business
    /// validation is a later phase).
    /// </summary>
    private static void AddHeaderExtraction(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services
            .AddOptions<PurchaseOrderExtractionOptions>()
            .Bind(configuration.GetSection(PurchaseOrderExtractionOptions.SectionName))
            .Validate(
                options => options.LowConfidenceThreshold is >= 0 and <= 1,
                "PurchaseOrderExtraction:LowConfidenceThreshold must be between 0 and 1.")
            .Validate(
                options => options.LayoutProfiles.All(profile => !string.IsNullOrWhiteSpace(profile.Name)
                    && profile.Markers.Count > 0 && profile.Markers.All(marker => !string.IsNullOrWhiteSpace(marker))
                    && profile.LetterheadMaxX is > 0 and <= 1),
                "PurchaseOrderExtraction:LayoutProfiles need a Name, at least one non-blank Marker and a LetterheadMaxX between 0 and 1.")
            .Validate(
                options => options.LayoutProfiles.All(profile =>
                    (string.IsNullOrWhiteSpace(profile.DateOrder) || profile.DateOrder.Trim() is "DayFirst" or "MonthFirst")
                    && (string.IsNullOrWhiteSpace(profile.DecimalSeparator) || profile.DecimalSeparator.Trim() is "." or ",")),
                "PurchaseOrderExtraction:LayoutProfiles: DateOrder must be DayFirst or MonthFirst, DecimalSeparator '.' or ','.")
            .ValidateOnStart();
        services.AddSingleton<IFieldExtractionStrategy, HeaderIdentificationStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderDateStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderTermsStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderCurrencyStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderAmountStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderPartyStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderDocumentTypeStrategy>();
        services.AddSingleton<IFieldExtractionStrategy, HeaderLetterheadStrategy>(); // Track C: only with a matching layout profile
        services.AddSingleton<ILineItemExtractor, LineItemTableExtractor>();

        // Phase 6f: non-destructive arithmetic consistency checks (report only; values and evidence are never changed).
        services.AddSingleton<IPurchaseOrderValidator, LineItemConsistencyValidator>();
        services.AddSingleton<IFieldResolver, HeaderFieldResolver>();
        services.AddSingleton<IPurchaseOrderExtractor, PurchaseOrderHeaderExtractor>();
    }

    /// <summary>
    /// Rendering and OCR policy (<c>PdfRendering</c>, <c>Ocr</c>) and the OCR orchestration. The renderer and the OCR
    /// engine themselves (<see cref="IPdfPageRenderer"/>, <see cref="IOcrEngine"/>) are provided by Infrastructure.
    /// </summary>
    private static void AddOcrPipeline(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<PageRenderingOptions>()
            .Bind(configuration.GetSection(PageRenderingOptions.SectionName))
            .Validate(
                options => options.Dpi is >= PageRenderingOptions.LowestDpi and <= PageRenderingOptions.HighestDpi,
                $"PdfRendering:Dpi must be between {PageRenderingOptions.LowestDpi} and {PageRenderingOptions.HighestDpi}.")
            .Validate(
                options => options.MinimumDpi >= PageRenderingOptions.LowestDpi / 2 && options.MinimumDpi <= options.Dpi,
                "PdfRendering:MinimumDpi must be at least 36 and not greater than Dpi.")
            .Validate(
                options => options.MaxPageWidthPixels is >= 1 and <= PageRenderingOptions.HighestPageDimensionPixels
                    && options.MaxPageHeightPixels is >= 1 and <= PageRenderingOptions.HighestPageDimensionPixels,
                $"PdfRendering:MaxPageWidthPixels and MaxPageHeightPixels must be between 1 and {PageRenderingOptions.HighestPageDimensionPixels}.")
            .Validate(
                options => options.MaxPixelsPerPage is >= 1 and <= PageRenderingOptions.HighestPixelsPerPage,
                $"PdfRendering:MaxPixelsPerPage must be between 1 and {PageRenderingOptions.HighestPixelsPerPage}.")
            .Validate(
                options => options.MaxPixelsPerDocument >= options.MaxPixelsPerPage,
                "PdfRendering:MaxPixelsPerDocument must be at least MaxPixelsPerPage.")
            .Validate(options => Enum.IsDefined(options.PixelFormat), "PdfRendering:PixelFormat must be Gray8 or Bgra32.")
            .Validate(options => options.RenderTimeoutSeconds > 0, "PdfRendering:RenderTimeoutSeconds must be positive.")
            .ValidateOnStart();

        services
            .AddOptions<OcrProcessingOptions>()
            .Bind(configuration.GetSection(OcrProcessingOptions.SectionName))
            .PostConfigure(options =>
            {
                if (options.PageContentTypes.Length == 0)
                {
                    options.PageContentTypes = [.. OcrProcessingOptions.DefaultPageContentTypes];
                }
            })
            .Validate(
                options => options.PageContentTypes.All(Enum.IsDefined) && !options.PageContentTypes.Contains(PageContentType.TextBased),
                "Ocr:PageContentTypes may contain ImageBased, MixedContent, Empty or Unknown only.")
            .Validate(options => options.MinimumWordConfidence is >= 0 and <= 1, "Ocr:MinimumWordConfidence must be within [0, 1].")
            .Validate(options => options.MaxConcurrentPages is >= 1 and <= 64, "Ocr:MaxConcurrentPages must be between 1 and 64.")
            .Validate(
                options => options.DuplicateMinimumOverlapRatio is > 0 and <= 1 && options.DuplicateMinimumTextSimilarity is > 0 and <= 1,
                "Ocr duplicate thresholds must be within (0, 1].")
            .Validate(options => options.PageSizeTolerancePoints is >= 0 and <= 72, "Ocr:PageSizeTolerancePoints must be between 0 and 72.")
            .ValidateOnStart();

        services.AddSingleton<OcrWordMapper>();
        services.AddSingleton<OcrDuplicateDetector>();
        services.AddSingleton<OcrConcurrencyLimiter>();
        services.AddSingleton<IDocumentOcrProcessor, DocumentOcrProcessor>();
    }
}
