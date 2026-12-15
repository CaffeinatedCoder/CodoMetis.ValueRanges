namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The last-day half of the SQL guard grid (#870) with Npgsql's infinity conversions on, the default (#939): the cells
/// of <see cref="SqlGuardGridLastDay"/>, which <c>SqlGuardGridInfinityDisabledTests</c> runs with them off.
/// </summary>
[TestClass]
public sealed class SqlGuardGridLastDayTests : SqlGuardGridLastDay
{
    protected override string? ServerConnectionString => ContainerLifecycle.ServerConnectionString;

    protected override void RequireDatabase() => ContainerLifecycle.RequireDatabase();
}
