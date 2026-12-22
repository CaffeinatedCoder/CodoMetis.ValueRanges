using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges;

/// <summary>
/// An immutable, canonical set of 32-bit signed integers — the value-set counterpart of a
/// PostgreSQL <c>integer[]</c> column.
/// </summary>
/// <remarks>
/// Canonical form — deduplicated, numerically sorted — is enforced at construction, so
/// SQL <c>=</c> on the stored array is equivalent to CLR set equality.
/// The empty set is distinct from a NULL column and maps to the empty array <c>{}</c>.
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(Int32Set), nameof(From))]
[JsonConverter(typeof(ValueSetJsonConverter<Int32Set, int>))]
[TypeConverter(typeof(ValueSetTypeConverter<Int32Set, int>))]
public sealed class Int32Set : IValueSet<int>, IValueSetFactory<Int32Set, int>, IEquatable<Int32Set>
{
    private readonly ImmutableArray<int> _elements;

    private Int32Set(ImmutableArray<int> elements) => _elements = elements;

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static Int32Set Empty { get; } = new([]);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static Int32Set From(IEnumerable<int> values)
        => FromTrusted(ValueSetCore.Canonicalize(values, Comparer<int>.Default));

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static Int32Set From(params ReadOnlySpan<int> values)
        => FromTrusted(ValueSetCore.Canonicalize(values, Comparer<int>.Default));

    /// <summary>Collection-expression builder for <see cref="Int32Set{TElement}"/>.</summary>
    public static Int32Set<TElement> From<TElement>(ReadOnlySpan<TElement> values)
        where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
        => Int32Set<TElement>.From(values);

    internal static Int32Set FromTrusted(ImmutableArray<int> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static Int32Set IValueSetFactory<Int32Set, int>.FromTrusted(ImmutableArray<int> elements)
        => FromTrusted(elements);

    /// <summary>The canonical elements: deduplicated, numerically sorted.</summary>
    public ImmutableArray<int> Values => _elements;

    /// <summary>The number of elements — PostgreSQL <c>cardinality</c>.</summary>
    public int Count => _elements.Length;

    /// <summary>Gets the element at <paramref name="index"/>, in canonical order.</summary>
    /// <param name="index">The zero-based index.</param>
    public int this[int index] => _elements[index];

    /// <summary>Whether the set contains no elements — PostgreSQL <c>cardinality(…) = 0</c>.</summary>
    public bool IsEmpty => _elements.IsEmpty;

    /// <summary>Enumerates the canonical elements (supports <see langword="foreach"/>).</summary>
    public ImmutableArray<int>.Enumerator GetEnumerator() => _elements.GetEnumerator();

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.ParseValue"/>
    /// <remarks>PostgreSQL 16\'s integer grammar — decimal, or <c>0x</c>, <c>0o</c> or <c>0b</c> digits, with single
    /// underscores between digits (<see cref="IntegerLiteral"/>); the provider is ignored.</remarks>
    public static int ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => IntegerLiteral.Parse<int>(s);

    /// <summary>The text <c>FormatValue</c> gives, through the element's own span form.</summary>
    static bool IValueSetFactory<Int32Set, int>.TryFormatValue(int value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => value.TryFormat(destination, out charsWritten, format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses a PostgreSQL array literal (e.g. <c>{1,2}</c>, <c>{}</c>) into an
    /// <see cref="Int32Set"/>, normalizing to canonical form.
    /// </summary>
    public static Int32Set Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<Int32Set, int>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static Int32Set Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<Int32Set, int>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into an <see cref="Int32Set"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out Int32Set result)
        => SetFormat.TryParse<Int32Set, int>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Int32Set result)
        => SetFormat.TryParse<Int32Set, int>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(Int32Set? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Int32Set);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(Int32Set)"/>.</summary>
    public static bool operator ==(Int32Set? left, Int32Set? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(Int32Set? left, Int32Set? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<Int32Set, int>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<Int32Set, int>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SetFormat.TryFormat<Int32Set, int>(this, destination, out charsWritten, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SetFormat.TryFormat<Int32Set, int>(this, utf8Destination, out bytesWritten, format, provider);
}

/// <summary>
/// An immutable, canonical set of validated int-backed elements (e.g. typed IDs) — the
/// value-set counterpart of a PostgreSQL <c>integer[]</c> column.
/// </summary>
/// <remarks>
/// <typeparamref name="TElement"/> requires only BCL interfaces. The contract that cannot be
/// expressed in constraints: <em>the element's invariant text form must be exactly the backing
/// <see cref="int"/>'s text form</em> — a decorative format fails loudly at the persistence
/// boundary. Canonical order is the element's own <see cref="IComparable{T}"/>, which for
/// generated wrappers delegates to the backing <see cref="int"/>.
/// </remarks>
/// <typeparam name="TElement">The validated element type backed by an <see cref="int"/>.</typeparam>
[DebuggerDisplay("{ToString(),nq}")]
[CollectionBuilder(typeof(Int32Set), nameof(Int32Set.From))]
[JsonConverter(typeof(RangeJsonConverterFactory))]
[TypeConverter(typeof(LiteralTypeConverter))]
public sealed class Int32Set<TElement> :
    IValueSet<TElement>, IValueSetFactory<Int32Set<TElement>, TElement>, IEquatable<Int32Set<TElement>>
    where TElement : struct, IEquatable<TElement>, IComparable<TElement>, IFormattable, IParsable<TElement>
{
    // Hands the closed converters to the factory without reflection; see GenericConverters.
    internal static readonly bool ConvertersRegistered = GenericConverters.Register(
        typeof(Int32Set<TElement>),
        static () => new ValueSetJsonConverter<Int32Set<TElement>, TElement>(),
        static () => new ValueSetTypeConverter<Int32Set<TElement>, TElement>());

    /// <summary>
    /// The format the family asks its elements for: their default, which is the backing primitive's
    /// own text form — the contract <see cref="WrapperElement"/> checks.
    /// </summary>
    private const string? RoundTripFormat = null;

    private readonly ImmutableArray<TElement> _elements;

    private Int32Set(ImmutableArray<TElement> elements) => _elements = elements;

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.Empty"/>
    public static Int32Set<TElement> Empty { get; } = new([]);

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static Int32Set<TElement> From(IEnumerable<TElement> values)
        => FromTrusted(ValueSetCore.Canonicalize(values, Comparer<TElement>.Default));

    /// <inheritdoc cref="IValueSetFactory{TSet,T}.From(IEnumerable{T})"/>
    public static Int32Set<TElement> From(params ReadOnlySpan<TElement> values)
        => FromTrusted(ValueSetCore.Canonicalize(values, Comparer<TElement>.Default));

    internal static Int32Set<TElement> FromTrusted(ImmutableArray<TElement> elements)
        => elements.IsEmpty ? Empty : new(elements);

    static Int32Set<TElement> IValueSetFactory<Int32Set<TElement>, TElement>.FromTrusted(ImmutableArray<TElement> elements)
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
    /// Parses an element with the family's grammar — an integer as PostgreSQL 16 reads it (decimal,
    /// or <c>0x</c>/<c>0o</c>/<c>0b</c>, with <c>_</c> between digits), exactly as
    /// <see cref="Int32Set.ParseValue"/> reads it — and hands the element the parsed
    /// <see cref="int"/>'s invariant text via <see cref="IParsable{TSelf}"/>, which re-runs
    /// its validation: corrupt data throws rather than materializing.
    /// </summary>
    /// <remarks>
    /// The element's own <c>Parse</c> never sees the raw text. A generated wrapper's
    /// <c>Parse</c> is typically the BCL default or wider, and would otherwise decide the grammar
    /// — before 9.0.0 a group separator made <c>"1,5"</c> fifteen here while the primitive family
    /// refused it.
    /// </remarks>
    /// <summary>The family's element parser, unchecked: the grammar, then the element's own <c>Parse</c>. See <see cref="WrapperElement"/>.</summary>
    private static TElement ParseElement(string s)
        => TElement.Parse(
            Int32Set.ParseValue(s, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);

    /// <summary>
    /// What <see cref="FormatValue"/> reads an element's text back with: <see cref="ParseElement"/>, or for an element
    /// that implements <c>IStoredValueRebuild</c> over <see cref="int"/> the grammar and its <c>FromStored</c> (#1115).
    /// </summary>
    private static readonly Func<string, TElement> WrittenElement = WrapperElement.WriteLeg<TElement, int>(ParseElement, static s => Int32Set.ParseValue(s, CultureInfo.InvariantCulture));

    /// <summary>
    /// Checked: the element the text parsed to must format back to text that reads as the same
    /// element, or the read fails (<see cref="WrapperElement"/>, <c>FormatException</c>).
    /// </summary>
    public static TElement ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider)
        => WrapperElement.Parsed(ParseElement(s.ToString()), RoundTripFormat, ParseElement);

    /// <summary>Formats an element via <see cref="IFormattable"/> — its backing text form.</summary>
    public static string FormatValue(TElement value, string? format, IFormatProvider? provider)
        => string.IsNullOrEmpty(format)
               ? WrapperElement.Formatted(value, RoundTripFormat, WrittenElement, provider)
               : value.ToString(format, provider ?? CultureInfo.InvariantCulture);

    /// <summary>
    /// The JSON fallback for elements that carry no converter of their own: a JSON number holding
    /// the same text form as <see cref="FormatValue"/>, so the wrapper serializes exactly like the
    /// primitive it wraps and <see cref="ParseValue"/> re-runs its validation on the way in.
    /// Consulted only when nothing else has claimed <typeparamref name="TElement"/> — see
    /// <see cref="IValueSetFactory{TSet,T}.ElementJsonConverter"/>.
    /// </summary>
    static JsonConverter<TElement>? IValueSetFactory<Int32Set<TElement>, TElement>.ElementJsonConverter
        => ValueSetIntegerElementJsonConverter<Int32Set<TElement>, TElement>.Instance;

    /// <summary>
    /// Parses a PostgreSQL array literal into an <see cref="Int32Set{TElement}"/>, re-validating
    /// every element and normalizing to canonical form.
    /// </summary>
    public static Int32Set<TElement> Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<Int32Set<TElement>, TElement>(s.AsSpan(), provider);

    /// <summary>Parses a PostgreSQL array literal from a character span.</summary>
    public static Int32Set<TElement> Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<Int32Set<TElement>, TElement>(s, provider);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal into an <see cref="Int32Set{TElement}"/>.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(string? s, IFormatProvider? provider, out Int32Set<TElement> result)
        => SetFormat.TryParse<Int32Set<TElement>, TElement>(s.AsSpan(), provider, out result);

    /// <summary>
    /// Tries to parse a PostgreSQL array literal from a character span.
    /// Returns <see langword="false"/> and <see cref="Empty"/> on failure.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Int32Set<TElement> result)
        => SetFormat.TryParse<Int32Set<TElement>, TElement>(s, provider, out result);

    /// <summary>Structural equality — set equality over canonical form.</summary>
    public bool Equals(Int32Set<TElement>? other)
        => other is not null && ValueSetCore.SetEquals(_elements, other._elements);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Int32Set<TElement>);

    /// <inheritdoc />
    public override int GetHashCode() => ValueSetCore.SetHashCode(_elements);

    /// <summary>Structural equality — delegates to <see cref="Equals(Int32Set{TElement})"/>.</summary>
    public static bool operator ==(Int32Set<TElement>? left, Int32Set<TElement>? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    public static bool operator !=(Int32Set<TElement>? left, Int32Set<TElement>? right) => !(left == right);

    /// <inheritdoc />
    public override string ToString() => SetFormat.Format<Int32Set<TElement>, TElement>(this, null, CultureInfo.InvariantCulture);

    // Implemented here rather than left to the interface's default: ILCompiler 11 RC2 compiles the
    // default's shared-generic stub to a trap under Native AOT (#291).
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<Int32Set<TElement>, TElement>(this, format, provider);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWrite(SetFormat.Format<Int32Set<TElement>, TElement>(this, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <inheritdoc />
    /// <remarks>
    /// Writes the text <see cref="ToString()"/> gives, and with a format what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
    /// gives: without <paramref name="format"/> the invariant array literal whatever <paramref name="provider"/>.
    /// </remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        => SpanLiteral.TryWriteUtf8(SetFormat.Format<Int32Set<TElement>, TElement>(this, SpanLiteral.Format(format), provider), utf8Destination, out bytesWritten);
}
