using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
// The subquery over unnest is built from EF Core's SelectExpression constructor and Npgsql's
// PgUnnestExpression, both internal (EF1001), as MultirangeCount builds its own. Acknowledged here.
#pragma warning disable EF1001

/// <summary>
/// Builds a question asked of a set's elements on the final SQL tree (#95):
/// <c>EXISTS (SELECT 1 FROM unnest(x) AS veN(x) WHERE veN.x IS NOT NULL AND predicate)</c> and
/// <c>(SELECT count(DISTINCT veN.x)::integer FROM unnest(x) AS veN(x) WHERE …)</c>.
/// </summary>
/// <remarks>
/// <para>
/// A translator has no alias manager, and EF Core's alias pass reads every alias as one letter and a
/// number, so <see cref="SetElementTranslator"/> emits placeholders and this runs after that pass, from the
/// decorated processor (<see cref="ValueRangesParameterBasedSqlProcessorFactory"/>), as
/// <see cref="MultirangeCount"/> does. The <c>veN</c> aliases collide with neither EF Core's, the guard's
/// <c>vrN</c> nor <see cref="MultirangeCount"/>'s <c>vcN</c>.
/// </para>
/// <para>
/// Each question names its element by depth: its predicate's <see cref="ElementPlaceholder"/> of the same
/// depth becomes <c>veN.x</c>, and a question nested in the predicate, one level deeper, is built in turn.
/// A NULL element another tool stored is skipped, as the read would refuse it, and <c>Count</c> counts each
/// element once, as the set it loads as holds it once: a row another tool wrote with duplicates answers
/// as memory does. Equality of the store type is the canonical comparer's for every family (a text family
/// is compared under a deterministic collation, which compares bytes, #483), so <c>DISTINCT</c> folds what
/// the canonical form folds.
/// </para>
/// <para>
/// It fails closed: without the decorated processor the placeholders reach PostgreSQL, which rejects
/// functions it does not have.
/// </para>
/// </remarks>
internal static class SetElementSubquery
{
    /// <summary>The element a question is asked of, until <see cref="Expand"/> names its column.</summary>
    public const string ElementPlaceholder = "valueranges_set_element_without_sql_guard";

    /// <summary><c>Any</c> (and <c>All</c>, negated around it) until <see cref="Expand"/> builds it.</summary>
    public const string ExistsPlaceholder = "valueranges_set_elements_exist_without_sql_guard";

    /// <summary><c>Count</c> until <see cref="Expand"/> builds it.</summary>
    public const string CountPlaceholder = "valueranges_set_elements_count_without_sql_guard";

    /// <summary>The query, update or delete with every question built as its subquery.</summary>
    public static Expression Expand(
        Expression queryExpression, ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
        => new Expander(sqlExpressionFactory, typeMappingSource).Visit(queryExpression);

    private sealed class Expander(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
        : ExpressionVisitor
    {
        private int _aliases;

        protected override Expression VisitExtension(Expression node)
        {
            // An element outside its question: EF Core split a question it could not translate whole, and
            // projected the element on its own to finish the rest in memory, which cannot work.
            if (node is SqlFunctionExpression { Name: ElementPlaceholder })
                throw new InvalidOperationException(SetElements.UntranslatedMessage);

            if (node is not SqlFunctionExpression { Name: ExistsPlaceholder or CountPlaceholder, Arguments: [var set, SqlConstantExpression { Value: int depth }, var predicate] } placeholder)
                return base.VisitExtension(node);

            if (!SetElementSource.TryResolve(set.Type, typeMappingSource, out var source))
                throw new InvalidOperationException($"{placeholder.Name} over {set.Type} has no set definition.");

            var alias = "ve" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var x     = new ColumnExpression("x", alias, source.ElementClrType, source.ElementTypeMapping, nullable: !source.IsRangeSet);

            var named  = new ElementNamer(depth, x).Visit(predicate);
            // An array another tool wrote may hold a NULL element, which the read would refuse; a multirange
            // holds none.
            SqlExpression? filter = named is SqlConstantExpression { Value: true } ? null : (SqlExpression)named;
            if (!source.IsRangeSet)
                filter = filter is null ? sqlExpressionFactory.IsNotNull(x) : sqlExpressionFactory.AndAlso(sqlExpressionFactory.IsNotNull(x), filter);
            var where = filter is null ? null : (SqlExpression)Visit(filter);

            var unnested = (SqlExpression)Visit(set);

            SqlExpression projection = placeholder.Name == ExistsPlaceholder
                ? new SqlConstantExpression(1, typeMappingSource.FindMapping(typeof(int)))
                : sqlExpressionFactory.Convert(
                    sqlExpressionFactory.Function(
                        "count", [sqlExpressionFactory.Fragment(source.IsRangeSet ? "*" : $"DISTINCT {alias}.{x.Name}")], nullable: false,
                        argumentsPropagateNullability: [false], typeof(long)),
                    typeof(int), placeholder.TypeMapping);

            var select = new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression(alias, unnested, x.Name, withOrdinality: false)],
                predicate: where,
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(projection, "")],
                distinct: false,
                orderings: [],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());

            return placeholder.Name == ExistsPlaceholder
                       ? new ExistsExpression(select, placeholder.TypeMapping)
                       : new ScalarSubqueryExpression(select);
        }
    }

    /// <summary>Names the element placeholders of one depth as the question's column.</summary>
    private sealed class ElementNamer(int depth, ColumnExpression column) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: ElementPlaceholder, Arguments: [SqlConstantExpression { Value: int level }] } && level == depth
                   ? column
                   : base.VisitExtension(node);
    }
}
