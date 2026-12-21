namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// <c>CreateBetween</c> as <c>docs/ranges.md#create-a-range</c> shows it (#1120). <c>OptionalBoundsContractTests</c>
/// holds every range type against the four-arm switch; these are the lines of the guide.
/// </summary>
[TestClass]
public sealed class CreateBetweenTests
{
    private static readonly DateOnly? From = new DateOnly(2026, 1, 1);
    private static readonly DateOnly? Until = new DateOnly(2026, 12, 31);

    [TestMethod]
    public void BothBounds_IsTheClosedRange_OfADiscreteType()
        => Assert.AreEqual("[2026-01-01,2026-12-31]", DateRange.CreateBetween(From, Until).ToString());

    [TestMethod]
    public void OnlyAnEnd_IncludesIt_WhereCreateUnboundedStartExcludesItByDefault()
    {
        Assert.AreEqual("(,2026-12-31]", DateRange.CreateBetween(null, Until).ToString());
        Assert.IsTrue(DateRange.CreateBetween(null, Until).Contains(Until!.Value));
        Assert.IsFalse(DateRange.CreateUnboundedStart(Until.Value).Contains(Until.Value));
    }

    [TestMethod]
    public void OnlyAStart_IsUnboundedOnTheRight()
        => Assert.AreEqual("[2026-01-01,)", DateRange.CreateBetween(From, null).ToString());

    [TestMethod]
    public void NoBound_IsTheWholeDomain()
        => Assert.AreSame(DateRange.Infinite, DateRange.CreateBetween(null, null));

    [TestMethod]
    public void AContinuousType_ExcludesItsEndByDefault_AsItsCreateFiniteDoes()
    {
        Assert.AreEqual(DecimalRange.CreateFinite(1m, 2m), DecimalRange.CreateBetween(1m, 2m));
        Assert.IsFalse(DecimalRange.CreateBetween(null, 2m).Contains(2m));
        Assert.IsTrue(DecimalRange.CreateBetween(null, 2m, endInclusive: true).Contains(2m));
    }

    [TestMethod]
    public void AStartAfterTheEnd_IsTheEmptyRange()
        => Assert.AreSame(DateRange.Empty, DateRange.CreateBetween(Until, From));
}
