using System.Diagnostics.CodeAnalysis;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// A set a question can be asked of (#95, #94): a value set, whose elements are its values, or a range set,
/// whose elements are its ranges. What the rewriter, the translator and the expander need to know of it.
/// </summary>
/// <param name="ElementClrType">The type of an element: the value set's element, or the range type.</param>
/// <param name="SetTypeMapping">The column's mapping.</param>
/// <param name="ElementTypeMapping">The mapping <c>unnest</c>'s column is read with.</param>
/// <param name="IsRangeSet">
/// A multirange: PostgreSQL stores it merged and sorted, without empty or NULL ranges, so its elements need
/// neither a NULL test nor <c>DISTINCT</c>. An array another tool wrote may hold NULLs and duplicates.
/// </param>
internal sealed record SetElementSource(
    Type ElementClrType, RelationalTypeMapping SetTypeMapping, RelationalTypeMapping? ElementTypeMapping, bool IsRangeSet)
{
    /// <summary>The source for a column of type <paramref name="setType"/>, when it is a registered value set or range set.</summary>
    public static bool TryResolve(
        Type setType, IRelationalTypeMappingSource typeMappingSource, [NotNullWhen(true)] out SetElementSource? source)
    {
        if (SetTypeRegistry.TryGetByClrType(setType, out var set))
        {
            source = new SetElementSource(
                set.ElementClrType, set.SetTypeMapping,
                set.ElementTypeMapping ?? typeMappingSource.FindMapping(set.ElementClrType, set.ElementStoreType),
                IsRangeSet: false);
            return true;
        }

        if (RangeTypeRegistry.TryGetByClrType(setType, out var range, out var isSet) && isSet)
        {
            source = new SetElementSource(range.RangeClrType, range.RangeSetTypeMapping, range.RangeTypeMapping, IsRangeSet: true);
            return true;
        }

        source = null;
        return false;
    }

    /// <summary>The element type of a set of type <paramref name="setType"/>, without resolving mappings.</summary>
    public static Type? ElementTypeOf(Type setType)
        => SetTypeRegistry.TryGetByClrType(setType, out var set) ? set.ElementClrType
         : RangeTypeRegistry.TryGetByClrType(setType, out var range, out var isSet) && isSet ? range.RangeClrType
         : null;
}
