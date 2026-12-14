using System.Reflection;
using System.Text.RegularExpressions;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// What the two grid classes share (#870): the steps of the SQL processor, read from its source, and an outcome as one
/// line. Linked into the infinity-disabled project, whose grid holds the step that registers only there.
/// </summary>
internal static class SqlGuardGrid
{
    private const string Processor = "src/CodoMetis.ValueRanges.EFCore.PostgreSQL/Query/ValueRangesParameterBasedSqlProcessorFactory.cs";

    /// <summary>The steps the processor runs, as its source calls them (<c>FiniteFloatSql.Columns</c>), as #863's sweep reads them.</summary>
    public static IReadOnlySet<string> Steps()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, Processor));
        var process = source[source.IndexOf("public override Expression Process(", StringComparison.Ordinal)..];
        var steps = Regex.Matches(process, @"\b([A-Z]\w+)\.([A-Z]\w+)\(")
                         .Select(m => m.Value.TrimEnd('('))
                         .Where(step => !step.StartsWith("Dependencies.", StringComparison.Ordinal))
                         .ToHashSet(StringComparer.Ordinal);
        Assert.IsGreaterThanOrEqualTo(8, steps.Count, $"read {steps.Count} steps from {Processor}: {string.Join(", ", steps)}");
        return steps;
    }

    /// <summary>The phrases a guard's refusal carries, whether it is raised before the statement runs or by the server.</summary>
    private static readonly string[] Refusals =
    [
        "finite numbers only",                        // a float operand or a float value ExecuteUpdate writes (FiniteFloat, FiniteFloatSql)
        "is compared with a number or an infinity only", // a NaN handed to a float length (FloatLengthWidening)
        "cannot be compared",                         // a string set under a collation (ValueSetSqlGuard)
        "last day",                                   // a date range past the last day (LastDateUpdateRefusal)
        "on the last date its type holds",            // a date range ending on it that a parameter carries (LastDateRefusal)
        "text form 'NaN'", "text form 'Infinity'", "text form '-Infinity'" // a wrapper arity's element, when it is bound
    ];

    /// <summary>
    /// Whether <paramref name="error"/> is a guard's refusal: an <see cref="ArgumentException"/> or
    /// <see cref="InvalidOperationException"/> before the statement runs, or <c>22P02</c> from the server, with the
    /// guard's message.
    /// </summary>
    public static bool IsRefusal(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
        {
            var refused = Refusals.Any(phrase => inner.Message.Contains(phrase, StringComparison.Ordinal));
            if (refused && inner is PostgresException { SqlState: PostgresErrorCodes.InvalidTextRepresentation }) return true;
            if (refused && inner is ArgumentException or InvalidOperationException) return true;
        }

        return false;
    }

    /// <summary>Whether <paramref name="error"/> says EF Core cannot write the statement at all.</summary>
    public static bool IsUntranslatable(Exception error)
        => Unwrap(error) is var inner
        && (inner is NotSupportedException or NotImplementedException
         || inner is InvalidOperationException && (inner.Message.Contains("could not be translated", StringComparison.Ordinal)
                                                || inner.Message.Contains("is not supported", StringComparison.Ordinal)
                                                || inner.Message.Contains("cannot be translated", StringComparison.Ordinal)));

    /// <summary>
    /// Whether <paramref name="error"/> is <c>ValueSetSqlGuard</c>'s refusal of a value that may be NULL on some row, a
    /// subquery that finds no row among them, written into a JSON property that is not nullable.
    /// </summary>
    public static bool IsMaybeNullRefusal(Exception error)
        => Unwrap(error) is InvalidOperationException { Message: var message } && message.Contains("value written may be null on some rows", StringComparison.Ordinal);

    /// <summary>An error by where it was raised: PostgreSQL's code and message, or the type and first line of the exception.</summary>
    public static string Describe(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is PostgresException postgres) return $"PostgreSQL {postgres.SqlState}: {FirstLine(postgres.MessageText)}";

        var unwrapped = Unwrap(error);
        return $"{unwrapped.GetType().Name}: {FirstLine(unwrapped.Message)}";
    }

    private static Exception Unwrap(Exception error)
    {
        while (error is TargetInvocationException or AggregateException && error.InnerException is { } inner) error = inner;
        return error;
    }

    private static string FirstLine(string message)
    {
        var line = message.Split('\n')[0].Trim();
        return line.Length > 220 ? line[..220] + "…" : line;
    }

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    /// <summary>
    /// Drops a grid database <c>WITH (FORCE)</c>, which ends every connection to it whatever pool holds it: EF Core's
    /// data source and the seed's own pool (its connection string differs) are both out of
    /// <c>NpgsqlConnection.ClearPool</c>'s reach, and left 2 connections open in each of the grid's databases on the
    /// shared server, whose headroom check fails above half its limit.
    /// </summary>
    public static async Task Drop(string server, string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        await using var admin = new NpgsqlConnection(server);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Fails when one of <paramref name="databases"/> still exists or a connection to it is still open: the grid must
    /// leave the shared server as it found it.
    /// </summary>
    public static async Task RequireNoneLeft(string server, IReadOnlyCollection<string> databases)
    {
        await using var admin = new NpgsqlConnection(server);
        await admin.OpenAsync();
        await using var count = new NpgsqlCommand(
            """
            SELECT datname || ' exists' FROM pg_database WHERE datname = ANY(@names)
            UNION ALL
            SELECT datname || ' holds ' || count(*) || ' connections' FROM pg_stat_activity WHERE datname = ANY(@names) GROUP BY datname
            """, admin);
        count.Parameters.AddWithValue("names", databases.ToArray());
        var left = new List<string>();
        await using (var reader = await count.ExecuteReaderAsync())
            while (await reader.ReadAsync()) left.Add(reader.GetString(0));
        Assert.IsEmpty(left, $"of the grid's {databases.Count} databases: {string.Join("; ", left)}");
    }
}
