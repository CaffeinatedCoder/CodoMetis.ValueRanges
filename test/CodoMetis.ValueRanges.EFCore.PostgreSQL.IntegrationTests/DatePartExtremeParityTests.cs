using CodoMetis.ValueRanges.Oracles;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// With Npgsql's infinity conversions on, a part of a temporal value read out of a type of this library answers as memory
/// does at the extremes the server stores as <c>-infinity</c> / <c>infinity</c>, and away from them (#940): every property
/// and translated arithmetic of every temporal element type, read from a range's bounds and <c>Clamp</c>, a range set's
/// bounds, a value set's elements and a range's <c>Values()</c>. The grid is <see cref="DatePartExtremeGrid"/>; a plain
/// column of each element type runs beside it as the control, and shows Npgsql's own answers, which this does not change.
/// </summary>
[TestClass]
public sealed class DatePartExtremeParityTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EveryPartOfEverySite_AnswersAsInMemory_AtBothExtremes()
    {
        ContainerLifecycle.RequireServer();
        Assert.IsTrue(DatePartExtremeGrid.InfinityConversions, "this project runs with Npgsql's infinity conversions on");

        var outcome = await DatePartExtremeGrid.Run(ContainerLifecycle.ServerConnectionString!, "valueranges_date_part_extremes");
        outcome.Write(TestContext);

        Assert.IsEmpty(outcome.NotWritten, "rows not written:\n" + string.Join('\n', outcome.NotWritten));
        Assert.IsGreaterThan(3000, outcome.Asked, "too few questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeParityTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartOfEverySite_AnswersAsInMemory_AtBothExtremes));
    }

    /// <summary>
    /// The same parts with something between the place and the part (#1011): a projection, <c>??</c>, <c>?:</c>, a subquery or a
    /// derived table. A plain column through the same carriers keeps Npgsql's own SQL, also beside a bound.
    /// </summary>
    [TestMethod]
    public async Task EveryPartThroughEveryCarrier_AnswersAsInMemory_AtBothExtremes()
    {
        ContainerLifecycle.RequireServer();

        var outcome = await DatePartCarrierGrid.Run(ContainerLifecycle.ServerConnectionString!, "valueranges_date_part_carriers");
        outcome.Write(TestContext);

        Assert.IsEmpty(outcome.NotWritten, "rows not written:\n" + string.Join('\n', outcome.NotWritten));
        Assert.IsGreaterThan(10000, outcome.Asked, "too few questions were asked");
        Assert.IsGreaterThan(1000, outcome.ControlAsked, "too few control questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeParityTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartThroughEveryCarrier_AnswersAsInMemory_AtBothExtremes), rowPrefix: "| ");
    }
}
