using System.Globalization;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// <c>CreateFiniteStrict</c> (#429): <see cref="IRangeFactory{TRange,T}.CreateFinite"/>, except that a start
/// after the end throws instead of giving the empty range. The literal parser's rule (<see cref="RangeFormat"/>)
/// and PostgreSQL's range constructor's: the bounds are compared as written, before a discrete type closes
/// them, so <c>(1,2)</c> over integers and <c>[x,x)</c> stay a legitimate empty range.
/// </summary>
internal static class StrictFinite
{
    internal static TRange Create<TRange, T>(T start, T end, bool startInclusive, bool endInclusive)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => start.CompareTo(end) > 0
               ? throw new ArgumentException(
                     $"The range's start, {TRange.FormatValue(start, null, CultureInfo.InvariantCulture)}, is after its end, "
                   + $"{TRange.FormatValue(end, null, CultureInfo.InvariantCulture)}.",
                     nameof(start))
               : TRange.CreateFinite(start, end, startInclusive, endInclusive);
}
