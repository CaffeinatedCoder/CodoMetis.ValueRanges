using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A question asked of a discrete range's values runs as SQL (#651): <c>Any</c>, <c>All</c> and <c>Count</c> over
/// <c>Values()</c> or <c>Values(step)</c> become a subquery over <c>generate_series</c> of the range, built as for a
/// set's elements (#95, #94), with the series the range set bridges use (#650). That the server's answers are
/// memory's is <c>RangeValuesQuestionParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class RangeValuesQuestionTranslationTests
{
    [TestMethod]
    public void Any_OverAnIntegerRangesValues_IsAnExistsOverGenerateSeries()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Seats.Values().Any(s => s % 10 == 0)).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE EXISTS ( SELECT 1 FROM generate_series(CASE WHEN lower_inf(b.\"Seats\") OR upper_inf(b.\"Seats\") THEN ( SELECT 'Cannot enumerate an unbounded range (''' || b.\"Seats\"::text || '''): the sequence would not terminate.')::int ELSE lower(b.\"Seats\") END, upper(b.\"Seats\") - 1) AS ve0(x) WHERE ve0.x % 10 = 0)");
    }

    [TestMethod]
    public void AStep_IsTheSeriesStep_AndRaisesWhenItIsNotPositive()
    {
        var step = 5;
        var sql  = Sql(db => db.Bookings.Where(b => b.Seats.Values(step).Any(s => s > 100)).Select(b => b.Id));

        StringAssert.Contains(sql, "generate_series(CASE WHEN @step <= 0 THEN ( SELECT 'Cannot step through the range (''");
        StringAssert.Contains(sql, "upper(b.\"Seats\") - 1, @step) AS ve0(x)");
    }

    [TestMethod]
    public void ADateRange_StepsByDays_AsTimestamps()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Period.Values(7).All(d => d.DayOfWeek != DayOfWeek.Sunday)).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE NOT EXISTS ( SELECT 1 FROM generate_series(CAST(CASE WHEN 7 <= 0 THEN ");
        StringAssert.Contains(sql, "LEAST(7, 8000000) * INTERVAL '1 day') AS ve0(x)", "a step is cut to the widest range, so the next timestamp stays in PostgreSQL's range");
    }

    [TestMethod]
    public void Count_OverADateRange_FoldsTheSentinelBesideTheExtreme()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Period.Values().Count()));

        StringAssert.Contains(sql, "SELECT count(DISTINCT (CASE WHEN ve0.x = DATE '0001-01-02' - 1 THEN DATE '-infinity' WHEN ve0.x = DATE '9999-12-30' + 1 THEN DATE 'infinity' ELSE ve0.x::date END))::int FROM generate_series(");
    }

    [TestMethod]
    public void Count_OverAnIntegerRange_CountsTheRows()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Tickets.Values().Count(t => t > 3)));

        StringAssert.Contains(sql, "SELECT count(*)::int FROM generate_series(");
    }

    [TestMethod]
    public void LongCount_OverABigintRange_ReadsTheCountAsTheBigintItIs()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Tickets.Values().LongCount(t => t > 3)));

        StringAssert.Contains(sql, "SELECT count(*) FROM generate_series(");
        Assert.DoesNotContain("::int", sql, "[0, 2147483647] has 2,147,483,648 values, past an integer (#739)");
    }

    [TestMethod]
    public void AQuestionNestedInAQuestion_NamesEachLevel()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.SeatBlocks.Any(r => r.Values().Any(s => s == 13))).Select(b => b.Id));

        StringAssert.Contains(sql, "FROM unnest(b.\"SeatBlocks\") AS ve0(x) WHERE EXISTS ( SELECT 1 FROM generate_series(");
        StringAssert.Contains(sql, "AS ve1(x) WHERE ve1.x = 13))");
    }

    [TestMethod]
    public void BareValues_InAFinalSelect_StaysInMemory()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Seats.Values()));

        Assert.DoesNotContain("generate_series", sql);
    }

    private static string Sql<T>(Func<TestDbContext, IQueryable<T>> query)
    {
        using var context = new TestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
