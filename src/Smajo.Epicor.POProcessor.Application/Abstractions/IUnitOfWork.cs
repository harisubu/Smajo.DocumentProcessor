namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Commits the changes staged through the stores and the audit writer of one request or job, atomically.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Saves all staged changes in one database transaction.
    /// </summary>
    /// <exception cref="Exceptions.ConcurrencyConflictException">Another user changed the same data first.</exception>
    /// <exception cref="Exceptions.DuplicateKeyException">A unique constraint was violated.</exception>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="operation"/> inside one explicit database transaction (for operations that combine
    /// conditional updates with staged changes). The transaction commits when the operation returns and rolls back
    /// when it throws.
    /// </summary>
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
}
