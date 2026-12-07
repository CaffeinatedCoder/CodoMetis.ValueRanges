using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// <c>Length</c> on <see cref="InstantRange"/> runs as SQL (#684): the interval between the bounds, typed as a
/// <see cref="Duration"/>, zero for the empty range and NULL where a bound is <c>-infinity</c> or <c>infinity</c>.
/// On <see cref="LocalDateRange"/> it runs as SQL too (#689): the days between the bounds, measured from every finite
/// lower bound (<see cref="LocalDate.MinIsoValue"/> is below PostgreSQL's 4714 BC) and to an exclusive 9999-12-30.
/// On <see cref="YearMonthRange"/>, stored as a month-aligned <c>daterange</c>, it is the months between the bounds
/// (#691), counted by <c>age()</c> over the bounds as timestamps, from every finite lower bound and to an exclusive
/// 9999-12-01, and NULL for a row whose bounds are not first days of a month.
/// <see cref="LocalDateTimeRange"/>'s <c>Length</c>, a <see cref="Period"/> in calendar units, stays in memory
/// (#661). That the server's answers are memory's is the integration project's <c>TimestampLengthParityTests</c>,
/// <c>DateLengthParityTests</c> and <c>MonthLengthParityTests</c> to show.
/// </summary>
[TestClass]
public sealed class NodaLengthTranslationTests
{
    private const string WindowLength =
        """
        CASE
            WHEN isempty(r."Window") THEN INTERVAL '00:00:00'
            WHEN isfinite(lower(r."Window")) AND isfinite(upper(r."Window")) THEN upper(r."Window") - lower(r."Window")
        END
        """;

    private const string PeriodLength =
        """
        CASE
            WHEN isempty(r."Period") THEN 0
            WHEN isfinite(lower(r."Period")) AND upper(r."Period") <= DATE '9999-12-30' THEN upper(r."Period") - lower(r."Period")
        END
        """;

    private const string BillingLength =
        """
        CASE
            WHEN isempty(r."BillingPeriod") THEN 0
            WHEN isfinite(lower(r."BillingPeriod")) AND upper(r."BillingPeriod") <= DATE '9999-12-01' AND date_part('day', lower(r."BillingPeriod")) = 1.0 AND date_part('day', upper(r."BillingPeriod")) = 1.0 THEN CAST(date_part('year', age(upper(r."BillingPeriod")::timestamp, lower(r."BillingPeriod")::timestamp)) * 12.0 + date_part('month', age(upper(r."BillingPeriod")::timestamp, lower(r."BillingPeriod")::timestamp)) AS integer)
        END
        """;

    [TestMethod]
    public void LocalDateRangeLength_InAProjection_IsTheDaysBetweenMeasuredBounds()
    {
        using var context = new NodaTestDbContext();

        var query = context.Reservations.Select(r => r.Period.Length);

        Assert.AreEqual(typeof(int?), query.ElementType);
        StringAssert.Contains(Normalize(query.ToQueryString()), Normalize($"SELECT {PeriodLength}"));
    }

    [TestMethod]
    public void LocalDateRangeLength_InAFilterAndAnOrdering_IsComparedAsAnInteger()
    {
        using var context = new NodaTestDbContext();

        var sql = context.Reservations.Where(r => r.Period.Length >= 7 || r.Period.Length == null).OrderBy(r => r.Period.Length)
                         .Select(r => r.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {PeriodLength} >= 7 OR {PeriodLength} IS NULL"));
        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {PeriodLength}"));
    }

    [TestMethod]
    public void YearMonthRangeLength_InAProjection_IsTheMonthsBetweenMeasuredMonthAlignedBounds()
    {
        using var context = new NodaTestDbContext();

        var query = context.Reservations.Select(r => r.BillingPeriod.Length);

        Assert.AreEqual(typeof(int?), query.ElementType);
        StringAssert.Contains(Normalize(query.ToQueryString()), Normalize($"SELECT {BillingLength}"));
    }

    [TestMethod]
    public void YearMonthRangeLength_InAFilterAndAnOrdering_IsComparedAsAnInteger()
    {
        using var context = new NodaTestDbContext();

        var sql = context.Reservations.Where(r => r.BillingPeriod.Length > 3 || r.BillingPeriod.Length == null).OrderBy(r => r.BillingPeriod.Length)
                         .Select(r => r.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {BillingLength} > 3 OR {BillingLength} IS NULL"));
        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {BillingLength}"));
    }

    [TestMethod]
    public void InstantRangeLength_InAProjection_IsTheIntervalBetweenFiniteBounds_ReadAsADuration()
    {
        using var context = new NodaTestDbContext();

        var query = context.Reservations.Select(r => r.Window.Length);

        Assert.AreEqual(typeof(Duration?), query.ElementType);
        StringAssert.Contains(Normalize(query.ToQueryString()), Normalize($"SELECT {WindowLength}"));
    }

    [TestMethod]
    public void InstantRangeLength_InAFilterAndAnOrdering_IsComparedAsAnInterval()
    {
        using var context = new NodaTestDbContext();

        var sql = context.Reservations.Where(r => r.Window.Length > Duration.FromHours(8)).OrderBy(r => r.Window.Length)
                         .Select(r => r.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {WindowLength} > INTERVAL '08:00:00'"));
        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {WindowLength}"));
    }

    [TestMethod]
    public void LocalDateTimeRangeLength_InAFilter_DoesNotTranslate()
    {
        using var context = new NodaTestDbContext();

        Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Reservations.Where(r => r.WallClockSlot.Length == Period.FromHours(8)).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
