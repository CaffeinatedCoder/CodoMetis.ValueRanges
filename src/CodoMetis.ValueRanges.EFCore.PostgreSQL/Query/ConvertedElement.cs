using System.Collections.Concurrent;
using System.Linq.Expressions;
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
/// between numbers, and to and from text, keep it (<see cref="BuiltIn"/>). Any other must store the type the range or
/// set itself stores, the element type or the primitive a wrapper wraps, and give back each sample value it reads
/// (<see cref="Keeps"/>). That accepts <c>v =&gt; v.ToUniversalTime()</c> and a wrapper's <c>v =&gt; v.Value</c>, without
/// which no wrapper column could be compared with a set of its own type.
/// </para>
/// <para>
/// Samples show that a converter changes values, never that it does not: one that changes only a value outside them
/// passes. What a converter of the consumer's own writes as another type is refused without asking, also where the
/// cast would read it back: PostgreSQL reads text by the session's <c>DateStyle</c> and <c>TimeZone</c>.
/// </para>
/// </remarks>
internal static class ConvertedElement
{
    /// <summary>The stored values a converter is asked to read, by their type. A satellite adds its own types.</summary>
    private static readonly ConcurrentDictionary<Type, object[]> Samples = new()
    {
        [typeof(short)]          = [(short)1, (short)2, (short)10, (short)250, (short)-3],
        [typeof(int)]            = [1, 2, 10, 250, 100_000, -3],
        [typeof(long)]           = [1L, 2L, 10L, 250L, 100_000L, -3L],
        [typeof(decimal)]        = [1m, 2.5m, 10m, 250m, 100_000m, -3m],
        [typeof(double)]         = [1d, 2.5d, 10d, 250d, 100_000d, -3d],
        [typeof(float)]          = [1f, 2.5f, 10f, 250f, 100_000f, -3f],
        // Four letters and "QUJD" are Base64, so a converter that decodes reads them as something else.
        [typeof(string)]         = ["a", "Ab", "abcd", "QUJD", "1", "user@example.com"],
        [typeof(Guid)]           = [new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"), new Guid("7c9e6679-7425-40de-944b-e07fc1f90ae7")],
        [typeof(DateOnly)]       = [new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 1), new DateOnly(2024, 2, 29)],
        [typeof(TimeOnly)]       = [new TimeOnly(1, 2, 3), new TimeOnly(13, 30)],
        [typeof(DateTime)]       = [new DateTime(2026, 1, 1, 1, 2, 3), new DateTime(2026, 7, 1, 13, 30, 0)],
        [typeof(DateTimeOffset)] = [new DateTimeOffset(2026, 1, 1, 1, 2, 3, TimeSpan.Zero), new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero)]
    };

    private static readonly HashSet<Type> ValueKeeping =
    [
        typeof(CastingConverter<,>),
        typeof(NumberToStringConverter<>),
        typeof(GuidToStringConverter),
        typeof(StringToGuidConverter),
        typeof(DateOnlyToStringConverter),
        typeof(TimeOnlyToStringConverter),
        typeof(DateTimeToStringConverter),
        typeof(DateTimeOffsetToStringConverter)
    ];

    /// <summary>Adds sample values of types this package does not reference. Called before any query is translated.</summary>
    public static void RegisterSamples<T>(params T[] values) where T : notnull
    {
        Samples[typeof(T)] = [.. values.Cast<object>()];
    }

    /// <summary>
    /// <paramref name="operand"/>, or an <see cref="InvalidOperationException"/> naming its column when its converter
    /// changes the value. <paramref name="element"/> is the mapping the range or set holds an element with.
    /// </summary>
    public static SqlExpression Require(SqlExpression operand, RelationalTypeMapping? element)
    {
        Check(operand, element);

        // (double)r.Amount: the cast has a mapping of its own, and what it casts is still the stored value.
        for (var inner = operand; inner is SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast;)
        {
            inner = cast.Operand;
            if (inner.TypeMapping?.Converter is { } converter && Samples.ContainsKey(Underlying(converter.ModelClrType)))
                Check(inner, null);
        }

        return operand;
    }

    private static void Check(SqlExpression operand, RelationalTypeMapping? element)
    {
        if (operand.TypeMapping is not { Converter: { } converter } mapping || IsOwn(mapping) || BuiltIn(converter) || Keeps(converter, element))
            return;

        throw new InvalidOperationException(
            $"{Name(operand, converter)} is stored through a value converter from {converter.ModelClrType.Name} to {converter.ProviderClrType.Name} that "
          + "does not keep the value as the range or set holds it. The database would compare what the column stores, where memory compares "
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
    /// Whether <paramref name="converter"/> stores the type an element is stored as and reads each sample as itself, seen
    /// through the library's own converter where the element is not its own primitive (a wrapper, a <c>YearMonth</c>).
    /// </summary>
    private static bool Keeps(ValueConverter converter, RelationalTypeMapping? element)
    {
        var own    = element?.Converter;
        var stored = Underlying(converter.ProviderClrType);
        if (stored != Underlying(own?.ProviderClrType ?? element?.ClrType ?? converter.ModelClrType)) return false;

        if (!Samples.TryGetValue(stored, out var samples)) return true;

        var read = false;
        foreach (var sample in samples)
        {
            object? back;
            try
            {
                // A value the library itself does not keep, such as a day that is not the first of its month, says nothing.
                if (own is not null && !sample.Equals(own.ConvertToProvider(own.ConvertFromProvider(sample)))) continue;
                var loaded = converter.ConvertFromProvider(sample);
                back = own is null ? loaded : own.ConvertToProvider(loaded);
            }
            catch (Exception)
            {
                continue; // The converter, or the type it makes, does not take this value.
            }

            if (!sample.Equals(back)) return false;
            read = true;
        }

        // A wrapper may reject every sample. A plain element has nothing to reject: a converter that reads none decodes.
        return read || Underlying(converter.ModelClrType) != stored;
    }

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
