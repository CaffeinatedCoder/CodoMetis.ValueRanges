using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>ToInt32Set()</c>, <c>ToInt64Set()</c> and <c>ToDateSet()</c> on a range set run as SQL (#650): the array of
/// every value each range holds, built by the SQL guard after EF Core's alias pass. Every test asserts the whole
/// statement; the answers are asserted against a server in <c>ValueBridgeParityTests</c> (integration), and the
/// NodaTime sets in <c>NodaValueBridgeTranslationTests</c>.
/// </summary>
[TestClass]
public sealed class ValueBridgeTranslationTests
{
    private const string Int32Series =
        """
        unnest(b."SeatBlocks") AS vr0(r)
            CROSS JOIN generate_series(CASE
                WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN CAST('Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.' AS integer)
                ELSE lower(vr0.r)
            END, upper(vr0.r) - 1) AS vr1(x)
        """;

    private static string Sql(Func<TestDbContext, IQueryable> query)
    {
        using var context = new TestDbContext();
        return query(context).ToQueryString().ReplaceLineEndings("\n");
    }

    private static void AssertSql(string expected, string actual)
        => Assert.AreEqual(expected.ReplaceLineEndings("\n"), actual);

    /// <summary>The read canonicalizes, so the outermost projection gets the series without the sort.</summary>
    [TestMethod]
    public void Int32RangeSet_InTheProjection_IsTheSeries()
        => AssertSql(
            $"""
            SELECT ARRAY((
                SELECT vr1.x
                FROM {Int32Series}))
            FROM "Bookings" AS b
            """,
            Sql(db => db.Bookings.Select(b => b.SeatBlocks.ToInt32Set())));

    /// <summary>Equality compares the arrays element by element, so there the values are sorted.</summary>
    [TestMethod]
    public void Int32RangeSet_UnderEquality_IsSorted()
        => AssertSql(
            $"""
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE ARRAY((
                SELECT vr1.x
                FROM {Int32Series}
                ORDER BY vr1.x)) = b."Codes"
            """,
            Sql(db => db.Bookings.Where(b => b.SeatBlocks.ToInt32Set() == b.Codes).Select(b => b.Id)));

    /// <summary>Under containment order does not count, so the series is written without the sort.</summary>
    [TestMethod]
    public void Int32RangeSet_UnderContainment_IsTheMultiset()
        => AssertSql(
            $"""
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE ARRAY((
                SELECT vr1.x
                FROM {Int32Series})) @> b."Codes"
            """,
            Sql(db => db.Bookings.Where(b => b.SeatBlocks.ToInt32Set().IsSupersetOf(b.Codes)).Select(b => b.Id)));

    /// <summary>
    /// A day at a time as timestamps, the extremes written as the sentinels Npgsql stores, and <c>DISTINCT</c>
    /// for a finite first or last date another tool wrote beside one.
    /// </summary>
    [TestMethod]
    public void DateRangeSet_StepsByADay_WithTheExtremesAsTheStoredSentinels()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE ARRAY((
                SELECT DISTINCT CASE
                    WHEN vr1.x = DATE '0001-01-02' - 1 THEN DATE '-infinity'
                    WHEN vr1.x = DATE '9999-12-30' + 1 THEN DATE 'infinity'
                    ELSE vr1.x::date
                END AS x
                FROM unnest(b."BlockedDays") AS vr0(r)
                CROSS JOIN generate_series(CAST(CASE
                    WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN CAST('Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.' AS date)
                    WHEN lower(vr0.r) = DATE '-infinity' THEN CASE
                        WHEN lower_inc(vr0.r) THEN DATE '0001-01-02' - 1
                        ELSE DATE '0001-01-02'
                    END
                    WHEN lower(vr0.r) = DATE 'infinity' THEN DATE '9999-12-30' + 1
                    ELSE lower(vr0.r)
                END AS timestamp without time zone), CAST(CASE
                    WHEN upper(vr0.r) = DATE 'infinity' THEN CASE
                        WHEN upper_inc(vr0.r) THEN DATE '9999-12-30' + 1
                        ELSE DATE '9999-12-30'
                    END
                    WHEN upper(vr0.r) = DATE '-infinity' THEN DATE '0001-01-02' - 1
                    ELSE upper(vr0.r) - 1
                END AS timestamp without time zone), INTERVAL '1 day') AS vr1(x)
                ORDER BY CASE
                    WHEN vr1.x = DATE '0001-01-02' - 1 THEN DATE '-infinity'
                    WHEN vr1.x = DATE '9999-12-30' + 1 THEN DATE 'infinity'
                    ELSE vr1.x::date
                END)) = b."BlackoutDays"
            """,
            Sql(db => db.Bookings.Where(b => b.BlockedDays.ToDateSet() == b.BlackoutDays).Select(b => b.Id)));

    [TestMethod]
    public void ANullableRangeSet_IsNull_WhenItIsNull()
        => StringAssert.StartsWith(
            Sql(db => db.Bookings.Select(b => b.MaybeBlockedDays!.ToDateSet())),
            """
            SELECT CASE
                WHEN b."MaybeBlockedDays" IS NULL THEN NULL::date[]
                ELSE ARRAY((
            """.ReplaceLineEndings("\n"));

    /// <summary>The bridge's own null test reads the range set, not the array built from it.</summary>
    [TestMethod]
    public void ANullTest_ReadsTheRangeSet()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE b."MaybeBlockedDays" IS NOT NULL
            """,
            Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null).Select(b => b.Id)));

    /// <summary>The forward bridge under the reverse one: each is built with aliases of its own.</summary>
    [TestMethod]
    public void BothBridges_Nested_GetAnAliasEach()
        => StringAssert.Contains(
            Sql(db => db.Bookings.Select(b => b.Codes.ToRangeSet().ToInt32Set())),
            "FROM unnest(COALESCE((\n");
}
