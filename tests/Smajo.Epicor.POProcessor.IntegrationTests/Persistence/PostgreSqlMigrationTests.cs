using Microsoft.EntityFrameworkCore;
using Npgsql;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Persistence;

/// <summary>The PostgreSQL tests share one disposable database, so they never run in parallel (concurrent migrations).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgreSqlCollection
{
    public const string Name = "PostgreSQL";
}

/// <summary>
/// REQUIRES A POSTGRESQL INSTANCE. Skipped unless <see cref="ConnectionStringVariable"/> is set.
/// Point it at a disposable database: the test applies all migrations.
/// </summary>
[Trait("Category", "PostgreSQL")]
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlMigrationTests
{
    public const string ConnectionStringVariable = "POPROCESSOR_TEST_POSTGRES";

    [Fact]
    public async Task Migrations_ApplyCleanlyToPostgreSql()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(connectionString),
            $"Set {ConnectionStringVariable} to a disposable PostgreSQL database to run this test.");

        var builder = new DbContextOptionsBuilder<POProcessorDbContext>();
        DatabaseConfiguration.Configure(builder, connectionString!);
        await using var context = new POProcessorDbContext(builder.Options);
        var cancellationToken = TestContext.Current.CancellationToken;

        await context.Database.MigrateAsync(cancellationToken);

        Assert.True(await context.Database.CanConnectAsync(cancellationToken));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(cancellationToken));

        // Seeded roles (Phase 1B).
        Assert.Equal(
            ["Administrator", "Approver", "Viewer"],
            await context.Roles.OrderBy(role => role.Id).Select(role => role.Name).ToListAsync(cancellationToken));

        // Append-only history is enforced by the database: an audit event can be written but never changed.
        var audit = new AuditEventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            ActorType = ActorType.System,
            EventType = "Test.MigrationCheck",
            EntityType = "Test",
            EntityId = Guid.NewGuid().ToString("N"),
        };
        context.AuditEvents.Add(audit);
        await context.SaveChangesAsync(cancellationToken);

        var update = await Assert.ThrowsAsync<PostgresException>(() => context.AuditEvents
            .Where(row => row.Id == audit.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EventType, "Changed"), cancellationToken));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, update.SqlState);
    }
}
