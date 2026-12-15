using System.Linq.Expressions;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>
/// The C# a migration or its snapshot writes for a value of the provider's range type,
/// <c>new NpgsqlRange&lt;T&gt;(…)</c>, which is what a default value or a seed is scaffolded as when
/// the column's mapping is this package's (#858). Npgsql writes it for its own range mappings; a custom
/// range has none of them, and EF Core refuses to scaffold a literal no mapping can write.
/// </summary>
internal static class ProviderRangeCodeLiteral
{
    /// <summary>The expression that builds <paramref name="range"/>.</summary>
    public static Expression Range<T>(NpgsqlRange<T> range)
        where T : struct
    {
        if (range.IsEmpty)
            return Expression.Property(null, typeof(NpgsqlRange<T>).GetProperty(nameof(NpgsqlRange<>.Empty), typeof(NpgsqlRange<T>))!);

        // An infinite bound holds no value: its slot is the default, as the constructor takes it.
        var constructor = typeof(NpgsqlRange<T>).GetConstructor([typeof(T), typeof(bool), typeof(bool), typeof(T), typeof(bool), typeof(bool)])!;
        return Expression.New(
            constructor,
            Expression.Constant(range.LowerBoundInfinite ? default : range.LowerBound, typeof(T)),
            Expression.Constant(range.LowerBoundIsInclusive),
            Expression.Constant(range.LowerBoundInfinite),
            Expression.Constant(range.UpperBoundInfinite ? default : range.UpperBound, typeof(T)),
            Expression.Constant(range.UpperBoundIsInclusive),
            Expression.Constant(range.UpperBoundInfinite));
    }

    /// <summary>The expression that builds the array of <paramref name="ranges"/>.</summary>
    public static Expression Ranges<T>(NpgsqlRange<T>[] ranges)
        where T : struct
        => Expression.NewArrayInit(typeof(NpgsqlRange<T>), ranges.Select(Range));
}
