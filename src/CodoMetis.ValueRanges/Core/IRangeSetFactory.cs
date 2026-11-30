using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// The static factory of a range set type and the members that name both the set and its range:
/// construction from ranges, and the algebra with a single range as the operand. Parsing and
/// formatting use the PostgreSQL multirange literal (<c>{[1,3],[5,7]}</c>, <c>{}</c>).
/// </summary>
/// <remarks>
/// Implemented by the shipped set types only (<c>Int32RangeSet</c>, <c>DateRangeSet</c>, … and the
/// four in the NodaTime satellite). An internal member keeps it that way, as it does for the value
/// sets, so every set holds the invariant <see cref="IRangeSet{TRange,T}"/> describes.
/// </remarks>
/// <typeparam name="TSet">The concrete range set type.</typeparam>
/// <typeparam name="TRange">The concrete range type the set is composed of.</typeparam>
/// <typeparam name="T">The element type of the ranges.</typeparam>
[JsonConverter(typeof(InterfaceDeclaredJsonConverter))]
public interface IRangeSetFactory<TSet, TRange, T> : IRangeSetOperations<TSet>, ISpanParsable<TSet>, ISpanFormattable, IUtf8SpanFormattable
    where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    where TRange : IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <summary>
    /// Creates a normalized set from arbitrary ranges: empty ranges are dropped, the rest
    /// are sorted by lower bound, and overlapping or adjacent neighbours are merged.
    /// Any <see cref="IInfinityRange{T}"/> input collapses the result to <see cref="IRangeSetOperations{TSet}.Infinite"/>.
    /// </summary>
    /// <param name="ranges">The ranges to build the set from, in any order.</param>
    /// <returns>The normalized range set.</returns>
    /// <exception cref="ArgumentException"><paramref name="ranges"/> holds a <see langword="null"/> range.</exception>
    static abstract TSet From(IEnumerable<TRange> ranges);

    /// <inheritdoc cref="From(IEnumerable{TRange})"/>
    static abstract TSet From(params ReadOnlySpan<TRange> ranges);

    /// <summary>
    /// Returns the union of this set and <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The range to add.</param>
    /// <returns>
    /// A normalized set containing every value of this set and of <paramref name="other"/>;
    /// the range is merged into existing elements where it overlaps or is adjacent.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Union(TRange other);

    /// <summary>
    /// Returns the union of <paramref name="left"/> and <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to add to.</param>
    /// <param name="right">The range to add.</param>
    /// <returns>
    /// A normalized set containing every value of <paramref name="left"/> and of <paramref name="right"/>;
    /// the range is merged into existing elements where it overlaps or is adjacent.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator |(TSet left, TRange right);

    /// <summary>
    /// Returns the intersection of this set with <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The range to intersect with.</param>
    /// <returns>
    /// A set containing, for each element, its overlap with <paramref name="other"/>;
    /// <see cref="IRangeSetOperations{TSet}.Empty"/> when nothing overlaps.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Intersect(TRange other);

    /// <summary>
    /// Returns the intersection of <paramref name="left"/> with <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to intersect.</param>
    /// <param name="right">The range to intersect with.</param>
    /// <returns>
    /// A set containing, for each element of <paramref name="left"/>, its overlap with <paramref name="right"/>;
    /// <see cref="IRangeSetOperations{TSet}.Empty"/> when nothing overlaps.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator &(TSet left, TRange right);

    /// <summary>
    /// Returns what remains of this set after removing every value covered by <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The range to subtract.</param>
    /// <returns>
    /// A normalized set of the remaining pieces; an element split by
    /// <paramref name="other"/> contributes both of its parts.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Except(TRange other);

    /// <summary>
    /// Returns what remains of <paramref name="left"/> after removing every value covered by <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to subtract from.</param>
    /// <param name="right">The range to subtract.</param>
    /// <returns>
    /// A normalized set of the remaining pieces; an element split by
    /// <paramref name="right"/> contributes both of its parts.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator -(TSet left, TRange right);

    /// <summary>
    /// Returns the parts of <paramref name="window"/> that the set does not cover — the free
    /// slots inside a day, a week or any other window.
    /// </summary>
    /// <remarks>
    /// The same values as <c>Complement().Intersect(window)</c>, computed without the
    /// complement. Elements outside the window play no part, and an unbounded window keeps its
    /// unbounded side wherever the set leaves it uncovered. In an EF Core query this is
    /// <c>multirange(window) - set</c>.
    /// </remarks>
    /// <param name="window">The range to find the uncovered parts of.</param>
    /// <returns>
    /// <paramref name="window"/> minus this set; <see cref="IRangeSetOperations{TSet}.Empty"/> when the set covers the
    /// whole window or the window is empty.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is <see langword="null"/>.</exception>
    TSet Gaps(TRange window);

    /// <summary>
    /// Wraps an engine, which already holds the invariant. Internal, which is what keeps the family
    /// closed to implementations outside this package family.
    /// </summary>
    internal static abstract TSet FromEngine(RangeSetEngine<TRange, T> engine);
}
