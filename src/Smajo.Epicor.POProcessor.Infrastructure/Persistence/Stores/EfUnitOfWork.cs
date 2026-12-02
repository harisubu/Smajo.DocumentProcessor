using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>
/// Commits the scoped <see cref="POProcessorDbContext"/>. Explicit transactions run inside the provider's execution
/// strategy, because the context is configured with <c>EnableRetryOnFailure</c>.
/// </summary>
internal sealed class EfUnitOfWork : IUnitOfWork
{
    private readonly POProcessorDbContext _context;

    public EfUnitOfWork(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException(exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            throw new DuplicateKeyException(unique.ConstraintName, exception);
        }
    }

    public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            operation,
            async (_, work, ct) =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(ct);
                var result = await work(ct);
                await transaction.CommitAsync(ct);
                return result;
            },
            verifySucceeded: null,
            cancellationToken);
    }
}

/// <summary>Stages audit events in the scoped context, so they commit with the audited change.</summary>
internal sealed class EfAuditWriter : IAuditWriter
{
    private static readonly JsonSerializerOptions DataOptions = new(JsonSerializerDefaults.Web);

    private readonly POProcessorDbContext _context;

    public EfAuditWriter(POProcessorDbContext context)
    {
        _context = context;
    }

    public void Add(AuditEntry entry) =>
        _context.AuditEvents.Add(new AuditEventEntity
        {
            OccurredAt = entry.OccurredAt,
            ActorType = entry.Actor.Type,
            ActorUserId = entry.Actor.UserId,
            ActorRoles = [.. entry.Actor.Roles],
            EventType = entry.EventType,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            DocumentId = entry.DocumentId,
            CorrelationId = entry.CorrelationId,
            Data = entry.Data is null ? null : JsonSerializer.Serialize(entry.Data, entry.Data.GetType(), DataOptions),
        });
}
