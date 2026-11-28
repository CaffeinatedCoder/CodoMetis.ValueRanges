using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The three generic helpers <c>docs/ranges.md</c> shows under "Write code that works for any range
/// set", as that page writes them, called over two range set types. They are the page's claim about
/// what a consumer has to declare: three type parameters to build a set, two to read one, one to
/// combine two (#275).
/// </summary>
[TestClass]
public sealed class RangeSetGenericCodeTests
{
    // The parts of a window that no booking covers, for any range type.
    static TSet Free<TSet, TRange, T>(TSet booked, TRange window)
        where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => booked.Gaps(window);

    // Reading a set needs no set type parameter: C# infers both arguments from the set you pass.
    static bool IsOpenEnded<TRange, T>(IRangeSet<TRange, T> set)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.IsUnboundedStart() || set.IsUnboundedEnd();

    // Combining sets needs only the set type, which C# infers too.
    static TSet Either<TSet>(TSet first, TSet second) where TSet : IRangeSetOperations<TSet>
        => first.Union(second);

    // Two ranges give their set through IRangeSetProducer.
    static TSet Both<TRange, T, TSet>(TRange first, TRange second)
        where TRange : IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => first.Union(second);

    [TestMethod]
    public void Free_BuildsTheSetTypeOfTheRange()
    {
        DateRangeSet booked = [DateRange.CreateFinite(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 7))];
        var july = DateRange.CreateFinite(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31));

        DateRangeSet free = Free<DateRangeSet, DateRange, DateOnly>(booked, july);

        Assert.AreEqual("{[2026-07-08,2026-07-31]}", free.ToString());
        Assert.AreEqual("{[1,2],[8,9]}", Free<Int32RangeSet, Int32Range, int>([Int32Range.CreateFinite(3, 7)], Int32Range.CreateFinite(1, 9)).ToString());
    }

    [TestMethod]
    public void IsOpenEnded_InfersBothTypeArguments()
    {
        Assert.IsFalse(IsOpenEnded(Int32RangeSet.From(Int32Range.CreateFinite(1, 5))));
        Assert.IsTrue(IsOpenEnded(DecimalRangeSet.From(DecimalRange.CreateUnboundedEnd(1m))));
        Assert.IsTrue(IsOpenEnded(DateRangeSet.Infinite));
    }

    [TestMethod]
    public void Either_InfersTheSetType()
    {
        Int32RangeSet low = [Int32Range.CreateFinite(1, 3)], high = [Int32Range.CreateFinite(7, 9)];

        Int32RangeSet either = Either(low, high);

        Assert.AreEqual("{[1,3],[7,9]}", either.ToString());
    }

    [TestMethod]
    public void TwoRanges_GiveTheirSet_ThroughTheProducerConstraint()
    {
        TimeRangeSet overnight = Both<TimeRange, TimeOnly, TimeRangeSet>(
            TimeRange.CreateUnboundedEnd(new TimeOnly(22, 0)), TimeRange.CreateUnboundedStart(new TimeOnly(6, 0)));

        Assert.AreEqual(2, overnight.Count);
        Assert.IsTrue(overnight.Contains(new TimeOnly(23, 30)));
        Assert.IsFalse(overnight.Contains(new TimeOnly(12, 0)));
    }

    /// <summary>
    /// The consumer's line, with no type argument: a range and a sealed variant of it both give the
    /// set type of the range, and the set aggregates infer theirs from the source.
    /// </summary>
    [TestMethod]
    public void NoTypeArgument_IsWrittenAtACallSite()
    {
        var a = Int32Range.CreateFinite(1, 3);
        var b = (Int32Range.Finite)Int32Range.CreateFinite(7, 9);

        Int32RangeSet union       = a.Union(b);
        Int32RangeSet fromVariant = b.Union(a);
        Int32RangeSet difference  = a.Except(b);
        Int32RangeSet all         = new[] { union, difference }.RangeAgg();
        Int32RangeSet? common     = new[] { union, difference }.RangeIntersectAgg();

        Assert.AreEqual(union, fromVariant);
        Assert.AreEqual("{[1,3],[7,9]}", all.ToString());
        Assert.AreEqual("{[1,3]}", common!.ToString());
    }
}
