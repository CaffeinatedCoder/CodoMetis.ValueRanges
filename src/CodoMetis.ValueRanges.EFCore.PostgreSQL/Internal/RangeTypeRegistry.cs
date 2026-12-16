using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// The single place where range types are wired to PostgreSQL. The six built-in range types
/// are registered up front; satellite packages (e.g. the NodaTime companion) contribute
/// additional <see cref="RangeTypeDefinition{TRange,T,TSet}"/>s via <see cref="Register"/> at
/// options-configuration time — mappings, multirange support, and all query translations
/// follow automatically.
/// </summary>
/// <remarks>
/// Definitions are global type wirings — a range CLR type binds to the same PostgreSQL type
/// in every context — so the registry is deliberately process-wide. Registration is additive,
/// idempotent per range CLR type, and thread-safe: lookups read an immutable snapshot that is
/// atomically replaced under a lock on registration.
/// </remarks>
internal static class RangeTypeRegistry
{
    private sealed record Snapshot(
        ImmutableArray<IRangeTypeDefinition>                            Definitions,
        FrozenDictionary<Type, (IRangeTypeDefinition Definition, bool IsSet)>   ByClrType,
        FrozenDictionary<string, (IRangeTypeDefinition Definition, bool IsSet)> ByStoreType,
        FrozenDictionary<Type, IRangeTypeDefinition>                    ByElementType,
        FrozenDictionary<Type, (IRangeTypeDefinition Definition, bool IsSet)>   ByProviderClrType,
        FrozenSet<Type>                                                 AggregateDeclaringTypes
    );

    private static readonly Lock RegistrationLock = new();

    private static volatile Snapshot Current = BuildSnapshot(
        [
            new RangeTypeDefinition<Int32Range, int, Int32RangeSet>("int4range", "int4multirange", "integer"),
            new RangeTypeDefinition<Int64Range, long, Int64RangeSet>("int8range", "int8multirange", "bigint"),
            new RangeTypeDefinition<DecimalRange, decimal, DecimalRangeSet>("numrange", "nummultirange", "numeric"),

            // `float8range` is not built into PostgreSQL: the database needs
            // `CREATE TYPE float8range AS RANGE (subtype = float8)` — deliberately without a
            // subtype_diff, since float8mi overflows building a GiST index over extreme values — and
            // the Npgsql data source needs EnableUnmappedTypes(), as for `timerange` below. The range
            // holds finite numbers only, and so does every operand.
            new RangeTypeDefinition<Float64Range, double, Float64RangeSet>(
                "float8range", "float8multirange", "double precision", normalizeValue: FiniteFloat.Require),

            // `float4range` likewise: `CREATE TYPE float4range AS RANGE (subtype = float4)`. There is no
            // subtype_diff to leave out — float4mi returns real, and a diff function must return float8.
            new RangeTypeDefinition<Float32Range, float, Float32RangeSet>(
                "float4range", "float4multirange", "real", normalizeValue: FiniteFloat.Require),

            // The temporal definitions end in StoreTemporal: bounds truncated to the store's
            // microsecond and the extremes written as infinity, exactly as Npgsql sends them, so a
            // JSON document and a SQL literal carry the value a parameter would.
            // A bound reader answers an exclusive infinite bound as memory loads it, one day inside (#489).
            // Length is upper - lower in days, measured from 0001-01-03 and to an exclusive 9999-12-30: memory reads a
            // start on either of the first two days and a closed end on either of the last two as an infinity (#689).
            new RangeTypeDefinition<DateRange, DateOnly, DateRangeSet>(
                "daterange", "datemultirange", "date", infinityText: StoreTemporal.InfinityText,
                exclusiveInfinity: (DateOnly.MinValue, new DateOnly(1, 1, 2), DateOnly.MaxValue, new DateOnly(9999, 12, 30)),
                elapsedLength: new ElapsedLength(typeof(int), new DateOnly(1, 1, 3), new DateOnly(9999, 12, 30))),

            // PostgreSQL `timestamp` has no time zone: Npgsql rejects UTC-kinded values, so
            // bounds are written as wall-clock time with DateTimeKind.Unspecified.
            // Length is the interval between the bounds, measured from 0001-01-01 00:00:00.000001 up: the
            // microsecond below is DateTime.MinValue, which memory does not measure from (#662, #684). The same
            // holds for DateTimeOffsetRange.
            new RangeTypeDefinition<DateTimeRange, DateTime, DateTimeRangeSet>(
                "tsrange", "tsmultirange", "timestamp without time zone",
                value => DateTime.SpecifyKind(value, DateTimeKind.Unspecified),
                StoreTemporal.Truncate, StoreTemporal.InfinityText,
                elapsedLength: new ElapsedLength(typeof(TimeSpan), new DateTime(1, 1, 1, 0, 0, 0, 0, 1), Totals: SpanTotals.TimeSpan),
                splitStep: SplitStep.Ticks(firstValueInDatabase: true)),

            // PostgreSQL `timestamptz` stores an instant: Npgsql requires offset zero, so bounds
            // are normalized to UTC. This preserves the instant (DateTimeOffset compares by UTC ticks).
            new RangeTypeDefinition<DateTimeOffsetRange, DateTimeOffset, DateTimeOffsetRangeSet>(
                "tstzrange", "tstzmultirange", "timestamp with time zone",
                value => value.ToUniversalTime(),
                StoreTemporal.Truncate, StoreTemporal.InfinityText,
                elapsedLength: new ElapsedLength(typeof(TimeSpan), new DateTimeOffset(1, 1, 1, 0, 0, 0, 0, 1, TimeSpan.Zero), Totals: SpanTotals.TimeSpan),
                splitStep: SplitStep.Ticks(firstValueInDatabase: true)),

            // `timerange` is not built into PostgreSQL: the database needs
            // `CREATE TYPE timerange AS RANGE (subtype = time)` (e.g. via HasPostgresRange)
            // and the Npgsql data source needs EnableUnmappedTypes() to put it on the wire.
            new RangeTypeDefinition<TimeRange, TimeOnly, TimeRangeSet>(
                "timerange", "timemultirange", "time without time zone", storeValue: StoreTemporal.Truncate,
                splitStep: SplitStep.Ticks(firstValueInDatabase: true))
        ],
        [typeof(RangeAggregateExtensions)]);

    /// <summary>All registered range type definitions.</summary>
    public static IReadOnlyList<IRangeTypeDefinition> Definitions => Current.Definitions;

    /// <summary>
    /// Registers an additional range type definition. Safe to call repeatedly — a definition
    /// whose range CLR type is already registered is ignored, so satellite packages can
    /// register from their options-builder extension on every context configuration.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A different range type is already registered for the same element CLR type — the
    /// element type is the fallback lookup for operands statically typed as
    /// <c>IRange&lt;T&gt;</c>, so it must resolve unambiguously.
    /// </exception>
    /// <remarks>
    /// Definitions may share PostgreSQL store type names with earlier registrations (the
    /// NodaTime <c>LocalDateRange</c> binds to <c>daterange</c> just like <c>DateRange</c>).
    /// Lookups by CLR type are always unambiguous; lookups by store type name alone keep the
    /// first-registered owner, so the built-in types remain the default for scaffolding-style
    /// resolution.
    /// </remarks>
    public static void Register(IRangeTypeDefinition definition)
    {
        if (Current.ByClrType.ContainsKey(definition.RangeClrType)) return;

        lock (RegistrationLock)
        {
            if (Current.ByClrType.ContainsKey(definition.RangeClrType)) return;

            if (Current.ByElementType.TryGetValue(definition.ElementClrType, out var existing))
            {
                throw new InvalidOperationException(
                    $"Cannot register range type '{definition.RangeClrType}' for element type "      +
                    $"'{definition.ElementClrType}': '{existing.RangeClrType}' is already registered " +
                    "for that element type.");
            }

            Current = BuildSnapshot(
                [.. Current.Definitions, definition],
                Current.AggregateDeclaringTypes);
        }
    }

    /// <summary>
    /// Registers a static class whose <c>RangeAgg</c>/<c>RangeIntersectAgg</c> overloads the
    /// aggregate translator should recognize. The core <see cref="RangeAggregateExtensions"/>
    /// is pre-registered; satellite packages register their own per-type overload classes.
    /// Safe to call repeatedly.
    /// </summary>
    public static void RegisterAggregateExtensions(Type declaringType)
    {
        if (Current.AggregateDeclaringTypes.Contains(declaringType)) return;

        lock (RegistrationLock)
        {
            if (Current.AggregateDeclaringTypes.Contains(declaringType)) return;

            Current = BuildSnapshot(
                Current.Definitions,
                [.. Current.AggregateDeclaringTypes, declaringType]);
        }
    }

    /// <summary>
    /// Whether <paramref name="declaringType"/> hosts registered
    /// <c>RangeAgg</c>/<c>RangeIntersectAgg</c> aggregate overloads.
    /// </summary>
    public static bool IsAggregateDeclaringType(Type? declaringType)
        => declaringType is not null && Current.AggregateDeclaringTypes.Contains(declaringType);

    private static Snapshot BuildSnapshot(
        ImmutableArray<IRangeTypeDefinition> definitions,
        IEnumerable<Type>                    aggregateDeclaringTypes
    )
    {
        var byClrType = definitions
           .SelectMany(definition => new[]
                                     {
                                         KeyValuePair.Create(definition.RangeClrType,    (definition, IsSet: false)),
                                         KeyValuePair.Create(definition.RangeSetClrType, (definition, IsSet: true))
                                     })
           .ToFrozenDictionary();

        // Store type names may be shared across definitions (BCL and NodaTime types bind to
        // the same PostgreSQL types) — the first-registered definition owns the name.
        var byStoreType = definitions
           .SelectMany(definition => new[]
                                     {
                                         KeyValuePair.Create(definition.RangeStoreType,      (definition, IsSet: false)),
                                         KeyValuePair.Create(definition.MultirangeStoreType, (definition, IsSet: true))
                                     })
           .DistinctBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
           .ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        var byElementType = definitions.ToFrozenDictionary(definition => definition.ElementClrType);

        // The provider's own type a snapshot names a column by (NpgsqlRange<T>, its array); a definition
        // with none is not in it. Two definitions cannot share one: the element type is unique.
        var byProviderClrType = definitions
           .SelectMany(definition => new[]
                                     {
                                         (Mapping: definition.ProviderRangeTypeMapping,    Definition: definition, IsSet: false),
                                         (Mapping: definition.ProviderRangeSetTypeMapping, Definition: definition, IsSet: true)
                                     })
           .Where(entry => entry.Mapping is not null)
           .DistinctBy(entry => entry.Mapping!.ClrType)
           .ToFrozenDictionary(entry => entry.Mapping!.ClrType, entry => (entry.Definition, entry.IsSet));

        return new Snapshot(
            definitions,
            byClrType,
            byStoreType,
            byElementType,
            byProviderClrType,
            aggregateDeclaringTypes.ToFrozenSet());
    }

    /// <summary>
    /// Looks up a definition by range or set CLR type;
    /// <paramref name="isSet"/> tells which of the two matched.
    /// </summary>
    public static bool TryGetByClrType(
        Type                                          clrType,
        [NotNullWhen(true)] out IRangeTypeDefinition? definition,
        out                     bool                  isSet
    )
    {
        if (Current.ByClrType.TryGetValue(clrType, out var entry))
        {
            (definition, isSet) = entry;
            return true;
        }

        (definition, isSet) = (null, false);
        return false;
    }

    /// <summary>
    /// The definition a range set member belongs to, by the type that declares it: a registered set type
    /// (<c>Int32RangeSet.Union</c>), or one of the set interfaces closed over a registered type
    /// (<c>IRangeSet&lt;Int32Range, int&gt;.Contains</c>, <c>IRangeSetOperations&lt;Int32RangeSet&gt;.Union</c>),
    /// which is what a query written in code generic over the set calls.
    /// </summary>
    public static bool TryGetBySetMember(Type? declaringType, [NotNullWhen(true)] out IRangeTypeDefinition? definition)
    {
        definition = null;
        if (declaringType is null) return false;

        if (TryGetByClrType(declaringType, out definition, out var isSet)) return isSet;

        if (declaringType is not { IsInterface: true, IsGenericType: true }) return false;

        var open     = declaringType.GetGenericTypeDefinition();
        var argument = declaringType.GetGenericArguments()[0];

        // IRangeSet<TRange, T> names the range; the other two name the set.
        if (open == typeof(IRangeSet<,>))
            return TryGetByClrType(argument, out definition, out isSet) && !isSet;

        if (open == typeof(IRangeSetOperations<>) || open == typeof(IRangeSetFactory<,,>))
            return TryGetByClrType(argument, out definition, out isSet) && isSet;

        return false;
    }

    /// <summary>
    /// Looks up a definition by PostgreSQL store type name (range or multirange);
    /// <paramref name="isSet"/> tells which of the two matched. When several definitions
    /// share a store type name, the first-registered one is returned.
    /// </summary>
    public static bool TryGetByStoreType(
        string                                        storeType,
        [NotNullWhen(true)] out IRangeTypeDefinition? definition,
        out                     bool                  isSet
    )
    {
        if (Current.ByStoreType.TryGetValue(storeType, out var entry))
        {
            (definition, isSet) = entry;
            return true;
        }

        (definition, isSet) = (null, false);
        return false;
    }

    /// <summary>
    /// Looks up a definition by the provider's own type a migration snapshot records its columns as
    /// (<c>NpgsqlRange&lt;T&gt;</c>, or its array for the set); <paramref name="isSet"/> tells which matched.
    /// </summary>
    public static bool TryGetByProviderClrType(
        Type                                          clrType,
        [NotNullWhen(true)] out IRangeTypeDefinition? definition,
        out                     bool                  isSet
    )
    {
        if (Current.ByProviderClrType.TryGetValue(clrType, out var entry))
        {
            (definition, isSet) = entry;
            return true;
        }

        (definition, isSet) = (null, false);
        return false;
    }

    /// <summary>
    /// Looks up a definition by range element type — the fallback when an expression is
    /// statically typed as <c>IRange&lt;T&gt;</c> and only <c>T</c> is known.
    /// </summary>
    public static bool TryGetByElementType(Type elementType, [NotNullWhen(true)] out IRangeTypeDefinition? definition)
        => Current.ByElementType.TryGetValue(elementType, out definition);
}
