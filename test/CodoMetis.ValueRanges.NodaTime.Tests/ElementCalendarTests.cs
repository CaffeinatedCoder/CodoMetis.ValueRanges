using NodaTime;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// An element in another calendar asked of a NodaTime range or range set (#767). The bounds are ISO, so an element is
/// read as its ISO value, as <c>LocalDateSet</c> reads it; NodaTime refused to compare values in two calendars.
/// <c>YearMonthRange</c> refuses a non-ISO year-month as it refuses a bound.
/// </summary>
[TestClass]
public sealed class ElementCalendarTests
{
    // Julian 2026-02-20 is ISO 2026-03-05.
    private static readonly LocalDate Julian = new(2026, 2, 20, CalendarSystem.Julian);

    [TestMethod]
    public void LocalDateRange_AndItsSet_ContainAJulianDateAsItsIsoDay()
    {
        var range = LocalDateRange.CreateFinite(new LocalDate(2026, 3, 1), new LocalDate(2026, 3, 10));
        var early = LocalDateRange.CreateFinite(new LocalDate(2026, 2, 15), new LocalDate(2026, 2, 25));

        Assert.IsTrue(range.Contains(Julian));
        Assert.IsFalse(early.Contains(Julian), "Julian 2026-02-20 is ISO 2026-03-05, after the range");
        Assert.IsTrue(LocalDateRangeSet.From([early, range]).Contains(Julian));
        Assert.IsFalse(LocalDateRangeSet.From([early]).Contains(Julian));
    }

    [TestMethod]
    public void LocalDateTimeRange_AndItsSet_ContainAJulianDateTimeAsItsIsoValue()
    {
        var range = LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 3, 5, 0, 0), new LocalDateTime(2026, 3, 6, 0, 0));
        var value = Julian.At(new LocalTime(9, 30));

        Assert.IsTrue(range.Contains(value));
        Assert.IsTrue(LocalDateTimeRangeSet.From([range]).Contains(value));
        Assert.IsFalse(LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 2, 20, 0, 0), new LocalDateTime(2026, 2, 21, 0, 0)).Contains(value));
    }

    [TestMethod]
    public void YearMonthRange_RefusesAJulianYearMonth_WithItsOwnMessage()
    {
        var julian = new YearMonth(2026, 3, CalendarSystem.Julian);
        var range  = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(2026, 12));

        foreach (var (name, call) in new (string, Action)[]
                 {
                     ("Contains", () => range.Contains(julian)),
                     ("range set Contains", () => YearMonthRangeSet.From([range]).Contains(julian)),
                     ("CreateFinite", () => YearMonthRange.CreateFinite(julian, new YearMonth(2026, 12))),
                     ("CreateFiniteStrict", () => YearMonthRange.CreateFiniteStrict(julian, new YearMonth(2026, 12))),
                     ("CreateFiniteStrict, end", () => YearMonthRange.CreateFiniteStrict(new YearMonth(2026, 1), julian))
                 })
        {
            var ex = Assert.ThrowsExactly<ArgumentException>(call, name);
            StringAssert.Contains(ex.Message, "YearMonthRange bounds must be in the ISO calendar", name);
        }
    }
}
