namespace Smajo.Epicor.POProcessor.Application.Exceptions;

/// <summary>The requested resource does not exist (HTTP 404). The message is safe to show to API consumers.</summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The data was changed by someone else since it was read (optimistic concurrency, HTTP 412). The caller must reload.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
        : base("The data was changed by another user. Reload it and try again.")
    {
    }

    public ConcurrencyConflictException(Exception innerException)
        : base("The data was changed by another user. Reload it and try again.", innerException)
    {
    }
}

/// <summary>A unique database constraint was violated (for example a duplicate user name inserted concurrently).</summary>
public sealed class DuplicateKeyException : Exception
{
    public DuplicateKeyException(string? constraintName, Exception innerException)
        : base("A record with the same unique value already exists.", innerException)
    {
        ConstraintName = constraintName;
    }

    /// <summary>The violated constraint or index, when the provider reports it.</summary>
    public string? ConstraintName { get; }
}

/// <summary>A request parameter is not valid for the addressed resource (HTTP 400), for example an unknown field path.</summary>
public sealed class InvalidRequestException : Exception
{
    public InvalidRequestException(string message)
        : base(message)
    {
    }
}
