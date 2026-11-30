using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Gives the ordering column of the query root EF Core writes for a captured collection that expanded
/// to no rows the integer type it has when the collection has elements.
/// </summary>
/// <remarks>
/// <para>
/// A captured collection of value sets, or of ranges, is sent one parameter per element
/// (<see cref="ValueRangesQueryExpressionInterceptor"/>), so <c>Any</c> or <c>Count</c> over it reads
/// the elements from <c>VALUES (@p1), (@p2), …</c>. EF Core expands that parameter into rows in its
/// parameter-based processing, one row per element; for an empty collection that is zero rows. In
/// memory the same <c>Any</c> is <see langword="false"/> and the same <c>Count</c> is <c>0</c>
/// (issue #137).
/// </para>
/// <para>
/// EF Core 10.0.0 and 10.0.1 refused a <c>VALUES</c> with no rows in the SQL generator ("Empty
/// collections are not supported as inline query roots"), and against those this gave the
/// <c>SELECT</c> holding it one row of typed <c>NULL</c>s under <c>WHERE FALSE</c>. EF Core 11 (and
/// EF Core 10.0.2, dotnet/efcore#37216) replaces the empty <c>VALUES</c> itself, in its nullability processing, with
/// <c>(SELECT NULL AS "Value" WHERE FALSE) AS w</c> — but the <c>NULL</c> is bare: Npgsql writes a
/// null constant without its type, PostgreSQL types a bare <c>NULL</c> as <c>text</c>, and
/// <c>w."Value" &amp;&amp; b."Seats"</c> then failed on the server with <c>42883</c>, "operator does
/// not exist: text &amp;&amp; int4range" (#290). Since #327 the plugin's range, range set and value set
/// mappings write a <c>NULL</c> constant typed themselves, <c>NULL::int4range</c>, wherever EF Core puts
/// one, so the value column needs nothing here. EF Core types its <c>_ord</c> ordering column with the
/// element's mapping too, which would make it <c>NULL::int4range</c>, so that one becomes <c>0</c>, the
/// integer it is when the list has elements (#319). Every consumer of
/// the subquery then answers for an empty table: <c>EXISTS</c> is false, <c>count(*)</c> is 0,
/// <c>NOT EXISTS</c> (<c>All</c>) is true, an aggregate is <c>NULL</c>.
/// </para>
/// <para>
/// This runs after the provider's processing, from <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>,
/// so it sees the replacement. Only a projection whose constant is a registered range or value set
/// type is cast: a collection of some other type that a context configured for
/// <c>MultipleParameters</c> sends the same way keeps EF Core's own SQL, since the plugin did not put
/// it on this path. Nothing here depends on how the LINQ was written, only on the shape EF Core gives
/// the empty query root, and EF Core has already disabled caching of the generated SQL when it read
/// the collection, so a later execution with elements is generated again.
/// </para>
/// </remarks>
internal static class EmptyCollectionRewriter
{
    /// <summary>Types the <c>NULL</c>s of every empty query root in <paramref name="queryExpression"/>.</summary>
    public static Expression Rewrite(Expression queryExpression, ISqlExpressionFactory sqlExpressionFactory)
        => new Visitor(sqlExpressionFactory).Visit(queryExpression);

    private sealed class Visitor(ISqlExpressionFactory factory) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            // Visit once: visiting the children again for the return doubled the work at every level,
            // so a tree of depth d took 2^d visits, on every query the plugin processes (#249).
            var visited = base.VisitExtension(node);
            if (visited is not SelectExpression select || !IsEmptyRoot(select)) return visited;

            // The value columns need nothing: the plugin's mappings write their NULL typed (#327).
            // EF Core types its ordering column like the elements, though; it is an integer when the
            // list has any, so it is written as one here too (#319).
            var projections = select.Projection.Select(projection =>
                projection is { Alias: "_ord", Expression: SqlConstantExpression { Value: null } constant } && HoldsAPluginType(constant)
                    ? projection.Update(factory.ApplyDefaultTypeMapping(factory.Constant(0)))
                    : projection).ToList();

            return projections.SequenceEqual(select.Projection)
                ? select
                : select.Update(select.Tables, select.Predicate, select.GroupBy, select.Having, projections, select.Orderings, select.Offset, select.Limit);
        }

        /// <summary>EF Core's replacement for an empty <c>VALUES</c>: no table, <c>WHERE FALSE</c>, null constants projected.</summary>
        private static bool IsEmptyRoot(SelectExpression select)
            => select is { Tables: [], Predicate: SqlConstantExpression { Value: false }, Projection.Count: > 0 }
            && select.Projection.All(projection => projection.Expression is SqlConstantExpression { Value: null });

        /// <summary>Whether the constant's type is a registered range or value set type.</summary>
        private static bool HoldsAPluginType(SqlConstantExpression constant)
            => RangeTypeRegistry.TryGetByClrType(constant.Type, out _, out _) || SetTypeRegistry.TryGetByClrType(constant.Type, out _);
    }
}
