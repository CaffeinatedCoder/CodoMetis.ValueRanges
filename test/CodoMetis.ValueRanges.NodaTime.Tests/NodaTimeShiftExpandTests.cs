using NodaTime;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// <c>Shift</c> and <c>Expand</c> on the NodaTime ranges, where the step is a <see cref="Period"/>, a
/// <see cref="Duration"/> or a number of months. <c>RangeArithmeticOracleTests</c> sweeps every shape;
/// these pin what only NodaTime's own arithmetic decides.
/// </summary>
[TestClass]
public class NodaTimeShiftExpandTests
{
    [TestMethod]
    public void LocalDateRange_ShiftByWeeks_RoundTrips()
    {
        var week = LocalDateRange.CreateFinite(new LocalDate(2026, 6, 1), new LocalDate(2026, 6, 7));

        Assert.AreEqual("[2026-06-08,2026-06-14]", week.Shift(Period.FromWeeks(1)).ToString());
        Assert.AreEqual(week, week.Shift(Period.FromWeeks(1)).Shift(Period.FromWeeks(-1)));
        Assert.AreEqual("[2026-05-31,2026-06-08]", week.Expand(Period.FromDays(1)).ToString());
    }

    /// <summary>
    /// A period of months moves the exclusive end, the day after the last, so a whole month lands on a
    /// whole month, as the <c>daterange</c> <c>[2026-02-01,2026-03-01)</c> moves in PostgreSQL and as
    /// <c>LocalDateTimeRange</c> moves. Moving the closed last day instead turned February into
    /// March 1 to 28 (#223). Every month of a leap and a non-leap year, both directions.
    /// </summary>
    [TestMethod]
    [DataRow(2024)]
    [DataRow(2026)]
    public void LocalDateRange_ShiftByMonths_MovesAWholeMonthToAWholeMonth(int year)
    {
        for (var month = 1; month <= 12; month++)
        {
            var current = LocalDateRange.Month(year, month);
            var next    = LocalDateRange.Month(new YearMonth(year, month).PlusMonths(1).OnDayOfMonth(1));
            var before  = LocalDateRange.Month(new YearMonth(year, month).PlusMonths(-1).OnDayOfMonth(1));

            Assert.AreEqual(next, current.Shift(Period.FromMonths(1)), $"{current} + P1M");
            Assert.AreEqual(before, current.Shift(Period.FromMonths(-1)), $"{current} - P1M");
            Assert.AreEqual(current, current.Shift(Period.FromMonths(1)).Shift(Period.FromMonths(-1)), $"{current} round trip");
        }

        for (var quarter = 1; quarter <= 4; quarter++)
        {
            var current = LocalDateRange.Quarter(year, quarter);
            var next    = quarter == 4 ? LocalDateRange.Quarter(year + 1, 1) : LocalDateRange.Quarter(year, quarter + 1);
            Assert.AreEqual(next, current.Shift(Period.FromMonths(3)), $"{current} + P3M");
        }

        Assert.AreEqual(LocalDateRange.Year(year + 1), LocalDateRange.Year(year).Shift(Period.FromYears(1)));
    }

    [TestMethod]
    public void LocalDateRange_ExpandByMonths_GrowsByWholeMonths()
    {
        Assert.AreEqual("[2026-01-01,2026-03-31]", LocalDateRange.Month(2026, 2).Expand(Period.FromMonths(1)).ToString());
        Assert.AreEqual("[2024-01-01,2024-03-31]", LocalDateRange.Month(2024, 2).Expand(Period.FromMonths(1)).ToString());
        Assert.AreEqual(LocalDateRange.Month(2026, 2), LocalDateRange.Quarter(2026, 1).Expand(Period.FromMonths(-1)));
    }

    [TestMethod]
    public void LocalDateRange_ShiftByMonths_AStartOnThe31stStillClips()
    {
        var range = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 31), new LocalDate(2026, 2, 27));

        // The start clips to the shorter month; the end moves through its exclusive end: February 28 plus a month, less a day.
        Assert.AreEqual("[2026-02-28,2026-03-27]", range.Shift(Period.FromMonths(1)).ToString());
    }

    [TestMethod]
    public void YearMonthRange_ShiftByMonths_MovesAWholeQuarter()
    {
        for (var quarter = 1; quarter <= 4; quarter++)
            Assert.AreEqual(quarter == 4 ? YearMonthRange.Quarter(2027, 1) : YearMonthRange.Quarter(2026, quarter + 1),
                            YearMonthRange.Quarter(2026, quarter).Shift(3));
    }

    [TestMethod]
    public void LocalDateRange_PeriodWithATimePart_Throws()
    {
        var day = LocalDateRange.CreateFinite(new LocalDate(2026, 6, 1), new LocalDate(2026, 6, 1));

        Assert.ThrowsExactly<ArgumentException>(() => day.Shift(Period.FromHours(1)));
    }

    [TestMethod]
    public void InstantRange_ExpandByADuration()
    {
        var call = InstantRange.CreateFinite(Instant.FromUtc(2026, 6, 1, 9, 0), Instant.FromUtc(2026, 6, 1, 10, 0));

        Assert.AreEqual(InstantRange.CreateFinite(Instant.FromUtc(2026, 6, 1, 8, 45), Instant.FromUtc(2026, 6, 1, 10, 15)),
                        call.Expand(Duration.FromMinutes(15)));
    }

    [TestMethod]
    public void YearMonthRange_ShiftByMonths()
    {
        var quarter = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(2026, 3));

        Assert.AreEqual(YearMonthRange.CreateFinite(new YearMonth(2027, 1), new YearMonth(2027, 3)), quarter.Shift(12));
        Assert.AreEqual(YearMonthRange.CreateFinite(new YearMonth(2025, 12), new YearMonth(2026, 4)), quarter.Expand(1));
        Assert.ThrowsExactly<OverflowException>(() => YearMonthRange.CreateUnboundedStart(new YearMonth(9999, 11), true).Shift(2));

        // 9999-12 is the last month of the ISO calendar, stored as infinity: it stays (#224).
        Assert.AreEqual(YearMonthRange.CreateUnboundedStart(new YearMonth(9999, 12), true),
                        YearMonthRange.CreateUnboundedStart(new YearMonth(9999, 12), true).Shift(1));
    }

    [TestMethod]
    public void LocalDateTimeRange_ShiftKeepsTheWallClock()
    {
        var slot = LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 3, 28, 9, 0), new LocalDateTime(2026, 3, 28, 10, 0));

        Assert.AreEqual(LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 3, 29, 9, 0), new LocalDateTime(2026, 3, 29, 10, 0)),
                        slot.Shift(Period.FromDays(1)));
    }

    /// <summary>
    /// The day before <see cref="LocalDate.MaxIsoValue"/> stands for <c>infinity)</c> as a closed end, the
    /// form a column holding <c>[x,infinity)</c> loads as, and stays; a finite end moved onto it throws
    /// (#257, #260). A closed end at the minimum is a date, and moves.
    /// </summary>
    [TestMethod]
    public void LocalDateRange_InfiniteEnds_StayAndFiniteOnesDoNotLandThere()
    {
        var openEnded = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), LocalDate.MaxIsoValue.PlusDays(-1));
        Assert.AreEqual(LocalDateRange.CreateFinite(new LocalDate(2025, 12, 31), LocalDate.MaxIsoValue.PlusDays(-1)),
                        openEnded.Shift(Period.FromDays(-1)));

        var nearEnd = LocalDateRange.CreateFinite(LocalDate.MaxIsoValue.PlusDays(-4), LocalDate.MaxIsoValue.PlusDays(-3));
        Assert.AreEqual(nearEnd, nearEnd.Shift(Period.FromDays(1)).Shift(Period.FromDays(-1)));
        Assert.ThrowsExactly<OverflowException>(() => nearEnd.Shift(Period.FromDays(2)));

        Assert.AreEqual(LocalDateRange.CreateFinite(LocalDate.MinIsoValue, LocalDate.MinIsoValue.PlusDays(5)),
                        LocalDateRange.CreateFinite(LocalDate.MinIsoValue, LocalDate.MinIsoValue).Shift(Period.FromDays(5)));

        var wallClock = LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 1, 1, 0, 0), LocalDateTime.MaxIsoValue.PlusMinutes(-2));
        Assert.AreEqual(wallClock, wallClock.Shift(Period.FromMinutes(1)).Shift(Period.FromMinutes(-1)));
        Assert.ThrowsExactly<OverflowException>(() => wallClock.Shift(Period.FromMinutes(2)));

        var instants = InstantRange.CreateFinite(Instant.FromUtc(2026, 1, 1, 0, 0), Instant.MaxValue.Minus(Duration.FromMinutes(2)));
        Assert.AreEqual(instants, instants.Shift(Duration.FromMinutes(1)).Shift(Duration.FromMinutes(-1)));
        Assert.ThrowsExactly<OverflowException>(() => instants.Shift(Duration.FromMinutes(2)));

        var months = YearMonthRange.CreateFinite(new YearMonth(9999, 9), new YearMonth(9999, 10));
        Assert.AreEqual(months, months.Shift(1).Shift(-1));
        Assert.ThrowsExactly<OverflowException>(() => months.Shift(2), "9999-12 stands for infinity");
        Assert.AreEqual(YearMonthRange.CreateFinite(new YearMonth(-9998, 1), new YearMonth(-9998, 6)),
                        YearMonthRange.CreateFinite(new YearMonth(-9998, 1), new YearMonth(-9998, 1)).Shift(5),
                        "the first month as an end is a date, and moves; as a start it stands for -infinity, and stays");
    }

    /// <summary>
    /// The lower side mirrors the upper one (#664). A column holding <c>(-infinity,x)</c> loads as
    /// starting the day after <see cref="LocalDate.MinIsoValue"/>, and that start stands for
    /// <c>-infinity</c>: it stays where it is. Until #664 it moved as a date, and a move down threw,
    /// because the start would have landed on the minimum. A finite start moved onto that day throws
    /// (#260), and one step short of it moves and comes back.
    /// </summary>
    [TestMethod]
    public void LocalDateRange_AStartThatStandsForAnExclusiveMinusInfinity_Stays()
    {
        var first             = LocalDate.MinIsoValue.PlusDays(1);
        var fromMinusInfinity = LocalDateRange.CreateFinite(first, new LocalDate(2026, 6, 1));

        Assert.AreEqual(LocalDateRange.CreateFinite(first, new LocalDate(2026, 6, 8)), fromMinusInfinity.Shift(Period.FromDays(7)));
        Assert.AreEqual(LocalDateRange.CreateFinite(first, new LocalDate(2026, 5, 31)), fromMinusInfinity.Shift(Period.FromDays(-1)));
        Assert.AreEqual(fromMinusInfinity, fromMinusInfinity.Shift(Period.FromMonths(1)).Shift(Period.FromMonths(-1)));
        Assert.AreEqual(LocalDateRange.CreateFinite(first, new LocalDate(2026, 6, 2)), fromMinusInfinity.Expand(Period.FromDays(1)));

        var firstDate = first.PlusDays(1);
        Assert.ThrowsExactly<OverflowException>(() => LocalDateRange.CreateFinite(firstDate, new LocalDate(2026, 6, 1)).Shift(Period.FromDays(-1)),
                                                "the start would land on the day that stands for (-infinity");
        Assert.ThrowsExactly<OverflowException>(() => LocalDateRange.CreateFinite(firstDate, new LocalDate(2026, 6, 1)).Expand(Period.FromDays(1)));

        var dates = LocalDateRange.CreateFinite(firstDate.PlusDays(1), firstDate.PlusDays(2));
        Assert.AreEqual(dates, dates.Shift(Period.FromDays(-1)).Shift(Period.FromDays(1)));
    }

    /// <summary>
    /// A month or year shift of a short range ending on the 28th to 31st can be <c>Empty</c>: the start
    /// and the day after the end clip separately and can meet. That is PostgreSQL's answer for the
    /// <c>daterange</c> and <c>LocalDateTimeRange</c>'s for the same days, and the maintainer kept it (#259).
    /// </summary>
    [TestMethod]
    public void LocalDateRange_ShortRangeByMonths_CanBeEmpty_AsLocalDateTimeRangeIs()
    {
        static LocalDateRange Day(int year, int month, int day) => LocalDateRange.CreateFinite(new LocalDate(year, month, day), new LocalDate(year, month, day));

        Assert.AreEqual(LocalDateRange.Empty, Day(2024, 2, 28).Shift(Period.FromYears(1)));
        Assert.AreEqual(LocalDateRange.Empty, Day(2024, 3, 30).Shift(Period.FromMonths(1)));
        Assert.AreEqual(LocalDateRange.Empty, Day(2024, 1, 29).Shift(Period.FromMonths(1)));
        Assert.AreEqual(LocalDateRange.Empty, Day(2023, 12, 30).Shift(Period.FromMonths(-1)));
        Assert.AreEqual(LocalDateTimeRange.Empty,
                        LocalDateTimeRange.CreateFinite(new LocalDateTime(2024, 2, 28, 0, 0), new LocalDateTime(2024, 2, 29, 0, 0)).Shift(Period.FromYears(1)));

        // A whole month never empties, and a range of days that does not end late in a month never does.
        Assert.AreEqual(LocalDateRange.Month(2025, 2), LocalDateRange.Month(2024, 2).Shift(Period.FromYears(1)));
        Assert.AreEqual(Day(2024, 4, 15), Day(2024, 3, 15).Shift(Period.FromMonths(1)));

        // The sweep the analysis ran: every day from December 2023 to March 2025, lengths 0 to 35,
        // and steps of a month, a year and thirteen months either way. The date range moves exactly
        // as the date-time range over the same days, [start, end + 1), Empty included.
        var failures = new List<string>();
        var empties  = 0;
        Period[] steps = [Period.FromMonths(1), Period.FromMonths(-1), Period.FromYears(1), Period.FromYears(-1), Period.FromMonths(13)];

        for (var start = new LocalDate(2023, 12, 1); start <= new LocalDate(2025, 3, 31); start = start.PlusDays(1))
        for (var length = 0; length <= 35; length++)
        foreach (var step in steps)
        {
            var end      = start.PlusDays(length);
            var dates    = LocalDateRange.CreateFinite(start, end).Shift(step);
            var times    = LocalDateTimeRange.CreateFinite(start.AtMidnight(), end.PlusDays(1).AtMidnight()).Shift(step);
            var asTimes  = dates is LocalDateRange.Finite f
                               ? LocalDateTimeRange.CreateFinite(f.Start.AtMidnight(), f.End.PlusDays(1).AtMidnight())
                               : LocalDateTimeRange.Empty;

            if (dates.IsEmpty()) empties++;
            if (asTimes != times)
                failures.Add($"[{start:yyyy-MM-dd},{end:yyyy-MM-dd}] + {step} → {dates}, the date-time range gives {times}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Take(20)));
        Assert.IsTrue(empties > 0, "the sweep should reach the ranges a month shift empties");
    }
}
