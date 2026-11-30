using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

using static RangeBoundHelpers;

internal static class MergeEngine
{
    // One switch over the shape pair. The only callers are the range set engine's greedy merges, which reach
    // this behind `current.Overlaps(next) || current.IsAdjacentTo(next)` — both false for an empty
    // operand — and behind Normalize, which collapses any Infinity input to the Infinite singleton
    // before an element ever reaches here. Those pairs therefore have no arm and throw rather than
    // falling back to Empty, which would have been the wrong answer for both; see ShapePair.
    internal static TRange Execute<TRange, T>(IRange<T> left, IRange<T> right)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        // A switch over the Shape pair with no discard arm, so a missing pair does not compile (#40):
        // CS8509 names it. The last arm covers the values no Shape member names, which ShapePair.Of
        // never returns; suppressing CS8524 instead would also hide CS8509.
        => (ShapePair.Of(left), ShapePair.Of(right)) switch
           {
               (Shape.Finite, Shape.Finite)         => FiniteWithFinite<TRange, T>(Finite(left), Finite(right)),
               (Shape.Finite, Shape.UnboundedStart) => OpenStartWithFinite<TRange, T>(OpenStart(right), Finite(left)),
               (Shape.Finite, Shape.UnboundedEnd)   => OpenEndWithFinite<TRange, T>(OpenEnd(right), Finite(left)),

               (Shape.UnboundedStart, Shape.Finite)         => OpenStartWithFinite<TRange, T>(OpenStart(left), Finite(right)),
               (Shape.UnboundedStart, Shape.UnboundedStart) => OpenStartWithOpenStart<TRange, T>(OpenStart(left), OpenStart(right)),
               (Shape.UnboundedStart, Shape.UnboundedEnd)   => TRange.Infinite,

               (Shape.UnboundedEnd, Shape.Finite)         => OpenEndWithFinite<TRange, T>(OpenEnd(left), Finite(right)),
               (Shape.UnboundedEnd, Shape.UnboundedStart) => TRange.Infinite,
               (Shape.UnboundedEnd, Shape.UnboundedEnd)   => OpenEndWithOpenEnd<TRange, T>(OpenEnd(left), OpenEnd(right)),

               (Shape.Empty or Shape.Infinity, _) or (_, Shape.Empty or Shape.Infinity)
                   => throw ShapePair.Unreachable(nameof(MergeEngine), left, right),

               (< Shape.Empty or > Shape.UnboundedEnd, _) or (_, < Shape.Empty or > Shape.UnboundedEnd)
                   => throw ShapePair.Unreachable(nameof(MergeEngine), left, right)
           };

    private static TRange FiniteWithFinite<TRange, T>(IFiniteRange<T> b, IFiniteRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = EarlierStart(b.Start, b.StartInclusive, o.Start, o.StartInclusive);
        var (uv, ui) = LaterEnd(b.End, b.EndInclusive, o.End, o.EndInclusive);
        return TRange.CreateFinite(lv, uv, li, ui);
    }

    // UnboundedStart absorbs any finite lower bound — result is UnboundedStart at the later upper bound.
    private static TRange OpenStartWithFinite<TRange, T>(IUnboundedStartRange<T> s, IFiniteRange<T> b)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (uv, ui) = LaterEnd(s.End, s.EndInclusive, b.End, b.EndInclusive);
        return TRange.CreateUnboundedStart(uv, ui);
    }

    // UnboundedEnd absorbs any finite upper bound — result is UnboundedEnd at the earlier lower bound.
    private static TRange OpenEndWithFinite<TRange, T>(IUnboundedEndRange<T> e, IFiniteRange<T> b)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = EarlierStart(e.Start, e.StartInclusive, b.Start, b.StartInclusive);
        return TRange.CreateUnboundedEnd(lv, li);
    }

    // Two UnboundedStart ranges — result is UnboundedStart at the later upper bound.
    private static TRange OpenStartWithOpenStart<TRange, T>(IUnboundedStartRange<T> s, IUnboundedStartRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (uv, ui) = LaterEnd(s.End, s.EndInclusive, o.End, o.EndInclusive);
        return TRange.CreateUnboundedStart(uv, ui);
    }

    // Two UnboundedEnd ranges — result is UnboundedEnd at the earlier lower bound.
    private static TRange OpenEndWithOpenEnd<TRange, T>(IUnboundedEndRange<T> e, IUnboundedEndRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = EarlierStart(e.Start, e.StartInclusive, o.Start, o.StartInclusive);
        return TRange.CreateUnboundedEnd(lv, li);
    }
}