using System.Globalization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The argument checks of <c>Split</c>, the stepping <c>Values</c>, the calendar periods and
/// <c>TimeRange</c>'s arithmetic at the edges of the day, each held where nothing further down
/// answers the same way. A step of zero is refused by the walk too, but only for a range that has a
/// start to move: on the empty range the check at the call is the only one, and without it a wrong
/// step yields nothing instead of throwing (#1062, the mutation run).
/// </summary>
[TestClass]
public class RangeStepArgumentTests
{
    private static readonly DateOnly June1 = new(2026, 6, 1);
    private static readonly DateTime Noon = new(2026, 6, 1, 12, 0, 0);

    /// <summary>
    /// Every fixed-step member of the core range types: its name, the name of its step parameter, and
    /// the call over the empty range (<c>true</c>) or a bounded one, with a step of <c>sign</c> units.
    /// </summary>
    private static readonly (string Member, string Parameter, Func<bool, int, object> Call)[] SteppingMembers =
    [
        ("Int32Range.Split", "step", (empty, sign) => (empty ? Int32Range.Empty : Int32Range.CreateFinite(1, 10)).Split(sign)),
        ("Int32Range.Values", "step", (empty, sign) => (empty ? Int32Range.Empty : Int32Range.CreateFinite(1, 10)).Values(sign)),
        ("Int64Range.Split", "step", (empty, sign) => (empty ? Int64Range.Empty : Int64Range.CreateFinite(1, 10)).Split(sign)),
        ("Int64Range.Values", "step", (empty, sign) => (empty ? Int64Range.Empty : Int64Range.CreateFinite(1, 10)).Values(sign)),
        ("DecimalRange.Split", "step", (empty, sign) => (empty ? DecimalRange.Empty : DecimalRange.CreateFinite(1m, 10m)).Split(sign)),
        ("DateRange.Split", "days", (empty, sign) => (empty ? DateRange.Empty : DateRange.Month(2026, 6)).Split(sign)),
        ("DateRange.Values", "days", (empty, sign) => (empty ? DateRange.Empty : DateRange.Month(2026, 6)).Values(sign)),
        ("TimeRange.Split", "step", (empty, sign) => (empty ? TimeRange.Empty : TimeRange.CreateFinite(new TimeOnly(9, 0), new TimeOnly(17, 0))).Split(TimeSpan.FromHours(sign))),
        ("DateTimeRange.Split", "step", (empty, sign) => (empty ? DateTimeRange.Empty : DateTimeRange.CreateFinite(Noon, Noon.AddDays(1))).Split(TimeSpan.FromHours(sign))),
        ("DateTimeOffsetRange.Split", "step", (empty, sign) => (empty ? DateTimeOffsetRange.Empty : DateTimeOffsetRange.CreateFinite(new DateTimeOffset(Noon, TimeSpan.Zero), new DateTimeOffset(Noon.AddDays(1), TimeSpan.Zero))).Split(TimeSpan.FromHours(sign)))
    ];

    [TestMethod]
    public void AStepOfZeroOrLess_ThrowsAtTheCall_OnTheEmptyRangeToo_AndNamesItsParameter()
    {
        foreach (var (member, parameter, call) in SteppingMembers)
        foreach (var empty in new[] { true, false })
        foreach (var sign in new[] { 0, -1 })
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => call(empty, sign), $"{member}, a step of {sign}, {(empty ? "the empty range" : "a bounded range")}");

            Assert.AreEqual(parameter, exception.ParamName, member);
        }
    }

    [TestMethod]
    public void SplitByAPeriod_ANullFunction_ThrowsAtTheCall_OnTheEmptyRangeToo()
    {
        Func<DateOnly, DateRange> none = null!;

        Assert.AreEqual("period", Assert.ThrowsExactly<ArgumentNullException>(() => DateRange.Month(2026, 6).Split(none)).ParamName);
        Assert.AreEqual("period", Assert.ThrowsExactly<ArgumentNullException>(() => DateRange.Empty.Split(none)).ParamName);
    }

    /// <summary>
    /// The second boundary of a step of 2^62 from zero is 2^63, one past the last value: the walk ends
    /// there with the piece that reaches the maximum.
    /// </summary>
    [TestMethod]
    public void Int64_AStepWhoseSecondMultipleIsPastTheMaximum_EndsTheWalkAtTheMaximum()
    {
        const long step = 1L << 62;
        var all = Int64Range.CreateFinite(0, long.MaxValue);

        Assert.AreEqual("[0,4611686018427387903] [4611686018427387904,9223372036854775807]", string.Join(" ", all.Split(step).Take(5)));
        CollectionAssert.AreEqual(new[] { 0, step }, all.Values(step).Take(5).ToArray());
    }

    /// <summary>
    /// A step past the maximum from a start near it: the range has one value to give. Unchecked, the
    /// sum wraps to a negative value, which is below the range's end and so was the next value.
    /// </summary>
    [TestMethod]
    public void Int64_AStepPastTheMaximum_YieldsTheStartAlone()
    {
        var top = Int64Range.CreateFinite(long.MaxValue - 10, long.MaxValue);

        CollectionAssert.AreEqual(new[] { long.MaxValue - 10 }, top.Values(20).Take(5).ToArray());
        Assert.AreEqual("[9223372036854775797,9223372036854775807]", string.Join(" ", top.Split(20).Take(5)));
    }

    /// <summary>
    /// A step no value of the element type is apart: one piece, the range itself.
    /// </summary>
    [TestMethod]
    public void AStepWiderThanTheDomain_IsOnePiece()
    {
        var hours = TimeRange.CreateFinite(new TimeOnly(9, 0), new TimeOnly(17, 0));
        var day   = DateTimeRange.CreateFinite(Noon, Noon.AddDays(1));
        var days  = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(Noon, TimeSpan.Zero), new DateTimeOffset(Noon.AddDays(1), TimeSpan.Zero));

        CollectionAssert.AreEqual(new[] { hours }, hours.Split(TimeSpan.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { day }, day.Split(TimeSpan.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { days }, days.Split(TimeSpan.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { DateRange.Month(2026, 6) }, DateRange.Month(2026, 6).Split(int.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { June1 }, DateRange.Month(2026, 6).Values(int.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { Int32Range.CreateFinite(1, 10) }, Int32Range.CreateFinite(1, 10).Split(int.MaxValue).Take(3).ToArray());
    }

    [TestMethod]
    public void Quarter_OutsideOneToFour_NamesTheQuarter()
    {
        foreach (var quarter in new[] { int.MinValue, -1, 0, 5, int.MaxValue })
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => DateRange.Quarter(2026, quarter), $"quarter {quarter}");

            Assert.AreEqual("quarter", exception.ParamName);
            Assert.AreEqual(quarter, exception.ActualValue);
        }
    }

    /// <summary>
    /// Week 51 of 9999 ends on December 26 and is the last that fits; week 52 starts on Monday the
    /// 27th and would end in the year 10000. The refusal says so, where <see cref="DateOnly.AddDays"/>
    /// would only report a value out of range.
    /// </summary>
    [TestMethod]
    public void IsoWeek_TheLastWeekBeforeTheMaximum_IsAnswered_AndTheNextSaysWhyNot()
    {
        Assert.AreEqual("[9999-12-20,9999-12-26]", DateRange.IsoWeek(9999, 51).ToString());
        Assert.AreEqual(DateRange.IsoWeek(9999, 51), DateRange.IsoWeek(new DateOnly(9999, 12, 26)));

        foreach (var call in new Func<DateRange>[] { () => DateRange.IsoWeek(9999, 52), () => DateRange.IsoWeek(new DateOnly(9999, 12, 27)), () => DateRange.IsoWeek(DateOnly.MaxValue) })
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => call());

            StringAssert.Contains(exception.Message, "runs past DateOnly.MaxValue");
            Assert.AreEqual(new DateOnly(9999, 12, 27), exception.ActualValue);
        }
    }

    /// <summary>
    /// A bound may land on the first or the last tick of the day; one tick further leaves it.
    /// </summary>
    [TestMethod]
    public void TimeRange_ShiftAndExpand_ReachBothEndsOfTheDay_AndNoFurther()
    {
        var tick      = TimeSpan.FromTicks(1);
        var morning   = TimeRange.CreateFinite(new TimeOnly(1, 0), new TimeOnly(2, 0));
        var evening   = TimeRange.CreateFinite(new TimeOnly(22, 0), new TimeOnly(23, 0), true, true);
        var toTheEnd  = TimeOnly.MaxValue - new TimeOnly(23, 0);

        Assert.AreEqual(TimeRange.CreateFinite(TimeOnly.MinValue, new TimeOnly(1, 0)), morning.Shift(TimeSpan.FromHours(-1)));
        Assert.AreEqual(TimeRange.CreateFinite(new TimeOnly(22, 0).Add(toTheEnd), TimeOnly.MaxValue, true, true), evening.Shift(toTheEnd));

        var inner = TimeRange.CreateFinite(new TimeOnly(1), new TimeOnly(TimeOnly.MaxValue.Ticks - 1), true, true);
        Assert.AreEqual(TimeRange.CreateFinite(TimeOnly.MinValue, TimeOnly.MaxValue, true, true), inner.Expand(tick));

        Assert.ThrowsExactly<OverflowException>(() => morning.Shift(TimeSpan.FromHours(-1) - tick));
        Assert.ThrowsExactly<OverflowException>(() => evening.Shift(toTheEnd + tick));
        Assert.ThrowsExactly<OverflowException>(() => evening.Shift(TimeSpan.MaxValue));
        Assert.ThrowsExactly<OverflowException>(() => evening.Shift(TimeSpan.MinValue));
    }

    /// <summary>
    /// With an explicit format the provider applies; without one the text is the literal's, whatever
    /// the provider.
    /// </summary>
    [TestMethod]
    public void TimeRange_FormatValue_AnExplicitFormatTakesTheProvider()
    {
        var value = new TimeOnly(13, 30, 15);
        var fi    = CultureInfo.GetCultureInfo("fi-FI");

        Assert.AreEqual("13.30.15", value.ToString("T", fi), "the premise: fi-FI writes the time with dots");
        Assert.AreEqual("13.30.15", TimeRange.FormatValue(value, "T", fi));
        Assert.AreEqual("13:30:15", TimeRange.FormatValue(value, "T", null));
        Assert.AreEqual("13:30:15.0000000", TimeRange.FormatValue(value, null, fi));
        Assert.AreEqual("13:30:15.0000000", TimeRange.FormatValue(value, "", fi));
    }

    /// <inheritdoc cref="TimeRange_FormatValue_AnExplicitFormatTakesTheProvider"/>
    [TestMethod]
    public void DateTimeRanges_FormatValue_AnExplicitFormatTakesTheProvider()
    {
        var de     = CultureInfo.GetCultureInfo("de-DE");
        var local  = new DateTime(2026, 3, 15, 13, 30, 15, DateTimeKind.Unspecified);
        var offset = new DateTimeOffset(local, TimeSpan.FromHours(1));

        Assert.AreEqual("März", local.ToString("MMMM", de), "the premise: de-DE names the month its own way");

        Assert.AreEqual("März", DateTimeRange.FormatValue(local, "MMMM", de));
        Assert.AreEqual("March", DateTimeRange.FormatValue(local, "MMMM", null));
        Assert.AreEqual("2026-03-15T13:30:15.0000000", DateTimeRange.FormatValue(local, null, de));
        Assert.AreEqual("2026-03-15T13:30:15.0000000", DateTimeRange.FormatValue(local, "", de));

        Assert.AreEqual("März", DateTimeOffsetRange.FormatValue(offset, "MMMM", de));
        Assert.AreEqual("March", DateTimeOffsetRange.FormatValue(offset, "MMMM", null));
        Assert.AreEqual("2026-03-15T13:30:15.0000000+01:00", DateTimeOffsetRange.FormatValue(offset, null, de));
        Assert.AreEqual("2026-03-15T13:30:15.0000000+01:00", DateTimeOffsetRange.FormatValue(offset, "", de));
    }
}
