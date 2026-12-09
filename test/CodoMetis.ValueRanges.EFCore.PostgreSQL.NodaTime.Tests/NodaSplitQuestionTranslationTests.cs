using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// A question asked of a NodaTime range's pieces (#652): an <see cref="InstantRange"/> steps by a <see cref="Duration"/>,
/// bound as its nanoseconds, and a <see cref="YearMonthRange"/> by months; a <see cref="Period"/> stays in memory.
/// </summary>
[TestClass]
public sealed class NodaSplitQuestionTranslationTests
{
    [TestMethod]
    public void AnInstantRange_StepsByItsDurationInNanoseconds()
    {
        var step = Duration.FromMinutes(30);
        var sql  = Sql(db => db.Reservations.Select(r => r.Window.Split(step).Count()));

        StringAssert.StartsWith(sql, "-- @step='1800000000000' ");
        StringAssert.Contains(sql, "WHEN @step::numeric % 1000.0 <> 0.0 THEN CAST('Cannot split the range (''' || r.\"Window\"::text || ''') in the database: the step is not a whole number of microseconds, which PostgreSQL cannot hold.' AS timestamp with time zone) ");
        StringAssert.Contains(
            sql,
            "WHEN lower(r.\"Window\") = TIMESTAMPTZ '-infinity' THEN CAST('Cannot split the range (''' || r.\"Window\"::text || ''') in the database: its first pieces are before PostgreSQL''s first timestamp.' AS timestamp with time zone) ",
            "Instant.MinValue is in 9998 BC");
        StringAssert.Contains(sql, "make_interval(0, 0, 0, 0, LEAST(GREATEST(floor((@step::numeric / 1000.0) / 3600000000.0), 0.0), 2000000000.0)::int, 0, ");
    }

    [TestMethod]
    public void AMonthRange_StepsByMonths_AndItsLastPieceKeepsTheStoredEnd()
    {
        var sql = Sql(db => db.Reservations.Select(r => r.BillingPeriod.Split(3).Any(p => p.Contains(new YearMonth(2026, 6)))));

        StringAssert.Contains(sql, "LEAST(3, 240000) * INTERVAL '1 month') AS ve0(x) WHERE CASE WHEN ve0.x + LEAST(3, 240000) * INTERVAL '1 month' <= ");
        StringAssert.Contains(sql, "THEN daterange(ve0.x::date, CAST(ve0.x + LEAST(3, 240000) * INTERVAL '1 month' AS date), '[)') ELSE r.\"BillingPeriod\" * daterange(ve0.x::date, NULL, '[)') END");
    }

    [TestMethod]
    public void SplitByAPeriod_StaysInMemory()
    {
        var sql = Sql(db => db.Reservations.Select(r => r.Period.Split(Period.FromMonths(1)).Count()));
        var wallClock = Sql(db => db.Reservations.Select(r => r.WallClockSlot.Split(Period.FromHours(1)).Count()));

        Assert.DoesNotContain("generate_series", sql);
        Assert.DoesNotContain("generate_series", wallClock);
    }

    private static string Sql<T>(Func<NodaTestDbContext, IQueryable<T>> query)
    {
        using var context = new NodaTestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
