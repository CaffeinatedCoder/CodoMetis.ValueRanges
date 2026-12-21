using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;
using NodaTime;

namespace CodoMetis.ValueRanges;

/// <summary>
/// A range over <see cref="LocalDateTime"/> values, equivalent to the PostgreSQL <c>tsrange</c>
/// (timestamp without time zone) type.
/// </summary>
/// <remarks>
/// <para>
/// This is a discriminated union with five variants: <see cref="Finite"/>, <see cref="UnboundedStart"/>,
/// <see cref="UnboundedEnd"/>, <see cref="Infinity"/> and <see cref="EmptyRange"/>. Use a <see langword="switch"/> expression for
/// exhaustive handling of all variants.
/// The default boundary convention for <see cref="CreateFinite"/> is a half-open interval <c>[start, end)</c>,
/// which is conventional for timestamp ranges.
/// </para>
/// <para>
/// <see cref="LocalDateTime"/> is wall-clock time by construction — unlike <see cref="DateTime"/>,
/// there is no <c>Kind</c> to reinterpret at the database boundary.
/// Bounds are normalized to the ISO calendar at construction — <see cref="LocalDateTime.CompareTo"/>
/// is only defined between values of the same calendar system, and PostgreSQL <c>timestamp</c> is
/// proleptic Gregorian. Every calendar NodaTime ships spans a subset of the ISO calendar's range,
/// so the conversion cannot fail.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(RangeJsonConverter<LocalDateTimeRange, LocalDateTime>))]
[TypeConverter(typeof(RangeTypeConverter<LocalDateTimeRange, LocalDateTime>))]
public closed partial record LocalDateTimeRange
    : IRange<LocalDateTime>, IRangeFactory<LocalDateTimeRange, LocalDateTime>, IRangeSetProducer<LocalDateTimeRange, LocalDateTime, LocalDateTimeRangeSet>
{
    private LocalDateTimeRange()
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
    protected LocalDateTimeRange(LocalDateTimeRange original) => ClosedUnion.Require(this);

    private static LocalDateTime ToIso(LocalDateTime value)
        => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso);

    // An element is read in the ISO calendar, as a bound is: the bounds are ISO, and NodaTime refuses to compare values
    // in two calendars (#767).
    LocalDateTime IRange<LocalDateTime>.NormalizeElement(LocalDateTime value) => ToIso(value);

    /// <summary>
    /// Represents an empty <see cref="LocalDateTimeRange"/> that contains no values.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<EmptyRange, LocalDateTimeRange, LocalDateTime>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<EmptyRange, LocalDateTimeRange, LocalDateTime>))]
    public sealed partial record EmptyRange : LocalDateTimeRange, IEmptyRange<LocalDateTime>;

    /// <summary>
    /// Represents a <see cref="LocalDateTimeRange"/> bounded on both sides.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<Finite, LocalDateTimeRange, LocalDateTime>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<Finite, LocalDateTimeRange, LocalDateTime>))]
    public sealed partial record Finite : LocalDateTimeRange, IFiniteRange<LocalDateTime>
    {
        internal Finite(LocalDateTime start, LocalDateTime end, bool startInclusive, bool endInclusive)
        {
            Start          = start;
            End            = end;
            StartInclusive = startInclusive;
            EndInclusive   = endInclusive;
        }

        /// <inheritdoc/>
        public LocalDateTime Start { get; }

        /// <inheritdoc/>
        public LocalDateTime End { get; }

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
        /// <see cref="LocalDateTimeRange.CreateFinite"/> would silently apply its half-open default.
        /// </remarks>
        /// <param name="start">Receives <see cref="Start"/>.</param>
        /// <param name="end">Receives <see cref="End"/>.</param>
        /// <param name="startInclusive">Receives <see cref="StartInclusive"/>.</param>
        /// <param name="endInclusive">Receives <see cref="EndInclusive"/>.</param>
        public void Deconstruct(out LocalDateTime start, out LocalDateTime end, out bool startInclusive, out bool endInclusive) =>
            (start, end, startInclusive, endInclusive) = (Start, End, StartInclusive, EndInclusive);
    }

    /// <summary>
    /// Represents a <see cref="LocalDateTimeRange"/> unbounded on the left:
    /// <c>(-∞, End]</c> or <c>(-∞, End)</c>.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<UnboundedStart, LocalDateTimeRange, LocalDateTime>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<UnboundedStart, LocalDateTimeRange, LocalDateTime>))]
    public sealed partial record UnboundedStart : LocalDateTimeRange, IUnboundedStartRange<LocalDateTime>
    {
        /// <summary>
        /// Creates a range unbounded on the left with the upper bound <paramref name="end"/>
        /// (normalized to the ISO calendar).
        /// </summary>
        /// <param name="end">The upper (right) bound of the range.</param>
        /// <param name="endInclusive"><see langword="true"/> to include <paramref name="end"/> in the range.</param>
        public UnboundedStart(LocalDateTime end, bool endInclusive)
        {
            End          = ToIso(end);
            EndInclusive = endInclusive;
        }

        /// <inheritdoc/>
        public LocalDateTime End { get; }

        /// <inheritdoc/>
        public bool EndInclusive { get; }

        /// <summary>
        /// Deconstructs the range into its upper bound and its inclusiveness, as the positional
        /// variants of the other range types do: <c>range is LocalDateTimeRange.UnboundedStart(var end, var endInclusive)</c>.
        /// </summary>
        /// <param name="end">Receives <see cref="End"/>.</param>
        /// <param name="endInclusive">Receives <see cref="EndInclusive"/>.</param>
        public void Deconstruct(out LocalDateTime end, out bool endInclusive) =>
            (end, endInclusive) = (End, EndInclusive);
    }

    /// <summary>
    /// Represents a <see cref="LocalDateTimeRange"/> unbounded on the right:
    /// <c>[Start, +∞)</c> or <c>(Start, +∞)</c>.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<UnboundedEnd, LocalDateTimeRange, LocalDateTime>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<UnboundedEnd, LocalDateTimeRange, LocalDateTime>))]
    public sealed partial record UnboundedEnd : LocalDateTimeRange, IUnboundedEndRange<LocalDateTime>
    {
        /// <summary>
        /// Creates a range unbounded on the right with the lower bound <paramref name="start"/>
        /// (normalized to the ISO calendar).
        /// </summary>
        /// <param name="start">The lower (left) bound of the range.</param>
        /// <param name="startInclusive"><see langword="true"/> to include <paramref name="start"/> in the range.</param>
        public UnboundedEnd(LocalDateTime start, bool startInclusive)
        {
            Start          = ToIso(start);
            StartInclusive = startInclusive;
        }

        /// <inheritdoc/>
        public LocalDateTime Start { get; }

        /// <inheritdoc/>
        public bool StartInclusive { get; }

        /// <summary>
        /// Deconstructs the range into its lower bound and its inclusiveness, as the positional
        /// variants of the other range types do: <c>range is LocalDateTimeRange.UnboundedEnd(var start, var startInclusive)</c>.
        /// </summary>
        /// <param name="start">Receives <see cref="Start"/>.</param>
        /// <param name="startInclusive">Receives <see cref="StartInclusive"/>.</param>
        public void Deconstruct(out LocalDateTime start, out bool startInclusive) =>
            (start, startInclusive) = (Start, StartInclusive);
    }

    /// <summary>
    /// Represents a <see cref="LocalDateTimeRange"/> unbounded on both sides: <c>(-∞, +∞)</c>.
    /// </summary>
    [JsonConverter(typeof(RangeVariantJsonConverter<Infinity, LocalDateTimeRange, LocalDateTime>))]
    [TypeConverter(typeof(RangeVariantTypeConverter<Infinity, LocalDateTimeRange, LocalDateTime>))]
    public sealed partial record Infinity : LocalDateTimeRange, IInfinityRange<LocalDateTime>;

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> unbounded on the left.
    /// </summary>
    /// <param name="end">The upper (right) bound of the range.</param>
    /// <param name="endInclusive">
    /// <see langword="true"/> to include <paramref name="end"/> in the range.
    /// Defaults to <see langword="false"/>.
    /// </param>
    /// <returns>An <see cref="UnboundedStart"/> range: <c>(-∞, end]</c> or <c>(-∞, end)</c>.</returns>
    public static LocalDateTimeRange CreateUnboundedStart(LocalDateTime end, bool endInclusive = false)
        => new UnboundedStart(end, endInclusive);

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> unbounded on the right.
    /// </summary>
    /// <param name="start">The lower (left) bound of the range.</param>
    /// <param name="startInclusive">
    /// <see langword="true"/> to include <paramref name="start"/> in the range.
    /// Defaults to <see langword="true"/>.
    /// </param>
    /// <returns>An <see cref="UnboundedEnd"/> range: <c>[start, +∞)</c> or <c>(start, +∞)</c>.</returns>
    public static LocalDateTimeRange CreateUnboundedEnd(LocalDateTime start, bool startInclusive = true)
        => new UnboundedEnd(start, startInclusive);

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> that spans the entire domain: <c>(-∞, +∞)</c>.
    /// </summary>
    /// <returns>An <see cref="Infinity"/> range covering all timestamp values.</returns>
    public static LocalDateTimeRange Infinite { get; } = new Infinity();

    /// <summary>
    /// Returns an empty <see cref="LocalDateTimeRange"/> that contains no values.
    /// </summary>
    public static LocalDateTimeRange Empty { get; } = new EmptyRange();

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> bounded on both sides.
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
    public static LocalDateTimeRange CreateFinite(
        LocalDateTime start,
        LocalDateTime end,
        bool          startInclusive = true,
        bool          endInclusive   = false
    )
    {
        start = ToIso(start);
        end   = ToIso(end);
        return start.CompareTo(end) switch
        {
            > 0 => Empty,
            0 => startInclusive && endInclusive
                     ? new Finite(start, end, startInclusive, endInclusive)
                     : Empty,
            _ => new Finite(start, end, startInclusive, endInclusive)
        };
    }

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> bounded on both sides, as <see cref="CreateFinite"/> does, except that a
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
    public static LocalDateTimeRange CreateFiniteStrict(
        LocalDateTime start,
        LocalDateTime end,
        bool          startInclusive = true,
        bool          endInclusive   = false
    ) => StrictFinite.Create<LocalDateTimeRange, LocalDateTime>(ToIso(start), ToIso(end), startInclusive, endInclusive);

    /// <summary>
    /// Creates a <see cref="LocalDateTimeRange"/> from two optional bounds: a bound that is <see langword="null"/> is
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
    public static LocalDateTimeRange CreateBetween(
        LocalDateTime? start,
        LocalDateTime? end,
        bool startInclusive = true,
        bool endInclusive   = false
    ) => OptionalBounds.Create<LocalDateTimeRange, LocalDateTime>(start, end, startInclusive, endInclusive);

    /// <summary>
    /// Cuts the range into consecutive pieces of <paramref name="step"/> each, from its start:
    /// <c>[09:00,12:00).Split(Period.FromMinutes(30))</c> is the six half-hour slots from 09:00.
    /// </summary>
    /// <remarks>
    /// The pieces are adjacent and hold exactly the values of the range, so
    /// <c>LocalDateTimeRangeSet.From(range.Split(step))</c> is the range itself. The last piece is clipped to the range's end and keeps the range's upper bound. On a continuous type each piece but the last is half-open, so a closed range ends in a closed piece rather than a single point. Each boundary is counted from the range's start, so a split by months keeps the start's day where the calendar has it.
    /// The empty range yields nothing. This runs in memory only; an EF Core
    /// query doesn't translate it.
    /// </remarks>
    /// <param name="step">The length of each piece; it must be positive.</param>
    /// <returns>The pieces, in order. The checks run at the call; the pieces are computed as you enumerate.</returns>
    /// <exception cref="NotSupportedException">The range is unbounded on either side.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="step"/> is zero or negative.</exception>
    public IEnumerable<LocalDateTimeRange> Split(Period step)
    {
        NodaPeriods.RequirePositive(step, nameof(step));
        return RangeSplitting.Split<LocalDateTimeRange, LocalDateTime>(this, RangeSplitting.Steps<LocalDateTime>(this, (start, n) => start.Plus(NodaPeriods.Times(step, n)), previous => RangeArithmetic.Checked(() => previous.Plus(step))));
    }

    /// <summary>
    /// The calendar period between the bounds, or <see langword="null"/> when the range is
    /// unbounded or a bound stands for an infinity. The empty range measures <see cref="Period.Zero"/>.
    /// </summary>
    /// <remarks>
    /// A <see cref="Period"/> rather than a <see cref="Duration"/>, because the bounds are
    /// wall-clock and a period is what NodaTime defines between them: months and years are
    /// calendar quantities whose length in time depends on where they start.
    /// <para>
    /// A bound at <see cref="LocalDateTime.MinIsoValue"/> or <see cref="LocalDateTime.MaxIsoValue"/> stands for PostgreSQL's <c>-infinity</c> or
    /// <c>infinity</c>, and a range that has one measures <see langword="null"/>, as an unbounded one does:
    /// <see cref="Shift"/> and <see cref="Expand"/> leave such a bound where it is, and there is no length to it.
    /// Until 11.0.0 this measured to the extreme (#662).
    /// </para>
    /// </remarks>
    public Period? Length =>
        this switch
        {
            IEmptyRange<LocalDateTime>    => Period.Zero,
            IFiniteRange<LocalDateTime> f when IsInfinity(f.Start) || IsInfinity(f.End) => null,
            IFiniteRange<LocalDateTime> f => Period.Between(f.Start, f.End),
            _                             => null
        };

    /// <inheritdoc />
    public static LocalDateTime ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => NodaPatterns.ParseDateTime(s.ToString());

    /// <summary>
    /// Formats a <see cref="LocalDateTime"/> value using extended ISO 8601
    /// (<c>uuuu-MM-ddTHH:mm:ss.FFFFFFFFF</c>, subsecond digits only when present) by default.
    /// </summary>
    public static string FormatValue(LocalDateTime value, string? format, IFormatProvider? provider)
        => string.IsNullOrEmpty(format)
               ? NodaPatterns.DateTime.Format(value)
               : value.ToString(format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses a PostgreSQL range literal (e.g. <c>[2024-01-01T00:00:00,2024-12-31T23:59:59)</c>,
    /// <c>empty</c>, <c>(,)</c>) into a <see cref="LocalDateTimeRange"/>.
    /// </summary>
    public static LocalDateTimeRange Parse(string s, IFormatProvider? provider)
        => RangeFormat.Parse<LocalDateTimeRange, LocalDateTime>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL range literal from a character span.</summary>
    public static LocalDateTimeRange Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => RangeFormat.Parse<LocalDateTimeRange, LocalDateTime>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL range literal into a <see cref="LocalDateTimeRange"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out LocalDateTimeRange result)
        => RangeFormat.TryParse<LocalDateTimeRange, LocalDateTime>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL range literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out LocalDateTimeRange result)
        => RangeFormat.TryParse<LocalDateTimeRange, LocalDateTime>(s, provider, out result);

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
    public int CompareTo(LocalDateTimeRange? other) => RangeOrder.Compare<LocalDateTime>(this, other);

    /// <inheritdoc cref="CompareTo(LocalDateTimeRange)"/>
    /// <exception cref="ArgumentException"><paramref name="other"/> is not a <see cref="LocalDateTimeRange"/>.</exception>
    int IComparable.CompareTo(object? other) => RangeOrder.CompareObject<LocalDateTimeRange>(this, other, static (a, b) => a.CompareTo(b));

    /// <summary>
    /// Returns the range moved by <paramref name="delta"/>: both bounds move together and keep their
    /// inclusiveness, so <c>[09:00,10:00).Shift(Period.FromWeeks(1))</c> is the same hour a week later.
    /// </summary>
    /// <remarks>
    /// <see cref="Empty"/> and <see cref="Infinite"/> come back as they are, and an unbounded side stays
    /// unbounded. A negative <paramref name="delta"/> moves the range down.
    /// A period with months or years follows NodaTime's calendar arithmetic, which clips to the end of a
    /// shorter month, so moving back does not always restore the range. Days, weeks and time units move
    /// every value by the same amount.
    /// This runs in memory only; an EF Core query doesn't translate it.
    /// A bound at <see cref="LocalDateTime.MinIsoValue"/> or <see cref="LocalDateTime.MaxIsoValue"/> stands for PostgreSQL's <c>-infinity</c> or
    /// <c>infinity</c>, and it stays where it is, as <c>infinity ± d</c> does in PostgreSQL. A finite
    /// bound moved past either one still throws.
    /// </remarks>
    /// <param name="delta">How far to move the range.</param>
    /// <returns>The moved range.</returns>
    /// <exception cref="OverflowException">A moved bound is outside the values <see cref="LocalDateTime"/> can hold.</exception>
    public LocalDateTimeRange Shift(Period delta) => RangeArithmetic.MoveKeepingInfinity<LocalDateTimeRange, LocalDateTime>(this, value => RangeArithmetic.Checked(() => value.Plus(delta)), value => RangeArithmetic.Checked(() => value.Plus(delta)), IsInfinity, IsInfinity);

    /// <summary>
    /// Returns the range grown by <paramref name="amount"/> on both sides: the lower bound moves down
    /// and the upper bound up, each keeping its inclusiveness, so <c>[09:00,10:00).Expand(Period.FromMinutes(15))</c> is <c>[08:45,10:15)</c>.
    /// </summary>
    /// <remarks>
    /// A negative <paramref name="amount"/> shrinks the range, and a range shrunk past its own width is
    /// <see cref="Empty"/>. <see cref="Empty"/> and <see cref="Infinite"/> come back as they are, and an
    /// unbounded side stays unbounded. This runs in memory only; an EF Core query doesn't translate it.
    /// A bound at <see cref="LocalDateTime.MinIsoValue"/> or <see cref="LocalDateTime.MaxIsoValue"/> stands for PostgreSQL's <c>-infinity</c> or
    /// <c>infinity</c>, and it stays where it is, as <c>infinity ± d</c> does in PostgreSQL. A finite
    /// bound moved past either one still throws.
    /// </remarks>
    /// <param name="amount">How far to move each bound outward.</param>
    /// <returns>The grown, or shrunk, range.</returns>
    /// <exception cref="OverflowException">A moved bound is outside the values <see cref="LocalDateTime"/> can hold.</exception>
    public LocalDateTimeRange Expand(Period amount) => RangeArithmetic.MoveKeepingInfinity<LocalDateTimeRange, LocalDateTime>(this, value => RangeArithmetic.Checked(() => value.Minus(amount)), value => RangeArithmetic.Checked(() => value.Plus(amount)), IsInfinity, IsInfinity);

    /// <summary>
    /// Whether <paramref name="value"/> is an extreme that stands for PostgreSQL's <c>-infinity</c> or
    /// <c>infinity</c>, which <see cref="Shift"/> and <see cref="Expand"/> leave where it is (#224) and <see cref="Length"/> does not measure to (#662).
    /// </summary>
    private static bool IsInfinity(LocalDateTime value) => value == LocalDateTime.MinIsoValue || value == LocalDateTime.MaxIsoValue;

    /// <inheritdoc />
    public override sealed string ToString()
        => ((IFormattable)this).ToString(null, CultureInfo.InvariantCulture);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant range literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(((IFormattable)this).ToString(SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant range literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(((IFormattable)this).ToString(SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}
