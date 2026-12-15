using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The repair statement of <c>docs/migration.md#check-ranges-executeupdate-wrote-into-a-json-column-under-another-datestyle</c>,
/// read from the page with the table that says which <c>DateStyle</c> to run it under (#938): for every <c>DateStyle</c>
/// a document can have been written under, rows written that way are repaired to the ISO text of the dates written, a
/// row already in ISO is left as it is. The ISO text is what <c>SessionTextGridTests</c> holds to load as the value
/// written.
/// </summary>
/// <remarks>
/// The written styles are every order of <c>German</c>, <c>SQL</c> and <c>Postgres</c>; the table must name each once.
/// Reading <c>German, MDY</c> text under <c>MDY</c> gives other dates without an error, and the <c>YMD</c> styles fail
/// the cast under <c>YMD</c>, so a wrong row of the table fails here.
/// </remarks>
[TestClass]
public sealed class MigrationRepairStatementTests
{
    private const string Page    = "docs/migration.md";
    private const string Heading = "### Check ranges `ExecuteUpdate` wrote into a JSON column under another `DateStyle`";

    private static readonly string[] Written =
    [
        "German, DMY", "German, MDY", "German, YMD", "SQL, DMY", "SQL, MDY", "SQL, YMD", "Postgres, DMY", "Postgres, MDY", "Postgres, YMD"
    ];

    /// <summary>The dates written, as PostgreSQL builds them, with the text they have under ISO.</summary>
    private static readonly (string Sql, string Iso)[] Periods =
    [
        ("daterange('2026-01-02', '2026-03-05')", "[2026-01-02,2026-03-05)"),
        ("daterange('2026-01-13', '2026-12-31', '[]')", "[2026-01-13,2027-01-01)"),
        ("daterange('0044-03-15 BC', '2026-12-31')", "[\"0044-03-15 BC\",2026-12-31)"),
        ("daterange(NULL, '2026-03-05', '(]')", "(,2026-03-06)"),
        ("daterange('2026-01-02', 'infinity')", "[2026-01-02,infinity)"),
        ("daterange('-infinity', '2026-01-02')", "[-infinity,2026-01-02)"),
        ("'empty'::daterange", "empty")
    ];

    [TestMethod]
    public async Task TheRepairStatement_UnderTheDocumentedDateStyle_WritesTheIsoTextOfTheDatesWritten()
    {
        ContainerLifecycle.RequireServer();
        var (statement, readUnder) = Documented();
        CollectionAssert.AreEquivalent(Written, readUnder.Keys.ToArray(), $"the table of {Page} names each written DateStyle once");

        var server = ContainerLifecycle.ServerConnectionString!;
        await using (var admin = new NpgsqlConnection(server))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand("CREATE DATABASE valueranges_repair", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(server) { Database = "valueranges_repair", MaxPoolSize = 2 }.ConnectionString;
        try
        {
            var failed = new List<string>();
            foreach (var style in Written)
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await Run(connection, """DROP TABLE IF EXISTS "Contracts"; CREATE TABLE "Contracts" ("Id" int PRIMARY KEY, "Terms" jsonb NOT NULL)""");

                // Each period written under the style, as to_jsonb printed it, and once more under ISO.
                await Run(connection, $"SET DateStyle = '{style}'");
                for (var i = 0; i < Periods.Length; i++)
                    await Run(connection, $"""INSERT INTO "Contracts" VALUES ({Id(i)}, jsonb_build_object('Period', to_jsonb({Periods[i].Sql})))""");
                await Run(connection, "SET DateStyle = 'ISO, MDY'");
                for (var i = 0; i < Periods.Length; i++)
                    await Run(connection, $"""INSERT INTO "Contracts" VALUES ({Id(100 + i)}, jsonb_build_object('Period', to_jsonb({Periods[i].Sql})))""");

                // The page's SET for the style, then its statement.
                await Run(connection, readUnder[style]);
                try
                {
                    await Run(connection, statement);
                }
                catch (PostgresException error)
                {
                    failed.Add($"{style}, then {readUnder[style]}: the statement failed with {error.SqlState}: {error.MessageText}");
                    continue;
                }

                await Run(connection, "SET DateStyle = 'ISO, MDY'");
                for (var i = 0; i < Periods.Length; i++)
                foreach (var id in new[] { i, 100 + i })
                {
                    await using var read = new NpgsqlCommand($"""SELECT "Terms" ->> 'Period' FROM "Contracts" WHERE "Id" = {Id(id)}""", connection);
                    var text = (string)(await read.ExecuteScalarAsync())!;
                    var row  = id < 100 ? $"written under {style}" : "written under ISO";
                    if (text != Periods[i].Iso)
                        failed.Add($"{Periods[i].Sql} {row}, repaired after {readUnder[style]}: {text}, expected {Periods[i].Iso}");
                }
            }

            Assert.IsEmpty(failed, string.Join("\n", failed));
        }
        finally
        {
            await SqlGuardGrid.Drop(server, connectionString);
        }
    }

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task Run(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The section's <c>UPDATE</c>, and its table of written <c>DateStyle</c> to the <c>SET</c> to run first.</summary>
    private static (string Statement, Dictionary<string, string> ReadUnder) Documented()
    {
        var page    = File.ReadAllText(Path.Combine(RepositoryRoot(), Page)).ReplaceLineEndings("\n");
        var start   = page.IndexOf(Heading + "\n", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"{Page} has no heading '{Heading}'");
        var end     = page.IndexOf("\n### ", start + Heading.Length, StringComparison.Ordinal);
        var section = page[start..(end < 0 ? page.Length : end)];

        var statement = Regex.Matches(section, "```sql\n(.*?)```", RegexOptions.Singleline)
                             .Select(m => m.Groups[1].Value)
                             .Single(sql => sql.Contains("UPDATE \"Contracts\"", StringComparison.Ordinal));

        var readUnder = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match row in Regex.Matches(section, @"^\| (?<written>`[^|]+) \| `(?<set>SET DateStyle = '[^']+';)` \|$", RegexOptions.Multiline))
        foreach (Match style in Regex.Matches(row.Groups["written"].Value, "`([^`]+)`"))
            Assert.IsTrue(readUnder.TryAdd(style.Groups[1].Value, row.Groups["set"].Value), $"{style.Groups[1].Value} is in two rows of the table");

        return (statement, readUnder);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory.FullName;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }
}
