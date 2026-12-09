using NodaTime;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// <c>CreateFiniteStrict</c> over bounds in different calendars (#735). <c>CreateFinite</c> reads each bound as its
/// ISO day before comparing them, so the strict factory must too: NodaTime refuses to compare values in two
/// calendars, which threw for ordered bounds that <c>CreateFinite</c> accepts.
/// </summary>
[TestClass]
public sealed class StrictFiniteCalendarTests
{
    // Julian 2026-02-20 is ISO 2026-03-05.
    private static readonly LocalDate JulianStart = new(2026, 2, 20, CalendarSystem.Julian);

    [TestMethod]
    public void LocalDateRange_AJulianStartAndALaterIsoEnd_GiveCreateFinitesRange()
    {
        var end = new LocalDate(2026, 3, 10);

        var strict = LocalDateRange.CreateFiniteStrict(JulianStart, end);

        Assert.AreEqual(LocalDateRange.CreateFinite(JulianStart, end), strict);
        Assert.AreEqual("[2026-03-05,2026-03-10]", strict.ToString());
    }

    [TestMethod]
    public void LocalDateRange_AJulianStartAfterAnIsoEnd_StillThrowsAsInverted()
    {
        // ISO 2026-03-01 is before the Julian start's ISO day, 2026-03-05, though its year-month-day is later.
        var ex = Assert.ThrowsExactly<ArgumentException>(() => LocalDateRange.CreateFiniteStrict(JulianStart, new LocalDate(2026, 3, 1)));

        StringAssert.Contains(ex.Message, "2026-03-05");
    }

    [TestMethod]
    public void LocalDateTimeRange_AJulianStartAndALaterIsoEnd_GiveCreateFinitesRange()
    {
        var start = JulianStart.At(new LocalTime(9, 0));
        var end   = new LocalDateTime(2026, 3, 5, 17, 0);

        var strict = LocalDateTimeRange.CreateFiniteStrict(start, end);

        Assert.AreEqual(LocalDateTimeRange.CreateFinite(start, end), strict);
        Assert.AreEqual("[2026-03-05T09:00:00,2026-03-05T17:00:00)", strict.ToString());
    }

    [TestMethod]
    public void LocalDateTimeRange_AJulianStartAfterAnIsoEnd_StillThrowsAsInverted()
    {
        var start = JulianStart.At(new LocalTime(9, 0));

        var ex = Assert.ThrowsExactly<ArgumentException>(
            () => LocalDateTimeRange.CreateFiniteStrict(start, new LocalDateTime(2026, 3, 5, 8, 0)));

        StringAssert.Contains(ex.Message, "2026-03-05T09:00:00");
    }
}
