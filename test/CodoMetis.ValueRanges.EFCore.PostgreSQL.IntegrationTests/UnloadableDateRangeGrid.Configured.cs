using System.Reflection;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The carriers as a product rather than a list, so one nobody thought of is a cell: what the property holds (a range or a
/// range set of each date type), in what (alone, an array, a <see cref="List{T}"/>) and how the model configures it (by
/// convention, through <c>Property</c>, or as a type of the consumer's own behind a value converter).
/// </summary>
/// <remarks>
/// EF Core describes the same array in two ways: a primitive collection, found by convention, has an element type, and one
/// configured with <c>Property</c> has none, only its mapping's. Each cell asks the question of the rest of the grid.
/// </remarks>
internal static partial class UnloadableDateRangeGrid
{
    private static readonly Type[] Held =
        [typeof(DateRange), typeof(DateRangeSet), typeof(LocalDateRange), typeof(LocalDateRangeSet), typeof(YearMonthRange), typeof(YearMonthRangeSet)];

    private static readonly Type[] Carried = [.. Held.SelectMany(type => new[] { type, type.MakeArrayType(), typeof(List<>).MakeGenericType(type) })];

    /// <summary>
    /// Whether EF Core maps a type converted to <paramref name="type"/> inside a JSON document: not one converted to an array or a
    /// list, which it refuses when it builds the model, so there is nothing to write.
    /// </summary>
    private static bool ConvertsInADocument(Type type)
        => !type.IsArray && !type.IsGenericType;

    private static string TableOf(Type type) => $"unloadable_{(type.IsArray ? type.GetElementType()!.Name + "_array" : type.IsGenericType ? type.GetGenericArguments()[0].Name + "_list" : type.Name)}".ToLowerInvariant();

    private static MethodInfo Generic(string name, Type type)
        => typeof(UnloadableDateRangeGrid).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);

    private static async Task<(int Cells, int Refused, List<string> Disagreements)> Configured(string connectionString)
    {
        var (cells, refused, disagreements) = (0, 0, new List<string>());
        foreach (var type in Carried)
        {
            var part = await (Task<(int, int, List<string>)>)Generic(nameof(ConfiguredAs), type).Invoke(null, [connectionString])!;
            (cells, refused) = (cells + part.Item1, refused + part.Item2);
            disagreements.AddRange(part.Item3);
        }

        return (cells, refused, disagreements);
    }

    private static async Task<(int, int, List<string>)> ConfiguredAs<T>(string connectionString)
        where T : class
    {
        var name = TableOf(typeof(T))["unloadable_".Length..];
        var grid = new Cells<ConfiguredRow<T>>(connectionString, TableOf(typeof(T)), pairs => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)));

        await using var context = new GridContext(connectionString);
        var storeType = context.Model.FindEntityType(typeof(ConfiguredRow<T>))!.FindProperty(nameof(ConfiguredRow<T>.Convention))!.GetRelationalTypeMapping().StoreType;
#pragma warning disable EF1002 // Names of this file, never input.
        await context.Database.ExecuteSqlRawAsync(
            $$"""
              DROP TABLE IF EXISTS {{TableOf(typeof(T))}};
              CREATE TABLE {{TableOf(typeof(T))}} ("Id" integer PRIMARY KEY, "Convention" {{storeType}} NOT NULL, "Configured" {{storeType}} NOT NULL, "Converted" {{storeType}} NOT NULL, "Doc" jsonb NOT NULL);
              INSERT INTO {{TableOf(typeof(T))}}
              SELECT i, v, v, v, jsonb_build_object('Convention', to_jsonb(v), 'Renamed', to_jsonb(v), 'Converted', to_jsonb(v)) FROM (SELECT '{{(storeType == "daterange" ? "empty" : "{{}}")}}'::{{storeType}} AS v) AS e, generate_series(1, 2) AS i;
              """);
#pragma warning restore EF1002

        await grid.Computed($"{name}, by convention", r => r.Convention, "Convention", storeType);
        await grid.Computed($"{name}, Property", r => r.Configured, "Configured", storeType);
        await grid.Computed($"{name}, a converter", r => r.Converted, "Converted", storeType);

        await grid.Serialized($"{name}, by convention", r => r.Doc.Convention, r => r.Convention, "Convention", "Convention", storeType);
        await grid.Serialized($"{name}, Property", r => r.Doc.Configured, r => r.Configured, "Renamed", "Configured", storeType);
        if (ConvertsInADocument(typeof(T)))
            await grid.Serialized($"{name}, a converter", r => r.Doc.Converted, r => r.Converted, "Converted", "Converted", storeType);

        await grid.Copied($"{name}, by convention", r => r.Doc.Convention, "Convention", storeType);
        await grid.Copied($"{name}, Property", r => r.Doc.Configured, "Renamed", storeType);
        if (ConvertsInADocument(typeof(T)))
            await grid.Copied($"{name}, a converter", r => r.Doc.Converted, "Converted", storeType);

        var values = ValuesOf<T>();
        await grid.Passed($"{name}, by convention", r => r.Convention, (r, v) => r.Convention = v, "Convention", values);
        await grid.Passed($"{name}, Property", r => r.Configured, (r, v) => r.Configured = v, "Configured", values);
        await grid.Passed($"{name}, a converter", r => r.Converted, (r, v) => r.Converted = v, "Converted", values.Select(v => new Own<T>(v)));

        return (grid.Count, grid.Refused, grid.Disagreements);
    }

    /// <summary>A range at each end of its type, alone or as the last of two in a set or a list.</summary>
    private static IEnumerable<T> ValuesOf<T>()
    {
        var type  = typeof(T);
        var item  = type.IsArray ? type.GetElementType()! : type.IsGenericType ? type.GetGenericArguments()[0] : type;
        var items = item == typeof(DateRange)         ? Ends<DateRange, DateOnly>(DateOnly.MinValue, new DateOnly(2026, 1, 1), DateOnly.MaxValue)
                  : item == typeof(DateRangeSet)      ? Ends<DateRange, DateOnly>(DateOnly.MinValue, new DateOnly(2026, 1, 1), DateOnly.MaxValue).Select(v => DateRangeSet.From([v]))
                  : item == typeof(LocalDateRange)    ? Ends<LocalDateRange, LocalDate>(new LocalDate(1, 1, 1), new LocalDate(2026, 1, 1), LocalDate.MaxIsoValue)
                  : item == typeof(LocalDateRangeSet) ? Ends<LocalDateRange, LocalDate>(new LocalDate(1, 1, 1), new LocalDate(2026, 1, 1), LocalDate.MaxIsoValue).Select(v => LocalDateRangeSet.From([v]))
                  : item == typeof(YearMonthRange)    ? Ends<YearMonthRange, YearMonth>(new YearMonth(1, 1), new YearMonth(2026, 1), new YearMonth(9999, 12))
                  : Ends<YearMonthRange, YearMonth>(new YearMonth(1, 1), new YearMonth(2026, 1), new YearMonth(9999, 12)).Select(v => YearMonthRangeSet.From([v])).Cast<object>();

        foreach (var value in items)
        {
            if (item == type)
            {
                yield return (T)value;
                continue;
            }

            var array = Array.CreateInstance(item, 1);
            array.SetValue(value, 0);
            yield return (T)(type.IsArray ? array : Activator.CreateInstance(type, array)!);
        }
    }

    private static IEnumerable<TRange> Ends<TRange, T>(T first, T between, T last)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        =>
        [
            TRange.Empty, TRange.Infinite, TRange.CreateFinite(first, between, true, true), TRange.CreateFinite(between, last, true, true),
            TRange.CreateFinite(between, last, true, false), TRange.CreateUnboundedStart(last, true), TRange.CreateUnboundedEnd(last, true), TRange.CreateFinite(last, last, true, true)
        ];

    private static void MapConfigured(ModelBuilder modelBuilder)
    {
        foreach (var type in Carried) Generic(nameof(Map), type).Invoke(null, [modelBuilder]);
    }

    private static void Map<T>(ModelBuilder modelBuilder)
        where T : class
        => modelBuilder.Entity<ConfiguredRow<T>>(row =>
        {
            row.ToTable(TableOf(typeof(T)));
            row.Property(r => r.Id).ValueGeneratedNever();
            row.Property(r => r.Configured).HasColumnName("Configured");
            row.Property(r => r.Converted).HasConversion(v => v.Value, v => new Own<T>(v));
            row.ComplexProperty(r => r.Doc, doc =>
            {
                doc.ToJson();
                doc.Property(d => d.Configured).HasJsonPropertyName("Renamed");
                if (ConvertsInADocument(typeof(T))) doc.Property(d => d.Converted).HasConversion(v => v.Value, v => new Own<T>(v));
                else doc.Ignore(d => d.Converted);
            });
        });

    public interface IOwn
    {
        object Held { get; }
    }

    /// <summary>The consumer's own type, stored as the library's, or as a list of it.</summary>
    public sealed record Own<T>(T Value) : IOwn
        where T : class
    {
        public object Held => Value;
    }

    public sealed class ConfiguredRow<T> : IGridRow
        where T : class
    {
        public int Id { get; set; }
        public T Convention { get; set; } = null!;
        public T Configured { get; set; } = null!;
        public Own<T> Converted { get; set; } = null!;
        public ConfiguredDocument<T> Doc { get; set; } = null!;
    }

    public sealed class ConfiguredDocument<T>
        where T : class
    {
        public T Convention { get; set; } = null!;
        public T Configured { get; set; } = null!;
        public Own<T> Converted { get; set; } = null!;
    }
}
