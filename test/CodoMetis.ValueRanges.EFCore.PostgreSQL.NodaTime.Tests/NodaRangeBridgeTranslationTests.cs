using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

using CodoMetis.ValueRanges;

/// <summary>
/// <c>ToRangeSet()</c> on <c>LocalDateSet</c> and <c>YearMonthSet</c> runs as SQL (#487). The satellite registers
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

    [TestMethod]
    public void TheReverseConversions_AreNotTranslated()
    {
        using var context = new NodaTestDbContext();
        var day = new LocalDate(2026, 3, 1);

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Reservations.Where(r => r.BlockedDays.ToLocalDateSet().Contains(day)).ToQueryString());

        StringAssert.Contains(refusal.Message, "could not be translated");
    }
}
