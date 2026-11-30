using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>ToRangeSet()</c> on <c>Int32Set</c>, <c>Int64Set</c> and <c>DateSet</c> runs as SQL (#487): one
/// <c>range_agg</c> over the one-element range of each value, built by the SQL guard after EF Core's alias
/// pass. Every test asserts the whole statement. The answers are asserted against a server in
/// <c>RangeBridgeParityTests</c> (integration), and the NodaTime sets in <c>NodaRangeBridgeTranslationTests</c>.
/// </summary>
[TestClass]
public sealed class RangeBridgeTranslationTests
{
    private static string Sql(Func<TestDbContext, IQueryable> query)
    {
        using var context = new TestDbContext();
        return query(context).ToQueryString().ReplaceLineEndings("\n");
    }

    private static void AssertSql(string expected, string actual)
        => Assert.AreEqual(expected.ReplaceLineEndings("\n"), actual);

    // -------------------------------------------------------------------------
    // The three core sets, each as the multirange of its own range type
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Int32Set_BridgesToAnInt4Multirange()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                FROM unnest(b."Codes") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int4multirange) @> 5
            """,
            Sql(db => db.Bookings.Where(b => b.Codes.ToRangeSet().Contains(5)).Select(b => b.Id)));

    /// <summary>The element operand keeps its type: <c>anymultirange @&gt; anyelement</c> takes no implicit cast.</summary>
    [TestMethod]
    public void Int64Set_BridgesToAnInt8Multirange()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(int8range(vr0.x, vr0.x, '[]'))
                FROM unnest(b."BigCodes") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int8multirange) @> 5::bigint
            """,
            Sql(db => db.Bookings.Where(b => b.BigCodes.ToRangeSet().Contains(5L)).Select(b => b.Id)));

    /// <summary>The question the issue opens with: are all the booked days inside the stay?</summary>
    [TestMethod]
    public void DateSet_BridgesToADateMultirange_UnderARangeOperator()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(daterange(vr0.x, vr0.x, '[]'))
                FROM unnest(b."BlackoutDays") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange) <@ b."Period"
            """,
            Sql(db => db.Bookings.Where(b => b.BlackoutDays.ToRangeSet().IsContainedBy(b.Period)).Select(b => b.Id)));

    [TestMethod]
    public void DateSet_BridgesToADateMultirange_AgainstAMultirangeColumn()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(daterange(vr0.x, vr0.x, '[]'))
                FROM unnest(b."BlackoutDays") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange) && b."BlockedDays"
            """,
            Sql(db => db.Bookings.Where(b => b.BlackoutDays.ToRangeSet().Overlaps(b.BlockedDays)).Select(b => b.Id)));

    // -------------------------------------------------------------------------
    // Where it composes
    // -------------------------------------------------------------------------

    [TestMethod]
    public void InTheProjection_ItRunsAsSql()
        => AssertSql(
            """
            SELECT COALESCE((
                SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                FROM unnest(b."Codes") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int4multirange)
            FROM "Bookings" AS b
            """,
            Sql(db => db.Bookings.Select(b => b.Codes.ToRangeSet())));

    [TestMethod]
    public void UnderEquality_ItComparesWithAMultirangeColumn()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                FROM unnest(b."Codes") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int4multirange) = b."SeatBlocks"
            """,
            Sql(db => db.Bookings.Where(b => b.Codes.ToRangeSet() == b.SeatBlocks).Select(b => b.Id)));

    /// <summary><c>RangeSet.Count</c> is built by its own expander (#484), around the bridge and with its own alias.</summary>
    [TestMethod]
    public void UnderCount_BothSubqueriesAreBuilt_WithAnAliasEach()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE (
                SELECT count(*)::int
                FROM unnest(COALESCE((
                    SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                    FROM unnest(b."Codes") AS vr0(x)
                    WHERE vr0.x IS NOT NULL), '{}'::int4multirange)) AS vc0(r)) > 1
            """,
            Sql(db => db.Bookings.Where(b => b.Codes.ToRangeSet().Count > 1).Select(b => b.Id)));

    [TestMethod]
    public void TwoBridgesInOnePredicate_GetAnAliasEach()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                FROM unnest(b."Codes") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int4multirange) && COALESCE((
                SELECT range_agg(int4range(vr1.x, vr1.x, '[]'))
                FROM unnest(array_cat(b."Codes", ARRAY[3]::integer[])) AS vr1(x)
                WHERE vr1.x IS NOT NULL), '{}'::int4multirange)
            """,
            Sql(db => db.Bookings.Where(b => b.Codes.ToRangeSet().Overlaps(b.Codes.Add(3).ToRangeSet())).Select(b => b.Id)));

    /// <summary>
    /// <c>range_agg</c> merges whatever the order and repeats, so a set operation under the bridge is written
    /// as the multiset, <c>array_cat</c>, not as the canonical subquery (#478).
    /// </summary>
    [TestMethod]
    public void ASetOperationUnderTheBridge_IsTheMultisetForm()
    {
        var codes = Int32Set.From(1, 2);

        AssertSql(
            """
            -- @codes={ '1', '2' } (DbType = Object)
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE COALESCE((
                SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                FROM unnest(array_cat(b."Codes", @codes)) AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::int4multirange) @> 5
            """,
            Sql(db => db.Bookings.Where(b => b.Codes.Union(codes).ToRangeSet().Contains(5)).Select(b => b.Id)));
    }

    /// <summary>A set your code passes in is bridged in memory and sent as one multirange.</summary>
    [TestMethod]
    public void OverAParameter_ItIsComputedInMemory()
    {
        var codes = Int32Set.From(1, 2);

        AssertSql(
            """
            -- @ToRangeSet={ '[1,2]' } (DbType = Object)
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE @ToRangeSet @> b."Id"
            """,
            Sql(db => db.Bookings.Where(b => codes.ToRangeSet().Contains(b.Id)).Select(b => b.Id)));
    }

    // -------------------------------------------------------------------------
    // NULL: a NULL set bridges to NULL (#360), and a predicate over it is false (#355)
    // -------------------------------------------------------------------------

    [TestMethod]
    public void ANullableColumn_BridgesToNull_InTheProjection()
        => AssertSql(
            """
            SELECT CASE
                WHEN b."MaybeCodes" IS NULL THEN NULL::int4multirange
                ELSE COALESCE((
                    SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                    FROM unnest(b."MaybeCodes") AS vr0(x)
                    WHERE vr0.x IS NOT NULL), '{}'::int4multirange)
            END
            FROM "Bookings" AS b
            """,
            Sql(db => db.Bookings.Select(b => b.MaybeCodes!.ToRangeSet())));

    /// <summary>
    /// EF Core tests a nullable operand beside the predicate. The bridge is NULL exactly when its set is, so
    /// that test reads the column, and the aggregate runs once.
    /// </summary>
    [TestMethod]
    public void ANullableColumn_UnderAPredicate_IsTestedByTheColumn_AndAggregatedOnce()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE b."MaybeCodes" IS NOT NULL AND CASE
                WHEN b."MaybeCodes" IS NULL THEN NULL::int4multirange
                ELSE COALESCE((
                    SELECT range_agg(int4range(vr0.x, vr0.x, '[]'))
                    FROM unnest(b."MaybeCodes") AS vr0(x)
                    WHERE vr0.x IS NOT NULL), '{}'::int4multirange)
            END @> 5
            """,
            Sql(db => db.Bookings.Where(b => b.MaybeCodes!.ToRangeSet().Contains(5)).Select(b => b.Id)));

    [TestMethod]
    public void ANullableColumn_ComparedWithNull_NeedsNoSubquery()
        => AssertSql(
            """
            SELECT b."Id"
            FROM "Bookings" AS b
            WHERE b."MaybeCodes" IS NULL
            """,
            Sql(db => db.Bookings.Where(b => b.MaybeCodes!.ToRangeSet() == null).Select(b => b.Id)));

    // -------------------------------------------------------------------------
    // The other direction still runs in memory (#407)
    // -------------------------------------------------------------------------

    [TestMethod]
    public void TheReverseConversion_IsNotTranslated()
    {
        using var context = new TestDbContext();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Bookings.Where(b => b.SeatBlocks.ToInt32Set().Contains(5)).ToQueryString());

        StringAssert.Contains(refusal.Message, "could not be translated");
    }
}
