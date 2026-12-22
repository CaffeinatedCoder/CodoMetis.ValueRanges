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
                WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN (
                    SELECT 'Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.')::int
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
                    WHEN lower_inf(vr0.r) OR upper_inf(vr0.r) THEN (
                        SELECT 'Cannot enumerate an unbounded range (''' || vr0.r::text || '''): the sequence would not terminate.')::date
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

    /// <summary>
    /// A null test alone builds the array, so an unbounded range raises as memory throws (#736). The bridge is NULL
    /// exactly when its range set is, but reading the range set answered for a set memory can't list.
    /// </summary>
    [TestMethod]
    public void ANullTest_Alone_BuildsTheArray()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null).Select(b => b.Id));

        StringAssert.StartsWith(
            sql,
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE CASE
                WHEN b."MaybeBlockedDays" IS NULL THEN NULL::date[]
                ELSE ARRAY((
            """.ReplaceLineEndings("\n"));
        StringAssert.Contains(sql, "Cannot enumerate an unbounded range");
        StringAssert.EndsWith(sql, "END IS NOT NULL");
    }

    /// <summary>
    /// Beside a predicate that builds the same array, the null test reads the range set: the predicate raises
    /// wherever the bridge would, so the array is built once per row (#736).
    /// </summary>
    [TestMethod]
    public void ANullTest_BesideAPredicateOverTheSameBridge_ReadsTheRangeSet()
    {
        var day = new DateOnly(2026, 1, 1);
        var sql = Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && b.MaybeBlockedDays!.ToDateSet().Contains(day))
                              .Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE b.\"MaybeBlockedDays\" IS NOT NULL AND b.\"MaybeBlockedDays\" IS NOT NULL AND CASE\n");
        Assert.AreEqual(1, sql.Split("FROM unnest(").Length - 1, sql);

        // The same, with the test after the predicate and inside a longer chain.
        var chained = Sql(db => db.Bookings.Where(b => b.Id > 0 && b.MaybeBlockedDays!.ToDateSet().Contains(day) && b.MaybeBlockedDays!.ToDateSet() != null)
                                  .Select(b => b.Id));
        Assert.AreEqual(1, chained.Split("FROM unnest(").Length - 1, chained);

        // Under OR, IS NULL can't settle the row either.
        var orNull = Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() == null || b.MaybeBlockedDays!.ToDateSet().Contains(day))
                                 .Select(b => b.Id));
        Assert.AreEqual(1, orNull.Split("FROM unnest(").Length - 1, orNull);
    }

    /// <summary>
    /// Where the other use of the bridge can be skipped, behind a condition of the other operator or in a branch, the
    /// null test builds the array itself: it read the range set, the condition settled the row, and the query
    /// answered for an unbounded range where memory throws (#794).
    /// </summary>
    [TestMethod]
    public void ANullTest_BesideAUseThatCanBeSkipped_BuildsTheArray()
    {
        var day = new DateOnly(2026, 1, 1);

        foreach (var sql in new[]
                 {
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && (b.Id > 0 || b.MaybeBlockedDays!.ToDateSet().Contains(day))).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() == null || (b.Id < 0 && b.MaybeBlockedDays!.ToDateSet().Contains(day))).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => (b.Id > 0 || b.MaybeBlockedDays!.ToDateSet().Contains(day)) && b.MaybeBlockedDays!.ToDateSet() != null).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && b.Id > 0 && b.MaybeBlockedDays!.ToDateSet().Contains(day)).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && (b.Id > 0 ? b.MaybeBlockedDays!.ToDateSet().Contains(day) : true)).Select(b => b.Id)),
                     // A subquery may return no rows and never reach the use (#798).
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && db.Bookings.Any(o => o.Id < 0 && b.MaybeBlockedDays!.ToDateSet().Contains(day))).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() == null || db.Bookings.Where(o => o.Id < 0).Select(o => b.MaybeBlockedDays!.ToDateSet().Contains(day)).Contains(true)).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null && db.Bookings.Count(o => b.MaybeBlockedDays!.ToDateSet().Contains(day)) > 0).Select(b => b.Id))
                 })
        {
            Assert.AreEqual(2, sql.Split("FROM unnest(").Length - 1, sql);
            StringAssert.Contains(sql, "END IS ");
        }
    }

    /// <summary>
    /// A null test that settles the chain for a set that isn't NULL, <c>IS NOT NULL</c> under <c>OR</c> and
    /// <c>IS NULL</c> under <c>AND</c>, builds the array itself: the other operand is never reached for an unbounded
    /// set, so reading the range set answered where memory throws (#736).
    /// </summary>
    [TestMethod]
    public void ANullTest_ThatSettlesItsChain_BuildsTheArray()
    {
        var day = new DateOnly(2026, 1, 1);

        foreach (var sql in new[]
                 {
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() != null || b.MaybeBlockedDays!.ToDateSet().Contains(day)).Select(b => b.Id)),
                     Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.ToDateSet() == null && b.MaybeBlockedDays!.ToDateSet().Contains(day)).Select(b => b.Id))
                 })
        {
            Assert.AreEqual(2, sql.Split("FROM unnest(").Length - 1, sql);
            StringAssert.Contains(sql, "END IS ");
        }
    }

    /// <summary>The forward bridge under the reverse one: each is built with aliases of its own.</summary>
    [TestMethod]
    public void BothBridges_Nested_GetAnAliasEach()
        => StringAssert.Contains(
            Sql(db => db.Bookings.Select(b => b.Codes.ToRangeSet().ToInt32Set())),
            "FROM unnest(COALESCE((\n");
}
