using System.Collections.Frozen;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>
/// Resolves type mappings for all range types and their <see cref="RangeSet{TRange,T}"/>
/// counterparts, by CLR type (model building) or by store type name (migrations,
/// scaffolding, <c>HasColumnType</c>).
/// </summary>
/// <remarks>
/// It also maps one pair that is not a type of this package: the provider's own type with the store
/// type of a custom range (<c>NpgsqlRange&lt;TimeOnly&gt;</c> with <c>timerange</c>, its array with
/// <c>timemultirange</c>). A migration snapshot records a property under its provider type, and when EF
/// Core builds the snapshot's model it asks for exactly that pair. Npgsql maps it for its built-in
/// ranges and knows no custom one, so without an answer here the snapshot's column had no mapping, and
/// EF Core's differ threw a <see cref="NullReferenceException"/> as soon as the snapshot was the target
/// of a diff: the Down of every <c>migrations add</c> after the first (#561). The built-in store types
/// stay the provider's.
/// </remarks>
public sealed class ValueRangesTypeMappingSourcePlugin : IRelationalTypeMappingSourcePlugin
{
    // The range and multirange types PostgreSQL ships, which Npgsql maps with NpgsqlRange<T> itself.
    private static readonly FrozenSet<string> ProviderStoreTypes = new[]
    {
        "int4range", "int8range", "numrange", "daterange", "tsrange", "tstzrange",
        "int4multirange", "int8multirange", "nummultirange", "datemultirange", "tsmultirange", "tstzmultirange"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public RelationalTypeMapping? FindMapping(in RelationalTypeMappingInfo mappingInfo)
    {
        var clrType   = mappingInfo.ClrType;
        var storeType = mappingInfo.StoreTypeName;

        if (clrType is not null)
        {
            if (!RangeTypeRegistry.TryGetByClrType(clrType, out var definition, out var isSet))
                return storeType is null ? null : FindProviderTypeMapping(clrType, storeType);

            var mapping = isSet ? definition.RangeSetTypeMapping : definition.RangeTypeMapping;

            // Honor an explicit store type only when it agrees with the CLR type;
            // a mismatch is left to other sources to resolve (or to fail meaningfully).
            return storeType is null || string.Equals(storeType, mapping.StoreType, StringComparison.OrdinalIgnoreCase)
                       ? mapping
                       : null;
        }

        return storeType is not null && RangeTypeRegistry.TryGetByStoreType(storeType, out var byStore, out var isSetStore)
                   ? isSetStore ? byStore.RangeSetTypeMapping : byStore.RangeTypeMapping
                   : null;
    }

    /// <summary>
    /// The mapping of the provider's type for a custom range or multirange store type, when
    /// <paramref name="clrType"/> is that type; <see langword="null"/> for every other pair, and for the
    /// store types the provider maps itself.
    /// </summary>
    private static RelationalTypeMapping? FindProviderTypeMapping(Type clrType, string storeType)
    {
        if (ProviderStoreTypes.Contains(storeType) || !RangeTypeRegistry.TryGetByStoreType(storeType, out var definition, out var isSet))
            return null;

        var mapping = isSet ? definition.ProviderRangeSetTypeMapping : definition.ProviderRangeTypeMapping;
        return mapping?.ClrType == clrType ? mapping : null;
    }
}