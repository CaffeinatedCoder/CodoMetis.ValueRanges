using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

using CodoMetis.ValueRanges;

/// <summary>
/// <c>ToRangeSet()</c> on <c>LocalDateSet</c> and <c>YearMonthSet</c> runs as SQL (#487), and so do
/// <c>ToLocalDateSet()</c> and <c>ToYearMonthSet()</c> in the other direction (#650). The satellite registers
/// the class that declares both overloads, and the core's translator and SQL guard do the rest. A
/// <c>YearMonthSet</c> holds the first day of each month, so one element spans a month. Every test asserts the
/// whole statement; <c>RangeBridgeParityTests</c> (integration) asserts the answers.
/// </summary>
[TestClass]
public sealed class NodaRangeBridgeTranslationTests
{
    private static string Sql(Func<NodaTestDbContext, IQueryable> query)
    {
        using var context = new NodaTestDbContext();
        return query(context).ToQueryString().ReplaceLineEndings("\n");
    }

    private static void AssertSql(string expected, string actual)
        => Assert.AreEqual(expected.ReplaceLineEndings("\n"), actual);

    [TestMethod]
    public void LocalDateSet_BridgesToADateMultirange()
        => AssertSql(
            """
            SELECT r."Id"
            FROM "Reservations" AS r
            WHERE COALESCE((
                SELECT range_agg(daterange(vr0.x, vr0.x, '[]'))
                FROM unnest(r."Holidays") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange) <@ r."Period"
            """,
            Sql(db => db.Reservations.Where(r => r.Holidays.ToRangeSet().IsContainedBy(r.Period)).Select(r => r.Id)));

    /// <summary>
    /// The month from its first day to the first day of the next, the form a <c>YearMonthRange</c> column
    /// stores. 9999-12 ends at <c>infinity</c>, as a stored range does, and -9998-01, which is stored as
    /// <c>-infinity</c> and which no interval moves, keeps a range instead of vanishing.
    /// </summary>
    [TestMethod]
    public void YearMonthSet_BridgesAMonthPerElement()
        => AssertSql(
            """
            SELECT r."Id"
            FROM "Reservations" AS r
            WHERE COALESCE((
                SELECT range_agg(CASE
                    WHEN NOT (isfinite(vr0.x)) THEN daterange(vr0.x, vr0.x, '[]')
                    WHEN vr0.x = DATE '9999-12-01' THEN daterange(vr0.x, 'infinity', '[]')
                    ELSE daterange(vr0.x, CAST(vr0.x + INTERVAL '1 month' AS date), '[)')
                END)
                FROM unnest(r."BillingMonths") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange) && r."BillingPeriod"
            """,
            Sql(db => db.Reservations.Where(r => r.BillingMonths.ToRangeSet().Overlaps(r.BillingPeriod)).Select(r => r.Id)));

    /// <summary>A month operand is sent as its first day, which the month's range holds.</summary>
    [TestMethod]
    public void YearMonthSet_ContainsAMonth()
    {
        var month = new YearMonth(2026, 3);

        AssertSql(
            """
            -- @month='Sunday, 01 March 2026' (DbType = Date)
            SELECT r."Id"
            FROM "Reservations" AS r
            WHERE COALESCE((
                SELECT range_agg(CASE
                    WHEN NOT (isfinite(vr0.x)) THEN daterange(vr0.x, vr0.x, '[]')
                    WHEN vr0.x = DATE '9999-12-01' THEN daterange(vr0.x, 'infinity', '[]')
                    ELSE daterange(vr0.x, CAST(vr0.x + INTERVAL '1 month' AS date), '[)')
                END)
                FROM unnest(r."BillingMonths") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange) @> @month
            """,
            Sql(db => db.Reservations.Where(r => r.BillingMonths.ToRangeSet().Contains(month)).Select(r => r.Id)));
    }

    [TestMethod]
    public void YearMonthSet_InTheProjection_ItRunsAsSql()
        => AssertSql(
            """
            SELECT COALESCE((
                SELECT range_agg(CASE
                    WHEN NOT (isfinite(vr0.x)) THEN daterange(vr0.x, vr0.x, '[]')
                    WHEN vr0.x = DATE '9999-12-01' THEN daterange(vr0.x, 'infinity', '[]')
                    ELSE daterange(vr0.x, CAST(vr0.x + INTERVAL '1 month' AS date), '[)')
                END)
                FROM unnest(r."BillingMonths") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange)
            FROM "Reservations" AS r
            """,
            Sql(db => db.Reservations.Select(r => r.BillingMonths.ToRangeSet())));

    /// <summary>
    /// <c>ToLocalDateSet()</c> (#650): a day at a time, the last date written as <c>infinity</c>, and a
    /// <c>-infinity</c> lower bound raised, since the days after NodaTime's first have no PostgreSQL date.
    /// </summary>
    [TestMethod]
    public void LocalDateRangeSet_BridgesToADateArray()
        => AssertSql(
            """
            SELECT r."Id"
            FROM "Reservations" AS r
            WHERE ARRAY((
                SELECT DISTINCT CASE
                    WHEN vr1.x = DATE '9999-12-30' + 1 THEN DATE 'infinity'
                    ELSE vr1.x::date
                END AS x
                FROM unnest(r."BlockedDays") AS vr0(r)
                CROSS JOIN generate_series(CAST(CASE
                    WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN (
                        SELECT 'Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.')::date
                    WHEN lower(vr0.r) = DATE '-infinity' THEN (
                        SELECT 'Cannot enumerate the range (''' || vr0.r::text || ''') in the database: its first dates are before PostgreSQL''s first date.')::date
                    WHEN lower(vr0.r) = DATE 'infinity' THEN DATE '9999-12-30' + 1
                    ELSE lower(vr0.r)
                END AS timestamp without time zone), CAST(CASE
                    WHEN upper(vr0.r) = DATE 'infinity' THEN CASE
                        WHEN upper_inc(vr0.r) THEN DATE '9999-12-30' + 1
                        ELSE DATE '9999-12-30'
                    END
                    ELSE upper(vr0.r) - 1
                END AS timestamp without time zone), INTERVAL '1 day') AS vr1(x)
                ORDER BY CASE
                    WHEN vr1.x = DATE '9999-12-30' + 1 THEN DATE 'infinity'
                    ELSE vr1.x::date
                END)) = r."Holidays"
            """,
            Sql(db => db.Reservations.Where(r => r.BlockedDays.ToLocalDateSet() == r.Holidays).Select(r => r.Id)));

    /// <summary>
    /// <c>ToYearMonthSet()</c> (#650): the first day of each month, a month at a time, to the first day of the last
    /// month, which an <c>infinity</c> end reads as 9999-12.
    /// </summary>
    [TestMethod]
    public void YearMonthRangeSet_BridgesToTheFirstDayOfEachMonth()
        => AssertSql(
            """
            SELECT r."Id"
            FROM "Reservations" AS r
            WHERE ARRAY((
                SELECT vr1.x::date AS x
                FROM unnest(r."BillingPeriods") AS vr0(r)
                CROSS JOIN generate_series(CAST(CASE
                    WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN (
                        SELECT 'Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.')::date
                    WHEN NOT (isfinite(lower(vr0.r))) THEN (
                        SELECT 'Cannot enumerate the range (''' || vr0.r::text || ''') in the database: its first months are before PostgreSQL''s first date.')::date
                    ELSE lower(vr0.r)
                END AS timestamp without time zone), CAST(CASE
                    WHEN NOT (isfinite(upper(vr0.r))) THEN DATE '9999-12-01'
                    ELSE CAST(upper(vr0.r) - INTERVAL '1 month' AS date)
                END AS timestamp without time zone), INTERVAL '1 month') AS vr1(x)
                ORDER BY vr1.x)) = r."BillingMonths"
            """,
            Sql(db => db.Reservations.Where(r => r.BillingPeriods.ToYearMonthSet() == r.BillingMonths).Select(r => r.Id)));
}
