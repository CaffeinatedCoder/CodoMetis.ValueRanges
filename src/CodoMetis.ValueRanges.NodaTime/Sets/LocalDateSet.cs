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
/// An immutable, canonical set of <see cref="LocalDate"/> values — the value-set counterpart of a
/// PostgreSQL <c>date[]</c> column.
/// </summary>
/// <remarks>
/// <para>
/// Canonical form — deduplicated, sorted by chronological order — is enforced at construction, so
/// SQL <c>=</c> on the stored array is equivalent to CLR set equality.
/// The empty set is distinct from a NULL column and maps to the empty array <c>{}</c>.
/// </para>
/// <para>
/// Elements are normalized to the ISO calendar at construction — <see cref="LocalDate.CompareTo"/>
/// is only defined between dates of the same calendar system, and PostgreSQL <c>date</c> is
/// proleptic Gregorian. Every calendar NodaTime ships spans a subset of the ISO calendar's range,
/// so the conversion cannot fail.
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
[CollectionBuilder(typeof(LocalDateSet), nameof(From))]
[JsonConverter(typeof(ValueSetJsonConverter<LocalDateSet, LocalDate>))]
[TypeConverter(typeof(ValueSetTypeConverter<LocalDateSet, LocalDate>))]
public sealed class LocalDateSet : IValueSet<LocalDate>, IValueSetFactory<LocalDateSet, LocalDate>, IEquatable<LocalDateSet>
{
    private readonly ImmutableArray<LocalDate> _elements;

    private LocalDateSet(ImmutableArray<LocalDate> elements) => _elements = elements;

    private static LocalDate ToIso(LocalDate value)
        => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso);

    // Element-level operations (Contains, Add, Remove) normalize their probe through the same
    // helper as From: LocalDate.CompareTo throws across calendar systems and Equals returns
    // false, so an un-normalized probe would neither match nor sort against stored elements.
    LocalDate IValueSet<LocalDate>.NormalizeElement(LocalDate value) => ToIso(value);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static LocalDateSet Empty { get; } = new([]);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static LocalDateSet From(IEnumerable<LocalDate> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return FromTrusted(ValueSetCore.Canonicalize(values.Select(ToIso), Comparer<LocalDate>.Default));
    }

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static LocalDateSet From(params ReadOnlySpan<LocalDate> values)
    {
        var normalized = new List<LocalDate>(values.Length);
        foreach (var value in values) normalized.Add(ToIso(value));
        return FromTrusted(ValueSetCore.Canonicalize(normalized, Comparer<LocalDate>.Default));
    }

    /// <summary>Collection-expression builder for <see cref="LocalDateSet{TElement}"/>.</summary>
    public static LocalDateSet<TElement> From<TElement>(ReadOnlySpan<TElement> values)
        where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
        => LocalDateSet<TElement>.From(values);

    internal static LocalDateSet FromTrusted(ImmutableArray<LocalDate> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static LocalDateSet IValueSetFactory<LocalDateSet, LocalDate>.FromTrusted(ImmutableArray<LocalDate> elements)
        => FromTrusted(elements);

    /// <summary>The canonical elements: deduplicated, sorted by chronological order.</summary>
    public ImmutableArray<LocalDate> Values => _elements;

    /// <summary>The number of elements — PostgreSQL <c>cardinality</c>.</summary>
    public int Count => _elements.Length;

    /// <summary>Gets the element at <paramref name="index"/>, in canonical order.</summary>
    /// <param name="index">The zero-based index.</param>
    public LocalDate this[int index] => _elements[index];

    /// <summary>Whether the set contains no elements — PostgreSQL <c>cardinality(…) = 0</c>.</summary>
    public bool IsEmpty => _elements.IsEmpty;

    /// <summary>Enumerates the canonical elements (supports <see langword="foreach"/>).</summary>
    public ImmutableArray<LocalDate>.Enumerator GetEnumerator() => _elements.GetEnumerator();

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.ParseValue"/>
    public static LocalDate ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => NodaPatterns.ParseDate(LiteralWhiteSpace.TrimAsInputFunction(s).ToString());

    /// <summary>
    /// Formats a <see cref="LocalDate"/> value using ISO 8601 (<c>uuuu-MM-dd</c>) by default.
    /// </summary>
    public static string FormatValue(LocalDate value, string? format, IFormatProvider? provider)
        => string.IsNullOrEmpty(format)
               ? NodaPatterns.Date.Format(value)
               : value.ToString(format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// The JSON fallback for <see cref="LocalDate"/> elements: the same ISO 8601 text form as
    /// <see cref="FormatValue"/>, so JSON, array literals and the wire form agree. Consulted only
    /// when no converter has claimed <see cref="LocalDate"/> — see
    /// <see cref="IValueSetFactory{TSet,T}.ElementJsonConverter"/>.
    /// </summary>
    static JsonConverter<LocalDate>? IValueSetFactory<LocalDateSet, LocalDate>.ElementJsonConverter
        => NodaElementJson.LocalDate;

    /// <summary>
    /// Parses a PostgreSQL array literal (e.g. <c>{2024-01-01,2024-12-24}</c>, <c>{}</c>) into a
    /// <see cref="LocalDateSet"/>, normalizing to canonical form.
    /// </summary>
    public static LocalDateSet Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<LocalDateSet, LocalDate>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static LocalDateSet Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<LocalDateSet, LocalDate>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into a <see cref="LocalDateSet"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out LocalDateSet result)
        => SetFormat.TryParse<LocalDateSet, LocalDate>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out LocalDateSet result)
        => SetFormat.TryParse<LocalDateSet, LocalDate>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(LocalDateSet? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as LocalDateSet);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(LocalDateSet)"/>.</summary>
    public static bool operator ==(LocalDateSet? left, LocalDateSet? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(LocalDateSet? left, LocalDateSet? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<LocalDateSet, LocalDate>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<LocalDateSet, LocalDate>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(SetFormat.Format<LocalDateSet, LocalDate>(this, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(SetFormat.Format<LocalDateSet, LocalDate>(this, SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}

/// <summary>
/// An immutable, canonical set of validated date-backed elements — the value-set counterpart of
/// a PostgreSQL <c>date[]</c> column.
/// </summary>
/// <remarks>
/// <para>
/// <typeparamref name="TElement"/> requires only BCL interfaces, which validated-value
/// generators provide out of the box. The contract that cannot be expressed in constraints:
/// <em>the element's ISO 8601 (<c>uuuu-MM-dd</c>) text form must be exactly the backing
/// <see cref="LocalDate"/>'s</em>. The family asks its elements for that format rather than
/// their default, because NodaTime's <see cref="IFormattable"/> with a null format produces the
/// culture's form, not ISO — a <see cref="LocalDate"/> renders as
/// <c>Saturday, 15 June 2024</c>. An element that ignores the format specifier is rejected at
/// the persistence boundary rather than stored truncated.
/// </para>
/// <para>
/// Canonical order is the element's own <see cref="IComparable{T}"/>, which for generated
/// wrappers delegates to the backing <see cref="LocalDate"/>.
/// </para>
/// <para>
/// The element must be backed by a value in the ISO calendar. The closed <see cref="LocalDateSet"/>
/// converts a non-ISO value; this arity cannot build its element from an ISO value except by parsing
/// it, so an element whose ISO text reads back as a different element — what a non-ISO value does,
/// since the pattern spells its own calendar's fields — is refused with
/// <see cref="ArgumentException"/> in <c>From</c>, in a collection expression, on read, and as the
/// probe of <c>Contains</c>, <c>Add</c> and <c>Remove</c>.
/// </para>
/// </remarks>
/// <typeparam name="TElement">The validated element type backed by a <see cref="LocalDate"/>.</typeparam>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(LocalDateSet), nameof(LocalDateSet.From))]
[JsonConverter(typeof(RangeJsonConverterFactory))]
[TypeConverter(typeof(LiteralTypeConverter))]
public sealed class LocalDateSet<TElement> :
    IValueSet<TElement>, IValueSetFactory<LocalDateSet<TElement>, TElement>, IEquatable<LocalDateSet<TElement>>
    where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
{
    // Hands the closed converters to the factory without reflection; see GenericConverters.
    internal static readonly bool ConvertersRegistered = GenericConverters.Register(
        typeof(LocalDateSet<TElement>),
        static () => new ValueSetJsonConverter<LocalDateSet<TElement>, TElement>(),
        static () => new ValueSetTypeConverter<LocalDateSet<TElement>, TElement>());

    private readonly ImmutableArray<TElement> _elements;

    private LocalDateSet(ImmutableArray<TElement> elements) => _elements = elements;

    /// <summary>
    /// The format the family asks its elements for — ISO 8601 (<c>uuuu-MM-dd</c>) — so the
    /// array literal, JSON and the EF Core bridge all agree on one text form. See the class
    /// remarks for why the element's own default will not do.
    /// </summary>
    private static readonly string RoundTripFormat = LocalDatePattern.Iso.PatternText;

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static LocalDateSet<TElement> Empty { get; } = new([]);

    // An element backed by a calendar other than ISO is refused rather than stored as the ISO value
    // its fields spell; the closed set converts one, which a wrapper cannot. See IsoWrapperElement.
    private static TElement RequireIso(TElement value) => IsoWrapperElement.Require<LocalDateSet<TElement>, TElement>(value);

    // Contains, Add and Remove refuse the probe From would refuse: against the empty set nothing is
    // compared, so a non-ISO probe answered false and Add stored it.
    TElement IValueSet<TElement>.NormalizeElement(TElement value) => RequireIso(value);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    /// <exception cref="ArgumentException">An element is backed by a value in a calendar other than ISO.</exception>
    public static LocalDateSet<TElement> From(IEnumerable<TElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return FromTrusted(ValueSetCore.Canonicalize(values.Select(RequireIso), Comparer<TElement>.Default));
    }

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    /// <exception cref="ArgumentException">An element is backed by a value in a calendar other than ISO.</exception>
    public static LocalDateSet<TElement> From(params ReadOnlySpan<TElement> values)
    {
        foreach (var value in values) RequireIso(value);
        return FromTrusted(ValueSetCore.Canonicalize(values, Comparer<TElement>.Default));
    }

    internal static LocalDateSet<TElement> FromTrusted(ImmutableArray<TElement> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static LocalDateSet<TElement> IValueSetFactory<LocalDateSet<TElement>, TElement>.FromTrusted(ImmutableArray<TElement> elements)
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
    /// Parses an element strictly as a date first — the grammar of <see cref="LocalDateSet"/> — then hands
    /// the element its own round-trip form through <see cref="IParsable{TSelf}"/>, which re-runs the
    /// element's validation. A lenient element parser cannot misread non-ISO text that way, and
    /// corrupt data throws rather than materializing.
    /// </summary>
    public static TElement ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => TElement.Parse(NodaPatterns.Date.Format(NodaPatterns.ParseDate(LiteralWhiteSpace.TrimAsInputFunction(s).ToString())), CultureInfo.InvariantCulture);

    /// <summary>Formats an element using ISO 8601 (<c>uuuu-MM-dd</c>) by default — see the
    /// class remarks.</summary>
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
    static JsonConverter<TElement>? IValueSetFactory<LocalDateSet<TElement>, TElement>.ElementJsonConverter
        => ValueSetTextElementJsonConverter<LocalDateSet<TElement>, TElement>.Instance;

    /// <summary>
    /// Parses a PostgreSQL array literal into a <see cref="LocalDateSet{TElement}"/>, re-validating
    /// every element and normalizing to canonical form.
    /// </summary>
    public static LocalDateSet<TElement> Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<LocalDateSet<TElement>, TElement>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static LocalDateSet<TElement> Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<LocalDateSet<TElement>, TElement>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into a <see cref="LocalDateSet{TElement}"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out LocalDateSet<TElement> result)
        => SetFormat.TryParse<LocalDateSet<TElement>, TElement>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out LocalDateSet<TElement> result)
        => SetFormat.TryParse<LocalDateSet<TElement>, TElement>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(LocalDateSet<TElement>? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as LocalDateSet<TElement>);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(LocalDateSet{TElement})"/>.</summary>
    public static bool operator ==(LocalDateSet<TElement>? left, LocalDateSet<TElement>? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(LocalDateSet<TElement>? left, LocalDateSet<TElement>? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<LocalDateSet<TElement>, TElement>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<LocalDateSet<TElement>, TElement>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(SetFormat.Format<LocalDateSet<TElement>, TElement>(this, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(SetFormat.Format<LocalDateSet<TElement>, TElement>(this, SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}
