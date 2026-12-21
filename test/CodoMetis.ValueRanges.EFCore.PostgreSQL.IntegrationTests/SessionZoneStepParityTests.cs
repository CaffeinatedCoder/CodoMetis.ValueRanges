using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A step of days or months from a bound, or into a range, is the same in every session (#1056): PostgreSQL adds an
/// interval's days on the session's clock, so a Berlin session was an hour off across a daylight-saving change, without an error.
/// </summary>
[TestClass]
public sealed class SessionZoneStepParityTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AStepOfThisLibrarys_AnswersAsInMemory_InEverySession()
    {
        ContainerLifecycle.RequireServer();

        var outcome = await SessionZoneStepGrid.Run(await CompositionDatabase.Create("session_zone_steps"));
        TestContext.WriteLine($"asked {outcome.Asked}, controls {outcome.ControlAsked}");

        Assert.IsGreaterThan(1500, outcome.Asked, "too few questions were asked");
        Assert.IsEmpty(outcome.Untranslated, string.Join("; ", outcome.Untranslated.Distinct()));
        Candidates.Verdict(nameof(SessionZoneStepParityTests), outcome.Failures, $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 100);
    }
}
