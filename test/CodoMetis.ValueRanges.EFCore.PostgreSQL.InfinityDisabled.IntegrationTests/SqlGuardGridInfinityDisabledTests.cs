using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The last-day half of the SQL guard grid (#870) with <c>Npgsql.DisableDateTimeInfinityConversions</c> set, which is per
/// process, so these cells live in this project. The cells and their expectations are <see cref="SqlGuardGridLastDay"/>,
/// linked from the integration project, where <c>SqlGuardGridLastDayTests</c> runs them with the conversions on.
/// </summary>
[TestClass]
public sealed class SqlGuardGridInfinityDisabledTests : SqlGuardGridLastDay
{
    protected override string? ServerConnectionString => ContainerLifecycle.ConnectionString;

    protected override void RequireDatabase() => ContainerLifecycle.RequireDatabase();
}
