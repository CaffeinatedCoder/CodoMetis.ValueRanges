using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// <c>CreateBetween</c> (#1120): a range from two optional bounds, a missing one read as unbounded. One of the type's
/// own four factories per pair, so every rule they hold (a discrete type's closed form, a float's finiteness, a
/// NodaTime value's calendar) is theirs, and a flag for a missing bound is not read.
/// </summary>
/// <remarks>
/// Written once because the four-arm switch it replaces was written wrongly by hand: <c>CreateUnboundedStart</c>
/// excludes its bound by default where <c>CreateFinite</c> of a discrete type includes it, so a copy that left the
/// flag out ended a period entered as "until the 31st" on the 30th.
/// </remarks>
internal static class OptionalBounds
{
    internal static TRange Create<TRange, T>(T? start, T? end, bool startInclusive, bool endInclusive)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => (start, end) switch
        {
            (null, null)             => TRange.Infinite,
            ({ } lower, null)        => TRange.CreateUnboundedEnd(lower, startInclusive),
            (null, { } upper)        => TRange.CreateUnboundedStart(upper, endInclusive),
            ({ } lower, { } upper)   => TRange.CreateFinite(lower, upper, startInclusive, endInclusive)
        };
}
