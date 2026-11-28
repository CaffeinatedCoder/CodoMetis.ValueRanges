using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A query written in code that is generic over the range set gives the SQL of the same query written
/// against the set type (#275).
/// </summary>
/// <remarks>
/// A range set type is not generic, so generic code names it with a type parameter, and a call on a
/// value of that type binds to the interface member: the expression tree holds
/// <c>IRangeSet&lt;DateRange, DateOnly&gt;.Contains</c>, <c>IRangeSetOperations&lt;DateRangeSet&gt;.Union</c>
/// or <c>IReadOnlyCollection&lt;DateRange&gt;.Count</c>, not <c>DateRangeSet</c>'s own member. Until
/// 11.0.0 the generic <c>RangeSet&lt;TRange, T&gt;</c> made both forms the same member. The translators
/// resolve the set from the declaring interface (<c>RangeTypeRegistry.TryGetBySetMember</c>), and for
/// <c>Count</c>, which the set inherits from the BCL's collection interface, from the instance.
/// </remarks>
[TestClass]
public sealed class GenericRangeSetQueryTranslationTests
{
    [TestMethod]
    public void DateRangeSet_GenericAndDirectQueries_GiveTheSameSql()
    {
        using var context = new TestDbContext();
        var range = DateRange.CreateFinite(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        var value = new DateOnly(2026, 3, 7);
        var sets  = context.Bookings.Select(b => b.BlockedDays);

        string[] direct =
        [
            sets.Where(s => s.Count > 2).ToQueryString(),
            sets.OrderBy(s => s.Count).ToQueryString(),
            sets.Where(s => s.Contains(value)).ToQueryString(),
            sets.Where(s => s.Contains(range)).ToQueryString(),
            sets.Where(s => s.Overlaps(s.Complement())).ToQueryString(),
            sets.Where(s => s.IsContainedBy(s.Union(range))).ToQueryString(),
            sets.Where(s => s.Intersect(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.Except(s).IsEmpty() && s.Gaps(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.LowerBound() != null && s.Merge().Contains(value)).ToQueryString(),
            sets.Where(s => range.IsContainedBy(s) && range.Union(range).Contains(s)).ToQueryString()
        ];

        var generic = Queries<DateRangeSet, DateRange, DateOnly>(sets, range, value);

        AssertSame(direct, generic);
    }

    [TestMethod]
    public void Int32RangeSet_GenericAndDirectQueries_GiveTheSameSql()
    {
        using var context = new TestDbContext();
        var range = Int32Range.CreateFinite(3, 8);
        var value = 5;
        var sets  = context.Bookings.Select(b => b.SeatBlocks);

        string[] direct =
        [
            sets.Where(s => s.Count > 2).ToQueryString(),
            sets.OrderBy(s => s.Count).ToQueryString(),
            sets.Where(s => s.Contains(value)).ToQueryString(),
            sets.Where(s => s.Contains(range)).ToQueryString(),
            sets.Where(s => s.Overlaps(s.Complement())).ToQueryString(),
            sets.Where(s => s.IsContainedBy(s.Union(range))).ToQueryString(),
            sets.Where(s => s.Intersect(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.Except(s).IsEmpty() && s.Gaps(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.LowerBound() != null && s.Merge().Contains(value)).ToQueryString(),
            sets.Where(s => range.IsContainedBy(s) && range.Union(range).Contains(s)).ToQueryString()
        ];

        var generic = Queries<Int32RangeSet, Int32Range, int>(sets, range, value);

        AssertSame(direct, generic);
    }

    // The same ten queries, with nothing known about the set but its interfaces.
    private static string[] Queries<TSet, TRange, T>(IQueryable<TSet> sets, TRange range, T value)
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where T : struct, IComparable<T>, IEquatable<T>
        =>
        [
            sets.Where(s => s.Count > 2).ToQueryString(),
            sets.OrderBy(s => s.Count).ToQueryString(),
            sets.Where(s => s.Contains(value)).ToQueryString(),
            sets.Where(s => s.Contains(range)).ToQueryString(),
            sets.Where(s => s.Overlaps(s.Complement())).ToQueryString(),
            sets.Where(s => s.IsContainedBy(s.Union(range))).ToQueryString(),
            sets.Where(s => s.Intersect(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.Except(s).IsEmpty() && s.Gaps(range).IsEmpty()).ToQueryString(),
            sets.Where(s => s.LowerBound() != null && s.Merge().Contains(value)).ToQueryString(),
            sets.Where(s => range.IsContainedBy(s) && range.Union(range).Contains(s)).ToQueryString()
        ];

    private static void AssertSame(string[] direct, string[] generic)
    {
        Assert.HasCount(direct.Length, generic);

        for (var index = 0; index < direct.Length; index++)
        {
            StringAssert.Contains(direct[index], "FROM \"Bookings\"", $"query {index} did not reach the table");
            Assert.AreEqual(direct[index], generic[index], $"query {index}: generic code translated differently from the set type's own member");
        }
    }
}
