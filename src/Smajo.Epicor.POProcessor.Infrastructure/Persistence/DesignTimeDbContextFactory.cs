using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> (migrations add/script/update). Not used at runtime.
/// </summary>
/// <remarks>
/// Reads <c>ConnectionStrings__POProcessorDatabase</c>. Creating a migration does not connect to the database,
/// so a credential-free local placeholder is used when the variable is absent.
/// </remarks>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<POProcessorDbContext>
{
    private const string LocalPlaceholderConnectionString = "Host=localhost;Port=5432;Database=smajo_po_processor";

    public POProcessorDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(DatabaseConfiguration.ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = LocalPlaceholderConnectionString;
        }

        var builder = new DbContextOptionsBuilder<POProcessorDbContext>();
        DatabaseConfiguration.Configure(builder, connectionString);
        return new POProcessorDbContext(builder.Options);
    }
}
