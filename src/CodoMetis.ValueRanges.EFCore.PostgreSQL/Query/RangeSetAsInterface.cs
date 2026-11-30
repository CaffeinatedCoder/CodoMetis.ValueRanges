using System.Linq.Expressions;
using System.Reflection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The form a range set converted to an interface it implements takes in a query once
/// <see cref="ValueRangesQueryExpressionInterceptor"/> has seen it: a call no translator knows, so the
/// column is read as the set and the conversion runs in memory (#585).
/// </summary>
/// <remarks>
/// EF Core translates a conversion to a type it has a mapping for as a cast. For
/// <c>IReadOnlyList&lt;DateRange&gt;</c> or <c>IEnumerable&lt;DateRange&gt;</c> it has one, the array
/// mapping Npgsql infers for a collection of a mapped element, so
/// <c>Select(r =&gt; (IReadOnlyList&lt;DateRange&gt;)r.BlockedDays)</c> sent
/// <c>r."BlockedDays"::daterange[]</c>, which PostgreSQL refuses (<c>42846</c>: cannot cast type
/// datemultirange to daterange[]). The set is the list of its ranges, so the conversion needs no SQL.
/// </remarks>
internal static class RangeSetAsInterface
{
    /// <summary><paramref name="set"/> as <typeparamref name="TInterface"/>.</summary>
    public static TInterface InMemory<TSet, TInterface>(TSet set) where TSet : TInterface => set;

    private static readonly MethodInfo Method = typeof(RangeSetAsInterface).GetMethod(nameof(InMemory))!;

    /// <summary><paramref name="set"/> converted to <paramref name="interfaceType"/>, as an <c>InMemory</c> call.</summary>
    public static MethodCallExpression Of(Expression set, Type interfaceType)
        => Expression.Call(Method.MakeGenericMethod(set.Type, interfaceType), set);
}
