using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A question asked of a range set's ranges runs as SQL (#94): <c>Any</c>, <c>All</c> and <c>Count</c> over the
/// set, which is the list of its ranges, become a subquery over <c>unnest</c> of the multirange, built as for a
/// value set's elements (#95). That the server's answers are memory's is <c>RangeSetElementQuestionParityTests</c>'
/// (integration) to show.
/// </summary>
[TestClass]
public sealed class RangeSetElementQuestionTranslationTests
{
    [TestMethod]
    public void Any_OverTheRanges_IsAnExistsOverUnnest_WithTheRangeMembersInSql()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.BlockedDays.Any(r => r.Length > 7)).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE EXISTS ( SELECT 1 FROM unnest(b.\"BlockedDays\") AS ve0(x) WHERE ");
        StringAssert.Contains(sql, "THEN upper(ve0.x) - lower(ve0.x) END > 7 THEN TRUE ELSE FALSE END)");
        Assert.DoesNotContain("ve0.x IS NOT NULL", sql, "a multirange holds no NULL range");
    }

    [TestMethod]
    public void All_IsNoCounterexample_AndFalseOverANullSet()
    {
        var day = new DateOnly(2026, 1, 1);
        var sql = Sql(db => db.Bookings.Where(b => b.MaybeBlockedDays!.All(r => r.Contains(day))).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE b.\"MaybeBlockedDays\" IS NOT NULL AND NOT EXISTS ( SELECT 1 FROM unnest(b.\"MaybeBlockedDays\") AS ve0(x) WHERE NOT (ve0.x @> ");
    }

    [TestMethod]
    public void Count_WithAPredicate_CountsTheMatchingRanges()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.SeatBlocks.Count(r => r.Length > 1)));

        StringAssert.Contains(sql, "SELECT ( SELECT count(*)::int FROM unnest(b.\"SeatBlocks\") AS ve0(x) WHERE ");
    }

    [TestMethod]
    public void LongCount_ReadsTheCountAsTheBigintItIs()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.SeatBlocks.LongCount(r => r.Length > 1)));

        StringAssert.Contains(sql, "SELECT ( SELECT count(*) FROM unnest(b.\"SeatBlocks\") AS ve0(x) WHERE ");
        Assert.DoesNotContain("::int", sql, "count(*) is a bigint, which LongCount reads as it is (#739)");
    }

    [TestMethod]
    public void Any_WithoutAPredicate_AsksWhetherThereIsARange()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.SeatBlocks.Any()).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE EXISTS ( SELECT 1 FROM unnest(b.\"SeatBlocks\") AS ve0(x))");
    }

    [TestMethod]
    public void ARangeOperatorAgainstAColumn_IsCorrelated()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.BlockedDays.Any(r => r.Overlaps(b.Period))).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE ve0.x && b.\"Period\")");
    }

    [TestMethod]
    public void TheSetsOwnCount_StaysTheMultirangeCount()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.BlockedDays.Count > 2).Select(b => b.Id));

        StringAssert.Contains(sql, "FROM unnest(b.\"BlockedDays\") AS vc0(r)) > 2");
    }

    private static string Sql<T>(Func<TestDbContext, IQueryable<T>> query)
    {
        using var context = new TestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
