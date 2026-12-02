using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Smajo.Epicor.POProcessor.API.Security;

/// <summary>
/// Declares the JWT bearer scheme in the OpenAPI document, so Swagger UI can send the access token
/// ("Authorize" → paste the <c>accessToken</c> from <c>POST /api/auth/login</c>).
/// </summary>
internal sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    private const string SchemeName = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Access token from POST /api/auth/login (valid for a few minutes; refresh with POST /api/auth/refresh).",
        };
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(SchemeName, document)] = [] });
        return Task.CompletedTask;
    }
}
