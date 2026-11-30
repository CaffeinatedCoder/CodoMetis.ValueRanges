using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

using static RangeBoundHelpers;

internal static class ExceptEngine
{
    // Subtraction is a function of the pair of shapes, so the dispatch is one switch over the
    // pair. Callers guarantee both operands are non-empty and the operand is not Infinity
    // (Except filters an empty operand through its Overlaps guard and a containing one through
    // its Contains guard), which is why those pairs have no arm and throw rather than falling
    // back — see ShapePair.
    internal static (TRange Left, TRange? Right) Execute<TRange, T>(IRange<T> left, IRange<T> right)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        // A switch over the Shape pair with no discard arm, so a missing pair does not compile (#40):
        // CS8509 names it. The last arm covers the values no Shape member names, which ShapePair.Of
        // never returns; suppressing CS8524 instead would also hide CS8509.
        => (ShapePair.Of(left), ShapePair.Of(right)) switch
           {
               // Infinity receiver — removes a bounded region from the entire domain.
               (Shape.Infinity, Shape.Finite) => (TRange.CreateUnboundedStart(Finite(right).Start, !Finite(right).StartInclusive),
                                                  (TRange?)TRange.CreateUnboundedEnd(Finite(right).End, !Finite(right).EndInclusive)),
               (Shape.Infinity, Shape.UnboundedStart) => (TRange.CreateUnboundedEnd(OpenStart(right).End, !OpenStart(right).EndInclusive), default),
               (Shape.Infinity, Shape.UnboundedEnd)   => (TRange.CreateUnboundedStart(OpenEnd(right).Start, !OpenEnd(right).StartInclusive), default),

               // Finite receiver.
               (Shape.Finite, Shape.Finite)         => FiniteExceptFinite<TRange, T>(Finite(left), Finite(right)),
               (Shape.Finite, Shape.UnboundedStart) => (TRange.CreateFinite(OpenStart(right).End, Finite(left).End, !OpenStart(right).EndInclusive, Finite(left).EndInclusive), default),
               (Shape.Finite, Shape.UnboundedEnd)   => (TRange.CreateFinite(Finite(left).Start, OpenEnd(right).Start, Finite(left).StartInclusive, !OpenEnd(right).StartInclusive), default),

               // UnboundedStart receiver.
               (Shape.UnboundedStart, Shape.Finite)         => OpenStartExceptFinite<TRange, T>(OpenStart(left), Finite(right)),
               (Shape.UnboundedStart, Shape.UnboundedStart) => (TRange.CreateFinite(OpenStart(right).End, OpenStart(left).End, !OpenStart(right).EndInclusive, OpenStart(left).EndInclusive), default),

               // (-∞, l.End] minus [o.Start, +∞): the operand runs to +∞, so it removes everything
               // from its own start upwards and what survives is (-∞, o.Start). Callers guarantee
               // the two overlap, so o.Start is at or below l.End and this bound is the binding one.
               (Shape.UnboundedStart, Shape.UnboundedEnd) => (TRange.CreateUnboundedStart(OpenEnd(right).Start, !OpenEnd(right).StartInclusive), default),

               // UnboundedEnd receiver.
               (Shape.UnboundedEnd, Shape.Finite)       => OpenEndExceptFinite<TRange, T>(OpenEnd(left), Finite(right)),
               (Shape.UnboundedEnd, Shape.UnboundedEnd) => (TRange.CreateFinite(OpenEnd(left).Start, OpenEnd(right).Start, OpenEnd(left).StartInclusive, !OpenEnd(right).StartInclusive), default),

               // The mirror of the case above: [l.Start, +∞) minus (-∞, o.End] leaves (o.End, +∞).
               (Shape.UnboundedEnd, Shape.UnboundedStart) => (TRange.CreateUnboundedEnd(OpenStart(right).End, !OpenStart(right).EndInclusive), default),

               // An empty operand on either side, and an Infinity operand, are answered by the callers.
               (Shape.Empty, _) or (_, Shape.Empty) or (_, Shape.Infinity)
                   => throw ShapePair.Unreachable(nameof(ExceptEngine), left, right),

               (< Shape.Empty or > Shape.UnboundedEnd, _) or (_, < Shape.Empty or > Shape.UnboundedEnd)
                   => throw ShapePair.Unreachable(nameof(ExceptEngine), left, right)
           };

    // Three cases: o sits strictly inside b (split), o covers b's start (left-trim), o covers b's end (right-trim).
    private static (TRange Left, TRange? Right) FiniteExceptFinite<TRange, T>(IFiniteRange<T> b, IFiniteRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        bool oStartInsideB = OuterStartCoversInnerStart(b.Start, b.StartInclusive, o.Start, o.StartInclusive);
        bool oEndInsideB   = OuterEndCoversInnerEnd(b.End, b.EndInclusive, o.End, o.EndInclusive);

        if (oStartInsideB && oEndInsideB)
            return (TRange.CreateFinite(b.Start, o.Start, b.StartInclusive, !o.StartInclusive),
                    (TRange?)TRange.CreateFinite(o.End, b.End, !o.EndInclusive, b.EndInclusive));

        if (OuterStartCoversInnerStart(o.Start, o.StartInclusive, b.Start, b.StartInclusive))
            return (TRange.CreateFinite(o.End, b.End, !o.EndInclusive, b.EndInclusive), default);

        return (TRange.CreateFinite(b.Start, o.Start, b.StartInclusive, !o.StartInclusive), default);
    }

    // o sits strictly inside s (split into UnboundedStart + Finite), or o trims s from the right (new UnboundedStart).
    private static (TRange Left, TRange? Right) OpenStartExceptFinite<TRange, T>(IUnboundedStartRange<T> s, IFiniteRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (OuterEndCoversInnerEnd(s.End, s.EndInclusive, o.End, o.EndInclusive))
            return (TRange.CreateUnboundedStart(o.Start, !o.StartInclusive),
                    (TRange?)TRange.CreateFinite(o.End, s.End, !o.EndInclusive, s.EndInclusive));

        return (TRange.CreateUnboundedStart(o.Start, !o.StartInclusive), default);
    }

    // o sits strictly inside e (split into Finite + UnboundedEnd), or o trims e from the left (new UnboundedEnd).
    private static (TRange Left, TRange? Right) OpenEndExceptFinite<TRange, T>(IUnboundedEndRange<T> e, IFiniteRange<T> o)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (OuterStartCoversInnerStart(e.Start, e.StartInclusive, o.Start, o.StartInclusive))
            return (TRange.CreateFinite(e.Start, o.Start, e.StartInclusive, !o.StartInclusive),
                    (TRange?)TRange.CreateUnboundedEnd(o.End, !o.EndInclusive));

        return (TRange.CreateUnboundedEnd(o.End, !o.EndInclusive), default);
    }
}