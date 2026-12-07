using Npgsql;
using Testcontainers.PostgreSql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Starts a single PostgreSQL container for the whole test assembly. When Docker is not
/// available, the container stays <see langword="null"/> and every test reports
/// <c>Inconclusive</c> instead of failing — except in CI (<c>CI</c> environment variable),
/// where the live parity layer is mandatory and a missing database fails the tests: a
/// silent skip would keep the build badge green while the suite's authority layer
/// stopped running.
/// </summary>
[TestClass]
public sealed class ContainerLifecycle
{
    /// <summary>
    /// The shared server's <c>max_connections</c>. The default, 100, is what the suite outgrew (#677): every
    /// test database gets a connection pool of its own, a pool keeps its idle connections until the process
    /// ends, and a run with four workers ended with 83 of the 100 open. One more test class took the rest,
    /// and the tests that then failed with <c>53300: sorry, too many clients already</c> were sixty others.
    /// </summary>
    private const int MaxConnections = 500;

    private static PostgreSqlContainer? _container;

    internal static string? ConnectionString { get; private set; }

    /// <summary>
    /// The server's connection string as soon as the container is up, whether or not the shared
    /// schema could be created. A test that creates its own database uses this one (see
    /// <see cref="RequireServer"/>), so a defect that breaks the shared <c>EnsureCreated</c> fails
    /// that test with the defect's own error instead of leaving it inconclusive.
    /// </summary>
    internal static string? ServerConnectionString { get; private set; }

    private static string? _unavailableReason;

    // A server below the 10.x floor fails every test, in CI or not: the sweeps would compare nothing.
    private static string? _belowFloor;

    [AssemblyInitialize]
    public static async Task StartContainer(TestContext _)
    {
        try
        {
            _container = new PostgreSqlBuilder(PostgresServer.Image)
               .WithCommand("-c", FormattableString.Invariant($"max_connections={MaxConnections}"))
               .Build();
            await _container.StartAsync();
            _belowFloor = await PostgresServer.BelowFloor(_container.GetConnectionString());
            if (_belowFloor is not null) return;
            ServerConnectionString = _container.GetConnectionString();
            ConnectionString       = ServerConnectionString;

            await using var context = new IntegrationDbContext();
            await context.Database.EnsureCreatedAsync();
        }
        catch (Exception exception)
        {
            _unavailableReason = exception.Message;
            ConnectionString   = null;
        }
    }

    [AssemblyCleanup]
    public static async Task StopContainer()
    {
        if (_container is null) return;

        try
        {
            await RequireConnectionHeadroom();
        }
        finally
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// Fails the run when it ends with more than half of the server's connections open. The count only
    /// grows while the suite runs, so the end of the run is where it is highest, and at half the limit the
    /// failure names the cause. At the limit it is <c>53300</c> in whichever tests opened a connection last.
    /// The limit is read from the server, not from <see cref="MaxConnections"/>, so a container started
    /// without it fails here too.
    /// </summary>
    private static async Task RequireConnectionHeadroom()
    {
        if (ServerConnectionString is null) return;

        int open, limit;
        try
        {
            await using var connection = new NpgsqlConnection(ServerConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*)::int, current_setting('max_connections')::int FROM pg_stat_activity WHERE backend_type = 'client backend'",
                connection);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            (open, limit) = (reader.GetInt32(0), reader.GetInt32(1));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.TooManyConnections)
        {
            throw new AssertFailedException(
                "The integration suite ended with every connection of the shared PostgreSQL container open. "
              + $"Raise {nameof(MaxConnections)} in ContainerLifecycle, or release the pools of the databases a test class creates (#677).",
                exception);
        }

        Assert.IsTrue(open * 2 <= limit,
                      FormattableString.Invariant($"The integration suite ended with {open} of the shared PostgreSQL container's {limit} connections open, more than half. ")
                    + $"Every test database keeps a connection pool until the process ends, so the count grows with the suite. Raise {nameof(MaxConnections)} "
                    + "in ContainerLifecycle, or release the pools of the databases a test class creates, before the limit is reached and unrelated tests fail with 53300 (#677).");
    }

    /// <summary>
    /// Like <see cref="RequireDatabase"/>, for a test that needs only the server, not the shared schema.
    /// </summary>
    internal static void RequireServer()
    {
        if (ServerConnectionString is not null) return;

        RequireDatabase();
    }

    /// <summary>
    /// Call at the start of every test: skips (Inconclusive) when no database is available,
    /// or fails outright when running in CI.
    /// </summary>
    internal static void RequireDatabase()
    {
        if (_belowFloor is not null) Assert.Fail(_belowFloor);
        if (ConnectionString is not null) return;

        var message = $"PostgreSQL test container unavailable ({_unavailableReason ?? "unknown"}). "
                    + "Docker is required for the integration tests.";

        if (IsCi)
            Assert.Fail($"{message} Running in CI, where the live-PostgreSQL layer is mandatory.");

        Assert.Inconclusive(message);
    }

    // GitHub Actions (and most CI systems) set CI=true; treat "1" as truthy as well.
    private static bool IsCi =>
        Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci
        && (ci.Equals("true", StringComparison.OrdinalIgnoreCase) || ci == "1");
}
