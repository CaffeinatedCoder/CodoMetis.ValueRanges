using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;
using CodoMetis.ValueRanges.Oracles;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The grid of #940 (<see cref="DatePartExtremeGrid"/>) with <c>Npgsql.DisableDateTimeInfinityConversions</c> set: the
/// extremes reach the server as the finite values they are, so every part answers as memory does without an arm, and the
/// rewrite that answers them where they are infinities writes none.
/// </summary>
/// <remarks>
/// A row the server cannot hold is not written, and is listed: NodaTime's first values (-9998) are below PostgreSQL's
/// 4713 BC, and a date range ending on the last day is refused (#627).
/// </remarks>
[TestClass]
public sealed class DatePartExtremeInfinityDisabledTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EveryPartOfEverySite_AnswersAsInMemory_WithNoInfinityStored()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsFalse(DatePartExtremeGrid.InfinityConversions, "this project runs with Npgsql's infinity conversions off");

        var outcome = await DatePartExtremeGrid.Run(ContainerLifecycle.ConnectionString!, "valueranges_date_part_extremes_finite");
        outcome.Write(TestContext);

        Assert.IsGreaterThan(2000, outcome.Asked, "too few questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeInfinityDisabledTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartOfEverySite_AnswersAsInMemory_WithNoInfinityStored));
    }

    /// <summary>A step by a value that is NULL is NULL, where no arm for an infinity stands before it either.</summary>
    [TestMethod]
    public async Task AStepByANullArgument_IsNull()
    {
        ContainerLifecycle.RequireDatabase();
        await DatePartCarrierGrid.NullArguments(ContainerLifecycle.ConnectionString!, "valueranges_date_part_null_steps_finite");
    }

    /// <summary>The same parts through every carrier (#1011, <see cref="DatePartCarrierGrid"/>), and the same control.</summary>
    [TestMethod]
    public async Task EveryPartThroughEveryCarrier_AnswersAsInMemory_WithNoInfinityStored()
    {
        ContainerLifecycle.RequireDatabase();

        var outcome = await DatePartCarrierGrid.Run(ContainerLifecycle.ConnectionString!, "valueranges_date_part_carriers_finite");
        outcome.Write(TestContext);

        Assert.IsGreaterThan(5000, outcome.Asked, "too few questions were asked");
        Assert.IsGreaterThan(1000, outcome.ControlAsked, "too few control questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeInfinityDisabledTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartThroughEveryCarrier_AnswersAsInMemory_WithNoInfinityStored), rowPrefix: "| ");
    }
}
