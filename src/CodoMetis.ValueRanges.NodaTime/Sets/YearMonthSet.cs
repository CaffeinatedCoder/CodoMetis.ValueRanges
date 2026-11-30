using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;
using NodaTime;
using NodaTime.Text;

namespace CodoMetis.ValueRanges;

/// <summary>
/// An immutable, canonical set of <see cref="YearMonth"/> values — the value-set counterpart of a
/// PostgreSQL <c>date[]</c> column.
/// </summary>
/// <remarks>
/// <para>
/// Canonical form — deduplicated, sorted by chronological order — is enforced at construction, so
/// SQL <c>=</c> on the stored array is equivalent to CLR set equality.
/// The empty set is distinct from a NULL column and maps to the empty array <c>{}</c>.
/// </para>
/// <para>
/// PostgreSQL has no month-granularity element type; the EF Core companion stores this type
/// as a month-aligned <c>date[]</c> (first-of-month dates) and reading a non-aligned date
/// throws. Elements must be in the ISO calendar: unlike a <see cref="LocalDate"/> — where a
/// non-ISO date names the same physical day and normalizes losslessly — a non-ISO year-month
/// spans parts of two ISO months, so construction throws <see cref="ArgumentException"/>
/// instead of reinterpreting the value.
/// </para>
/// <para>
/// System.Text.Json serialization produces ISO 8601 element strings with no setup beyond the
/// converter factory: System.Text.Json has no built-in converter for NodaTime types, so the
/// family supplies its own through
/// <see cref="IValueSetFactory{TSet,T}.ElementJsonConverter"/>. Registering an element converter
/// yourself takes precedence — <c>AddNodaTimeRangeConverters()</c> does that, and additionally
/// covers bare elements outside a set.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(YearMonthSet), nameof(From))]
[JsonConverter(typeof(ValueSetJsonConverter<YearMonthSet, YearMonth>))]
[TypeConverter(typeof(ValueSetTypeConverter<YearMonthSet, YearMonth>))]
public sealed class YearMonthSet : IValueSet<YearMonth>, IValueSetFactory<YearMonthSet, YearMonth>, IEquatable<YearMonthSet>
{
    private readonly ImmutableArray<YearMonth> _elements;

    private YearMonthSet(ImmutableArray<YearMonth> elements) => _elements = elements;

    private static YearMonth RequireIso(YearMonth value)
        => value.Calendar == CalendarSystem.Iso
               ? value
               : throw new ArgumentException(
                     $"YearMonthSet elements must be in the ISO calendar; got {NodaPatterns.YearMonth.Format(value)} ({value.Calendar.Id}). "
                   + "A non-ISO year-month spans parts of two ISO months and has no lossless ISO equivalent.");

    // Element-level operations (Contains, Add, Remove) validate their probe through the same
    // helper as From, so a non-ISO year-month is rejected at every entry point rather than
    // silently missing (Equals) or throwing from the comparer mid-operation.
    YearMonth IValueSet<YearMonth>.NormalizeElement(YearMonth value) => RequireIso(value);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static YearMonthSet Empty { get; } = new([]);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static YearMonthSet From(IEnumerable<YearMonth> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return FromTrusted(ValueSetCore.Canonicalize(values.Select(RequireIso), Comparer<YearMonth>.Default));
    }

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static YearMonthSet From(params ReadOnlySpan<YearMonth> values)
    {
        var normalized = new List<YearMonth>(values.Length);
        foreach (var value in values) normalized.Add(RequireIso(value));
        return FromTrusted(ValueSetCore.Canonicalize(normalized, Comparer<YearMonth>.Default));
    }

    /// <summary>Collection-expression builder for <see cref="YearMonthSet{TElement}"/>.</summary>
    public static YearMonthSet<TElement> From<TElement>(ReadOnlySpan<TElement> values)
        where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
        => YearMonthSet<TElement>.From(values);

    internal static YearMonthSet FromTrusted(ImmutableArray<YearMonth> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static YearMonthSet IValueSetFactory<YearMonthSet, YearMonth>.FromTrusted(ImmutableArray<YearMonth> elements)
        => FromTrusted(elements);

    /// <summary>The canonical elements: deduplicated, sorted by chronological order.</summary>
    public ImmutableArray<YearMonth> Values => _elements;

    /// <summary>The number of elements — PostgreSQL <c>cardinality</c>.</summary>
    public int Count => _elements.Length;

    /// <summary>Gets the element at <paramref name="index"/>, in canonical order.</summary>
    /// <param name="index">The zero-based index.</param>
    public YearMonth this[int index] => _elements[index];

    /// <summary>Whether the set contains no elements — PostgreSQL <c>cardinality(…) = 0</c>.</summary>
    public bool IsEmpty => _elements.IsEmpty;

    /// <summary>Enumerates the canonical elements (supports <see langword="foreach"/>).</summary>
    public ImmutableArray<YearMonth>.Enumerator GetEnumerator() => _elements.GetEnumerator();

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.ParseValue"/>
    public static YearMonth ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => NodaPatterns.ParseYearMonth(LiteralWhiteSpace.TrimAsInputFunction(s).ToString());

    /// <summary>
    /// Formats a <see cref="YearMonth"/> value using ISO 8601 (<c>uuuu-MM</c>) by default.
    /// </summary>
    public static string FormatValue(YearMonth value, string? format, IFormatProvider? provider)
        => string.IsNullOrEmpty(format)
               ? NodaPatterns.YearMonth.Format(value)
               : value.ToString(format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// The JSON fallback for <see cref="YearMonth"/> elements: the same ISO 8601 text form as
    /// <see cref="FormatValue"/>, so JSON, array literals and the wire form agree. Consulted only
    /// when no converter has claimed <see cref="YearMonth"/> — see
    /// <see cref="IValueSetFactory{TSet,T}.ElementJsonConverter"/>.
    /// </summary>
    static JsonConverter<YearMonth>? IValueSetFactory<YearMonthSet, YearMonth>.ElementJsonConverter
        => NodaElementJson.YearMonth;

    /// <summary>
    /// Parses a PostgreSQL array literal (e.g. <c>{2024-01,2024-06}</c>, <c>{}</c>) into a
    /// <see cref="YearMonthSet"/>, normalizing to canonical form.
    /// </summary>
    public static YearMonthSet Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<YearMonthSet, YearMonth>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static YearMonthSet Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<YearMonthSet, YearMonth>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into a <see cref="YearMonthSet"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out YearMonthSet result)
        => SetFormat.TryParse<YearMonthSet, YearMonth>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out YearMonthSet result)
        => SetFormat.TryParse<YearMonthSet, YearMonth>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(YearMonthSet? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as YearMonthSet);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(YearMonthSet)"/>.</summary>
    public static bool operator ==(YearMonthSet? left, YearMonthSet? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(YearMonthSet? left, YearMonthSet? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<YearMonthSet, YearMonth>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<YearMonthSet, YearMonth>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(SetFormat.Format<YearMonthSet, YearMonth>(this, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(SetFormat.Format<YearMonthSet, YearMonth>(this, SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}

/// <summary>
/// An immutable, canonical set of validated year-month-backed elements — the value-set
/// counterpart of a PostgreSQL <c>date[]</c> column.
/// </summary>
/// <remarks>
/// <para>
/// <typeparamref name="TElement"/> requires only BCL interfaces, which validated-value
/// generators provide out of the box. The contract that cannot be expressed in constraints:
/// <em>the element's ISO 8601 (<c>uuuu-MM</c>) text form must be exactly the backing
/// <see cref="YearMonth"/>'s</em>. The family asks its elements for that format rather than
/// their default, because NodaTime's <see cref="IFormattable"/> with a null format produces the
/// culture's form, not ISO — a <see cref="LocalDate"/> renders as
/// <c>Saturday, 15 June 2024</c>. An element that ignores the format specifier is rejected at
/// the persistence boundary rather than stored truncated.
/// </para>
/// <para>
/// <see cref="YearMonth"/> has no PostgreSQL representation of its own: the EF Core satellite
/// stores each element as the first day of its month in a <c>date[]</c>, exactly as it does for
/// <see cref="YearMonthSet"/>, and reads validate the alignment.
/// </para>
/// <para>
/// Canonical order is the element's own <see cref="IComparable{T}"/>, which for generated
/// wrappers delegates to the backing <see cref="YearMonth"/>.
/// </para>
/// <para>
/// The element must be backed by a value in the ISO calendar. The closed <see cref="YearMonthSet"/>
/// converts a non-ISO value; this arity cannot build its element from an ISO value except by parsing
/// it, so an element whose ISO text reads back as a different element — what a non-ISO value does,
/// since the pattern spells its own calendar's fields — is refused with
/// <see cref="ArgumentException"/> in <c>From</c>, in a collection expression, on read, and as the
/// probe of <c>Contains</c>, <c>Add</c> and <c>Remove</c>.
/// </para>
/// </remarks>
/// <typeparam name="TElement">The validated element type backed by a <see cref="YearMonth"/>.</typeparam>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(YearMonthSet), nameof(YearMonthSet.From))]
[JsonConverter(typeof(RangeJsonConverterFactory))]
[TypeConverter(typeof(LiteralTypeConverter))]
public sealed class YearMonthSet<TElement> :
    IValueSet<TElement>, IValueSetFactory<YearMonthSet<TElement>, TElement>, IEquatable<YearMonthSet<TElement>>
    where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
{
    // Hands the closed converters to the factory without reflection; see GenericConverters.
    internal static readonly bool ConvertersRegistered = GenericConverters.Register(
        typeof(YearMonthSet<TElement>),
        static () => new ValueSetJsonConverter<YearMonthSet<TElement>, TElement>(),
        static () => new ValueSetTypeConverter<YearMonthSet<TElement>, TElement>());

    private readonly ImmutableArray<TElement> _elements;

    private YearMonthSet(ImmutableArray<TElement> elements) => _elements = elements;

    /// <summary>
    /// The format the family asks its elements for — ISO 8601 (<c>uuuu-MM</c>) — so the array
    /// literal, JSON and the EF Core bridge all agree on one text form. See the class remarks
    /// for why the element's own default will not do.
    /// </summary>
    private static readonly string RoundTripFormat = YearMonthPattern.Iso.PatternText;

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static YearMonthSet<TElement> Empty { get; } = new([]);

    // An element backed by a calendar other than ISO is refused rather than stored as the ISO value
    // its fields spell; the closed set converts one, which a wrapper cannot. See IsoWrapperElement.
    private static TElement RequireIso(TElement value) => IsoWrapperElement.Require<YearMonthSet<TElement>, TElement>(value);

    // Contains, Add and Remove refuse the probe From would refuse: against the empty set nothing is
    // compared, so a non-ISO probe answered false and Add stored it.
    TElement IValueSet<TElement>.NormalizeElement(TElement value) => RequireIso(value);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    /// <exception cref="ArgumentException">An element is backed by a value in a calendar other than ISO.</exception>
    public static YearMonthSet<TElement> From(IEnumerable<TElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return FromTrusted(ValueSetCore.Canonicalize(values.Select(RequireIso), Comparer<TElement>.Default));
    }

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    /// <exception cref="ArgumentException">An element is backed by a value in a calendar other than ISO.</exception>
    public static YearMonthSet<TElement> From(params ReadOnlySpan<TElement> values)
    {
        foreach (var value in values) RequireIso(value);
        return FromTrusted(ValueSetCore.Canonicalize(values, Comparer<TElement>.Default));
    }

    internal static YearMonthSet<TElement> FromTrusted(ImmutableArray<TElement> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static YearMonthSet<TElement> IValueSetFactory<YearMonthSet<TElement>, TElement>.FromTrusted(ImmutableArray<TElement> elements)
        => FromTrusted(elements);

    /// <summary>The canonical elements: deduplicated, sorted by the element's <see cref="IComparable{T}"/>.</summary>
    public ImmutableArray<TElement> Values => _elements;

    /// <summary>The number of elements — PostgreSQL <c>cardinality</c>.</summary>
    public int Count => _elements.Length;

    /// <summary>Gets the element at <paramref name="index"/>, in canonical order.</summary>
    /// <param name="index">The zero-based index.</param>
    public TElement this[int index] => _elements[index];

    /// <summary>Whether the set contains no elements — PostgreSQL <c>cardinality(…) = 0</c>.</summary>
    public bool IsEmpty => _elements.IsEmpty;

    /// <summary>Enumerates the canonical elements (supports <see langword="foreach"/>).</summary>
    public ImmutableArray<TElement>.Enumerator GetEnumerator() => _elements.GetEnumerator();

    /// <summary>
    /// Parses an element strictly as a year and month first — the grammar of <see cref="YearMonthSet"/> — then hands
    /// the element its own round-trip form through <see cref="IParsable{TSelf}"/>, which re-runs the
    /// element's validation. A lenient element parser cannot misread non-ISO text that way, and
    /// corrupt data throws rather than materializing.
    /// </summary>
    public static TElement ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TElement.Parse(NodaPatterns.YearMonth.Format(NodaPatterns.ParseYearMonth(LiteralWhiteSpace.TrimAsInputFunction(s).ToString())), CultureInfo.InvariantCulture);

    /// <summary>Formats an element using ISO 8601 (<c>uuuu-MM</c>) by default — see the class
    /// remarks.</summary>
    public static string FormatValue(TElement value, string? format, IFormatProvider? provider)
        => value.ToString(string.IsNullOrEmpty(format) ? RoundTripFormat : format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// The JSON fallback for elements that carry no converter of their own: a JSON string
    /// holding the same text form as <see cref="FormatValue"/>, so the wrapper serializes
    /// exactly like the primitive it wraps and <see cref="ParseValue"/> re-runs its validation
    /// on the way in. Consulted only when nothing else has claimed
    /// <typeparamref name="TElement"/> — see
    /// <see cref="IValueSetFactory{TSet,T}.ElementJsonConverter"/>.
    /// </summary>
    static JsonConverter<TElement>? IValueSetFactory<YearMonthSet<TElement>, TElement>.ElementJsonConverter
        => ValueSetTextElementJsonConverter<YearMonthSet<TElement>, TElement>.Instance;

    /// <summary>
    /// Parses a PostgreSQL array literal into a <see cref="YearMonthSet{TElement}"/>, re-validating
    /// every element and normalizing to canonical form.
    /// </summary>
    public static YearMonthSet<TElement> Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<YearMonthSet<TElement>, TElement>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static YearMonthSet<TElement> Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<YearMonthSet<TElement>, TElement>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into a <see cref="YearMonthSet{TElement}"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out YearMonthSet<TElement> result)
        => SetFormat.TryParse<YearMonthSet<TElement>, TElement>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out YearMonthSet<TElement> result)
        => SetFormat.TryParse<YearMonthSet<TElement>, TElement>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(YearMonthSet<TElement>? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as YearMonthSet<TElement>);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(YearMonthSet{TElement})"/>.</summary>
    public static bool operator ==(YearMonthSet<TElement>? left, YearMonthSet<TElement>? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(YearMonthSet<TElement>? left, YearMonthSet<TElement>? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<YearMonthSet<TElement>, TElement>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<YearMonthSet<TElement>, TElement>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(SetFormat.Format<YearMonthSet<TElement>, TElement>(this, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(SetFormat.Format<YearMonthSet<TElement>, TElement>(this, SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}
