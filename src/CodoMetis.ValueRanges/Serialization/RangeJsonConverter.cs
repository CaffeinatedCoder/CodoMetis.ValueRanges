using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Internals;

namespace CodoMetis.ValueRanges.Serialization;

/// <summary>
/// Serializes a range value as a PostgreSQL range literal JSON string, e.g. <c>"[1,5)"</c>,
/// <c>"empty"</c>, or <c>"(,)"</c>.
/// </summary>
/// <remarks>
/// <para>
/// <c>null</c> is left to System.Text.Json in both directions, as for any other reference type:
/// a null property writes as <c>null</c> and reads back as <c>null</c>. It stays distinct from
/// the empty range, which is the literal <c>"empty"</c> — an absent value and an empty interval
/// are different facts and have different wire forms.
/// </para>
/// <para>
/// This converter previously declared <c>HandleNull</c> so that <see cref="Read"/> could reject
/// a null token with a directed message. The cost was that the package could not read a document
/// it had just written: a null <c>Int32Range?</c> property serialized to <c>null</c> and threw
/// <see cref="JsonException"/> on the way back in, so an API could return a payload it was unable
/// to accept. The message was not worth that, and it guarded against a confusion the obvious
/// behaviour does not create — reading null yields null, never the empty range.
/// </para>
/// <para>
/// A range can also be a dictionary key: <c>Dictionary&lt;DateRange, int&gt;</c> writes
/// <c>{"[2026-01-01,2026-06-30]":1}</c>, the same literal as the value form.
/// <see cref="JsonSerializerOptions.DictionaryKeyPolicy"/> is not applied to it — a naming policy
/// would rewrite the literal into text that no longer parses, or parses to a different range.
/// </para>
/// </remarks>
/// <typeparam name="TRange">The concrete range type.</typeparam>
/// <typeparam name="T">The element type of the range.</typeparam>
public class RangeJsonConverter<TRange, T> : JsonConverter<TRange>
    where TRange : IRangeFactory<TRange, T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <inheritdoc />
    public override TRange Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var s = reader.GetString()
             ?? throw new JsonException($"Expected a non-null JSON string for a {typeof(TRange).Name} value.");

        return Parse(s);
    }

    /// <inheritdoc />
    public override TRange ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => Parse(reader.GetString()!);

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TRange value, JsonSerializerOptions options)
        => writer.WritePropertyName(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));

    // The refusal is the inner exception: a LiteralFormatException holding the whole input (#44).
    private static TRange Parse(string s)
    {
        try
        {
            return TRange.Parse(s, CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            throw new JsonException($"Cannot parse '{LiteralExcerpt.Of(s)}' as {typeof(TRange).Name}.", ex);
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TRange value, JsonSerializerOptions options)
    {
        // System.Text.Json writes null itself and does not call this converter for it. The guard
        // is kept so that re-declaring HandleNull could never reintroduce the dereference it
        // caused before 6.1.0.
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Serializes one sealed variant of a range union — <c>Int32Range.Finite</c>,
/// <c>Int32Range.EmptyRange</c>, … — to the same literal string as the union itself.
/// </summary>
/// <remarks>
/// <para>
/// System.Text.Json resolves converters by the type it is handed, which for a value reached
/// through <see langword="object"/>, an <c>object</c>-typed collection, or a variant-typed
/// declaration is the variant rather than the union. Only the union satisfies
/// <c>TRange : IRangeFactory&lt;TRange, T&gt;</c>, so the variant needs its own converter; it
/// parses through the union and narrows.
/// </para>
/// <para>
/// A literal that parses to a different variant is a read error, not a silent widening:
/// <c>"empty"</c> cannot be read into a declaration of type <c>Finite</c>.
/// </para>
/// <para>
/// A converter for the <em>union</em> registered on <see cref="JsonSerializerOptions.Converters"/>
/// reaches the variants too: when the first converter there that handles <typeparamref name="TRange"/>
/// is not this package's, this converter hands every value and every dictionary key to it — reading
/// a union and narrowing it as above. Without that, System.Text.Json would apply the custom converter
/// to union-typed declarations only, and one payload would carry two wire forms for the same type.
/// A converter placed on a property, and one registered for the variant type itself, are chosen by
/// System.Text.Json before this one is consulted, as for any type.
/// </para>
/// </remarks>
/// <typeparam name="TVariant">The sealed variant type being converted.</typeparam>
/// <typeparam name="TRange">The range union that declares the variant.</typeparam>
/// <typeparam name="T">The element type of the range.</typeparam>
public class RangeVariantJsonConverter<TVariant, TRange, T> : JsonConverter<TVariant>
    where TVariant : TRange
    where TRange : IRangeFactory<TRange, T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <inheritdoc />
    public override TVariant Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (UnionConverterOn(options) is { } union)
            return Narrow(union.Read(ref reader, typeof(TRange), options));

        var s = reader.GetString()
             ?? throw new JsonException($"Expected a non-null JSON string for a {typeof(TVariant).Name} value.");

        return Parse(s);
    }

    /// <inheritdoc />
    public override TVariant ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => UnionConverterOn(options) is { } union
               ? Narrow(union.ReadAsPropertyName(ref reader, typeof(TRange), options))
               : Parse(reader.GetString()!);

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TVariant value, JsonSerializerOptions options)
    {
        if (UnionConverterOn(options) is { } union)
            union.WriteAsPropertyName(writer, value, options);
        else
            writer.WritePropertyName(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
    }

    private static TVariant Parse(string s)
    {
        TRange parsed;
        try
        {
            parsed = TRange.Parse(s, CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            // The refusal is the inner exception: a LiteralFormatException holding the whole input (#44), and
            // naming the variant it was read as, as the variant's type converter does (#738).
            throw new JsonException(
                $"Cannot parse '{LiteralExcerpt.Of(s)}' as {typeof(TRange).Name}.{typeof(TVariant).Name}.",
                LiteralFormatException.For(ex, s, typeof(TVariant)));
        }

        if (parsed is TVariant variant)
            return variant;

        // A literal of another shape is refused as a literal too: the inner exception holds the input (#738).
        var message = $"Cannot read '{LiteralExcerpt.Of(s)}' as {typeof(TRange).Name}.{typeof(TVariant).Name}: "
                    + $"the literal is a {parsed!.GetType().Name}.";
        throw new JsonException(message, LiteralFormatException.For(new FormatException(message), s, typeof(TVariant)));
    }

    private static TVariant Narrow(TRange? parsed)
        => parsed switch
        {
            null              => default!,
            TVariant variant  => variant,
            _                 => throw new JsonException(
                                     $"Cannot read a {typeof(TRange).Name}.{parsed.GetType().Name} as "
                                   + $"{typeof(TRange).Name}.{typeof(TVariant).Name}.")
        };

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TVariant value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (UnionConverterOn(options) is { } union)
        {
            union.Write(writer, value, options);
            return;
        }

        writer.WriteStringValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
    }

    // Keyed by the options instance. Once System.Text.Json has used an options instance it is read-only,
    // so what its Converters resolve to cannot change; an instance still being configured is not cached.
    private static readonly ConditionalWeakTable<JsonSerializerOptions, StrongBox<JsonConverter<TRange>?>> UnionConverters = new();

    /// <summary>
    /// The converter System.Text.Json would choose for <typeparamref name="TRange"/> from
    /// <see cref="JsonSerializerOptions.Converters"/> — the first one that can handle it — unless that
    /// is this package's own, which writes the same literal this converter does.
    /// </summary>
    private static JsonConverter<TRange>? UnionConverterOn(JsonSerializerOptions options)
        => options.IsReadOnly
               ? UnionConverters.GetValue(options, static o => new StrongBox<JsonConverter<TRange>?>(FindUnionConverter(o))).Value
               : FindUnionConverter(options);

    private static JsonConverter<TRange>? FindUnionConverter(JsonSerializerOptions options)
    {
        foreach (var candidate in options.Converters)
        {
            if (!candidate.CanConvert(typeof(TRange)))
                continue;

            var converter = candidate is JsonConverterFactory factory
                                ? factory.CreateConverter(typeof(TRange), options)
                                : candidate;

            // First match decides, as it does for the union itself: if that is the package's own
            // converter, the variant keeps writing the literal.
            return converter is JsonConverter<TRange> union
                && converter.GetType().Assembly != typeof(RangeJsonConverter<,>).Assembly
                       ? union
                       : null;
        }

        return null;
    }
}

/// <summary>
/// Serializes a range set (<see cref="Int32RangeSet"/>, <see cref="DateRangeSet"/>, …) as a
/// PostgreSQL multirange literal JSON string, e.g. <c>"{[1,5],[7,10]}"</c> or <c>"{}"</c> for the
/// empty set. As a dictionary key it writes the same literal, with no
/// <see cref="JsonSerializerOptions.DictionaryKeyPolicy"/> applied.
/// </summary>
/// <remarks>
/// Every range set type names its own closed instance in its <c>[JsonConverter]</c>, so nothing
/// has to be registered and Native AOT compiles each one with the type that names it.
/// </remarks>
/// <typeparam name="TSet">The concrete range set type.</typeparam>
/// <typeparam name="TRange">The concrete range type.</typeparam>
/// <typeparam name="T">The element type of the range.</typeparam>
public class RangeSetJsonConverter<TSet, TRange, T> : JsonConverter<TSet>
    where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    where TRange : IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <inheritdoc />
    public override TSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var s = reader.GetString()
             ?? throw new JsonException($"Expected a non-null JSON string for a {typeof(TSet).Name} value.");

        return Parse(s);
    }

    /// <inheritdoc />
    public override TSet ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => Parse(reader.GetString()!);

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TSet value, JsonSerializerOptions options)
        => writer.WritePropertyName(value.ToString(null, CultureInfo.InvariantCulture));

    private static TSet Parse(string s)
    {
        try
        {
            return TSet.Parse(s.AsSpan(), CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            throw new JsonException($"Cannot parse '{LiteralExcerpt.Of(s)}' as {typeof(TSet).Name}.", ex);
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TSet value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString(null, CultureInfo.InvariantCulture));
}

// -----------------------------------------------------------------------
// Pre-built converters for each built-in range type
// -----------------------------------------------------------------------

/// <summary>JSON converter for <see cref="Int32Range"/>.</summary>
public sealed class Int32RangeJsonConverter : RangeJsonConverter<Int32Range, int>;

/// <summary>JSON converter for <see cref="Int64Range"/>.</summary>
public sealed class Int64RangeJsonConverter : RangeJsonConverter<Int64Range, long>;

/// <summary>JSON converter for <see cref="DecimalRange"/>.</summary>
public sealed class DecimalRangeJsonConverter : RangeJsonConverter<DecimalRange, decimal>;

/// <summary>JSON converter for <see cref="Float64Range"/>.</summary>
public sealed class Float64RangeJsonConverter : RangeJsonConverter<Float64Range, double>;

/// <summary>JSON converter for <see cref="Float32Range"/>.</summary>
public sealed class Float32RangeJsonConverter : RangeJsonConverter<Float32Range, float>;

/// <summary>JSON converter for <see cref="DateRange"/>.</summary>
public sealed class DateRangeJsonConverter : RangeJsonConverter<DateRange, DateOnly>;

/// <summary>JSON converter for <see cref="DateTimeRange"/>.</summary>
public sealed class DateTimeRangeJsonConverter : RangeJsonConverter<DateTimeRange, DateTime>;

/// <summary>JSON converter for <see cref="DateTimeOffsetRange"/>.</summary>
public sealed class DateTimeOffsetRangeJsonConverter : RangeJsonConverter<DateTimeOffsetRange, DateTimeOffset>;

/// <summary>JSON converter for <see cref="TimeRange"/>.</summary>
public sealed class TimeRangeJsonConverter : RangeJsonConverter<TimeRange, TimeOnly>;

/// <summary>JSON converter for <see cref="Int32RangeSet"/>.</summary>
public sealed class Int32RangeSetJsonConverter : RangeSetJsonConverter<Int32RangeSet, Int32Range, int>;

/// <summary>JSON converter for <see cref="Int64RangeSet"/>.</summary>
public sealed class Int64RangeSetJsonConverter : RangeSetJsonConverter<Int64RangeSet, Int64Range, long>;

/// <summary>JSON converter for <see cref="DecimalRangeSet"/>.</summary>
public sealed class DecimalRangeSetJsonConverter : RangeSetJsonConverter<DecimalRangeSet, DecimalRange, decimal>;

/// <summary>JSON converter for <see cref="Float64RangeSet"/>.</summary>
public sealed class Float64RangeSetJsonConverter : RangeSetJsonConverter<Float64RangeSet, Float64Range, double>;

/// <summary>JSON converter for <see cref="Float32RangeSet"/>.</summary>
public sealed class Float32RangeSetJsonConverter : RangeSetJsonConverter<Float32RangeSet, Float32Range, float>;

/// <summary>JSON converter for <see cref="DateRangeSet"/>.</summary>
public sealed class DateRangeSetJsonConverter : RangeSetJsonConverter<DateRangeSet, DateRange, DateOnly>;

/// <summary>JSON converter for <see cref="DateTimeRangeSet"/>.</summary>
public sealed class DateTimeRangeSetJsonConverter : RangeSetJsonConverter<DateTimeRangeSet, DateTimeRange, DateTime>;

/// <summary>JSON converter for <see cref="DateTimeOffsetRangeSet"/>.</summary>
public sealed class DateTimeOffsetRangeSetJsonConverter : RangeSetJsonConverter<DateTimeOffsetRangeSet, DateTimeOffsetRange, DateTimeOffset>;

/// <summary>JSON converter for <see cref="TimeRangeSet"/>.</summary>
public sealed class TimeRangeSetJsonConverter : RangeSetJsonConverter<TimeRangeSet, TimeRange, TimeOnly>;