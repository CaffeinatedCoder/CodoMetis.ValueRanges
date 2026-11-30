using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Internals;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// Provides abstract static factory methods for constructing value set instances, and default
/// implementations of <see cref="IParsable{TSelf}"/> and <see cref="IFormattable"/> using the
/// PostgreSQL array literal format (e.g. <c>{a,b}</c>, <c>{}</c>).
/// Implement this interface on a concrete set type to gain access to the set algebra extension
/// methods (<c>Overlaps</c>, <c>IsSubsetOf</c>, <c>Union</c>, …) as well as automatic
/// <see cref="System.Text.Json"/> support via <c>ValueSetJsonConverter&lt;TSet, T&gt;</c>.
/// </summary>
/// <typeparam name="TSet">The concrete set type being constructed.</typeparam>
/// <typeparam name="T">The element type of the set.</typeparam>
[JsonConverter(typeof(InterfaceDeclaredJsonConverter))]
public interface IValueSetFactory<TSet, T> : ISpanParsable<TSet>, ISpanFormattable, IUtf8SpanFormattable
    where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
    where T : IEquatable<T>
{
    /// <summary>
    /// Returns the empty set — a set that contains no elements. Distinct from a NULL column:
    /// the empty set maps to the PostgreSQL empty array <c>{}</c>.
    /// </summary>
    abstract static TSet Empty { get; }

    /// <summary>
    /// Creates a set from the given values, deduplicating and sorting into canonical form.
    /// Rejects <see langword="null"/> elements.
    /// </summary>
    abstract static TSet From(IEnumerable<T> values);

    /// <inheritdoc cref="From(IEnumerable{T})"/>
    abstract static TSet From(params ReadOnlySpan<T> values);

    /// <summary>
    /// Wraps elements that are already in canonical form without re-normalizing.
    /// Callers must guarantee the canonical invariant (sorted by
    /// <see cref="CanonicalComparer"/>, deduplicated, no <see langword="null"/>s).
    /// </summary>
    internal abstract static TSet FromTrusted(ImmutableArray<T> elements);

    /// <summary>
    /// The comparer that defines the canonical element order. String-backed set types use
    /// code point order over the invariant text form — never a culture-sensitive comparison —
    /// so that every writer produces the identical array for the same set, keeping SQL <c>=</c>
    /// on the stored array equivalent to CLR set equality.
    /// </summary>
    virtual static IComparer<T> CanonicalComparer => Comparer<T>.Default;

    /// <summary>
    /// Parses a single element from its string representation.
    /// Called by the default <see cref="IParsable{TSelf}.Parse"/> implementation.
    /// </summary>
    abstract static T ParseValue(ReadOnlySpan<char> s, IFormatProvider? provider);

    /// <summary>
    /// Formats a single element for inclusion in an array literal string.
    /// The default implementation delegates to <see cref="IFormattable"/> when available,
    /// and falls back to <see cref="object.ToString"/>. Override for types that require a
    /// specific canonical format (e.g. ISO 8601 for date types).
    /// </summary>
    /// <remarks>
    /// A <see langword="null"/> provider means the invariant culture, never the current one — it is
    /// what string interpolation and <c>string.Format</c> pass, and the result is a array literal.
    /// Before 9.0.0 it fell through to the element's own <c>ToString</c>, so under <c>de-DE</c> a
    /// decimal range interpolated as <c>[1,5,2)</c>, which parses back as <c>[1,52)</c>.
    /// </remarks>
    virtual static string FormatValue(T value, string? format, IFormatProvider? provider)
        => value is IFormattable f ? f.ToString(format, provider ?? CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture)!;

    /// <summary>
    /// Writes a single element into <paramref name="destination"/>: the text <see cref="FormatValue"/> gives,
    /// by the same rules. Generic code that writes an array literal into a span calls this rather than allocating
    /// the element's string.
    /// </summary>
    /// <remarks>
    /// The default formats through <see cref="FormatValue"/> and copies, so a type that overrides only
    /// <see cref="FormatValue"/> stays consistent. A type that overrides this must write exactly what
    /// <see cref="FormatValue"/> returns; <c>SpanFormatContractTests</c> holds the two equal.
    /// </remarks>
    /// <param name="value">The element to write.</param>
    /// <param name="destination">The span to write into.</param>
    /// <param name="charsWritten">The number of characters written, or 0 when <paramref name="destination"/> is too small.</param>
    /// <param name="format">The format <see cref="FormatValue"/> takes; empty is none, as <see langword="null"/> is.</param>
    /// <param name="provider">The provider <see cref="FormatValue"/> takes.</param>
    /// <returns><see langword="true"/> when the whole text fits; otherwise <see langword="false"/>.</returns>
    virtual static bool TryFormatValue(T value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        => SpanLiteral.TryWrite(TSet.FormatValue(value, SpanLiteral.Format(format), provider), destination, out charsWritten);

    /// <summary>
    /// A last-resort element converter for JSON, used only when
    /// <see cref="System.Text.Json"/> has no scalar converter for <typeparamref name="T"/> at
    /// all and would otherwise serialize it as a property dump.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Value sets serialize as plain JSON arrays and delegate their elements to
    /// <see cref="System.Text.Json"/>, which is the right default: it keeps element converters
    /// registered on the options, on the property and on the element type authoritative. It is
    /// also a trap for element types the serializer does not know — a type with no converter
    /// anywhere is written out as an object of its properties and read back as
    /// <see langword="default"/>, silently, on both legs.
    /// </para>
    /// <para>
    /// A set family whose element type is not natively serializable must override this to close
    /// that hole. It is consulted last, so registering a converter — by any of the three normal
    /// routes — still overrides it. The default is <see langword="null"/>: no fallback, delegate
    /// to <see cref="System.Text.Json"/> as before.
    /// </para>
    /// </remarks>
    virtual static JsonConverter<T>? ElementJsonConverter => null;

    // -----------------------------------------------------------------------
    // ISpanParsable<TSet> / IParsable<TSet> — default implementations
    //
    // The array literal grammar is parsed over a span throughout, so the string overloads are
    // the ones that widen: every entry point converges on SetFormat's span parser.
    // -----------------------------------------------------------------------

    /// <inheritdoc cref="IParsable{TSelf}.Parse"/>
    static TSet IParsable<TSet>.Parse(string s, IFormatProvider? provider)
        => SetFormat.Parse<TSet, T>(s.AsSpan(), provider);

    /// <inheritdoc cref="IParsable{TSelf}.TryParse"/>
    static bool IParsable<TSet>.TryParse(string? s, IFormatProvider? provider, out TSet result)
        => SetFormat.TryParse<TSet, T>(s.AsSpan(), provider, out result);

    /// <inheritdoc cref="ISpanParsable{TSelf}.Parse"/>
    static TSet ISpanParsable<TSet>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
        => SetFormat.Parse<TSet, T>(s, provider);

    /// <inheritdoc cref="ISpanParsable{TSelf}.TryParse"/>
    static bool ISpanParsable<TSet>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out TSet result)
        => SetFormat.TryParse<TSet, T>(s, provider, out result);

    // -----------------------------------------------------------------------
    // IFormattable — default implementation
    // -----------------------------------------------------------------------

    /// <summary>
    /// Returns the PostgreSQL array literal representation of this set, e.g. <c>{a,b}</c> or
    /// <c>{}</c>. The optional <paramref name="format"/> string is forwarded to
    /// <see cref="FormatValue"/> for each element.
    /// </summary>
    /// <param name="format">
    /// A format string forwarded to the element formatter, or <see langword="null"/> or empty
    /// for the literal — the type-specific default (ISO 8601 for date/time types).
    /// </param>
    /// <param name="provider">
    /// An <see cref="IFormatProvider"/> forwarded to the element formatter alongside an explicit
    /// <paramref name="format"/>. Without one it is ignored: the literal is a wire format and is
    /// always invariant.
    /// </param>
    // NoInlining: ILCompiler 11 inlines this default into the instantiating thunk of the shared-generic
    // interface, where the receiver is typed as the thunk's module type, so the cast of `this` fails and
    // the thunk is compiled to a trap (SIGTRAP, exit 133) in a net11.0 Native AOT consumer — measured on
    // 11.0.100-rc.2.26504.105, and again on 11.0.100: the fix is in dotnet/runtime's main, and its backport
    // (dotnet/runtime#136148) is not in 11.0.0 (#291, #299, #315, #532, dotnet/runtime#136073). Every set family also overrides
    // IFormattable.ToString itself, which is what keeps the trap out of a compiled consumer today; the
    // attribute keeps a family that forgets the override from trapping. The range default (IRangeFactory) did not trap in
    // the same publish, which prints range text through it, so it is left alone.
    [MethodImpl(MethodImplOptions.NoInlining)]
    string IFormattable.ToString(string? format, IFormatProvider? provider)
        => SetFormat.Format<TSet, T>((IValueSet<T>)this, format, provider);
}
