using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Numerics;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Refuses an element operand whose value converter stores another value than the one memory compares (#1012): SQL
/// sees what the column holds, so <c>Price.Contains(r.Amount)</c> over money kept in cents tested 125 against
/// <c>[1,2)</c>, without an error.
/// </summary>
/// <remarks>
/// <para>
/// EF Core does not say whether a converter keeps the value, so it is decided in two steps. EF Core's own converters
/// between numbers, and to and from text, keep it (<see cref="BuiltIn"/>). Any other is asked to write and read sample
/// values: what it reads back must be what PostgreSQL reads from the stored value as the element's type
/// (<see cref="Keeps"/>). That accepts <c>v =&gt; v.ToUniversalTime()</c> and a wrapper's <c>v =&gt; v.Value</c>, without
/// which no wrapper column could be compared with a set of its own type, and a <c>DateOnly</c> written as a
/// <c>DateTime</c>.
/// </para>
/// <para>
/// Every part of an operand that carries the value is asked (<see cref="Carriers"/>).
/// </para>
/// <para>
/// Samples show that a converter changes values, never that it does not: one that changes only a value outside them
/// passes, also one that stores another value for <see langword="null"/> alone, and one of a plain element's own type
/// that takes none of them is refused.
/// </para>
/// <para>
/// The 11 line refuses every converter of the consumer's own that stores another type than the range or set does. Here
/// such a query answered rightly in 10.7.0 where PostgreSQL reads the stored value as memory does whatever the session's
/// <c>DateStyle</c> and <c>TimeZone</c>, so <see cref="Same"/> accepts exactly those pairs of types.
/// </para>
/// </remarks>
internal static class ConvertedElement
{
    /// <summary>The stored values a converter is asked to read, by their type. A satellite adds its own types.</summary>
    private static readonly ConcurrentDictionary<Type, object[]> Samples = new()
    {
        // Numbers of several lengths, since an id may take one length only.
        [typeof(short)]          = [(short)1, (short)2, (short)10, (short)250, (short)12_345, (short)-3],
        [typeof(int)]            = [1, 2, 10, 250, 12_345, 100_000, 1_234_567, 12_345_678, -3],
        [typeof(long)]           = [1L, 2L, 10L, 250L, 12_345L, 100_000L, 1_234_567L, 12_345_678L, -3L],
        [typeof(decimal)]        = [1m, 2.5m, 10m, 250m, 100_000m, -3m],
        [typeof(double)]         = [1d, 2.5d, 10d, 250d, 100_000d, -3d],
        [typeof(float)]          = [1f, 2.5f, 10f, 250f, 100_000f, -3f],
        // Four letters and "QUJD" are Base64, so a converter that decodes reads them as something else; spaces, for one that trims.
        [typeof(string)]         = ["a", "Ab", "abcd", "QUJD", "1", "EUR", "en-US", "user@example.com", " ab", "ab "],
        [typeof(Guid)]           = [new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"), new Guid("7c9e6679-7425-40de-944b-e07fc1f90ae7"), new Guid("019b76da-a800-7000-8000-000000000001")],
        [typeof(DateOnly)]       = [new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 1), new DateOnly(2024, 2, 29)],
                [typeof(TimeSpan)]       = [TimeSpan.FromHours(1), TimeSpan.FromSeconds(90), TimeSpan.FromMilliseconds(1250)],
        [typeof(TimeOnly)]       = [new TimeOnly(1, 2, 3), new TimeOnly(13, 30), new TimeOnly(13, 30, 5, 250)],
        [typeof(DateTime)]       = [new DateTime(2026, 1, 1, 1, 2, 3), new DateTime(2026, 7, 1, 13, 30, 0), new DateTime(2026, 7, 1, 13, 30, 5, 250)],
        [typeof(DateTimeOffset)] = [new DateTimeOffset(2026, 1, 1, 1, 2, 3, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 5, 250, TimeSpan.Zero)]
    };

    private static readonly HashSet<Type> ValueKeeping =
    [
        typeof(CastingConverter<,>),
        typeof(EnumToNumberConverter<,>),
        typeof(NumberToStringConverter<>),
        typeof(GuidToStringConverter),
        typeof(StringToGuidConverter),
        typeof(DateOnlyToStringConverter),
        typeof(TimeOnlyToStringConverter),
        typeof(DateTimeToStringConverter),
        typeof(DateTimeOffsetToStringConverter)
    ];

    /// <summary>What a value of a type .NET does not have is in one it has, to compare the two. A satellite adds its own types.</summary>
    private static readonly ConcurrentDictionary<Type, Func<object, object>> Plain = new()
    {
        [typeof(char)]       = value => char.ToString((char)value),
        [typeof(BigInteger)] = value => (decimal)(BigInteger)value
    };

    /// <summary>Adds how a type this package does not reference is read as one of .NET's. Called before any query is translated.</summary>
    public static void RegisterPlain<T>(Func<T, object> read) where T : notnull => Plain[typeof(T)] = value => read((T)value);

    /// <summary>Adds sample values of types this package does not reference. Called before any query is translated.</summary>
    public static void RegisterSamples<T>(params T[] values) where T : notnull
    {
        Samples[typeof(T)] = [.. values.Cast<object>()];
    }

    /// <summary>
    /// <paramref name="operand"/>, or an <see cref="InvalidOperationException"/> naming the column whose converter
    /// changes the value. <paramref name="element"/> is the mapping the range or set holds an element with.
    /// </summary>
    public static SqlExpression Require(SqlExpression operand, RelationalTypeMapping? element)
    {
        new Carriers(operand, element).Visit(operand);
        return operand;
    }

    /// <summary>
    /// Checks every part of an operand that carries its value: EF Core gives a sum, a <c>CASE</c> or a function the mapping
    /// of its first operand and a cast one without a converter, so <c>r.Zero + r.Scaled</c> shows nothing from the outside.
    /// </summary>
    private sealed class Carriers(SqlExpression operand, RelationalTypeMapping? element) : ExpressionVisitor
    {
        /// <summary>The type the SQL around a part reads its value as, past what hands a value on as it is; null for the operand itself.</summary>
        private Type? _readAs;

        public override Expression? Visit(Expression? node)
        {
            // A test picks a value and is not one; EF Core compares its converted column by what it stores.
            if (node is SqlExpression sql)
            {
                if (Underlying(sql.Type) == typeof(bool)) return node;
                Check(sql, Underlying(sql.Type) == Underlying(operand.Type) ? element : null, _readAs);
            }

            var outer = _readAs;
            if (node is SqlExpression reader && !HandsOn(reader)) _readAs = Underlying(reader.Type);
            var visited = Parts(node);
            _readAs = outer;
            return visited;
        }

        private static bool HandsOn(SqlExpression node)
            => node is CaseExpression or ScalarSubqueryExpression or SqlFunctionExpression { Name: "COALESCE" or "max" or "min" or "GREATEST" or "LEAST" }
            || node is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast
               && (cast.Type == typeof(object) || Underlying(cast.Type) == Underlying(cast.Operand.Type));

        private Expression? Parts(Expression? node)
            => node switch
            {
                // How many rows there are does not depend on what a column holds, nor does a position in an array that EF
                // Core converts with it, nor what an aggregate orders by.
                SqlFunctionExpression { Name: "count" or "array_position" } or OrderingExpression => node,
                // A function the consumer mapped is SQL of their own, written for what the column stores.
                SqlFunctionExpression { IsBuiltIn: false } => node,
                // Of a subquery the projected value alone; its filter, joins and order are EF Core's own.
                ScalarSubqueryExpression { Subquery: var select } => Projected(select, node),
                _                                                  => base.Visit(node)
            };

        private Expression Projected(SelectExpression select, Expression node)
        {
            foreach (var projection in select.Projection) Visit(projection.Expression);
            return node;
        }
    }

    private static void Check(SqlExpression operand, RelationalTypeMapping? element, Type? readAs)
    {
        if (operand.TypeMapping is not { Converter: { } converter } mapping || IsOwn(mapping) || BuiltIn(converter)) return;

        // Behind a cast or a function a part has a type of its own: a wrapper's, or a range's whose bound is read, says
        // nothing here that the samples could be compared with.
        var model = Underlying(converter.ModelClrType);
        var stored = Underlying(converter.ProviderClrType);
        var asText = readAs == typeof(string) && stored == typeof(string) && model != typeof(string);
        if (!asText || IsItsText(converter, model))
        {
            if (element is null && !(model.IsEnum && IsNumber(stored)) && !Samples.ContainsKey(model)) return;
            if (Keeps(mapping, converter, element, instant: readAs == typeof(DateTimeOffset) && model == typeof(DateTime) && IsZoned(mapping.StoreType))) return;
        }

        throw new InvalidOperationException(
            $"{Name(operand, converter)} is stored through a value converter from {converter.ModelClrType.Name} to {converter.ProviderClrType.Name} that "
          + "changes the value, or that cannot be shown to keep it. The database would compare what the column stores, where memory compares "
          + "what the converter reads, and answer differently without an error. Read the rows and ask the question in memory, or store the "
          + "column without that converter (#1012).");
    }

    /// <summary>Whether the library itself made <paramref name="mapping"/>: its converter writes what a range or set stores.</summary>
    private static bool IsOwn(RelationalTypeMapping mapping)
        => mapping.GetType().Assembly.GetName().Name?.StartsWith("CodoMetis.ValueRanges.", StringComparison.Ordinal) == true
        && !FiniteFloatSql.IsComposed(mapping.Converter);

    /// <summary>One of EF Core's own converters that keep the value, or one derived from it, as to set other mapping hints.</summary>
    private static bool BuiltIn(ValueConverter converter)
    {
        for (var type = converter.GetType(); type is not null; type = type.BaseType)
        {
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
            if (ValueKeeping.Contains(definition)) return true;

            // PostgreSQL prints a whole number and a numeric as .NET does, and a float not always.
            if (definition == typeof(StringToNumberConverter<>))
                return Underlying(converter.ProviderClrType) is var number && number != typeof(double) && number != typeof(float);
        }

        return false;
    }

    /// <summary>
    /// Whether each sample that <paramref name="converter"/> writes is read by PostgreSQL as the converter reads it, seen
    /// through the library's own converter where the element is not its own primitive (a wrapper, a <c>YearMonth</c>).
    /// </summary>
    /// <remarks>
    /// A <c>DateTime</c> held as <c>timestamptz</c> that the query reads as a <c>DateTimeOffset</c> (<paramref name="instant"/>)
    /// is compared as the moment it is: <c>v =&gt; v.ToLocalTime()</c> gives another clock time of the same one.
    /// </remarks>
    private static bool Keeps(RelationalTypeMapping mapping, ValueConverter converter, RelationalTypeMapping? element, bool instant)
    {
        var own    = element?.Converter;
        var stored = Underlying(converter.ProviderClrType);
        var model  = Underlying(converter.ModelClrType);

        // HasConversion<uint>() is two of EF Core's casts in one converter that names neither, and an enum is read as its
        // number: both are compared as numbers, over samples that fit the smallest type. An enum's are its own values,
        // since a converter may take no other.
        if (own is null && IsNumber(stored) && model.IsEnum)
            return Enum.GetValuesAsUnderlyingType(model).Cast<object>().Take(16).All(number => ReadsWritten(converter, Enum.ToObject(model, number)));
        if (IsNumber(stored) && IsNumber(model) && FiniteFloatSql.IsComposed(converter))
            return SmallNumbers.All(number => ReadsNumber(converter, stored, number));

        // The type PostgreSQL compares as, and the samples of it.
        var compared = Underlying(own?.ProviderClrType ?? element?.ClrType ?? converter.ModelClrType);
        if (!Samples.TryGetValue(compared, out var samples)) return stored == compared;

        // Written first: what a column holds went through the converter, so one that lower-cases both ways keeps the value.
        bool wrote = false, read = false, unchanged = true;
        foreach (var sample in samples)
        {
            object? value, written;
            try
            {
                var loaded = own is null ? sample : own.ConvertFromProvider(sample);
                value   = own is null ? sample : own.ConvertToProvider(loaded);
                written = converter.ConvertToProvider(loaded);
            }
            catch (Exception)
            {
                continue; // The converter, or the type it makes, does not take this value.
            }

            if (value is null || written is null) continue;
            wrote = true;
            if (Reads(written) is not { } same) unchanged = unchanged && Same(written, value, mapping.StoreType);
            else if (same) read = true;
            else return false;
        }

        // One that reads nothing it writes checks what it reads, such as a code of three letters: kept if written as it is.
        if (wrote) return read || unchanged;

        // It writes none of them, as a Guid held in a string, so it is asked to read values of the type it stores.
        if (!Samples.TryGetValue(stored, out samples)) return false;
        foreach (var sample in samples)
        {
            if (Reads(sample) is not { } same) continue;
            if (!same) return false;
            read = true;
        }

        // A wrapper may reject every sample. A plain element has nothing to reject: a converter that reads none decodes.
        return read || stored == compared && model != stored;

        // Whether PostgreSQL reads the stored value as the converter does; null where the converter does not take it.
        bool? Reads(object value)
        {
            object? back;
            if (instant && value is DateTime clock) value = DateTime.SpecifyKind(clock, DateTimeKind.Utc); // As Npgsql reads it.
            try
            {
                back = converter.ConvertFromProvider(value);
                if (own is not null) back = own.ConvertToProvider(back);
            }
            catch (Exception)
            {
                return null;
            }

            if (instant && value is DateTime utc && back is DateTime read) return new DateTimeOffset(utc) == new DateTimeOffset(read);
            return back is not null && Same(value, back, mapping.StoreType);
        }
    }

    /// <summary>
    /// Whether PostgreSQL reads <paramref name="stored"/>, from a column of <paramref name="storeType"/>, as
    /// <paramref name="element"/>, in every session. A pair of types it reads by the session's <c>DateStyle</c> or
    /// <c>TimeZone</c>, or not at all, is never the same.
    /// </summary>
    private static bool Same(object stored, object element, string storeType)
    {
        stored  = AsPlain(stored);
        element = AsPlain(element);
        var zoned = IsZoned(storeType);

        return (stored, element) switch
        {
            // char(n) is padded, and loses the padding where it is compared as text.
            (string text, string value) when storeType.StartsWith("char", StringComparison.OrdinalIgnoreCase)
                                          && !storeType.StartsWith("character varying", StringComparison.OrdinalIgnoreCase)
                => text.TrimEnd(' ') == value,
            _ when stored.GetType() == element.GetType()
                => stored.Equals(element),
            _ when IsNumber(stored.GetType()) && IsNumber(element.GetType())
                => Convert.ToDecimal(stored, CultureInfo.InvariantCulture) == Convert.ToDecimal(element, CultureInfo.InvariantCulture),
            (string text, _) when IsNumber(element.GetType())
                => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && number == Convert.ToDecimal(element, CultureInfo.InvariantCulture),
            // PostgreSQL prints a whole number and a numeric as .NET does, and a float not always.
            (not (double or float), string text) when IsNumber(stored.GetType())
                => Convert.ToString(stored, CultureInfo.InvariantCulture) == text,
            (string text, Guid id)              => Guid.TryParse(text, out var parsed) && parsed == id,
            (Guid id, string text)              => id.ToString("D", CultureInfo.InvariantCulture) == text,
            (string text, DateOnly day)         => Exact(text, DateFormats) is { } read && read.DateTime == day.ToDateTime(default),
            (string text, TimeOnly time)        => TimeOnly.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var read) && read == time,
            (string text, DateTime moment)      => Exact(text, [.. DateFormats, .. MomentFormats]) is { } read && read.DateTime == moment,
            (string text, DateTimeOffset moment) => Exact(text, ZonedFormats) == moment,
            // A set compares the two as timestamps in places, so the day is the same at midnight only.
            (DateTime moment, DateOnly day)     => !zoned && (storeType.Equals("date", StringComparison.OrdinalIgnoreCase) ? moment.Date : moment) == day.ToDateTime(default),
            (DateTime moment, TimeOnly time)    => !zoned && TimeOnly.FromDateTime(moment) == time,
            (DateOnly day, DateTime moment)     => day.ToDateTime(default) == moment,
            (TimeSpan span, TimeOnly time)      => span == time.ToTimeSpan(),
            (DateTime moment, DateTimeOffset at) => zoned && new DateTimeOffset(moment.Ticks, TimeSpan.Zero) == at,
            _                                   => false
        };
    }

    private static bool IsZoned(string storeType)
        => storeType.StartsWith("timestamptz", StringComparison.OrdinalIgnoreCase)
        || storeType.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase) && storeType.Contains("with time zone", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the text <paramref name="converter"/> stores is the one <c>ToString()</c> gives in memory: SQL takes a value held as
    /// text for its <c>ToString()</c>, so a <c>Guid</c> without hyphens or a padded number is found as other text.
    /// </summary>
    private static bool IsItsText(ValueConverter converter, Type model)
    {
        var samples = model.IsEnum ? Enum.GetValuesAsUnderlyingType(model).Cast<object>().Take(16).Select(number => Enum.ToObject(model, number))
                                   : Samples.GetValueOrDefault(model, []);
        foreach (var sample in samples)
        {
            try
            {
                if (converter.ConvertToProvider(sample) is string text && Convert.ToString(converter.ConvertFromProvider(text), CultureInfo.InvariantCulture) != text) return false;
            }
            catch (Exception)
            {
                // The converter does not take this value.
            }
        }

        return true;
    }

    private static object AsPlain(object value) => Plain.TryGetValue(value.GetType(), out var read) ? read(value) : value;

    // ISO 8601, which PostgreSQL reads alike under every DateStyle; a moment of timestamptz needs its offset.
    private static readonly string[] DateFormats   = ["yyyy-MM-dd", "yyyyMMdd"];
    private static readonly string[] TimeFormats   = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];
    private static readonly string[] MomentFormats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];
    private static readonly string[] ZonedFormats  = [.. MomentFormats.SelectMany(format => new[] { format + "zzz", format + "zz", format + "'Z'" })];

    private static DateTimeOffset? Exact(string text, string[] formats)
        => DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read) ? read : null;

    private static readonly int[] SmallNumbers = [1, 2, 10, 100];

    private static bool ReadsNumber(ValueConverter converter, Type stored, object number)
    {
        try
        {
            var loaded = converter.ConvertFromProvider(Convert.ChangeType(number, stored, CultureInfo.InvariantCulture));
            return loaded is not null && Convert.ToDecimal(loaded, CultureInfo.InvariantCulture) == Convert.ToDecimal(number, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether an enum's value, where the converter takes it, is stored as the number it is read back as.</summary>
    private static bool ReadsWritten(ValueConverter converter, object value)
    {
        object? written;
        try { written = converter.ConvertToProvider(value); }
        catch (Exception) { return true; }

        if (written is null) return true;
        try
        {
            return converter.ConvertFromProvider(written) is { } loaded
                && Convert.ToDecimal(loaded, CultureInfo.InvariantCulture) == Convert.ToDecimal(written, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsNumber(Type type) => !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static string Name(SqlExpression operand, ValueConverter converter)
    {
        var finder = new StoredNameFinder(converter);
        finder.Visit(operand);
        return finder.Found is { } name ? $"The column '{name}'" : "An operand";
    }

    /// <summary>The first column, or property of a JSON document, an operand reads through <paramref name="converter"/>.</summary>
    private sealed class StoredNameFinder(ValueConverter converter) : ExpressionVisitor
    {
        public string? Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (Found is not null) return node;
            Found = node switch
            {
                SqlExpression { TypeMapping.Converter: var other } when other != converter => null,
                ColumnExpression column                                                   => column.Name,
                JsonScalarExpression { Path: [.., { PropertyName: { } name }] }           => name,
                _                                                                         => null
            };
            return Found is null ? base.Visit(node) : node;
        }
    }
}
