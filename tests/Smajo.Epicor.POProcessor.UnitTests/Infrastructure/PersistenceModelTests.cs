using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Smajo.Epicor.POProcessor.Infrastructure;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Verifies the EF Core setup without connecting to PostgreSQL.
/// </summary>
public sealed class PersistenceModelTests
{
    private const string OfflineConnectionString = "Host=localhost;Database=unit_test_never_connected";

    [Fact]
    public void DbContext_UsesApplicationSchemaAndNpgsql()
    {
        using var context = CreateContext(OfflineConnectionString);

        Assert.Equal(POProcessorDbContext.Schema, context.Model.GetDefaultSchema());
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
    }

    [Fact]
    public void DbContext_HasBaselineMigration()
    {
        using var context = CreateContext(OfflineConnectionString);

        Assert.Contains(context.Database.GetMigrations(), migration => migration.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void Migrations_AreUpToDateWithTheModel()
    {
        using var context = CreateContext(OfflineConnectionString);

        // Fails when an entity or configuration changed without a new migration (dotnet ef migrations add).
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Model_UsesShortSnakeCaseIdentifiers()
    {
        using var context = CreateContext(OfflineConnectionString);
        var names = new List<string>();

        // The design-time model also holds check constraints (the runtime model does not).
        var model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
            .GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(context).Model;
        foreach (var entity in model.GetEntityTypes())
        {
            var table = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            names.Add(entity.GetTableName()!);
            names.AddRange(entity.GetProperties().Select(property => property.GetColumnName(table)!));
            names.AddRange(entity.GetKeys().Select(key => key.GetName()!));
            names.AddRange(entity.GetForeignKeys().Select(foreignKey => foreignKey.GetConstraintName()!));
            names.AddRange(entity.GetIndexes().Select(index => index.GetDatabaseName()!));
            names.AddRange(entity.GetCheckConstraints().Select(check => check.Name!));
        }

        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Matches("^[a-z][a-z0-9_]{0,62}$", name));
    }

    [Theory]
    [InlineData("PurchaseOrderNumber", "purchase_order_number")]
    [InlineData("IX_users_NormalizedEmail", "ix_users_normalized_email")]
    [InlineData("EpicorCustId", "epicor_cust_id")]
    [InlineData("Sha256", "sha256")]
    [InlineData("already_snake", "already_snake")]
    public void ToSnakeCase_ConvertsIdentifiers(string input, string expected) =>
        Assert.Equal(expected, ModelConventions.ToSnakeCase(input));

    [Fact]
    public void ResolvingDbContext_WithoutConnectionString_ThrowsDescriptiveError()
    {
        var provider = BuildProvider(connectionString: null);
        using var scope = provider.CreateScope();

        var exception = Assert.Throws<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<POProcessorDbContext>().Model);

        Assert.Contains(DatabaseConfiguration.ConnectionStringEnvironmentVariable, exception.Message, StringComparison.Ordinal);
    }

    private static POProcessorDbContext CreateContext(string connectionString)
    {
        var provider = BuildProvider(connectionString);
        return provider.CreateScope().ServiceProvider.GetRequiredService<POProcessorDbContext>();
    }

    private static ServiceProvider BuildProvider(string? connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{DatabaseConfiguration.ConnectionStringName}"] = connectionString,
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider();
    }
}
