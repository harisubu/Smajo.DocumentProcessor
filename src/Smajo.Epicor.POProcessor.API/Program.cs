using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.API.ExceptionHandling;
using Smajo.Epicor.POProcessor.API.Security;
using Smajo.Epicor.POProcessor.Application;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApplication(builder.Configuration);
builder.Services.AddAccountManagement(builder.Configuration);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApiSecurity(builder.Configuration, builder.Environment);

// Request size limits are derived from the configured maximum PDF size plus multipart framing overhead.
var processingOptions = builder.Configuration
    .GetSection(DocumentProcessingOptions.SectionName)
    .Get<DocumentProcessingOptions>() ?? new DocumentProcessingOptions();
var maxRequestBodyBytes = processingOptions.MaxFileSizeBytes + ApiLimits.MultipartOverheadBytes;

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = maxRequestBodyBytes;
});

builder.Services.Configure<FormOptions>(form =>
{
    form.MultipartBodyLengthLimit = maxRequestBodyBytes;
    form.ValueCountLimit = ApiLimits.MaxFormValueCount;
});

// Enums are serialised as strings ("PdfText", "OCR" – see ExtractionMethod). MVC uses Mvc.JsonOptions for responses, while the
// OpenAPI generator reads Http.Json.JsonOptions; both must be configured so the published schema matches the wire format.
builder.Services
    .AddControllers()
    .AddJsonOptions(json => json.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddProblemDetails(problem =>
    problem.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions[ProblemDetailsKeys.TraceId] = context.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddOpenApi(openApi => openApi.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

var app = builder.Build();

if (app.Services.GetRequiredService<JwtSigningKey>().IsEphemeral)
{
    app.Logger.LogWarning("Authentication:Jwt:SigningKey is not configured; using a random development key (tokens end on restart).");
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>(ConfigurationKeys.SwaggerEnabled))
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(swagger =>
    {
        swagger.SwaggerEndpoint(ApiRoutes.OpenApiDocument, ApiRoutes.ApiTitle);
        swagger.RoutePrefix = ApiRoutes.SwaggerUiPrefix;
    });
}

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseCors(SecuritySetup.FrontendCorsPolicy);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapGet(ApiRoutes.Health, () => Results.Ok(new { status = "Healthy" }))
    .WithName("Health")
    .AllowAnonymous()
    .ExcludeFromDescription();

app.Run();
