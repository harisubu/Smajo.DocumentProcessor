using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence;

/// <summary>
/// Shared PostgreSQL configuration used at runtime and by the EF Core design-time tools.
/// </summary>
public static class DatabaseConfiguration
{
    /// <summary>
    /// Name of the connection string. In production supply it through the environment variable
    /// <c>ConnectionStrings__POProcessorDatabase</c>; never commit credentials.
    /// </summary>
    public const string ConnectionStringName = "POProcessorDatabase";

    /// <summary>Environment variable that carries the connection string.</summary>
    public const string ConnectionStringEnvironmentVariable = "ConnectionStrings__" + ConnectionStringName;

    /// <summary>Reads the connection string or throws a descriptive error when it is missing.</summary>
    public static string GetRequiredConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"The PostgreSQL connection string '{ConnectionStringName}' is not configured. " +
                $"Set the environment variable '{ConnectionStringEnvironmentVariable}'.");
        }

        return connectionString;
    }

    /// <summary>Applies the Npgsql provider settings.</summary>
    public static void Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        builder.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.MigrationsHistoryTable(POProcessorDbContext.MigrationsHistoryTable, POProcessorDbContext.Schema);
            npgsql.EnableRetryOnFailure();
        });
    }
}
