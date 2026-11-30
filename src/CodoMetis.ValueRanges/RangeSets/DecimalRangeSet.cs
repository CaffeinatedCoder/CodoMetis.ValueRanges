using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges;

/// <summary>
/// An immutable, normalized set of disjoint <see cref="DecimalRange"/>s over decimal numbers — the in-memory
/// counterpart of a PostgreSQL <c>nummultirange</c>.
/// </summary>
/// <remarks>
/// <para>
/// The set keeps one invariant at all times: its elements are sorted by lower bound, pairwise
/// disjoint and pairwise non-adjacent. Empty ranges are dropped on construction, overlapping or
/// adjacent inputs are merged, and an <see cref="DecimalRange.Infinity"/> element collapses the whole
/// set to <see cref="Infinite"/>.
/// </para>
/// <para>
/// So the set can hold what a single range cannot: the union of two disjoint ranges is a
/// two-element set, and a subtraction that splits a range yields both pieces. Zero elements is the
/// empty set. A collection expression builds one: <c>DecimalRangeSet set = [a, b];</c>.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(DecimalRangeSet), nameof(From))]
[JsonConverter(typeof(RangeSetJsonConverter<DecimalRangeSet, DecimalRange, decimal>))]
[TypeConverter(typeof(RangeSetTypeConverter<DecimalRangeSet, DecimalRange, decimal>))]
public sealed class DecimalRangeSet
    : IRangeSet<DecimalRange, decimal>, IRangeSetFactory<DecimalRangeSet, DecimalRange, decimal>, IComparable
{
    private readonly RangeSetEngine<DecimalRange, decimal> _core;

    // Trusted: an engine already holds the invariant.
    private DecimalRangeSet(RangeSetEngine<DecimalRange, decimal> core) => _core = core;

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Empty"/>
    public static DecimalRangeSet Empty { get; } = new(RangeSetEngine<DecimalRange, decimal>.Empty);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Infinite"/>
    public static DecimalRangeSet Infinite { get; } = new(RangeSetEngine<DecimalRange, decimal>.Infinite);

    /// <summary>
    /// A singleton <see cref="IComparer{T}"/> that orders ranges by their lower bound, matching
    /// the sort <see cref="From(IEnumerable{DecimalRange})"/> applies. Use it to sort a list of
    /// ranges the way the set does. An unbounded start sorts first; an inclusive lower bound
    /// sorts before an exclusive one at the same value.
    /// </summary>
    public static IComparer<DecimalRange> LowerBoundComparer => RangeLowerBoundComparer<DecimalRange, decimal>.Instance;

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.From(IEnumerable{TRange})"/>
    public static DecimalRangeSet From(IEnumerable<DecimalRange> ranges)
        => FromEngine(RangeSetEngine<DecimalRange, decimal>.From(ranges));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.From(IEnumerable{TRange})"/>
    public static DecimalRangeSet From(params ReadOnlySpan<DecimalRange> ranges)
        => FromEngine(RangeSetEngine<DecimalRange, decimal>.From(ranges));

    // The two distinguished sets stay the two instances, whichever operation arrived at them.
    internal static DecimalRangeSet FromEngine(RangeSetEngine<DecimalRange, decimal> core)
        => core.IsEmpty() ? Empty : core.IsInfinity() ? Infinite : new(core);

    static DecimalRangeSet IRangeSetFactory<DecimalRangeSet, DecimalRange, decimal>.FromEngine(RangeSetEngine<DecimalRange, decimal> engine)
        => FromEngine(engine);

    // RangeAgg over sets: the engine unions any number of sets in one pass.
    static DecimalRangeSet IRangeSetOperations<DecimalRangeSet>.UnionAll(IEnumerable<DecimalRangeSet> sets)
        => FromEngine(RangeSetEngine<DecimalRange, decimal>.UnionAll(sets.Select(static set => set._core)));

    // An operation that changed nothing hands back the operand it was given, not a copy.
    private DecimalRangeSet Wrap(RangeSetEngine<DecimalRange, decimal> core)
        => ReferenceEquals(core, _core) ? this : FromEngine(core);

    private DecimalRangeSet Wrap(RangeSetEngine<DecimalRange, decimal> core, DecimalRangeSet other)
        => ReferenceEquals(core, _core) ? this : ReferenceEquals(core, other._core) ? other : FromEngine(core);

    // -------------------------------------------------------------------------
    // IReadOnlyList<DecimalRange>
    // -------------------------------------------------------------------------

    /// <summary>The number of disjoint ranges in the set.</summary>
    public int Count => _core.Count;

    /// <summary>Gets the range at <paramref name="index"/>, in lower-bound order.</summary>
    /// <param name="index">The zero-based index.</param>
    public DecimalRange this[int index] => _core[index];

    /// <summary>Enumerates the disjoint ranges in lower-bound order.</summary>
    public IEnumerator<DecimalRange> GetEnumerator() => _core.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // -------------------------------------------------------------------------
    // State checks and bound accessors
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsEmpty"/>
    public bool IsEmpty() => _core.IsEmpty();

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsUnboundedStart"/>
    public bool IsUnboundedStart() => _core.IsUnboundedStart();

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsUnboundedEnd"/>
    public bool IsUnboundedEnd() => _core.IsUnboundedEnd();

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsInfinity"/>
    public bool IsInfinity() => _core.IsInfinity();

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsFinite"/>
    public bool IsFinite() => _core.IsFinite();

    /// <inheritdoc cref="IRangeSet{TRange,T}.LowerBound"/>
    public decimal? LowerBound() => _core.LowerBound();

    /// <inheritdoc cref="IRangeSet{TRange,T}.UpperBound"/>
    public decimal? UpperBound() => _core.UpperBound();

    /// <inheritdoc cref="IRangeSet{TRange,T}.LowerBoundInclusive"/>
    public bool LowerBoundInclusive() => _core.LowerBoundInclusive();

    /// <inheritdoc cref="IRangeSet{TRange,T}.UpperBoundInclusive"/>
    public bool UpperBoundInclusive() => _core.UpperBoundInclusive();

    // -------------------------------------------------------------------------
    // Query operations. A null operand answers false in the engine (#350).
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IRangeSet{TRange,T}.Contains(T)"/>
    public bool Contains(decimal value) => _core.Contains(value);

    /// <inheritdoc cref="IRangeSet{TRange,T}.Contains(IRange{T})"/>
    public bool Contains(IRange<decimal> range) => _core.Contains(range);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Contains(TSet)"/>
    public bool Contains(DecimalRangeSet other) => _core.Contains(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsContainedBy(IRange{T})"/>
    public bool IsContainedBy(IRange<decimal> other) => _core.IsContainedBy(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsContainedBy(TSet)"/>
    public bool IsContainedBy(DecimalRangeSet other) => _core.IsContainedBy(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.Overlaps(IRange{T})"/>
    public bool Overlaps(IRange<decimal> range) => _core.Overlaps(range);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Overlaps(TSet)"/>
    public bool Overlaps(DecimalRangeSet other) => _core.Overlaps(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsAdjacentTo(IRange{T})"/>
    public bool IsAdjacentTo(IRange<decimal> other) => _core.IsAdjacentTo(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsAdjacentTo(TSet)"/>
    public bool IsAdjacentTo(DecimalRangeSet other) => _core.IsAdjacentTo(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsStrictlyLeftOf(IRange{T})"/>
    public bool IsStrictlyLeftOf(IRange<decimal> other) => _core.IsStrictlyLeftOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsStrictlyLeftOf(TSet)"/>
    public bool IsStrictlyLeftOf(DecimalRangeSet other) => _core.IsStrictlyLeftOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsStrictlyRightOf(IRange{T})"/>
    public bool IsStrictlyRightOf(IRange<decimal> other) => _core.IsStrictlyRightOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsStrictlyRightOf(TSet)"/>
    public bool IsStrictlyRightOf(DecimalRangeSet other) => _core.IsStrictlyRightOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.DoesNotExtendRightOf(IRange{T})"/>
    public bool DoesNotExtendRightOf(IRange<decimal> other) => _core.DoesNotExtendRightOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.DoesNotExtendRightOf(TSet)"/>
    public bool DoesNotExtendRightOf(DecimalRangeSet other) => _core.DoesNotExtendRightOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.DoesNotExtendLeftOf(IRange{T})"/>
    public bool DoesNotExtendLeftOf(IRange<decimal> other) => _core.DoesNotExtendLeftOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.DoesNotExtendLeftOf(TSet)"/>
    public bool DoesNotExtendLeftOf(DecimalRangeSet other) => _core.DoesNotExtendLeftOf(other?._core);

    // -------------------------------------------------------------------------
    // Set operations
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Union(TRange)"/>
    public DecimalRangeSet Union(DecimalRange other) => Wrap(_core.Union(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Union(TSet)"/>
    public DecimalRangeSet Union(DecimalRangeSet other) => Wrap(_core.Union(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_BitwiseOr(TSet,TRange)"/>
    public static DecimalRangeSet operator |(DecimalRangeSet left, DecimalRange right) => Argument.NotNull(left).Union(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_BitwiseOr(TSet,TSet)"/>
    public static DecimalRangeSet operator |(DecimalRangeSet left, DecimalRangeSet right) => Argument.NotNull(left).Union(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Intersect(TRange)"/>
    public DecimalRangeSet Intersect(DecimalRange other) => Wrap(_core.Intersect(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Intersect(TSet)"/>
    public DecimalRangeSet Intersect(DecimalRangeSet other) => Wrap(_core.Intersect(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_BitwiseAnd(TSet,TRange)"/>
    public static DecimalRangeSet operator &(DecimalRangeSet left, DecimalRange right) => Argument.NotNull(left).Intersect(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_BitwiseAnd(TSet,TSet)"/>
    public static DecimalRangeSet operator &(DecimalRangeSet left, DecimalRangeSet right) => Argument.NotNull(left).Intersect(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Except(TRange)"/>
    public DecimalRangeSet Except(DecimalRange other) => Wrap(_core.Except(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Except(TSet)"/>
    public DecimalRangeSet Except(DecimalRangeSet other) => Wrap(_core.Except(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_Subtraction(TSet,TRange)"/>
    public static DecimalRangeSet operator -(DecimalRangeSet left, DecimalRange right) => Argument.NotNull(left).Except(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Subtraction(TSet,TSet)"/>
    public static DecimalRangeSet operator -(DecimalRangeSet left, DecimalRangeSet right) => Argument.NotNull(left).Except(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Complement"/>
    public DecimalRangeSet Complement() => Wrap(_core.Complement());

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Gaps"/>
    public DecimalRangeSet Gaps() => Wrap(_core.Gaps());

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Gaps(TRange)"/>
    public DecimalRangeSet Gaps(DecimalRange window) => Wrap(_core.Gaps(Argument.NotNull(window)));

    /// <inheritdoc cref="IRangeSet{TRange,T}.Merge"/>
    public DecimalRange Merge() => _core.Merge();

    // -------------------------------------------------------------------------
    // Equality and order
    // -------------------------------------------------------------------------

    /// <summary>
    /// Determines structural equality: two sets are equal when their normalized element
    /// sequences are equal, regardless of the inputs they were built from.
    /// </summary>
    /// <param name="other">The set to compare with.</param>
    /// <returns><see langword="true"/> if both sets contain the same ranges.</returns>
    public bool Equals(DecimalRangeSet? other) => other is not null && _core.Equals(other._core);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as DecimalRangeSet);

    /// <inheritdoc />
    public override int GetHashCode() => _core.GetHashCode();

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Equality(TSet,TSet)"/>
    public static bool operator ==(DecimalRangeSet? left, DecimalRangeSet? right)
        => left is null ? right is null : left.Equals(right);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Inequality(TSet,TSet)"/>
    public static bool operator !=(DecimalRangeSet? left, DecimalRangeSet? right) => !(left == right);

    /// <summary>
    /// Compares this set with <paramref name="other"/> in PostgreSQL's multirange order, the order
    /// <c>ORDER BY</c> and <c>&lt;</c> use on a <c>nummultirange</c> column: element by element in the
    /// range order of <see cref="DecimalRange"/>, and a set that runs out of elements first sorts first.
    /// </summary>
    /// <remarks>
    /// So the empty set sorts before every other set, and a set before the same set with one more
    /// element. The result is 0 exactly when the two sets are equal, and <see langword="null"/>
    /// sorts before every set. This is not <see cref="LowerBoundComparer"/>, which orders single
    /// ranges by their lower bound only.
    /// </remarks>
    /// <param name="other">The set to compare with.</param>
    /// <returns>
    /// A negative number when this set sorts first, 0 when the two are equal, and a positive number
    /// when <paramref name="other"/> sorts first or is <see langword="null"/>.
    /// </returns>
    public int CompareTo(DecimalRangeSet? other) => other is null ? 1 : _core.CompareTo(other._core);

    /// <inheritdoc cref="CompareTo(DecimalRangeSet)"/>
    /// <exception cref="ArgumentException"><paramref name="other"/> is not a <see cref="DecimalRangeSet"/>.</exception>
    int IComparable.CompareTo(object? other)
        => RangeOrder.CompareObject<DecimalRangeSet>(this, other, static (a, b) => a.CompareTo(b));

    // -------------------------------------------------------------------------
    // IFormattable / ISpanParsable
    // -------------------------------------------------------------------------

    /// <summary>
    /// Returns the PostgreSQL multirange literal for this set, e.g. <c>{[1.5,3),[5,7.25)}</c>.
    /// The optional <paramref name="format"/> string is forwarded to each element's formatter.
    /// </summary>
    public string ToString(string? format, IFormatProvider? provider) => _core.ToString(format, provider);

    /// <summary>Returns the PostgreSQL multirange literal for this set, e.g. <c>{[1.5,3),[5,7.25)}</c>.</summary>
    public override string ToString() => _core.ToString();

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant multirange literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => _core.TryFormat(destination, out charsWritten, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant multirange literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => _core.TryFormat(utf8Destination, out bytesWritten, format, provider);

    /// <summary>
    /// Parses a PostgreSQL multirange literal (e.g. <c>{[1.5,3),[5,7.25)}</c> or <c>{}</c>) into a
    /// <see cref="DecimalRangeSet"/>, normalizing it.
    /// </summary>
    public static DecimalRangeSet Parse(string s, IFormatProvider? provider)
        => FromEngine(RangeSetEngine<DecimalRange, decimal>.Parse(s, provider, typeof(DecimalRangeSet)));

    /// <inheritdoc cref="Parse(string, IFormatProvider)"/>
    public static DecimalRangeSet Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => FromEngine(RangeSetEngine<DecimalRange, decimal>.Parse(s, provider, typeof(DecimalRangeSet)));

    /// <summary>
    /// Tries to parse a PostgreSQL multirange literal into a <see cref="DecimalRangeSet"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out DecimalRangeSet result)
    {
        var parsed = RangeSetEngine<DecimalRange, decimal>.TryParse(s, provider, out var core);
        result = FromEngine(core);
        return parsed;
    }

    /// <inheritdoc cref="TryParse(string, IFormatProvider, out DecimalRangeSet)"/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out DecimalRangeSet result)
    {
        var parsed = RangeSetEngine<DecimalRange, decimal>.TryParse(s, provider, out var core);
        result = FromEngine(core);
        return parsed;
    }
}
