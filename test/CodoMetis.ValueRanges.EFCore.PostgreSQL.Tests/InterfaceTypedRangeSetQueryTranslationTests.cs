using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A set member called on a value whose type is a set interface gives the SQL of the same call on the
/// set type (#578).
/// </summary>
/// <remarks>
/// <para>
/// <c>docs/migration.md</c> tells a method that only reads a set to take
/// <c>IRangeSet&lt;TRange, T&gt;</c>. A query in such a method calls the interface's member on a
/// receiver typed as the interface, which is not the receiver code generic over the set produces
/// (<see cref="GenericRangeSetQueryTranslationTests"/>: there the receiver is the set type). Until
/// #578 every <c>Contains</c> on it threw an <see cref="ArgumentException"/> while the query was
/// compiled, in a filter and in a final projection alike, because the static form the interceptor
/// writes takes the set type.
/// </para>
/// <para>
/// Both receivers are held: a captured value declared as the interface, and a column cast to it. Each
/// is compared with the query written against the set type.
/// </para>
/// </remarks>
[TestClass]
public sealed class InterfaceTypedRangeSetQueryTranslationTests
{
    private static readonly DateRangeSet Blocked = DateRangeSet.Parse("{[2026-03-01,2026-03-05),[2026-04-01,2026-04-03)}", null);
    private static readonly DateRange    Range   = DateRange.CreateFinite(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 3));

    [TestMethod]
    public void ACapturedSet_DeclaredAsIRangeSet_TranslatesAsTheSetType()
    {
        using var context = new TestDbContext();
        var bookings = context.Bookings;

        DateRangeSet set                         = Blocked;
        IRangeSet<DateRange, DateOnly> declared = Blocked;

        AssertSame(
            "@declared", "@set",
            [
                bookings.Where(b => declared.Contains(b.Day)).ToQueryString(),
                bookings.Where(b => declared.Contains(b.Period)).ToQueryString(),
                bookings.Where(b => declared.Overlaps(b.Period)).ToQueryString(),
                bookings.Where(b => declared.IsContainedBy(b.Period)).ToQueryString(),
                bookings.Select(b => declared.Contains(b.Day)).ToQueryString()
            ],
            [
                bookings.Where(b => set.Contains(b.Day)).ToQueryString(),
                bookings.Where(b => set.Contains(b.Period)).ToQueryString(),
                bookings.Where(b => set.Overlaps(b.Period)).ToQueryString(),
                bookings.Where(b => set.IsContainedBy(b.Period)).ToQueryString(),
                bookings.Select(b => set.Contains(b.Day)).ToQueryString()
            ]);
    }

    [TestMethod]
    public void ACapturedSet_DeclaredAsIRangeSetOperations_TranslatesAsTheSetType()
    {
        using var context = new TestDbContext();
        var bookings = context.Bookings;

        DateRangeSet set                            = Blocked;
        IRangeSetOperations<DateRangeSet> declared = Blocked;

        AssertSame(
            "@declared", "@set",
            [
                bookings.Where(b => declared.Contains(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => declared.Overlaps(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => declared.IsContainedBy(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => declared.Union(b.BlockedDays) == b.BlockedDays).ToQueryString(),
                bookings.Where(b => declared.Intersect(b.BlockedDays) == b.BlockedDays).ToQueryString(),
                bookings.Where(b => declared.Except(b.BlockedDays) == b.BlockedDays).ToQueryString()
            ],
            [
                bookings.Where(b => set.Contains(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => set.Overlaps(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => set.IsContainedBy(b.BlockedDays)).ToQueryString(),
                bookings.Where(b => set.Union(b.BlockedDays) == b.BlockedDays).ToQueryString(),
                bookings.Where(b => set.Intersect(b.BlockedDays) == b.BlockedDays).ToQueryString(),
                bookings.Where(b => set.Except(b.BlockedDays) == b.BlockedDays).ToQueryString()
            ]);
    }

    [TestMethod]
    public void AColumn_CastToIRangeSet_TranslatesAsTheSetType()
    {
        using var context = new TestDbContext();
        var bookings = context.Bookings;
        var range    = Range;

        AssertSame(
            "", "",
            [
                bookings.Where(b => ((IRangeSet<DateRange, DateOnly>)b.BlockedDays).Contains(b.Day)).ToQueryString(),
                bookings.Where(b => ((IRangeSet<DateRange, DateOnly>)b.BlockedDays).Contains(range)).ToQueryString(),
                bookings.Where(b => ((IRangeSet<DateRange, DateOnly>)b.BlockedDays).Overlaps(range)).ToQueryString(),
                bookings.Where(b => ((IRangeSet<Int32Range, int>)b.SeatBlocks).Contains(b.Id)).ToQueryString(),
                bookings.Select(b => ((IRangeSet<DateRange, DateOnly>)b.BlockedDays).Contains(b.Day)).ToQueryString()
            ],
            [
                bookings.Where(b => b.BlockedDays.Contains(b.Day)).ToQueryString(),
                bookings.Where(b => b.BlockedDays.Contains(range)).ToQueryString(),
                bookings.Where(b => b.BlockedDays.Overlaps(range)).ToQueryString(),
                bookings.Where(b => b.SeatBlocks.Contains(b.Id)).ToQueryString(),
                bookings.Select(b => b.BlockedDays.Contains(b.Day)).ToQueryString()
            ]);
    }

    [TestMethod]
    public void AColumn_CastToIRangeSetOperations_TranslatesAsTheSetType()
    {
        using var context = new TestDbContext();
        var bookings = context.Bookings;
        var set      = Blocked;

        // Before #578 the first threw, the next two failed translation, and the projections of a
        // set operation read the column and ran the operation in memory.
        AssertSame(
            "", "",
            [
                bookings.Where(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Contains(set)).ToQueryString(),
                bookings.Where(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Overlaps(set)).ToQueryString(),
                bookings.Where(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).IsContainedBy(set)).ToQueryString(),
                bookings.Select(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Union(set)).ToQueryString(),
                bookings.Select(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Intersect(set)).ToQueryString(),
                bookings.Select(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Except(set)).ToQueryString(),
                bookings.Select(b => ((IRangeSetOperations<DateRangeSet>)b.BlockedDays).Complement()).ToQueryString()
            ],
            [
                bookings.Where(b => b.BlockedDays.Contains(set)).ToQueryString(),
                bookings.Where(b => b.BlockedDays.Overlaps(set)).ToQueryString(),
                bookings.Where(b => b.BlockedDays.IsContainedBy(set)).ToQueryString(),
                bookings.Select(b => b.BlockedDays.Union(set)).ToQueryString(),
                bookings.Select(b => b.BlockedDays.Intersect(set)).ToQueryString(),
                bookings.Select(b => b.BlockedDays.Except(set)).ToQueryString(),
                bookings.Select(b => b.BlockedDays.Complement()).ToQueryString()
            ]);
    }

    [TestMethod]
    public void AMethodThatTakesTheInterface_AsTheMigrationGuideAdvises_Translates()
    {
        using var context = new TestDbContext();
        var set = Blocked;

        Assert.AreEqual(
            context.Bookings.Where(b => set.Contains(b.Day)).ToQueryString(),
            BookingsOnABlockedDay(context.Bookings, Blocked).ToQueryString().Replace("@blocked", "@set"));
    }

    // docs/migration.md: "A method that only reads a set can take IRangeSet<TRange, T>".
    private static IQueryable<Booking> BookingsOnABlockedDay(IQueryable<Booking> bookings, IRangeSet<DateRange, DateOnly> blocked)
        => bookings.Where(b => blocked.Contains(b.Day));

    private static void AssertSame(string parameter, string setParameter, string[] throughTheInterface, string[] onTheSetType)
    {
        Assert.HasCount(onTheSetType.Length, throughTheInterface);

        for (var index = 0; index < onTheSetType.Length; index++)
        {
            StringAssert.Contains(onTheSetType[index], "FROM \"Bookings\"", $"query {index} did not reach the table");
            var actual = parameter.Length == 0 ? throughTheInterface[index] : throughTheInterface[index].Replace(parameter, setParameter);
            Assert.AreEqual(onTheSetType[index], actual, $"query {index}: the interface-typed receiver translated differently from the set type");
        }
    }
}
