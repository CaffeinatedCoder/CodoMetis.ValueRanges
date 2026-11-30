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
/// An immutable, normalized set of disjoint <see cref="Float64Range"/>s over finite double-precision numbers — the in-memory
/// counterpart of a PostgreSQL <c>float8multirange</c>.
/// </summary>
/// <remarks>
/// <para>
/// The set keeps one invariant at all times: its elements are sorted by lower bound, pairwise
/// disjoint and pairwise non-adjacent. Empty ranges are dropped on construction, overlapping or
/// adjacent inputs are merged, and an <see cref="Float64Range.Infinity"/> element collapses the whole
/// set to <see cref="Infinite"/>.
/// </para>
/// <para>
/// So the set can hold what a single range cannot: the union of two disjoint ranges is a
/// two-element set, and a subtraction that splits a range yields both pieces. Zero elements is the
/// empty set. A collection expression builds one: <c>Float64RangeSet set = [a, b];</c>.
/// </para>
/// <para>
/// <c>float8multirange</c> is not built into PostgreSQL. The database gets it with <c>float8range</c>:
/// <c>CREATE TYPE float8range AS RANGE (subtype = float8)</c> creates both.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(Float64RangeSet), nameof(From))]
[JsonConverter(typeof(RangeSetJsonConverter<Float64RangeSet, Float64Range, double>))]
[TypeConverter(typeof(RangeSetTypeConverter<Float64RangeSet, Float64Range, double>))]
public sealed class Float64RangeSet
    : IRangeSet<Float64Range, double>, IRangeSetFactory<Float64RangeSet, Float64Range, double>, IComparable
{
    private readonly RangeSetEngine<Float64Range, double> _core;

    // Trusted: an engine already holds the invariant.
    private Float64RangeSet(RangeSetEngine<Float64Range, double> core) => _core = core;

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Empty"/>
    public static Float64RangeSet Empty { get; } = new(RangeSetEngine<Float64Range, double>.Empty);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Infinite"/>
    public static Float64RangeSet Infinite { get; } = new(RangeSetEngine<Float64Range, double>.Infinite);

    /// <summary>
    /// A singleton <see cref="IComparer{T}"/> that orders ranges by their lower bound, matching
    /// the sort <see cref="From(IEnumerable{Float64Range})"/> applies. Use it to sort a list of
    /// ranges the way the set does. An unbounded start sorts first; an inclusive lower bound
    /// sorts before an exclusive one at the same value.
    /// </summary>
    public static IComparer<Float64Range> LowerBoundComparer => RangeLowerBoundComparer<Float64Range, double>.Instance;

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.From(IEnumerable{TRange})"/>
    public static Float64RangeSet From(IEnumerable<Float64Range> ranges)
        => FromEngine(RangeSetEngine<Float64Range, double>.From(ranges));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.From(IEnumerable{TRange})"/>
    public static Float64RangeSet From(params ReadOnlySpan<Float64Range> ranges)
        => FromEngine(RangeSetEngine<Float64Range, double>.From(ranges));

    // The two distinguished sets stay the two instances, whichever operation arrived at them.
    internal static Float64RangeSet FromEngine(RangeSetEngine<Float64Range, double> core)
        => core.IsEmpty() ? Empty : core.IsInfinity() ? Infinite : new(core);

    static Float64RangeSet IRangeSetFactory<Float64RangeSet, Float64Range, double>.FromEngine(RangeSetEngine<Float64Range, double> engine)
        => FromEngine(engine);

    // RangeAgg over sets: the engine unions any number of sets in one pass.
    static Float64RangeSet IRangeSetOperations<Float64RangeSet>.UnionAll(IEnumerable<Float64RangeSet> sets)
        => FromEngine(RangeSetEngine<Float64Range, double>.UnionAll(sets.Select(static set => set._core)));

    // An operation that changed nothing hands back the operand it was given, not a copy.
    private Float64RangeSet Wrap(RangeSetEngine<Float64Range, double> core)
        => ReferenceEquals(core, _core) ? this : FromEngine(core);

    private Float64RangeSet Wrap(RangeSetEngine<Float64Range, double> core, Float64RangeSet other)
        => ReferenceEquals(core, _core) ? this : ReferenceEquals(core, other._core) ? other : FromEngine(core);

    // -------------------------------------------------------------------------
    // IReadOnlyList<Float64Range>
    // -------------------------------------------------------------------------

    /// <summary>The number of disjoint ranges in the set.</summary>
    public int Count => _core.Count;

    /// <summary>Gets the range at <paramref name="index"/>, in lower-bound order.</summary>
    /// <param name="index">The zero-based index.</param>
    public Float64Range this[int index] => _core[index];

    /// <summary>Enumerates the disjoint ranges in lower-bound order.</summary>
    public IEnumerator<Float64Range> GetEnumerator() => _core.GetEnumerator();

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
    public double? LowerBound() => _core.LowerBound();

    /// <inheritdoc cref="IRangeSet{TRange,T}.UpperBound"/>
    public double? UpperBound() => _core.UpperBound();

    /// <inheritdoc cref="IRangeSet{TRange,T}.LowerBoundInclusive"/>
    public bool LowerBoundInclusive() => _core.LowerBoundInclusive();

    /// <inheritdoc cref="IRangeSet{TRange,T}.UpperBoundInclusive"/>
    public bool UpperBoundInclusive() => _core.UpperBoundInclusive();

    // -------------------------------------------------------------------------
    // Query operations. A null operand answers false in the engine (#350).
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IRangeSet{TRange,T}.Contains(T)"/>
    public bool Contains(double value) => _core.Contains(value);

    /// <inheritdoc cref="IRangeSet{TRange,T}.Contains(IRange{T})"/>
    public bool Contains(IRange<double> range) => _core.Contains(range);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Contains(TSet)"/>
    public bool Contains(Float64RangeSet other) => _core.Contains(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsContainedBy(IRange{T})"/>
    public bool IsContainedBy(IRange<double> other) => _core.IsContainedBy(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsContainedBy(TSet)"/>
    public bool IsContainedBy(Float64RangeSet other) => _core.IsContainedBy(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.Overlaps(IRange{T})"/>
    public bool Overlaps(IRange<double> range) => _core.Overlaps(range);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Overlaps(TSet)"/>
    public bool Overlaps(Float64RangeSet other) => _core.Overlaps(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsAdjacentTo(IRange{T})"/>
    public bool IsAdjacentTo(IRange<double> other) => _core.IsAdjacentTo(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsAdjacentTo(TSet)"/>
    public bool IsAdjacentTo(Float64RangeSet other) => _core.IsAdjacentTo(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsStrictlyLeftOf(IRange{T})"/>
    public bool IsStrictlyLeftOf(IRange<double> other) => _core.IsStrictlyLeftOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsStrictlyLeftOf(TSet)"/>
    public bool IsStrictlyLeftOf(Float64RangeSet other) => _core.IsStrictlyLeftOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.IsStrictlyRightOf(IRange{T})"/>
    public bool IsStrictlyRightOf(IRange<double> other) => _core.IsStrictlyRightOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.IsStrictlyRightOf(TSet)"/>
    public bool IsStrictlyRightOf(Float64RangeSet other) => _core.IsStrictlyRightOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.DoesNotExtendRightOf(IRange{T})"/>
    public bool DoesNotExtendRightOf(IRange<double> other) => _core.DoesNotExtendRightOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.DoesNotExtendRightOf(TSet)"/>
    public bool DoesNotExtendRightOf(Float64RangeSet other) => _core.DoesNotExtendRightOf(other?._core);

    /// <inheritdoc cref="IRangeSet{TRange,T}.DoesNotExtendLeftOf(IRange{T})"/>
    public bool DoesNotExtendLeftOf(IRange<double> other) => _core.DoesNotExtendLeftOf(other);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.DoesNotExtendLeftOf(TSet)"/>
    public bool DoesNotExtendLeftOf(Float64RangeSet other) => _core.DoesNotExtendLeftOf(other?._core);

    // -------------------------------------------------------------------------
    // Set operations
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Union(TRange)"/>
    public Float64RangeSet Union(Float64Range other) => Wrap(_core.Union(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Union(TSet)"/>
    public Float64RangeSet Union(Float64RangeSet other) => Wrap(_core.Union(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_BitwiseOr(TSet,TRange)"/>
    public static Float64RangeSet operator |(Float64RangeSet left, Float64Range right) => Argument.NotNull(left).Union(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_BitwiseOr(TSet,TSet)"/>
    public static Float64RangeSet operator |(Float64RangeSet left, Float64RangeSet right) => Argument.NotNull(left).Union(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Intersect(TRange)"/>
    public Float64RangeSet Intersect(Float64Range other) => Wrap(_core.Intersect(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Intersect(TSet)"/>
    public Float64RangeSet Intersect(Float64RangeSet other) => Wrap(_core.Intersect(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_BitwiseAnd(TSet,TRange)"/>
    public static Float64RangeSet operator &(Float64RangeSet left, Float64Range right) => Argument.NotNull(left).Intersect(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_BitwiseAnd(TSet,TSet)"/>
    public static Float64RangeSet operator &(Float64RangeSet left, Float64RangeSet right) => Argument.NotNull(left).Intersect(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Except(TRange)"/>
    public Float64RangeSet Except(Float64Range other) => Wrap(_core.Except(Argument.NotNull(other)));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Except(TSet)"/>
    public Float64RangeSet Except(Float64RangeSet other) => Wrap(_core.Except(Argument.NotNull(other)._core), other);

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.op_Subtraction(TSet,TRange)"/>
    public static Float64RangeSet operator -(Float64RangeSet left, Float64Range right) => Argument.NotNull(left).Except(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Subtraction(TSet,TSet)"/>
    public static Float64RangeSet operator -(Float64RangeSet left, Float64RangeSet right) => Argument.NotNull(left).Except(Argument.NotNull(right));

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Complement"/>
    public Float64RangeSet Complement() => Wrap(_core.Complement());

    /// <inheritdoc cref="IRangeSetOperations{TSet}.Gaps"/>
    public Float64RangeSet Gaps() => Wrap(_core.Gaps());

    /// <inheritdoc cref="IRangeSetFactory{TSet,TRange,T}.Gaps(TRange)"/>
    public Float64RangeSet Gaps(Float64Range window) => Wrap(_core.Gaps(Argument.NotNull(window)));

    /// <inheritdoc cref="IRangeSet{TRange,T}.Merge"/>
    public Float64Range Merge() => _core.Merge();

    // -------------------------------------------------------------------------
    // Equality and order
    // -------------------------------------------------------------------------

    /// <summary>
    /// Determines structural equality: two sets are equal when their normalized element
    /// sequences are equal, regardless of the inputs they were built from.
    /// </summary>
    /// <param name="other">The set to compare with.</param>
    /// <returns><see langword="true"/> if both sets contain the same ranges.</returns>
    public bool Equals(Float64RangeSet? other) => other is not null && _core.Equals(other._core);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Float64RangeSet);

    /// <inheritdoc />
    public override int GetHashCode() => _core.GetHashCode();

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Equality(TSet,TSet)"/>
    public static bool operator ==(Float64RangeSet? left, Float64RangeSet? right)
        => left is null ? right is null : left.Equals(right);

    /// <inheritdoc cref="IRangeSetOperations{TSet}.op_Inequality(TSet,TSet)"/>
    public static bool operator !=(Float64RangeSet? left, Float64RangeSet? right) => !(left == right);

    /// <summary>
    /// Compares this set with <paramref name="other"/> in PostgreSQL's multirange order, the order
    /// <c>ORDER BY</c> and <c>&lt;</c> use on a <c>float8multirange</c> column: element by element in the
    /// range order of <see cref="Float64Range"/>, and a set that runs out of elements first sorts first.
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
    public int CompareTo(Float64RangeSet? other) => other is null ? 1 : _core.CompareTo(other._core);

    /// <inheritdoc cref="CompareTo(Float64RangeSet)"/>
    /// <exception cref="ArgumentException"><paramref name="other"/> is not a <see cref="Float64RangeSet"/>.</exception>
    int IComparable.CompareTo(object? other)
        => RangeOrder.CompareObject<Float64RangeSet>(this, other, static (a, b) => a.CompareTo(b));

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
    /// <see cref="Float64RangeSet"/>, normalizing it.
    /// </summary>
    public static Float64RangeSet Parse(string s, IFormatProvider? provider)
        => FromEngine(RangeSetEngine<Float64Range, double>.Parse(s, provider, typeof(Float64RangeSet)));

    /// <inheritdoc cref="Parse(string, IFormatProvider)"/>
    public static Float64RangeSet Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => FromEngine(RangeSetEngine<Float64Range, double>.Parse(s, provider, typeof(Float64RangeSet)));

    /// <summary>
    /// Tries to parse a PostgreSQL multirange literal into a <see cref="Float64RangeSet"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out Float64RangeSet result)
    {
        var parsed = RangeSetEngine<Float64Range, double>.TryParse(s, provider, out var core);
        result = FromEngine(core);
        return parsed;
    }

    /// <inheritdoc cref="TryParse(string, IFormatProvider, out Float64RangeSet)"/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Float64RangeSet result)
    {
        var parsed = RangeSetEngine<Float64Range, double>.TryParse(s, provider, out var core);
        result = FromEngine(core);
        return parsed;
    }
}
