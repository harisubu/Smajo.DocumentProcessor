using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.API.Configuration;
using Smajo.Epicor.POProcessor.Application.Documents.Review;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.ExceptionHandling;

/// <summary>
/// Converts exceptions into RFC 9457 ProblemDetails responses. Internal exception details are never
/// returned to clients; only messages from known, client-safe exception types are exposed.
/// </summary>
internal sealed partial class GlobalExceptionHandler : IExceptionHandler
{
    /// <summary>Non-standard status used for requests aborted by the client (no response is sent).</summary>
    private const int ClientClosedRequestStatusCode = 499;

    private readonly IProblemDetailsService _problemDetailsService;
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(IProblemDetailsService problemDetailsService, ILogger<GlobalExceptionHandler> logger)
    {
        _problemDetailsService = problemDetailsService;
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            LogRequestAborted();
            httpContext.Response.StatusCode = ClientClosedRequestStatusCode;
            return true;
        }

        var problem = exception switch
        {
            DocumentValidationException validation => CreateProblem(
                MapStatusCode(validation.Error), "The uploaded document is not valid.", validation.Message, validation.Error.ToString()),

            PdfExtractionException { Error: PdfExtractionError.FileNotFound } => CreateInternalServerError(),

            PdfExtractionException extraction => CreateProblem(
                StatusCodes.Status422UnprocessableEntity, "The document could not be processed.", extraction.Message, extraction.Error.ToString()),

            // Only environment errors (renderer, engine or language data unavailable) reach this point; page-level
            // OCR failures are part of a successful (partial) response.
            OcrProcessingException ocr => CreateProblem(
                StatusCodes.Status503ServiceUnavailable, "OCR is temporarily unavailable.", ocr.Message, ocr.Error.ToString()),

            BadHttpRequestException badRequest => CreateProblem(
                badRequest.StatusCode, "The request could not be processed.", null, null),

            IdentityException identity => CreateProblem(
                MapStatusCode(identity.Error), "The account request was refused.", identity.Message, identity.Error.ToString()),

            NotFoundException notFound => CreateProblem(
                StatusCodes.Status404NotFound, "The resource was not found.", notFound.Message, "NotFound"),

            ReviewException review => CreateReviewProblem(review),

            InvalidRequestException invalid => CreateProblem(
                StatusCodes.Status400BadRequest, "The request is not valid.", invalid.Message, "InvalidRequest"),

            ConcurrencyConflictException conflict => CreateProblem(
                StatusCodes.Status412PreconditionFailed, "The resource was changed by someone else.", conflict.Message, "ConcurrencyConflict"),

            DuplicateKeyException duplicate => CreateProblem(
                StatusCodes.Status409Conflict, "The resource already exists.", duplicate.Message, "Duplicate"),

            _ => CreateInternalServerError(),
        };

        LogHandled(problem.Status ?? StatusCodes.Status500InternalServerError, exception.GetType().Name);
        if (problem.Status == StatusCodes.Status500InternalServerError)
        {
            LogUnhandled(exception);
        }

        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    private static int MapStatusCode(DocumentValidationError error) => error switch
    {
        DocumentValidationError.FileTooLarge => StatusCodes.Status413PayloadTooLarge,
        DocumentValidationError.UnsupportedContentType => StatusCodes.Status415UnsupportedMediaType,
        _ => StatusCodes.Status400BadRequest,
    };

    private static int MapStatusCode(IdentityError error) => error switch
    {
        IdentityError.InvalidCredentials or IdentityError.InvalidRefreshToken => StatusCodes.Status401Unauthorized,
        IdentityError.RegistrationDisabled => StatusCodes.Status403Forbidden,
        IdentityError.AccountAlreadyExists or IdentityError.LastAdministrator => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static ProblemDetails CreateReviewProblem(ReviewException review)
    {
        var status = review.Error switch
        {
            ReviewError.CommentRequired or ReviewError.InvalidCorrection or ReviewError.CustomerNotFound => StatusCodes.Status400BadRequest,
            ReviewError.FourEyes => StatusCodes.Status403Forbidden,
            ReviewError.PreconditionRequired => StatusCodes.Status428PreconditionRequired,
            _ => StatusCodes.Status409Conflict,
        };
        var problem = CreateProblem(status, "The review action was refused.", review.Message, review.Code);
        if (review.RelatedDocumentId is { } related)
        {
            problem.Extensions["relatedDocumentId"] = related;
        }

        return problem;
    }

    private static ProblemDetails CreateInternalServerError() =>
        CreateProblem(StatusCodes.Status500InternalServerError, "An unexpected error occurred.", null, null);

    private static ProblemDetails CreateProblem(int statusCode, string title, string? detail, string? errorCode)
    {
        var problem = new ProblemDetails { Status = statusCode, Title = title, Detail = detail };
        if (errorCode is not null)
        {
            problem.Extensions[ProblemDetailsKeys.ErrorCode] = errorCode;
        }

        return problem;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Request aborted by the client")]
    private partial void LogRequestAborted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Request failed with status {StatusCode} ({ExceptionType})")]
    private partial void LogHandled(int statusCode, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception")]
    private partial void LogUnhandled(Exception exception);
}
