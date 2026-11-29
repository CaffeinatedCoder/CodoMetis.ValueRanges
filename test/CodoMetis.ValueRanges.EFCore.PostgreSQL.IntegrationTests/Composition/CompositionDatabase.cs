using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;

/// <summary>
/// A database of its own per composition sweep, so its nullable columns and joined tables never change
/// the shared schema and its rows never meet another test's.
/// </summary>
internal static class CompositionDatabase
{
    /// <summary>
    /// The options of <c>CREATE DATABASE</c> that give a database an ICU default collation, under which
    /// <c>ORDER BY</c> on <c>text</c> is not byte order: <c>｡</c> and <c>😀</c> sort before <c>a</c>
    /// (measured on PostgreSQL 16 and 18). The official images' own default sorts <c>text</c> by its bytes,
    /// so a sort that forgot its key would pass there by luck.
    /// </summary>
    public const string IcuCollation = "TEMPLATE template0 LOCALE_PROVIDER icu ICU_LOCALE 'en-US'";

    public static async Task<string> Create(string prefix, string? options = null)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name} {options}", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = name }.ConnectionString;
    }

    public static void Configure(DbContextOptionsBuilder optionsBuilder, string connectionString)
        => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());
}
