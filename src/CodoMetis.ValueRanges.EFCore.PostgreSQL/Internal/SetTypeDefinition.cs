using System.Globalization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// The identity implementation of <see cref="ISetTypeDefinition"/> for set types whose element
/// CLR type is itself the primitive store representation (e.g. <c>StringSet</c>/<c>string</c>,
/// <c>DateSet</c>/<see cref="DateOnly"/>). Given only the element store type name (and an
/// optional element normalization for the way to the database), it derives everything else.
/// </summary>
/// <typeparam name="TSet">The set type, e.g. <c>StringSet</c>.</typeparam>
/// <typeparam name="T">The element type, which is also the primitive store representation.</typeparam>
internal sealed class SetTypeDefinition<TSet, T> : ISetTypeDefinition
    where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
    where T : IEquatable<T>
{
    /// <param name="elementStoreType">The PostgreSQL type of one element, e.g. <c>date</c>.</param>
    /// <param name="normalizeValue">
    /// The element normalization the set type's <c>From</c> applies (AGENTS.md: the same function as
    /// <c>NormalizeElement</c>), for parameters, literals and a bare element operand.
    /// </param>
    /// <param name="literalText">The element's SQL literal form; defaults to <see cref="SetProviderText.Of"/>.</param>
    /// <param name="storeValue">
    /// The element at the store's resolution, applied after <paramref name="normalizeValue"/> — for a
    /// temporal family <see cref="StoreTemporal"/>'s truncation.
    /// </param>
    /// <param name="storeText">
    /// Whether the set's store text — a JSON document — is the array of its store primitives rather
    /// than its own literal: the temporal families, whose store value is truncated and whose extremes
    /// are <c>infinity</c>.
    /// </param>
    internal SetTypeDefinition(
        string           elementStoreType,
        Func<T, T>?      normalizeValue = null,
        Func<T, string>? literalText    = null,
        Func<T, T>?      storeValue     = null,
        bool             storeText      = false
    )
    {
        var toStore = (normalizeValue, storeValue) switch
                      {
                          (null, null)   => static value => value,
                          ({ } n, null)  => n,
                          (null, { } v)  => v,
                          ({ } n, { } v) => (Func<T, T>)(value => v(n(value)))
                      };

        ElementStoreType = elementStoreType;
        ArrayStoreType   = elementStoreType + "[]";
        SetTypeMapping   = new ValueSetTypeMapping<TSet, T, T>(
            ArrayStoreType, toStore, static value => value, literalText, storeText: storeText);

        // The same normalization has to reach a bare element operand: in `column @> ARRAY[@p]`
        // the probe bypasses the set mapping entirely, and the provider's default mapping for
        // the element CLR type does not normalize. Without this, a probe that From would have
        // normalized binds raw — a non-ISO NodaTime date silently queries for its own
        // calendar's field values read as ISO.
        //
        // The store resolution has to reach it too. A parameter would be fine on the provider's
        // element mapping — Npgsql truncates on the wire — but a constant would not: Npgsql renders
        // a NodaTime Instant or LocalTime constant with nine fraction digits, which the server
        // rounds, so `InstantSet.Contains(EF.Constant(x))` missed the element it was stored from.
        ElementTypeMapping = normalizeValue is null && storeValue is null
                                 ? null
                                 : new BridgedElementTypeMapping<T, T>(
                                     elementStoreType, toStore, static value => value, literalText);
    }

    public Type SetClrType => typeof(TSet);

    public Type ElementClrType => typeof(T);

    public string ElementStoreType { get; }

    public string ArrayStoreType { get; }

    public RelationalTypeMapping SetTypeMapping { get; }

    public RelationalTypeMapping? ElementTypeMapping { get; }

    // Text is the one element type PostgreSQL orders by the database collation: its canonical form
    // sorts by the UTF-8 bytes, which are in code point order as the set is in memory (#479).
    public bool SortsByUtf8Bytes => typeof(T) == typeof(string);

    public object EmptySet => TSet.Empty;
}

/// <summary>
/// The <see cref="ISetTypeDefinition"/> for string-backed validated-wrapper set instantiations
/// (<c>StringSet&lt;TElement&gt;</c>): elements bridge to <c>text</c> through their
/// <see cref="IFormattable"/>/<see cref="IParsable{TSelf}"/> surface, and reads re-run the
/// element's validation.
/// </summary>
internal sealed class StringBridgedSetTypeDefinition<TSet, TElement> : ISetTypeDefinition
    where TSet : class, IValueSetFactory<TSet, TElement>, IValueSet<TElement>
    where TElement : struct, IEquatable<TElement>, IFormattable, IParsable<TElement>
{
    // The text column holds the element's text form, and the element must read it back as itself:
    // the same contract the core arities check in FormatValue and ParseValue (WrapperElement) and
    // the primitive-backed bridge below checks with requireRoundTrip, held here at the EF boundary
    // too. Until 10.0.0 a decorated element went to the column and failed only on the way back, with
    // the element's own message, and one whose Parse kept the decoration grew on every round trip (#53).
    private static string ToPrimitive(TElement element)
    {
        var text = element.ToString(null, CultureInfo.InvariantCulture);
        TElement back;
        try
        {
            back = FromPrimitive(text);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException(
                $"The invariant text form '{text}' of '{typeof(TElement)}' cannot be read back by its own Parse. "
              + "Value set elements must format to exactly the backing primitive's text form, and read it back as the same element.", ex);
        }

        if (!back.Equals(element))
            throw new InvalidOperationException(
                $"The '{typeof(TElement)}' element formats as '{text}', which reads back as a different element. "
              + "Value set elements must format to exactly the backing primitive's text form, and read it back as the same element.");

        return text;
    }

    // The element's IStoredValueRebuild over string, when it has one (#488): the column holds what this
    // application stored, so a rule tightened since then must not stop the row loading. Null otherwise.
    private static readonly Func<string, TElement>? FromStored =
        (Func<string, TElement>?)StoredRebuild.For<string, string>(typeof(TElement), static text => text);

    // Through the family's ParseValue rather than TElement.Parse: the text rule and the round-trip
    // check the literal and JSON apply, so a column holding text the element reads as another value
    // throws on materialization rather than loading it. An element that rebuilds from its stored value
    // is rebuilt so, with the same round-trip check; the write's check above and a bound element go
    // through here too, so all three agree on how a stored value is rebuilt.
    private static TElement FromPrimitive(string primitive)
        => FromStored is { } fromStored
               ? StoredRebuild.Checked(primitive, fromStored, null, static text => StringSet.ParseValue(text, CultureInfo.InvariantCulture))
               : TSet.ParseValue(primitive, CultureInfo.InvariantCulture);

    public Type SetClrType => typeof(TSet);

    public Type ElementClrType => typeof(TElement);

    public string ElementStoreType => "text";

    public string ArrayStoreType => "text[]";

    public RelationalTypeMapping SetTypeMapping { get; } = new ValueSetTypeMapping<TSet, TElement, string>(
        "text[]", ToPrimitive, FromPrimitive);

    public RelationalTypeMapping ElementTypeMapping { get; } = new BridgedElementTypeMapping<TElement, string>(
        "text", ToPrimitive, FromPrimitive);

    // The elements are stored as their text: sorted by its UTF-8 bytes, as StringSet is (#479).
    public bool SortsByUtf8Bytes => true;

    public object EmptySet => TSet.Empty;
}

/// <summary>
/// The <see cref="ISetTypeDefinition"/> for validated-wrapper set instantiations backed by a
/// struct primitive (<c>GuidSet&lt;TElement&gt;</c>, <c>Int32Set&lt;TElement&gt;</c>,
/// <c>DateTimeSet&lt;TElement&gt;</c>, the NodaTime arities, …): the bridge goes through a text
/// form in both directions, which is lossless exactly when the element's text form is the
/// backing primitive's text form — the documented contract. A decorative element format fails
/// loudly here with an error naming the type and the contract.
/// </summary>
/// <remarks>
/// <para>
/// The text form is the family's, not the element's default. The <c>elementFormat</c> argument
/// is what the element's <see cref="IFormattable"/> is asked for, and it is the same specifier
/// the primitive-backed sibling's <c>FormatValue</c> defaults to, so a set's array literal, its
/// JSON and this bridge all agree. A <see langword="null"/> format is right only where the
/// element's default already round-trips: <see cref="Guid"/> and the integers. It is wrong for
/// every temporal — <c>TimeOnly</c> renders as <c>09:30</c> and <c>DateTime</c> as
/// <c>06/15/2024 10:30:00</c> with a null format, dropping sub-seconds and
/// <see cref="DateTimeKind"/> silently.
/// </para>
/// <para>
/// The primitive legs are delegates rather than <see cref="IParsable{TSelf}"/>: NodaTime's
/// value types do not implement it at all, and <c>DateTime.Parse</c> reaches through it without
/// <see cref="DateTimeStyles.RoundtripKind"/>, which rewrites a UTC element to
/// <see cref="DateTimeKind.Local"/> on the way to the parameter.
/// </para>
/// </remarks>
/// <typeparam name="TSet">The closed wrapper set type, e.g. <c>Int32Set&lt;OrderId&gt;</c>.</typeparam>
/// <typeparam name="TElement">The validated wrapper element type.</typeparam>
/// <typeparam name="TPrimitive">The primitive store representation of one element.</typeparam>
internal sealed class BridgedSetTypeDefinition<TSet, TElement, TPrimitive> : ISetTypeDefinition
    where TSet : class, IValueSetFactory<TSet, TElement>, IValueSet<TElement>
    where TElement : struct, IEquatable<TElement>, IFormattable, IParsable<TElement>
    where TPrimitive : struct
{
    private readonly string?                  _elementFormat;
    private readonly Func<string, TPrimitive> _parsePrimitive;
    private readonly Func<TPrimitive, string> _formatPrimitive;
    private readonly Func<TPrimitive, TPrimitive>? _storeValue;
    private readonly bool _requireRoundTrip;
    private readonly Func<TPrimitive, TElement>? _fromStored;

    /// <param name="elementStoreType">The PostgreSQL type of one element, e.g. <c>integer</c>.</param>
    /// <param name="elementFormat">
    /// The format specifier handed to the element's <see cref="IFormattable"/>, or
    /// <see langword="null"/> to take its default.
    /// </param>
    /// <param name="parsePrimitive">The element's text form to the store primitive.</param>
    /// <param name="formatPrimitive">
    /// The store primitive back to text the element's <see cref="IParsable{TSelf}"/> accepts.
    /// Not necessarily the literal form — <c>YearMonthSet&lt;T&gt;</c> stores a first-of-month
    /// <c>date</c> and hands its element <c>2024-06</c>.
    /// </param>
    /// <param name="literalText">
    /// The primitive's SQL literal form; defaults to <see cref="SetProviderText.Of"/>.
    /// </param>
    /// <param name="storeValue">The primitive at the store's resolution — a temporal family's truncation.</param>
    /// <param name="storeText">
    /// Whether the set's store text is the array of its store primitives rather than its own
    /// literal — see <see cref="SetTypeDefinition{TSet,T}"/>.
    /// </param>
    /// <param name="parseStoreText">
    /// The store primitives back from that text, where the set's own <c>Parse</c> cannot read it:
    /// <c>YearMonthSet&lt;T&gt;</c> stores <c>2024-06-01</c> and its element speaks <c>2024-06</c>.
    /// </param>
    /// <param name="requireRoundTrip">
    /// Whether an element whose primitive does not read back as that element is refused, rather than
    /// bound, written or inlined as the value its text happens to spell. The NodaTime satellite sets
    /// it for <c>LocalDateSet&lt;T&gt;</c>, <c>LocalDateTimeSet&lt;T&gt;</c> and
    /// <c>YearMonthSet&lt;T&gt;</c>: the ISO pattern formats a non-ISO value in its own calendar's
    /// fields, so a Julian 2024-01-01 — ISO 2024-01-14 — would query for ISO 2024-01-01. The sets
    /// refuse such an element at construction; this is the same rule for a bare element operand.
    /// </param>
    /// <param name="fromStored">
    /// The element's <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> from a store primitive, when it
    /// implements one over the primitive its family wraps (#488); see <see cref="StoredRebuild"/>.
    /// </param>
    public BridgedSetTypeDefinition(
        string                                      elementStoreType,
        string?                                     elementFormat,
        Func<string, TPrimitive>                    parsePrimitive,
        Func<TPrimitive, string>                    formatPrimitive,
        Func<TPrimitive, string>?                   literalText    = null,
        Func<TPrimitive, TPrimitive>?               storeValue     = null,
        bool                                        storeText      = false,
        Func<string, IEnumerable<TPrimitive>>?      parseStoreText = null,
        bool                                        requireRoundTrip = false,
        Func<TPrimitive, TElement>?                 fromStored     = null
    )
    {
        _requireRoundTrip = requireRoundTrip;
        _fromStored       = fromStored;
        _elementFormat   = elementFormat;
        _parsePrimitive  = parsePrimitive;
        _formatPrimitive = formatPrimitive;
        _storeValue      = storeValue;

        ElementStoreType = elementStoreType;
        ArrayStoreType   = elementStoreType + "[]";
        SetTypeMapping   = new ValueSetTypeMapping<TSet, TElement, TPrimitive>(
            ArrayStoreType, ToPrimitive, FromPrimitive, literalText,
            storeText: storeText, parseStoreText: parseStoreText, fromStoreText: Parsed);
        ElementTypeMapping = new BridgedElementTypeMapping<TElement, TPrimitive>(
            ElementStoreType, ToPrimitive, FromPrimitive, literalText);
    }

    private TPrimitive ToPrimitive(TElement element)
    {
        // The element's own text, not the family's FormatValue: the round trip this boundary checks
        // (requireRoundTrip) goes through the store primitive, which is what the column holds. For a
        // DateTime element with Kind Local the two differ — the literal carries the machine's offset,
        // which the element's BCL Parse applies through the zone and so cannot read back a wall clock
        // the zone skips, while the store keeps the wall clock and drops the offset (9.0.0).
        var text = element.ToString(_elementFormat, CultureInfo.InvariantCulture);
        TPrimitive primitive;
        try
        {
            primitive = _parsePrimitive(text);
        }
        catch (FormatException ex)
        {
            // NodaTime's UnparsableValueException derives from FormatException, so the
            // satellite's patterns surface the same message rather than an opaque one.
            var asked = _elementFormat is null ? "invariant" : $"'{_elementFormat}'";

            throw new InvalidOperationException(
                $"The {asked} text form '{text}' of '{typeof(TElement)}' is not a valid "
              + $"'{typeof(TPrimitive)}' value. Value set elements must format to exactly the "
              + "backing primitive's text form.", ex);
        }

        // Compared before the store's truncation, which is a documented, deliberate loss. Every family
        // sets requireRoundTrip since 10.0.0 (#53); the NodaTime calendar-bearing ones did before.
        if (_requireRoundTrip)
        {
            TElement back;
            try
            {
                back = FromPrimitive(primitive);
            }
            catch (FormatException ex)
            {
                // The family's own read-leg check refused it (WrapperElement): the same contract, named here.
                throw new ArgumentException(
                    $"The '{typeof(TElement)}' element formats as '{text}', which cannot be read back as the same element "
                  + $"through '{typeof(TPrimitive)}'. Value set elements must format to exactly the backing primitive's "
                  + "text form, and read it back as the same element.", nameof(element), ex);
            }

            if (!back.Equals(element))
                throw new ArgumentException(
                    $"The '{typeof(TElement)}' element formats as '{text}', which reads back as a different element "
                  + $"through '{typeof(TPrimitive)}'. Value set elements must format to exactly the backing primitive's "
                  + "text form, and read it back as the same element. A NodaTime value in a calendar other than ISO "
                  + "does this, since its own fields are written as if they were ISO: convert it with "
                  + "WithCalendar(CalendarSystem.Iso) before wrapping it.",
                    nameof(element));
        }

        return _storeValue is null ? primitive : _storeValue(primitive);
    }

    // Through the family's ParseValue rather than TElement.Parse: the same grammar the literal and
    // JSON read, and the same round-trip check on the way in (WrapperElement), so a column holding
    // text the element reads as another value throws on materialization rather than loading it.
    //
    // An element that rebuilds from its stored value (IStoredValueRebuild, #488) is rebuilt so, with
    // the same round-trip check: the column holds what this application stored, so a rule tightened
    // since must not stop the row loading. The write's check above and a bound element go through
    // here too, so all three agree on how a stored value is rebuilt.
    private TElement FromPrimitive(TPrimitive primitive)
        => _fromStored is { } fromStored
               ? StoredRebuild.Checked(primitive, fromStored, _elementFormat, _parsePrimitive)
               : Parsed(primitive);

    // Input, whatever the element implements: a set inside a JSON document is read with the reader
    // request bodies use, which cannot tell the two apart.
    private TElement Parsed(TPrimitive primitive)
        => TSet.ParseValue(_formatPrimitive(primitive), CultureInfo.InvariantCulture);

    public Type SetClrType => typeof(TSet);

    public Type ElementClrType => typeof(TElement);

    public string ElementStoreType { get; }

    public string ArrayStoreType { get; }

    public RelationalTypeMapping SetTypeMapping { get; }

    public RelationalTypeMapping ElementTypeMapping { get; }

    // The wrapper sorts by its own CompareTo, which docs/value-sets.md requires to order as the
    // primitive does: PostgreSQL sorts the primitive, so the default (no UTF-8 sort key) is right.

    public object EmptySet => TSet.Empty;
}
