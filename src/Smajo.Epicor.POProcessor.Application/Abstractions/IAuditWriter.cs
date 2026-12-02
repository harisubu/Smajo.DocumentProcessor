using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>Who performed an audited action.</summary>
/// <param name="Type">User, System or Rule.</param>
/// <param name="UserId">The acting user, if any.</param>
/// <param name="Roles">The actor's roles at the time of the action.</param>
public sealed record AuditActor(ActorType Type, Guid? UserId, IReadOnlyList<string> Roles)
{
    /// <summary>The application itself (startup tasks, background jobs).</summary>
    public static AuditActor System { get; } = new(ActorType.System, null, []);

    public static AuditActor ForUser(Guid userId, IReadOnlyList<string> roles) => new(ActorType.User, userId, roles);
}

/// <summary>
/// One audit event. <paramref name="Data"/> is serialised to JSON (before/after values, comment); it must never contain
/// passwords, password hashes or tokens.
/// </summary>
public sealed record AuditEntry(
    string EventType,
    string EntityType,
    string EntityId,
    AuditActor Actor,
    DateTimeOffset OccurredAt,
    string? CorrelationId,
    object? Data = null,
    Guid? DocumentId = null);

/// <summary>
/// Stages audit events; they are written by the same <see cref="IUnitOfWork"/> commit as the audited change, so an
/// action and its audit record succeed or fail together.
/// </summary>
public interface IAuditWriter
{
    void Add(AuditEntry entry);
}
