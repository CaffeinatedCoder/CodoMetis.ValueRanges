using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;
using Testcontainers.PostgreSql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.LegacyTimestamp.IntegrationTests;

/// <summary>
/// One PostgreSQL container for the assembly, as in the other integration projects: Inconclusive without Docker, a
/// failure under <c>CI</c>. The process runs in <see cref="Zone"/>, set before Npgsql reads a value, because legacy mode
/// reads a <c>timestamptz</c> in the process's time zone, and in UTC it could not show a conversion made in another.
/// </summary>
[TestClass]
public sealed class ContainerLifecycle
{
    /// <summary>The process's time zone and every session's: the setup in which 10.7.0 answered as memory (#1086).</summary>
    internal const string Zone = "Europe/Berlin";

    private static PostgreSqlContainer? _container;

    private static string? _unavailableReason;

    // A server below the floor fails every test, in CI or not.
    private static string? _belowFloor;

    internal static string? ConnectionString { get; private set; }

    [AssemblyInitialize]
    public static async Task StartContainer(TestContext _)
    {
        // .NET reads TZ when it first needs the local zone; clearing its cache makes it read it again.
        Environment.SetEnvironmentVariable("TZ", Zone);
        TimeZoneInfo.ClearCachedData();

        try
        {
            _container = new PostgreSqlBuilder(PostgresServer.Image).Build();
            await _container.StartAsync();
            _belowFloor = await PostgresServer.BelowFloor(_container.GetConnectionString());
            if (_belowFloor is not null) return;
            ConnectionString = _container.GetConnectionString();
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
        if (_container is not null) await _container.DisposeAsync();
    }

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

    private static bool IsCi =>
        Environment.GetEnvironmentVariable("CI") is { Length: > 0 } ci
        && (ci.Equals("true", StringComparison.OrdinalIgnoreCase) || ci == "1");
}
