using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;
using CodoMetis.ValueRanges.Oracles;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The grid of #1056 (<see cref="SessionZoneStepGrid"/>) with <c>Npgsql.DisableDateTimeInfinityConversions</c> set, where a step
/// is held in its domain without an arm for the infinities.
/// </summary>
[TestClass]
public sealed class SessionZoneStepInfinityDisabledTests
{
    [TestMethod]
    public async Task AStepOfThisLibrarys_AnswersAsInMemory_InEverySession()
    {
        ContainerLifecycle.RequireDatabase();

        // EnsureCreated makes the database of its own.
        var database = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString!) { Database = "valueranges_session_zone_steps" }.ConnectionString;
        var outcome  = await SessionZoneStepGrid.Run(database);

        Assert.IsGreaterThan(1500, outcome.Asked, "too few questions were asked");
        Assert.IsEmpty(outcome.Untranslated, string.Join("; ", outcome.Untranslated.Distinct()));
        Candidates.Verdict(nameof(SessionZoneStepInfinityDisabledTests), outcome.Failures, $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 100);
    }
}
