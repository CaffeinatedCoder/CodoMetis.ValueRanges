using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

using static RangeBoundHelpers;

internal static class IntersectEngine
{
    // One switch over the shape pair. Callers guarantee the operands overlap (so neither is
    // Empty) and that an Infinity operand was answered before dispatch — RangeExtensions.Intersect
    // returns the other side for it, and IInfinityRange.IntersectWith re-expresses. Those pairs
    // therefore have no arm and throw rather than falling back to Empty; see ShapePair.
    internal static TRange Execute<TRange, T>(IRange<T> left, IRange<T> right)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        // A switch over the Shape pair with no discard arm, so a missing pair does not compile (#40):
        // CS8509 names it. The last arm covers the values no Shape member names, which ShapePair.Of
        // never returns; suppressing CS8524 instead would also hide CS8509.
        => (ShapePair.Of(left), ShapePair.Of(right)) switch
           {
               (Shape.Finite, Shape.Finite)         => FiniteWithFinite<TRange, T>(Finite(left), Finite(right)),
               (Shape.Finite, Shape.UnboundedStart) => FiniteWithOpenStart<TRange, T>(Finite(left), OpenStart(right)),
               (Shape.Finite, Shape.UnboundedEnd)   => FiniteWithOpenEnd<TRange, T>(Finite(left), OpenEnd(right)),

               (Shape.UnboundedStart, Shape.Finite)         => FiniteWithOpenStart<TRange, T>(Finite(right), OpenStart(left)),
               (Shape.UnboundedStart, Shape.UnboundedStart) => OpenStartWithOpenStart<TRange, T>(OpenStart(left), OpenStart(right)),
               (Shape.UnboundedStart, Shape.UnboundedEnd)   => OpenStartWithOpenEnd<TRange, T>(OpenStart(left), OpenEnd(right)),

               (Shape.UnboundedEnd, Shape.Finite)         => FiniteWithOpenEnd<TRange, T>(Finite(right), OpenEnd(left)),
               (Shape.UnboundedEnd, Shape.UnboundedStart) => OpenStartWithOpenEnd<TRange, T>(OpenStart(right), OpenEnd(left)),
               (Shape.UnboundedEnd, Shape.UnboundedEnd)   => OpenEndWithOpenEnd<TRange, T>(OpenEnd(left), OpenEnd(right)),

               (Shape.Empty or Shape.Infinity, _) or (_, Shape.Empty or Shape.Infinity)
                   => throw ShapePair.Unreachable(nameof(IntersectEngine), left, right),

               (< Shape.Empty or > Shape.UnboundedEnd, _) or (_, < Shape.Empty or > Shape.UnboundedEnd)
                   => throw ShapePair.Unreachable(nameof(IntersectEngine), left, right)
           };

    private static TRange FiniteWithFinite<TRange, T>(IFiniteRange<T> b, IFiniteRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = LaterStart(b.Start, b.StartInclusive, o.Start, o.StartInclusive);
        var (uv, ui) = EarlierEnd(b.End, b.EndInclusive, o.End, o.EndInclusive);
        return TRange.CreateFinite(lv, uv, li, ui);
    }

    // Finite ∩ UnboundedStart: the finite lower bound is more restrictive; upper bound is the earlier of the two.
    private static TRange FiniteWithOpenStart<TRange, T>(IFiniteRange<T> b, IUnboundedStartRange<T> s)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (uv, ui) = EarlierEnd(b.End, b.EndInclusive, s.End, s.EndInclusive);
        return TRange.CreateFinite(b.Start, uv, b.StartInclusive, ui);
    }

    // Finite ∩ UnboundedEnd: the finite upper bound is more restrictive; lower bound is the later of the two.
    private static TRange FiniteWithOpenEnd<TRange, T>(IFiniteRange<T> b, IUnboundedEndRange<T> e)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = LaterStart(b.Start, b.StartInclusive, e.Start, e.StartInclusive);
        return TRange.CreateFinite(lv, b.End, li, b.EndInclusive);
    }

    // UnboundedStart ∩ UnboundedStart: result is UnboundedStart at the earlier (more restrictive) upper bound.
    private static TRange OpenStartWithOpenStart<TRange, T>(IUnboundedStartRange<T> s, IUnboundedStartRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (uv, ui) = EarlierEnd(s.End, s.EndInclusive, o.End, o.EndInclusive);
        return TRange.CreateUnboundedStart(uv, ui);
    }

    // UnboundedEnd ∩ UnboundedEnd: result is UnboundedEnd at the later (more restrictive) lower bound.
    private static TRange OpenEndWithOpenEnd<TRange, T>(IUnboundedEndRange<T> e, IUnboundedEndRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (lv, li) = LaterStart(e.Start, e.StartInclusive, o.Start, o.StartInclusive);
        return TRange.CreateUnboundedEnd(lv, li);
    }

    // UnboundedStart ∩ UnboundedEnd: the overlapping region is finite — verified by Overlaps before this call.
    private static TRange OpenStartWithOpenEnd<TRange, T>(IUnboundedStartRange<T> s, IUnboundedEndRange<T> e)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => TRange.CreateFinite(e.Start, s.End, e.StartInclusive, s.EndInclusive);
}