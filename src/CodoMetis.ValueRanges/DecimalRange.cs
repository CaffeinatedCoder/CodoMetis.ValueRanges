using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges;

/// <summary>
/// A range over <see cref="decimal"/> values, equivalent to the PostgreSQL <c>numrange</c> type.
/// </summary>
/// <remarks>
/// This is a discriminated union with five variants: <see cref="Finite"/>, <see cref="UnboundedStart"/>,
/// <see cref="UnboundedEnd"/>, <see cref="Infinity"/> and <see cref="EmptyRange"/>. Use a <see langword="switch"/> expression for
/// exhaustive handling of all variants.
/// The default boundary convention for <see cref="CreateFinite"/> is a half-open interval <c>[start, end)</c>,
/// which is conventional for continuous numeric types such as monetary amounts.
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(RangeJsonConverter<DecimalRange, decimal>))]
[TypeConverter(typeof(RangeTypeConverter<DecimalRange, decimal>))]
public closed partial record DecimalRange
    : IRange<decimal>, IRangeFactory<DecimalRange, decimal>, IRangeSetProducer<DecimalRange, decimal, DecimalRangeSet>
{
    private DecimalRange()
    {
    }

    /// <summary>
    /// The copy constructor a <c>with</c> expression on a variant chains to.
    /// </summary>
    /// <remarks>
    /// A record's copy constructor cannot be private, so this check, not the private constructor
    /// above, is what keeps the union closed: a type declared outside the nested variants is
    /// refused here, before it can reach a switch.
    /// </remarks>
    /// <param name="original">The variant being copied.</param>
    /// <exception cref="InvalidOperationException">The runtime type is not one of the nested variants.</exception>
    protected DecimalRange(DecimalRange original) => ClosedUnion.Require(this);

    /// <summary>
    /// Represents an empty <see cref="DecimalRange"/> that contains no values.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<EmptyRange, DecimalRange, decimal>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<EmptyRange, DecimalRange, decimal>))]
    public sealed partial record EmptyRange : DecimalRange, IEmptyRange<decimal>;

    /// <summary>
    /// Represents a <see cref="DecimalRange"/> bounded on both sides.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<Finite, DecimalRange, decimal>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<Finite, DecimalRange, decimal>))]
    public sealed partial record Finite : DecimalRange, IFiniteRange<decimal>
    {
        internal Finite(decimal start, decimal end, bool startInclusive, bool endInclusive)
        {
            Start          = start;
            End            = end;
            StartInclusive = startInclusive;
            EndInclusive   = endInclusive;
        }

        /// <inheritdoc/>
        public decimal Start { get; }

        /// <inheritdoc/>
        public decimal End { get; }

        /// <inheritdoc/>
        public bool StartInclusive { get; }

        /// <inheritdoc/>
        public bool EndInclusive { get; }

        /// <summary>
        /// Deconstructs the range into its bounds and their inclusiveness:
        /// <c>var (start, end, startInclusive, endInclusive) = finite;</c>.
        /// </summary>
        /// <remarks>
        /// There is deliberately no form without the inclusiveness: passing only the bounds back to
        /// <see cref="DecimalRange.CreateFinite"/> would silently apply its half-open default.
        /// </remarks>
        /// <param name="start">Receives <see cref="Start"/>.</param>
        /// <param name="end">Receives <see cref="End"/>.</param>
        /// <param name="startInclusive">Receives <see cref="StartInclusive"/>.</param>
        /// <param name="endInclusive">Receives <see cref="EndInclusive"/>.</param>
        public void Deconstruct(out decimal start, out decimal end, out bool startInclusive, out bool endInclusive) =>
            (start, end, startInclusive, endInclusive) = (Start, End, StartInclusive, EndInclusive);
    }

    /// <summary>
    /// Represents a <see cref="DecimalRange"/> unbounded on the left:
    /// <c>(-∞, End]</c> or <c>(-∞, End)</c>.
    /// </summary>
    /// <param name="End">The upper (right) bound of the range.</param>
    /// <param name="EndInclusive"><see langword="true"/> to include <paramref name="End"/> in the range.</param>
    [JsonConverter(typeof(RangeVariantJsonConverter<UnboundedStart, DecimalRange, decimal>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<UnboundedStart, DecimalRange, decimal>))]
    public sealed partial record UnboundedStart(decimal End, bool EndInclusive) : DecimalRange, IUnboundedStartRange<decimal>;

    /// <summary>
    /// Represents a <see cref="DecimalRange"/> unbounded on the right:
    /// <c>[Start, +∞)</c> or <c>(Start, +∞)</c>.
    /// </summary>
    /// <param name="Start">The lower (left) bound of the range.</param>
    /// <param name="StartInclusive"><see langword="true"/> to include <paramref name="Start"/> in the range.</param>
    [JsonConverter(typeof(RangeVariantJsonConverter<UnboundedEnd, DecimalRange, decimal>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<UnboundedEnd, DecimalRange, decimal>))]
    public sealed partial record UnboundedEnd(decimal Start, bool StartInclusive) : DecimalRange, IUnboundedEndRange<decimal>;

    /// <summary>
    /// Represents a <see cref="DecimalRange"/> unbounded on both sides: <c>(-∞, +∞)</c>.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<Infinity, DecimalRange, decimal>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<Infinity, DecimalRange, decimal>))]
    public sealed partial record Infinity : DecimalRange, IInfinityRange<decimal>;

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> unbounded on the left.
    /// </summary>
    /// <param name="end">The upper (right) bound of the range.</param>
    /// <param name="endInclusive">
    /// <see langword="true"/> to include <paramref name="end"/> in the range.
    /// Defaults to <see langword="false"/>.
    /// </param>
    /// <returns>An <see cref="UnboundedStart"/> range: <c>(-∞, end]</c> or <c>(-∞, end)</c>.</returns>
    public static DecimalRange CreateUnboundedStart(decimal end, bool endInclusive = false)
        => new UnboundedStart(end, endInclusive);

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> unbounded on the right.
    /// </summary>
    /// <param name="start">The lower (left) bound of the range.</param>
    /// <param name="startInclusive">
    /// <see langword="true"/> to include <paramref name="start"/> in the range.
    /// Defaults to <see langword="true"/>.
    /// </param>
    /// <returns>An <see cref="UnboundedEnd"/> range: <c>[start, +∞)</c> or <c>(start, +∞)</c>.</returns>
    public static DecimalRange CreateUnboundedEnd(decimal start, bool startInclusive = true)
        => new UnboundedEnd(start, startInclusive);

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> that spans the entire domain: <c>(-∞, +∞)</c>.
    /// </summary>
    /// <returns>An <see cref="Infinity"/> range covering all decimal values.</returns>
    public static DecimalRange Infinite { get; } = new Infinity();

    /// <summary>
    /// Returns an empty <see cref="DecimalRange"/> that contains no values.
    /// </summary>
    public static DecimalRange Empty { get; } = new EmptyRange();

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> bounded on both sides.
    /// </summary>
    /// <param name="start">The lower (left) bound of the range.</param>
    /// <param name="end">The upper (right) bound of the range.</param>
    /// <param name="startInclusive">
    /// <see langword="true"/> to include <paramref name="start"/> in the range.
    /// Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="endInclusive">
    /// <see langword="true"/> to include <paramref name="end"/> in the range.
    /// Defaults to <see langword="false"/> (half-open convention).
    /// </param>
    /// <returns>
    /// A <see cref="Finite"/> range when <paramref name="start"/> is strictly less than
    /// <paramref name="end"/>, or when they are equal and both bounds are inclusive.
    /// Returns <see cref="EmptyRange"/> when <paramref name="start"/> is greater than
    /// <paramref name="end"/>, or when the bounds are equal but not both inclusive.
    /// </returns>
    public static DecimalRange CreateFinite(
        decimal start,
        decimal end,
        bool    startInclusive = true,
        bool    endInclusive   = false
    ) =>
        start.CompareTo(end) switch
        {
            > 0 => Empty,
            0 => startInclusive && endInclusive
                     ? new Finite(start, end, startInclusive, endInclusive)
                     : Empty,
            _ => new Finite(start, end, startInclusive, endInclusive)
        };

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> bounded on both sides, as <see cref="CreateFinite"/> does, except that a
    /// <paramref name="start"/> after <paramref name="end"/> throws instead of giving the empty range.
    /// </summary>
    /// <remarks>
    /// The bounds are compared as written, before a discrete type closes them, as the literal parser and
    /// PostgreSQL's range constructor compare them: equal bounds that are not both inclusive are still the
    /// empty range. In an EF Core query an inverted row raises on the server too.
    /// </remarks>
    /// <inheritdoc cref="CreateFinite" path="/param"/>
    /// <exception cref="ArgumentException">
    /// <paramref name="start"/> is after <paramref name="end"/>.
    /// </exception>
    public static DecimalRange CreateFiniteStrict(
        decimal start,
        decimal end,
        bool    startInclusive = true,
        bool    endInclusive   = false
    ) => StrictFinite.Create<DecimalRange, decimal>(start, end, startInclusive, endInclusive);

    /// <summary>
    /// Creates a <see cref="DecimalRange"/> from two optional bounds: a bound that is <see langword="null"/> is
    /// unbounded. With both bounds it is <see cref="CreateFinite"/>, <c>[start, end)</c> by default.
    /// </summary>
    /// <remarks>
    /// For a pair a form or a file holds as two optional values. It is <see cref="Infinite"/>,
    /// <see cref="CreateUnboundedEnd"/>, <see cref="CreateUnboundedStart"/> or <see cref="CreateFinite"/>, by which
    /// bounds are given, with this method's flags: <see cref="CreateUnboundedStart"/> on its own excludes its bound
    /// by default. A start after the end is the empty range. In an EF Core query it runs in memory only.
    /// </remarks>
    /// <param name="start">The lower (left) bound of the range, or <see langword="null"/> for none.</param>
    /// <param name="end">The upper (right) bound of the range, or <see langword="null"/> for none.</param>
    /// <param name="startInclusive">
    /// <see langword="true"/> to include <paramref name="start"/> in the range. Defaults to <see langword="true"/>.
    /// Not read when <paramref name="start"/> is <see langword="null"/>.
    /// </param>
    /// <param name="endInclusive">
    /// <see langword="true"/> to include <paramref name="end"/> in the range. Defaults to <see langword="false"/>.
    /// Not read when <paramref name="end"/> is <see langword="null"/>.
    /// </param>
    /// <returns>The range between the bounds that are given.</returns>
    public static DecimalRange CreateBetween(
        decimal? start,
        decimal? end,
        bool startInclusive = true,
        bool endInclusive   = false
    ) => OptionalBounds.Create<DecimalRange, decimal>(start, end, startInclusive, endInclusive);

    /// <summary>
    /// Cuts the range into consecutive pieces of <paramref name="step"/> each, from its start:
    /// <c>DecimalRange.CreateFinite(0m, 10m).Split(4m)</c> is <c>[0,4)</c>, <c>[4,8)</c>, <c>[8,10)</c>.
    /// </summary>
    /// <remarks>
    /// The pieces are adjacent and hold exactly the values of the range, so
    /// <c>DecimalRangeSet.From(range.Split(step))</c> is the range itself. The last piece is clipped to the range's end and keeps the range's upper bound. On a continuous type each piece but the last is half-open, so a closed range ends in a closed piece rather than a single point.
    /// The empty range yields nothing. In an EF Core query, <c>Any</c>, <c>All</c>, <c>Count</c> and
    /// <c>LongCount</c> over the pieces of a range column run as SQL; a final <c>Select</c> of the pieces
    /// themselves lists them in memory.
    /// </remarks>
    /// <param name="step">The length of each piece; it must be positive.</param>
    /// <returns>The pieces, in order. The checks run at the call; the pieces are computed as you enumerate.</returns>
    /// <exception cref="NotSupportedException">The range is unbounded on either side.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="step"/> is zero or negative.</exception>
    public IEnumerable<DecimalRange> Split(decimal step)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        return RangeSplitting.Split<DecimalRange, decimal>(this, RangeSplitting.Steps<decimal>(this, (start, n) => checked(start + n * step), previous => checked(previous + step)));
    }

    /// <summary>
    /// The span between the bounds, or <see langword="null"/> when the range is unbounded or the
    /// span is too large to represent. The empty range measures 0.
    /// </summary>
    /// <remarks>
    /// A span rather than a count: the domain is continuous, so there is nothing to count.
    /// Bound inclusiveness does not affect the span — <c>[1, 5]</c> and <c>[1, 5)</c> both
    /// measure 4.
    /// <para>
    /// A range straddling zero can be wider than <see cref="decimal"/> itself — the span of
    /// <c>[decimal.MinValue, decimal.MaxValue]</c> is twice <see cref="decimal.MaxValue"/> — and
    /// there is no wider type to compute it in. That case returns <see langword="null"/>, the same
    /// answer <c>Int64Range.Length</c> gives when a count exceeds <see cref="long.MaxValue"/>,
    /// rather than throwing <see cref="OverflowException"/> out of a property.
    /// </para>
    /// </remarks>
    public decimal? Length =>
        this switch
        {
            IEmptyRange<decimal>    => 0m,
            IFiniteRange<decimal> f => FiniteLength(f.Start, f.End),
            _                       => null
        };

    /// <summary>
    /// <c>end - start</c>, or <see langword="null"/> where that subtraction overflows.
    /// </summary>
    private static decimal? FiniteLength(decimal start, decimal end)
        => SpanOverflows(start, end) ? null : end - start;

    /// <summary>
    /// Whether <c>end - start</c> throws <see cref="OverflowException"/>, decided without the exception.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The subtraction rounds a result that needs more than 96 bits, half to even, and overflows only when
    /// the rounded result is above <see cref="decimal.MaxValue"/>. That value is odd, so the subtraction
    /// overflows exactly where the exact span is <c>decimal.MaxValue + 0.5</c> or more. Only a range with a
    /// negative start and a positive end can be that wide: any other span is at most one of its bounds.
    /// </para>
    /// <para>
    /// Every step here is exact, which the comparison <c>end > decimal.MaxValue + start</c> was not (#670):
    /// its sum is itself rounded to 96 bits, so within half a unit of the maximum it refused a span the
    /// subtraction has, or let through one that throws. A whole part takes no rounding to split off, the
    /// two fractions add up to less than 2 in at most 29 digits, and the room the whole parts leave below
    /// <see cref="decimal.MaxValue"/> is a whole number between its negative and itself.
    /// </para>
    /// </remarks>
    private static bool SpanOverflows(decimal start, decimal end)
    {
        if (start >= 0m || end <= 0m) return false;

        var below = -start;
        var (endWhole, belowWhole) = (decimal.Truncate(end), decimal.Truncate(below));
        var fraction = (end - endWhole) + (below - belowWhole);
        var room     = decimal.MaxValue - belowWhole - endWhole;

        return fraction - 0.5m >= room;
    }

    /// <inheritdoc />
    /// <remarks>PostgreSQL's <c>numeric</c> grammar, refused where <see cref="decimal"/> would round the number
    /// the text spells (<see cref="DecimalLiteral"/>); the provider is ignored.</remarks>
    public static decimal ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => DecimalLiteral.Parse(s);

    /// <summary>The text <c>FormatValue</c> gives, through the element's own span form.</summary>
    static bool IRangeFactory<DecimalRange, decimal>.TryFormatValue(decimal value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => value.TryFormat(destination, out charsWritten, format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses a PostgreSQL range literal (e.g. <c>[1.5,9.9)</c>, <c>empty</c>, <c>(,)</c>)
    /// into a <see cref="DecimalRange"/>.
    /// </summary>
    public static DecimalRange Parse(string s, IFormatProvider? provider)
        => RangeFormat.Parse<DecimalRange, decimal>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL range literal from a character span.</summary>
    public static DecimalRange Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => RangeFormat.Parse<DecimalRange, decimal>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL range literal into a <see cref="DecimalRange"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out DecimalRange result)
        => RangeFormat.TryParse<DecimalRange, decimal>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL range literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out DecimalRange result)
        => RangeFormat.TryParse<DecimalRange, decimal>(s, provider, out result);

    /// <summary>
    /// Compares this range with <paramref name="other"/> in PostgreSQL's range order, the order
    /// <c>ORDER BY</c> and <c>&lt;</c> use on a range column: the empty range first, then by lower
    /// bound, then by upper bound.
    /// </summary>
    /// <remarks>
    /// An unbounded side is the smallest lower bound and the largest upper bound. At the same value
    /// an inclusive lower bound sorts first and an inclusive upper bound sorts last, so
    /// <c>[1,5)</c> sorts before <c>[1,5]</c>, which sorts before <c>(1,5)</c>. The result is 0 exactly
    /// when the two ranges are equal, and <see langword="null"/> sorts before every range.
    /// </remarks>
    /// <param name="other">The range to compare with.</param>
    /// <returns>
    /// A negative number when this range sorts first, 0 when the two are equal, and a positive
    /// number when <paramref name="other"/> sorts first or is <see langword="null"/>.
    /// </returns>
    public int CompareTo(DecimalRange? other) => RangeOrder.Compare<decimal>(this, other);

    /// <inheritdoc cref="CompareTo(DecimalRange)"/>
    /// <exception cref="ArgumentException"><paramref name="other"/> is not a <see cref="DecimalRange"/>.</exception>
    int IComparable.CompareTo(object? other) => RangeOrder.CompareObject<DecimalRange>(this, other, static (a, b) => a.CompareTo(b));

    /// <summary>
    /// Returns the range moved by <paramref name="delta"/>: both bounds move together and keep their
    /// inclusiveness, so <c>[1.5,2).Shift(0.5m)</c> is <c>[2.0,2.5)</c>.
    /// </summary>
    /// <remarks>
    /// <see cref="Empty"/> and <see cref="Infinite"/> come back as they are, and an unbounded side stays
    /// unbounded. A negative <paramref name="delta"/> moves the range down.
    /// This runs in memory only; an EF Core query doesn't translate it.
    /// </remarks>
    /// <param name="delta">How far to move the range.</param>
    /// <returns>The moved range.</returns>
    /// <exception cref="OverflowException">A moved bound is outside the values <see cref="decimal"/> can hold.</exception>
    public DecimalRange Shift(decimal delta) => RangeArithmetic.Move<DecimalRange, decimal>(this, value => checked(value + delta), value => checked(value + delta));

    /// <summary>
    /// Returns the range grown by <paramref name="amount"/> on both sides: the lower bound moves down
    /// and the upper bound up, each keeping its inclusiveness, so <c>[1,2).Expand(0.5m)</c> is <c>[0.5,2.5)</c>.
    /// </summary>
    /// <remarks>
    /// A negative <paramref name="amount"/> shrinks the range, and a range shrunk past its own width is
    /// <see cref="Empty"/>. <see cref="Empty"/> and <see cref="Infinite"/> come back as they are, and an
    /// unbounded side stays unbounded. This runs in memory only; an EF Core query doesn't translate it.
    /// </remarks>
    /// <param name="amount">How far to move each bound outward.</param>
    /// <returns>The grown, or shrunk, range.</returns>
    /// <exception cref="OverflowException">A moved bound is outside the values <see cref="decimal"/> can hold.</exception>
    public DecimalRange Expand(decimal amount) => RangeArithmetic.Move<DecimalRange, decimal>(this, value => checked(value - amount), value => checked(value + amount));

    /// <inheritdoc />
    public override sealed string ToString()
        => ((IFormattable)this).ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant range literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => RangeFormat.TryFormat<DecimalRange, decimal>(this, destination, out charsWritten, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant range literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => RangeFormat.TryFormat<DecimalRange, decimal>(this, utf8Destination, out bytesWritten, format, provider);
}