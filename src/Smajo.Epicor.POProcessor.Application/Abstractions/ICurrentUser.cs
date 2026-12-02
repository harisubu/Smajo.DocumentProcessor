namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>The authenticated caller of the current request (provided by the API host).</summary>
public interface ICurrentUser
{
    /// <summary>True when the request carries a valid access token.</summary>
    bool IsAuthenticated { get; }

    /// <summary>The user id; throws when the caller is not authenticated.</summary>
    Guid UserId { get; }

    /// <summary>The caller's roles (empty when anonymous).</summary>
    IReadOnlyList<string> Roles { get; }

    /// <summary>The request's trace id, stored with audit events (the ProblemDetails <c>traceId</c>).</summary>
    string? CorrelationId { get; }
}
