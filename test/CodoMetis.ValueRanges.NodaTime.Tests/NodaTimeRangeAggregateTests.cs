using CodoMetis.ValueRanges.Tests;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// The core's generic <c>RangeAgg</c> and <c>RangeIntersectAgg</c> serve the NodaTime range types too
/// (#549); the same linked sweep checks them over this package's range types.
/// </summary>
[TestClass]
public class NodaTimeRangeAggregateTests
{
    [TestMethod]
    public void EveryRangeOverload_SkipsANullRangeWhereverItStands()
    {
        var failures = AggregateNullInputs.Disagreements(typeof(LocalDateRange).Assembly, minimumRangeTypes: 4);

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
