namespace Smajo.Epicor.POProcessor.API.Configuration;

/// <summary>HTTP limits that complement <c>DocumentProcessingOptions</c>.</summary>
internal static class ApiLimits
{
    /// <summary>Allowance for multipart boundaries and headers on top of the maximum file size (64 KiB).</summary>
    public const long MultipartOverheadBytes = 64 * 1024;

    /// <summary>The upload form carries a single file; a small value limit blocks form-flooding.</summary>
    public const int MaxFormValueCount = 16;
}

/// <summary>Route and OpenAPI constants.</summary>
internal static class ApiRoutes
{
    public const string Documents = "api/documents";
    public const string ExtractText = "extract-text";
    public const string ExtractPurchaseOrder = "extract-purchase-order";
    public const string Health = "/health";
    public const string OpenApiDocument = "/openapi/v1.json";
    public const string SwaggerUiPrefix = "swagger";
    public const string ApiTitle = "Smajo Epicor PO Processor API v1";
}

/// <summary>Configuration keys read directly by the API host.</summary>
internal static class ConfigurationKeys
{
    /// <summary>Enables Swagger UI outside the Development environment.</summary>
    public const string SwaggerEnabled = "Swagger:Enabled";
}

/// <summary>Extension member names added to ProblemDetails responses.</summary>
internal static class ProblemDetailsKeys
{
    public const string TraceId = "traceId";
    public const string ErrorCode = "errorCode";
}
