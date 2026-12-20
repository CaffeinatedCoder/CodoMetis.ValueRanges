using System.Globalization;
using NodaTime;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// The argument checks of <c>Split</c>, the stepping <c>Values</c> and the calendar periods on the
/// NodaTime ranges, each held where nothing further down answers the same way; a period taken
/// <c>n</c> times, unit by unit; and the provider an explicit format takes. A step of zero is refused
/// by the walk too, but only for a range that has a start to move: on the empty range the check at
/// the call is the only one (#1062, the mutation run).
/// </summary>
[TestClass]
public class NodaTimeStepArgumentTests
{
    private static readonly LocalDateTime Noon = new(2026, 6, 1, 12, 0);

    private static LocalDateRange Dates(bool empty) => empty ? LocalDateRange.Empty : LocalDateRange.Month(2026, 6);

    private static LocalDateTimeRange Times(bool empty) => empty ? LocalDateTimeRange.Empty : LocalDateTimeRange.CreateFinite(Noon, Noon.PlusDays(1));

    private static YearMonthRange Months(bool empty) => empty ? YearMonthRange.Empty : YearMonthRange.Year(2026);

    private static InstantRange Instants(bool empty)
        => empty ? InstantRange.Empty : InstantRange.CreateFinite(Instant.FromUtc(2026, 6, 1, 9, 0), Instant.FromUtc(2026, 6, 1, 10, 0));

    /// <summary>
    /// Every fixed-step member of the NodaTime range types that takes a number or a duration: its
    /// name, the name of its step parameter, and the call over the empty range (<c>true</c>) or a
    /// bounded one, with a step of <c>sign</c> units.
    /// </summary>
    private static readonly (string Member, string Parameter, Func<bool, int, object> Call)[] CountedSteps =
    [
        ("InstantRange.Split", "step", (empty, sign) => Instants(empty).Split(Duration.FromMinutes(sign))),
        ("YearMonthRange.Split", "months", (empty, sign) => Months(empty).Split(sign)),
        ("YearMonthRange.Values", "months", (empty, sign) => Months(empty).Values(sign))
    ];

    /// <summary>The members whose step is a <see cref="Period"/>.</summary>
    private static readonly (string Member, Func<bool, Period, object> Call)[] PeriodSteps =
    [
        ("LocalDateRange.Split", (empty, step) => Dates(empty).Split(step)),
        ("LocalDateRange.Values", (empty, step) => Dates(empty).Values(step)),
        ("LocalDateTimeRange.Split", (empty, step) => Times(empty).Split(step))
    ];

    [TestMethod]
    public void AStepOfZeroOrLess_ThrowsAtTheCall_OnTheEmptyRangeToo_AndNamesItsParameter()
    {
        foreach (var (member, parameter, call) in CountedSteps)
        foreach (var empty in new[] { true, false })
        foreach (var sign in new[] { 0, -1 })
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => call(empty, sign), $"{member}, a step of {sign}, {(empty ? "the empty range" : "a bounded range")}");

            Assert.AreEqual(parameter, exception.ParamName, member);
        }
    }

    /// <summary>
    /// A period of mixed signs, such as a month less a day, does move a June date forward, so the walk
    /// would take it; the check at the call refuses it rather than guess.
    /// </summary>
    [TestMethod]
    public void APeriodThatIsNotPositive_ThrowsAtTheCall_OnTheEmptyRangeToo()
    {
        var steps = new (string Name, Period Step)[]
        {
            ("zero", Period.Zero),
            ("a negative day", Period.FromDays(-1)),
            ("a month less a day", Period.FromMonths(1) - Period.FromDays(1))
        };

        foreach (var (member, call) in PeriodSteps)
        foreach (var empty in new[] { true, false })
        foreach (var (name, step) in steps)
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => call(empty, step), $"{member}, {name}, {(empty ? "the empty range" : "a bounded range")}");

            Assert.AreEqual("step", exception.ParamName, member);
            Assert.AreEqual(step, exception.ActualValue, member);
        }
    }

    [TestMethod]
    public void ANullPeriod_ThrowsAtTheCall_OnTheEmptyRangeToo()
    {
        foreach (var (member, call) in PeriodSteps)
        foreach (var empty in new[] { true, false })
        {
            var exception = Assert.ThrowsExactly<ArgumentNullException>(() => call(empty, null!), member);

            Assert.AreEqual("step", exception.ParamName, member);
        }
    }

    [TestMethod]
    public void SplitByAPeriodFunction_ANullFunction_ThrowsAtTheCall_OnTheEmptyRangeToo()
    {
        foreach (var empty in new[] { true, false })
        {
            Assert.AreEqual("period", Assert.ThrowsExactly<ArgumentNullException>(() => Dates(empty).Split((Func<LocalDate, LocalDateRange>)null!)).ParamName);
            Assert.AreEqual("period", Assert.ThrowsExactly<ArgumentNullException>(() => Months(empty).Split((Func<YearMonth, YearMonthRange>)null!)).ParamName);
        }
    }

    [TestMethod]
    public void Quarter_OutsideOneToFour_NamesTheQuarter()
    {
        foreach (var quarter in new[] { int.MinValue, -1, 0, 5, int.MaxValue })
        foreach (var call in new Func<object>[] { () => LocalDateRange.Quarter(2026, quarter), () => YearMonthRange.Quarter(2026, quarter) })
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => call(), $"quarter {quarter}");

            Assert.AreEqual("quarter", exception.ParamName);
            Assert.AreEqual(quarter, exception.ActualValue);
        }
    }

    /// <summary>
    /// The <c>n</c>-th boundary is the start plus <c>n</c> times the step, in every unit of the period:
    /// three pieces or more, because the first boundary is one step whatever the arithmetic. The walks
    /// are cut at eight elements, so one that stopped moving forward fails instead of running on.
    /// </summary>
    [TestMethod]
    public void LocalDateRange_SplitAndValues_CountEveryDateUnitFromTheStart()
    {
        var start = new LocalDate(2026, 1, 31);

        foreach (var unit in new[] { Period.FromYears(1), Period.FromMonths(1), Period.FromWeeks(1), Period.FromDays(1) })
        {
            var step     = unit + unit;
            var expected = Enumerable.Range(0, 5).Select(n => start.Plus(Multiplied(unit, 2 * n))).ToArray();
            var range    = LocalDateRange.CreateFinite(start, expected[^1]);

            CollectionAssert.AreEqual(expected, range.Values(step).Take(8).ToArray(), $"Values by {step}");
            CollectionAssert.AreEqual(expected, range.Split(step).Take(8).Select(piece => ((LocalDateRange.Finite)piece).Start).ToArray(), $"Split by {step}");
        }
    }

    [TestMethod]
    public void LocalDateTimeRange_Split_CountsEveryUnitFromTheStart()
    {
        var units = new[]
        {
            Period.FromYears(1), Period.FromMonths(1), Period.FromWeeks(1), Period.FromDays(1), Period.FromHours(1), Period.FromMinutes(1),
            Period.FromSeconds(1), Period.FromMilliseconds(1), Period.FromTicks(1), Period.FromNanoseconds(1)
        };

        foreach (var unit in units)
        {
            var step     = unit + unit;
            var expected = Enumerable.Range(0, 5).Select(n => Noon.Plus(Multiplied(unit, 2 * n))).ToArray();
            var range    = LocalDateTimeRange.CreateFinite(Noon, Noon.Plus(Multiplied(unit, 9)));

            CollectionAssert.AreEqual(expected, range.Split(step).Take(8).Select(piece => ((LocalDateTimeRange.Finite)piece).Start).ToArray(), $"Split by {step}");
        }
    }

    // A period of one unit taken n times, by adding: the test's own arithmetic, not the library's.
    private static Period Multiplied(Period unit, int times)
        => Enumerable.Repeat(unit, times).Aggregate(Period.Zero, (sum, next) => sum + next);

    /// <summary>
    /// A step no value of the element type is apart: one piece, the range itself.
    /// </summary>
    [TestMethod]
    public void AStepWiderThanTheDomain_IsOnePiece()
    {
        CollectionAssert.AreEqual(new[] { Months(false) }, Months(false).Split(int.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { new YearMonth(2026, 1) }, Months(false).Values(int.MaxValue).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { Instants(false) }, Instants(false).Split(Duration.MaxValue).Take(3).ToArray());

        foreach (var step in new[] { Period.FromYears(int.MaxValue), Period.FromMonths(int.MaxValue), Period.FromWeeks(int.MaxValue), Period.FromDays(int.MaxValue) })
        {
            CollectionAssert.AreEqual(new[] { Dates(false) }, Dates(false).Split(step).Take(3).ToArray(), $"LocalDateRange.Split by {step}");
            CollectionAssert.AreEqual(new[] { new LocalDate(2026, 6, 1) }, Dates(false).Values(step).Take(3).ToArray(), $"LocalDateRange.Values by {step}");
            CollectionAssert.AreEqual(new[] { Times(false) }, Times(false).Split(step).Take(3).ToArray(), $"LocalDateTimeRange.Split by {step}");
        }

        foreach (var step in new[] { Period.FromHours(long.MaxValue), Period.FromMinutes(long.MaxValue), Period.FromSeconds(long.MaxValue), Period.FromMilliseconds(long.MaxValue), Period.FromTicks(long.MaxValue), Period.FromNanoseconds(long.MaxValue) })
            CollectionAssert.AreEqual(new[] { Times(false) }, Times(false).Split(step).Take(3).ToArray(), $"LocalDateTimeRange.Split by {step}");
    }

    [TestMethod]
    public void YearMonthRange_Expand_ByTheSmallestInt_Overflows()
    {
        Assert.ThrowsExactly<OverflowException>(() => YearMonthRange.Year(2026).Expand(int.MinValue));
        Assert.ThrowsExactly<OverflowException>(() => YearMonthRange.Year(2026).Expand(int.MaxValue));
    }

    /// <summary>
    /// With an explicit format the provider applies; without one the text is the literal's, whatever
    /// the provider.
    /// </summary>
    [TestMethod]
    public void FormatValue_AnExplicitFormatTakesTheProvider_AndNoFormatIsTheLiteral()
    {
        Check(new LocalDate(2026, 3, 15), "D", "2026-03-15", LocalDateRange.FormatValue, (value, format, provider) => value.ToString(format, provider));
        Check(new LocalDateTime(2026, 3, 15, 13, 30), "F", "2026-03-15T13:30:00", LocalDateTimeRange.FormatValue, (value, format, provider) => value.ToString(format, provider));
        Check(Instant.FromUtc(2026, 3, 15, 13, 30), "dd MMMM uuuu HH:mm", "2026-03-15T13:30:00Z", InstantRange.FormatValue, (value, format, provider) => value.ToString(format, provider));
        Check(new YearMonth(2026, 3), "MMMM uuuu", "2026-03", YearMonthRange.FormatValue, (value, format, provider) => value.ToString(format, provider));
    }

    private static void Check<T>(
        T value, string format, string literal, Func<T, string?, IFormatProvider?, string> formatValue, Func<T, string, IFormatProvider, string> nodaTime)
    {
        var german    = CultureInfo.GetCultureInfo("de-DE");
        var name      = typeof(T).Name;
        var inGerman  = nodaTime(value, format, german);
        var invariant = nodaTime(value, format, CultureInfo.InvariantCulture);

        StringAssert.Contains(inGerman, "März", $"{name}: the premise, a format that writes the month's name");
        Assert.AreNotEqual(inGerman, invariant, $"{name}: the premise, a format the culture changes");

        Assert.AreEqual(inGerman, formatValue(value, format, german), $"{name}: a format and a provider");
        Assert.AreEqual(invariant, formatValue(value, format, null), $"{name}: a format and no provider");

        foreach (var culture in new[] { "de-DE", "th-TH", "ar-SA", "fa-IR" })
        {
            Assert.AreEqual(literal, formatValue(value, null, CultureInfo.GetCultureInfo(culture)), $"{name}: no format under {culture}");
            Assert.AreEqual(literal, formatValue(value, "", CultureInfo.GetCultureInfo(culture)), $"{name}: an empty format under {culture}");
        }
    }
}
