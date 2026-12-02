using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence;

/// <summary>
/// Shared mapping conventions: snake_case identifiers, enums as text with CHECK constraints, exact numerics, JSON as
/// jsonb and xmin concurrency tokens. No naming-convention package is used.
/// </summary>
internal static class ModelConventions
{
    /// <summary>PostgreSQL's identifier limit (longer names would be truncated silently).</summary>
    public const int MaxIdentifierLength = 63;

    /// <summary>Column length for persisted enum names.</summary>
    private const int EnumTextLength = 40;

    /// <summary>Stores the enum by member name (stable, readable, matches the string enums of the JSON contract).</summary>
    public static PropertyBuilder<TEnum> HasEnumText<TEnum>(this PropertyBuilder<TEnum> property)
        where TEnum : struct, Enum =>
        property.HasConversion<string>().HasMaxLength(EnumTextLength);

    /// <inheritdoc cref="HasEnumText{TEnum}(PropertyBuilder{TEnum})"/>
    public static PropertyBuilder<TEnum?> HasEnumText<TEnum>(this PropertyBuilder<TEnum?> property)
        where TEnum : struct, Enum =>
        property.HasConversion<string?>().HasMaxLength(EnumTextLength);

    /// <summary>SQL that restricts <paramref name="column"/> to the member names of <typeparamref name="TEnum"/> (NULL passes).</summary>
    public static string EnumCheck<TEnum>(string column)
        where TEnum : struct, Enum =>
        $"{column} IN ({string.Join(", ", Enum.GetNames<TEnum>().Select(name => $"'{name}'"))})";

    /// <summary>Adds a CHECK constraint named <c>ck_{table}_{column}</c> for an enum column.</summary>
    public static void HasEnumCheck<TEnum>(this TableBuilder table, string tableName, string column)
        where TEnum : struct, Enum =>
        table.HasCheckConstraint($"ck_{tableName}_{column}", EnumCheck<TEnum>(column));

    /// <summary>Exact decimal without precision or scale, so the printed scale is preserved.</summary>
    public static PropertyBuilder<decimal?> IsExactNumeric(this PropertyBuilder<decimal?> property) =>
        property.HasColumnType("numeric");

    /// <summary>A JSON document column (the property holds serialised JSON text).</summary>
    public static PropertyBuilder<TProperty> IsJson<TProperty>(this PropertyBuilder<TProperty> property) =>
        property.HasColumnType("jsonb");

    /// <summary>Maps a <see cref="uint"/> property to PostgreSQL's <c>xmin</c> system column as the optimistic concurrency token.</summary>
    public static PropertyBuilder<uint> IsXminConcurrencyToken(this PropertyBuilder<uint> property) =>
        property.HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

    /// <summary>
    /// Converts every table, column, key, foreign key and index name to snake_case. Runs after all entity
    /// configurations; names that are already snake_case are unchanged. Fails fast on identifiers longer than
    /// <see cref="MaxIdentifierLength"/>, so a migration can never contain a silently truncated name.
    /// </summary>
    public static void ApplySnakeCaseNames(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            entity.SetTableName(Checked(ToSnakeCase(entity.GetTableName()!)));
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());

            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(Checked(ToSnakeCase(property.GetColumnName(table)!)));
            }
        }

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var key in entity.GetKeys())
            {
                key.SetName(Checked(ToSnakeCase(key.GetName()!)));
            }

            // fk_{table}_{columns}: the principal table is omitted, because EF's default (which includes it) is
            // truncated with "~" for long table names. Table + columns is unique, since a column has one foreign key.
            foreach (var foreignKey in entity.GetForeignKeys())
            {
                var columns = string.Join("_", foreignKey.Properties.Select(property => property.GetColumnName()));
                foreignKey.SetConstraintName(Checked($"fk_{entity.GetTableName()}_{columns}"));
            }

            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName(Checked(ToSnakeCase(index.GetDatabaseName()!)));
            }
        }
    }

    /// <summary><c>PurchaseOrderNumber</c> → <c>purchase_order_number</c>; <c>IX_Users_Email</c> → <c>ix_users_email</c>.</summary>
    internal static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var current = name[i];
            if (char.IsUpper(current))
            {
                var previous = i > 0 ? name[i - 1] : '_';
                var next = i + 1 < name.Length ? name[i + 1] : '_';
                var startsWord = previous != '_' && (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && char.IsLower(next)));
                if (startsWord)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(current));
            }
            else
            {
                builder.Append(current);
            }
        }

        return builder.ToString();
    }

    // EF Core truncates long default names to the provider limit and marks them with "~"; such names are rejected
    // as well, so every identifier is a plain, unquoted snake_case name.
    private static string Checked(string identifier) =>
        identifier.Length <= MaxIdentifierLength && !identifier.Contains('~', StringComparison.Ordinal)
            ? identifier
            : throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"The database identifier '{identifier}' is longer than {MaxIdentifierLength} characters or was truncated; configure a shorter name."));
}
