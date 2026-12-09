using System.Diagnostics.CodeAnalysis;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>Where a question's elements come from.</summary>
internal enum SetElementKind
{
    /// <summary>A value set's array, read with <c>unnest</c>. It may hold NULLs and repeats another tool wrote.</summary>
    ValueSet,

    /// <summary>
    /// A range set's multirange, read with <c>unnest</c>. PostgreSQL stores it merged and sorted, without
    /// empty or NULL ranges, so it needs neither a NULL test nor <c>DISTINCT</c>.
    /// </summary>
    RangeSet,

    /// <summary>A discrete range's values, read with <c>generate_series</c> (<see cref="RangeSeries"/>, #651).</summary>
    Series,

    /// <summary>A range's pieces, <c>Split(step)</c>, one row per boundary (<see cref="RangeSplit"/>, #652).</summary>
    Pieces
}

/// <summary>
/// A set a question can be asked of (#95, #94, #651, #652): a value set, whose elements are its values, a range set,
/// whose elements are its ranges, a discrete range's <c>Values()</c>, or a range's <c>Split(step)</c>. What the translator and the expander
/// need to know of it.
/// </summary>
/// <param name="ElementClrType">The type of an element: the value set's element, the range type (of a range set or of pieces), or the range's element.</param>
/// <param name="SetTypeMapping">The column's mapping: the set's, or for a series or pieces the range's.</param>
/// <param name="ElementTypeMapping">The mapping an element is read with.</param>
/// <param name="Kind">Where the elements come from.</param>
/// <param name="Range">The range type of a series or of pieces, which builds them.</param>
/// <param name="FirstCopies">
/// Whether two equal elements of a value set can read differently (<c>1.0</c> and <c>1.00</c>, <c>-0</c> and <c>0</c>), so
/// that a question must see only the first copy of each, as the set loads (#743).
/// </param>
internal sealed record SetElementSource(
    Type ElementClrType, RelationalTypeMapping SetTypeMapping, RelationalTypeMapping? ElementTypeMapping, SetElementKind Kind,
    IRangeTypeDefinition? Range = null, bool FirstCopies = false)
{
    /// <summary>Store types whose equal values can differ: a <c>numeric</c>'s scale, a float's <c>-0</c>.</summary>
    private static bool EqualValuesDiffer(string storeType)
        => storeType.StartsWith("numeric", StringComparison.Ordinal) || storeType is "double precision" or "real";

    /// <summary>
    /// The source for a set of type <paramref name="setType"/>: a registered value set or range set, or the
    /// <see cref="SeriesOf{TRange,T}"/> of a registered range.
    /// </summary>
    public static bool TryResolve(
        Type setType, IRelationalTypeMappingSource typeMappingSource, [NotNullWhen(true)] out SetElementSource? source)
    {
        if (SetTypeRegistry.TryGetByClrType(setType, out var set))
        {
            source = new SetElementSource(
                set.ElementClrType, set.SetTypeMapping,
                set.ElementTypeMapping ?? typeMappingSource.FindMapping(set.ElementClrType, set.ElementStoreType),
                SetElementKind.ValueSet, FirstCopies: EqualValuesDiffer(set.ElementStoreType));
            return true;
        }

        if (RangeTypeRegistry.TryGetByClrType(setType, out var range, out var isSet) && isSet)
        {
            source = new SetElementSource(range.RangeClrType, range.RangeSetTypeMapping, range.RangeTypeMapping, SetElementKind.RangeSet);
            return true;
        }

        if (setType.IsGenericType && setType.GetGenericTypeDefinition() == typeof(SeriesOf<,>)
         && RangeTypeRegistry.TryGetByClrType(setType.GetGenericArguments()[0], out var discrete, out var discreteIsSet) && !discreteIsSet)
        {
            source = new SetElementSource(
                discrete.ElementClrType, discrete.RangeTypeMapping,
                discrete.ElementTypeMapping ?? typeMappingSource.FindMapping(discrete.ElementClrType, discrete.ElementStoreType),
                SetElementKind.Series, discrete);
            return true;
        }

        if (setType.IsGenericType && setType.GetGenericTypeDefinition() == typeof(PiecesOf<>)
         && RangeTypeRegistry.TryGetByClrType(setType.GetGenericArguments()[0], out var split, out var splitIsSet) && !splitIsSet)
        {
            source = new SetElementSource(split.RangeClrType, split.RangeTypeMapping, split.RangeTypeMapping, SetElementKind.Pieces, split);
            return true;
        }

        source = null;
        return false;
    }
}
