using System.Globalization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The measure of a range, per element type. Two conventions carry the whole surface: a discrete
/// domain counts its values (both bounds included), a continuous one measures the span between
/// the bounds, and every unbounded shape measures <see langword="null"/> because there is no
/// number to give.
/// </summary>
[TestClass]
public class RangeLengthTests
{
    // -------------------------------------------------------------------------
    // Discrete domains count, inclusive of both ends
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Int32_CountsValuesInclusiveOfBothBounds()
    {
        Assert.AreEqual(10L, Int32Range.CreateFinite(1, 10).Length);
        Assert.AreEqual(1L, Int32Range.CreateFinite(5, 5).Length);
    }

    /// <summary>
    /// The half-open spelling canonicalizes to closed before the measure is taken, so both
    /// spellings of the same set measure the same.
    /// </summary>
    [TestMethod]
    public void Int32_HalfOpenSpelling_MeasuresTheSameAsItsClosedForm()
    {
        var halfOpen = Int32Range.CreateFinite(1, 11, true, false);  // [1,11) ≡ [1,10]
        var closed   = Int32Range.CreateFinite(1, 10);

        Assert.AreEqual(closed, halfOpen);
        Assert.AreEqual(closed.Length, halfOpen.Length);
        Assert.AreEqual(10L, halfOpen.Length);
    }

    [TestMethod]
    public void Date_CountsDaysInclusive()
    {
        var january = DateRange.CreateFinite(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31));

        Assert.AreEqual(31, january.Length, "a calendar month measures its own number of days");
        Assert.AreEqual(1, DateRange.CreateFinite(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 1)).Length);
    }

    [TestMethod]
    public void Date_LeapDayIsCounted()
        => Assert.AreEqual(29, DateRange.CreateFinite(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29)).Length);

    [TestMethod]
    public void Int64_CountsValuesInclusiveOfBothBounds()
        => Assert.AreEqual(10L, Int64Range.CreateFinite(1L, 10L).Length);

    /// <summary>
    /// The one case where the count does not fit the type that reports it: the near-full domain
    /// holds more than <see cref="long.MaxValue"/> values. Computed in decimal and refused,
    /// rather than wrapping to a plausible negative.
    /// </summary>
    [TestMethod]
    public void Int64_CountExceedingLongMaxValue_IsNullRatherThanWrapped()
    {
        var whole = Int64Range.CreateFinite(long.MinValue, long.MaxValue);

        Assert.IsNull(whole.Length);

        // Just inside the representable count, to show the refusal is not blanket.
        var representable = Int64Range.CreateFinite(0L, long.MaxValue - 1);
        Assert.AreEqual(long.MaxValue, representable.Length);
    }

    // -------------------------------------------------------------------------
    // Continuous domains measure the span
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Decimal_MeasuresTheSpanNotACount()
        => Assert.AreEqual(4m, DecimalRange.CreateFinite(1m, 5m, true, true).Length);

    /// <summary>
    /// A continuous span does not depend on which side claims the boundary point — unlike a
    /// discrete count, where inclusiveness moves the canonical bound.
    /// </summary>
    [TestMethod]
    public void Decimal_InclusivenessDoesNotChangeTheSpan()
    {
        Assert.AreEqual(4m, DecimalRange.CreateFinite(1m, 5m, true, true).Length);
        Assert.AreEqual(4m, DecimalRange.CreateFinite(1m, 5m, true, false).Length);
        Assert.AreEqual(4m, DecimalRange.CreateFinite(1m, 5m, false, true).Length);
    }

    [TestMethod]
    public void DateTime_MeasuresElapsedTime()
    {
        var shift = DateTimeRange.CreateFinite(
            new DateTime(2024, 6, 15, 9, 0, 0), new DateTime(2024, 6, 15, 17, 30, 0));

        Assert.AreEqual(TimeSpan.FromHours(8.5), shift.Length);
    }

    [TestMethod]
    public void DateTimeOffset_MeasuresRealElapsedTimeAcrossOffsets()
    {
        // 09:00+02:00 to 09:00+00:00 is two hours of real time, not zero.
        var window = DateTimeOffsetRange.CreateFinite(
            new DateTimeOffset(2024, 6, 15, 9, 0, 0, TimeSpan.FromHours(2)),
            new DateTimeOffset(2024, 6, 15, 9, 0, 0, TimeSpan.Zero));

        Assert.AreEqual(TimeSpan.FromHours(2), window.Length);
    }

    [TestMethod]
    public void Time_MeasuresElapsedTime()
        => Assert.AreEqual(
            TimeSpan.FromHours(8),
            TimeRange.CreateFinite(new TimeOnly(9, 0), new TimeOnly(17, 0), true, true).Length);

    // -------------------------------------------------------------------------
    // The shapes with no measure
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Empty_MeasuresZero()
    {
        Assert.AreEqual(0L, Int32Range.Empty.Length);
        Assert.AreEqual(0L, Int64Range.Empty.Length);
        Assert.AreEqual(0, DateRange.Empty.Length);
        Assert.AreEqual(0m, DecimalRange.Empty.Length);
        Assert.AreEqual(TimeSpan.Zero, DateTimeRange.Empty.Length);
        Assert.AreEqual(TimeSpan.Zero, DateTimeOffsetRange.Empty.Length);
        Assert.AreEqual(TimeSpan.Zero, TimeRange.Empty.Length);
    }

    [TestMethod]
    public void UnboundedAndInfinite_MeasureNull()
    {
        Assert.IsNull(Int32Range.CreateUnboundedStart(10, true).Length);
        Assert.IsNull(Int32Range.CreateUnboundedEnd(10).Length);
        Assert.IsNull(Int32Range.Infinite.Length);

        Assert.IsNull(DateRange.CreateUnboundedEnd(new DateOnly(2024, 1, 1)).Length);
        Assert.IsNull(DecimalRange.Infinite.Length);
        Assert.IsNull(DateTimeRange.CreateUnboundedStart(DateTime.UnixEpoch, true).Length);
    }

    /// <summary>
    /// Zero and null mean different things and must not be conflated: the empty range contains
    /// nothing (a measure of zero), an unbounded one contains too much to measure.
    /// </summary>
    [TestMethod]
    public void EmptyAndUnbounded_AreDistinguishable()
    {
        Assert.AreEqual(0L, Int32Range.Empty.Length);
        Assert.IsNull(Int32Range.Infinite.Length);
        Assert.AreNotEqual(Int32Range.Empty.Length, Int32Range.Infinite.Length);
    }

    // -------------------------------------------------------------------------
    // A bound that stands for an infinity measures null, as an absent bound does (#662)
    // -------------------------------------------------------------------------

    /// <summary>
    /// <see cref="DateOnly.MaxValue"/> and <see cref="DateOnly.MinValue"/> are stored as
    /// <c>infinity</c> and <c>-infinity</c>, and <c>Shift</c> and <c>Expand</c> leave them where they
    /// are (#224). <c>Length</c> reads them the same way: there is no number of days to an infinity.
    /// The day before the maximum is one too as a closed end, because a column holding
    /// <c>[x,infinity)</c> loads as <c>[x,9999-12-30]</c>.
    /// </summary>
    [TestMethod]
    public void Date_BoundThatStandsForInfinity_MeasuresNull()
    {
        var day = new DateOnly(2026, 1, 1);

        Assert.IsNull(DateRange.CreateFinite(day, DateOnly.MaxValue).Length, "[x,infinity]");
        Assert.IsNull(DateRange.CreateFinite(day, DateOnly.MaxValue.AddDays(-1)).Length, "[x,infinity) as it loads");
        Assert.IsNull(DateRange.CreateFinite(DateOnly.MinValue, day).Length, "[-infinity,x]");
        Assert.IsNull(DateRange.CreateFinite(DateOnly.MinValue, DateOnly.MaxValue).Length);
        Assert.IsNull(DateRange.CreateFinite(DateOnly.MaxValue, DateOnly.MaxValue).Length, "[infinity,infinity]");
        Assert.IsNull(DateRange.Year(9999).Length, "a calendar range that reaches the last day");
    }

    /// <summary>
    /// The lower side mirrors the upper one (#664). A column holding <c>(-infinity,x)</c> loads as
    /// <c>[0001-01-02,x-1]</c>, so as a start the day after the minimum stands for <c>-infinity</c>,
    /// as the day before the maximum stands for <c>infinity</c> as an end. Until #664 such a range
    /// measured from 0001-01-02.
    /// </summary>
    [TestMethod]
    public void Date_StartThatStandsForAnExclusiveMinusInfinity_MeasuresNull()
    {
        var fromMinusInfinity = DateRange.Parse("(-infinity,2026-01-02)", null);
        Assert.AreEqual("[0001-01-02,2026-01-01]", fromMinusInfinity.ToString(), "as the column and the literal load");

        Assert.IsNull(fromMinusInfinity.Length, "(-infinity,x) as it loads");
        Assert.IsNull(DateRange.CreateFinite(DateOnly.MinValue.AddDays(1), DateOnly.MinValue.AddDays(1)).Length);
        Assert.IsNull(DateRange.CreateFinite(DateOnly.MinValue.AddDays(1), DateOnly.MaxValue.AddDays(-2)).Length);
    }

    /// <summary>
    /// The rule is exact: the last end and the first start that are dates still count. The first
    /// such start is 0001-01-03 since #664.
    /// </summary>
    [TestMethod]
    public void Date_BoundNextToAnInfinity_StillCounts()
    {
        var lastDate  = DateOnly.MaxValue.AddDays(-2);
        var firstDate = DateOnly.MinValue.AddDays(2);

        Assert.AreEqual(2, DateRange.CreateFinite(lastDate.AddDays(-1), lastDate).Length);
        Assert.AreEqual(2, DateRange.CreateFinite(firstDate, firstDate.AddDays(1)).Length);
        Assert.AreEqual(lastDate.DayNumber - firstDate.DayNumber + 1, DateRange.CreateFinite(firstDate, lastDate).Length);
        Assert.AreEqual(2912441, DateRange.CreateFinite(new DateOnly(2026, 1, 1), lastDate).Length, "the number docs/migration.md shows");
    }

    [TestMethod]
    public void DateTime_BoundThatStandsForInfinity_MeasuresNull()
    {
        var moment = new DateTime(2026, 1, 1, 9, 0, 0);

        Assert.IsNull(DateTimeRange.CreateFinite(moment, DateTime.MaxValue).Length);
        Assert.IsNull(DateTimeRange.CreateFinite(moment, DateTime.MaxValue, true, true).Length);
        Assert.IsNull(DateTimeRange.CreateFinite(DateTime.MinValue, moment).Length);
        Assert.IsNull(DateTimeRange.CreateFinite(DateTime.MinValue, moment, false, false).Length);
        Assert.IsNull(DateTimeRange.CreateFinite(DateTime.MinValue, DateTime.MaxValue).Length);
    }

    /// <summary>One tick inside either extreme is a time, and measures. Holds with or without #662.</summary>
    [TestMethod]
    public void DateTime_BoundNextToAnInfinity_StillMeasures()
    {
        var first = DateTime.MinValue.AddTicks(1);
        var last  = DateTime.MaxValue.AddTicks(-1);

        Assert.AreEqual(last - first, DateTimeRange.CreateFinite(first, last).Length);
    }

    [TestMethod]
    public void DateTimeOffset_BoundThatStandsForInfinity_MeasuresNull()
    {
        var moment = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(2));

        Assert.IsNull(DateTimeOffsetRange.CreateFinite(moment, DateTimeOffset.MaxValue).Length);
        Assert.IsNull(DateTimeOffsetRange.CreateFinite(moment, DateTimeOffset.MaxValue, true, true).Length);
        Assert.IsNull(DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, moment).Length);
        Assert.IsNull(DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, moment, false, false).Length);
        Assert.IsNull(DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, DateTimeOffset.MaxValue).Length);
    }

    /// <summary>One tick inside either extreme is an instant, and measures. Holds with or without #662.</summary>
    [TestMethod]
    public void DateTimeOffset_BoundNextToAnInfinity_StillMeasures()
    {
        var first = DateTimeOffset.MinValue.AddTicks(1);
        var last  = DateTimeOffset.MaxValue.AddTicks(-1);

        Assert.AreEqual(last - first, DateTimeOffsetRange.CreateFinite(first, last).Length);
    }

    /// <summary>
    /// The types without a value that stands for an infinity measure to their extremes as before:
    /// <c>time</c> has no infinity, and the numeric ranges store their extremes as numbers.
    /// Holds with or without #662.
    /// </summary>
    [TestMethod]
    public void TypesWithoutAnInfinityValue_MeasureToTheirExtremes()
    {
        Assert.AreEqual(TimeOnly.MaxValue - TimeOnly.MinValue, TimeRange.CreateFinite(TimeOnly.MinValue, TimeOnly.MaxValue).Length);
        Assert.AreEqual(4294967296L, Int32Range.CreateFinite(int.MinValue, int.MaxValue).Length);
    }

    /// <summary>
    /// A <see cref="DecimalRange"/> straddling zero can be wider than <see cref="decimal"/> itself,
    /// and there is no wider type to measure it in — so <c>Length</c> answers
    /// <see langword="null"/>, as <c>Int64Range</c> does for a count above
    /// <see cref="long.MaxValue"/>.
    /// </summary>
    /// <remarks>
    /// It threw <see cref="OverflowException"/> out of the property until 7.0.0 — the only measure
    /// in the family that could fail, where its sibling had already established the answer.
    /// </remarks>
    [TestMethod]
    public void Length_Decimal_SpanWiderThanTheDomain_IsNullRatherThanThrowing()
    {
        Assert.IsNull(DecimalRange.CreateFinite(decimal.MinValue, decimal.MaxValue).Length);
        Assert.IsNull(DecimalRange.CreateFinite(-1m, decimal.MaxValue).Length);
    }

    /// <summary>
    /// The refusal is exact, not approximate: a span of exactly <see cref="decimal.MaxValue"/>
    /// still measures. A guard that rounded would take these with it.
    /// </summary>
    [TestMethod]
    public void Length_Decimal_WidestRepresentableSpan_StillMeasures()
    {
        Assert.AreEqual(decimal.MaxValue, DecimalRange.CreateFinite(0m, decimal.MaxValue).Length);
        Assert.AreEqual(decimal.MaxValue, DecimalRange.CreateFinite(decimal.MinValue, 0m).Length);
        Assert.AreEqual(decimal.MaxValue, DecimalRange.CreateFinite(-1m, decimal.MaxValue - 1m).Length);

        // One unit wider on the same lower bound is where it tips over.
        Assert.IsNull(DecimalRange.CreateFinite(-1m, decimal.MaxValue).Length);
    }

    /// <summary>
    /// Within half a unit of <see cref="decimal.MaxValue"/> the rule is the subtraction's own: a span that
    /// rounds to <see cref="decimal.MaxValue"/> measures it, and one that rounds past it is
    /// <see langword="null"/>. The exact span <c>decimal.MaxValue + 0.5</c> rounds half to even, so up.
    /// </summary>
    /// <remarks>
    /// Until #670 the guard compared with <c>decimal.MaxValue + start</c>, which is itself rounded to 96 bits.
    /// The first four ranges threw <see cref="OverflowException"/> out of the property, and the next two
    /// answered <see langword="null"/> for a span the subtraction has.
    /// </remarks>
    [TestMethod]
    [DataRow("-1.5", "79228162514264337593543950334", null)]
    [DataRow("-9.5", "79228162514264337593543950326", null)]
    [DataRow("-3.50", "79228162514264337593543950332", null)]
    [DataRow("-5.5", "79228162514264337593543950330", null)]
    [DataRow("-79228162514264337593543950335", "0.00000000000181", "79228162514264337593543950335")]
    [DataRow("-79228162514264337593543950335", "0.09999997", "79228162514264337593543950335")]
    [DataRow("-79228162514264337593543950335", "0.4999999999999999999999999999", "79228162514264337593543950335")]
    [DataRow("-79228162514264337593543950335", "0.5", null)]
    [DataRow("-0.4", "79228162514264337593543950335", "79228162514264337593543950335")]
    [DataRow("-0.5", "79228162514264337593543950335", null)]
    [DataRow("-1.4999999999999999999999999999", "79228162514264337593543950334", "79228162514264337593543950335")]
    [DataRow("-1.5000000000000000000000000001", "79228162514264337593543950334", null)]
    public void Length_Decimal_WithinHalfAUnitOfTheMaximum_IsWhatTheSubtractionGives(string start, string end, string? expected)
    {
        var range = DecimalRange.CreateFinite(decimal.Parse(start, CultureInfo.InvariantCulture), decimal.Parse(end, CultureInfo.InvariantCulture));

        decimal? length;
        try { length = range.Length; }
        catch (OverflowException) { Assert.Fail($"{range}.Length threw OverflowException out of the property."); return; }

        Assert.AreEqual(expected is null ? null : decimal.Parse(expected, CultureInfo.InvariantCulture), length, $"{range}.Length");
    }

    /// <summary>
    /// <c>Length</c> is <c>end - start</c> as <see cref="decimal"/> computes it, digit for digit and with its
    /// scale, and <see langword="null"/> exactly where that subtraction throws: over ranges built at the
    /// boundary, on either side of zero, and over ranges with any bounds.
    /// </summary>
    /// <remarks>
    /// The reference is the subtraction itself, so the guard is compared with what it guards. A range built at
    /// the boundary has one bound a whole number close to an extreme and the other a small number with a
    /// fraction on either side of a half, which is the only place the overflow depends on a rounding.
    /// </remarks>
    [TestMethod]
    public void Length_Decimal_OverGeneratedRanges_IsTheSubtractionOrNullWhereItThrows()
    {
        var random   = new Random(670);
        var failures = new List<string>();
        var (kept, refused, overflowed, measured) = (0, 0, 0, 0);

        void Check(decimal start, decimal end, bool atTheBoundary)
        {
            decimal? subtraction;
            try { subtraction = end - start; }
            catch (OverflowException) { subtraction = null; }

            string actual;
            try { actual = Show(DecimalRange.CreateFinite(start, end).Length); }
            catch (OverflowException) { actual = "OverflowException"; }

            if (actual != Show(subtraction) && failures.Count < 20)
                failures.Add($"[{start.ToString(CultureInfo.InvariantCulture)},{end.ToString(CultureInfo.InvariantCulture)}]: Length {actual}, end - start {Show(subtraction)}");

            switch (atTheBoundary, subtraction)
            {
                case (true, null):  refused++; break;
                case (true, _):     kept++; break;
                case (false, null): overflowed++; break;
                default:            measured++; break;
            }
        }

        for (var i = 0; i < 20_000; i++)
        {
            var scale    = random.Next(1, 29);
            var unit     = new decimal(1, 0, 0, false, (byte)scale);
            var fraction = random.Next(6) switch
            {
                0 => 0.5m,
                1 => 0.5m - unit,
                2 => 0.5m + unit,
                3 => unit,
                4 => 1m - unit,
                _ => new decimal(random.Next(), random.Next(), random.Next(0x204FCE5E), false, 28)
            };

            // A whole part the fraction still fits beside: 28 digits in all.
            var whole = (decimal)random.NextInt64(0, (long)Math.Pow(10, Math.Min(28 - fraction.Scale, 18)));
            var small = whole + fraction;
            // Two in three leave no room below the maximum, so the fraction alone decides.
            var huge  = decimal.MaxValue - whole - Math.Max(0, random.Next(-3, 3));

            if (random.Next(2) == 0) Check(-small, huge, atTheBoundary: true);
            else Check(-huge, small, atTheBoundary: true);
        }

        for (var i = 0; i < 50_000; i++)
        {
            var (a, b) = (Anywhere(random), Anywhere(random));
            Check(Math.Min(a, b), Math.Max(a, b), atTheBoundary: false);
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
        Assert.IsTrue(kept >= 5_000 && refused >= 5_000 && overflowed >= 2_000 && measured >= 20_000,
                      $"The generator must reach both sides of the boundary: {kept} kept and {refused} refused at it, {overflowed} overflowed and {measured} measured elsewhere.");

        static string Show(decimal? value)
            => value is null ? "null" : $"{value.Value.ToString(CultureInfo.InvariantCulture)} (scale {value.Value.Scale})";

        static decimal Anywhere(Random random)
        {
            // Every third value sits at an extreme, so a third of the pairs straddle zero widely enough to overflow.
            var high = random.Next(3) == 0 ? -1 : random.Next();
            return new decimal(random.Next(), random.Next(), high, random.Next(2) == 0, (byte)(random.Next(3) == 0 ? 0 : random.Next(0, 29)));
        }
    }

    /// <summary>
    /// The same boundary on the sibling that already had the guard, asserted from both directions
    /// so an off-by-one in either would show.
    /// </summary>
    [TestMethod]
    public void Length_Int64_RefusalBoundary_IsExact()
    {
        Assert.AreEqual(long.MaxValue, Int64Range.CreateFinite(1L, long.MaxValue).Length);
        Assert.AreEqual(long.MaxValue, Int64Range.CreateFinite(long.MinValue + 1, -1L).Length);

        Assert.IsNull(Int64Range.CreateFinite(0L, long.MaxValue).Length);
        Assert.IsNull(Int64Range.CreateFinite(long.MinValue, -1L).Length);
    }
}
