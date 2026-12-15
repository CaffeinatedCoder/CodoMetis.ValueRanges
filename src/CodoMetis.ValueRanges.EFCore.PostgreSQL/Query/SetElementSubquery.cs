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
/// <c>(SELECT count(DISTINCT veN.x)::integer FROM unnest(x) AS veN(x) WHERE …)</c>, without the cast for <c>LongCount</c>.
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
/// the canonical form folds. Where two equal values can read differently (a decimal's scale, a float's
/// <c>-0</c>), the question is asked of the first copy of each only, which is the one the set loads (#743).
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

    /// <summary>A range's <c>Values()</c> as a question's set (#651), until <see cref="Expand"/> builds its series.</summary>
    public const string SeriesPlaceholder = "valueranges_range_values_without_sql_guard";

    /// <summary>A range's <c>Split(step)</c> as a question's set (#652), until <see cref="Expand"/> builds its pieces.</summary>
    public const string PiecesPlaceholder = "valueranges_range_split_without_sql_guard";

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
            if (node is SqlFunctionExpression { Name: ElementPlaceholder or SeriesPlaceholder or PiecesPlaceholder })
                throw new InvalidOperationException(SetElements.UntranslatedMessage);

            if (node is not SqlFunctionExpression { Name: ExistsPlaceholder or CountPlaceholder, Arguments: [var set, SqlConstantExpression { Value: int depth }, var predicate] } placeholder)
                return base.VisitExtension(node);

            if (!SetElementSource.TryResolve(set.Type, typeMappingSource, out var source))
                throw new InvalidOperationException($"{placeholder.Name} over {set.Type} has no set definition.");

            var alias = "ve" + (_aliases++).ToString(CultureInfo.InvariantCulture);

            // The rows, their element as the predicate reads it, and whether a count must fold repeats.
            TableExpressionBase table;
            SqlExpression element;
            var folds = false;
            SqlExpression? rows = null;
            switch (source.Kind)
            {
                case SetElementKind.Pieces:
                    if (set is not SqlFunctionExpression { Name: PiecesPlaceholder, Arguments: [var whole, var step] })
                        throw new InvalidOperationException($"{placeholder.Name} over {set.Type} has no pieces.");
                    var pieces = RangeSplit.Build((SqlExpression)Visit(whole), source.Range!, alias, typeMappingSource, (SqlExpression)Visit(step));
                    (table, element, rows) = (pieces.Table, pieces.Piece, pieces.Rows);
                    break;

                case SetElementKind.Series:
                    if (set is not SqlFunctionExpression { Name: SeriesPlaceholder, Arguments: { Count: 1 or 2 } operands })
                        throw new InvalidOperationException($"{placeholder.Name} over {set.Type} has no series.");
                    var series = RangeSeries.Build(
                        (SqlExpression)Visit(operands[0]), source.Range!, alias, typeMappingSource,
                        operands.Count == 2 ? (SqlExpression)Visit(operands[1]) : null);
                    (table, element, folds) = (series.Table, series.Value, series.HasSentinels);
                    break;

                case SetElementKind.ValueSet or SetElementKind.RangeSet:
                    var x      = new ColumnExpression("x", alias, source.ElementClrType, source.ElementTypeMapping, nullable: source.Kind == SetElementKind.ValueSet);
                    var array  = (SqlExpression)Visit(set);
                    if (source.FirstCopies)
                        array = FirstCopies(array, source);
                    (table, element, folds) = (new PgUnnestExpression(alias, array, x.Name, withOrdinality: false), x, source.Kind == SetElementKind.ValueSet);
                    break;

                default:
                    throw new InvalidOperationException($"{placeholder.Name} over {set.Type} has a source of kind {source.Kind}, which it cannot read. This is a bug in CodoMetis.ValueRanges.");
            }

            var named  = new ElementNamer(depth, element).Visit(predicate);
            // An array another tool wrote may hold a NULL element, which the read would refuse; a multirange
            // and a series hold none.
            SqlExpression? filter = named is SqlConstantExpression { Value: true } ? null : (SqlExpression)named;
            // A continuous range's series runs to where it stops, and only the boundaries before it start a piece.
            if (rows is not null)
                filter = filter is null ? rows : sqlExpressionFactory.AndAlso(rows, filter);
            if (source.Kind == SetElementKind.ValueSet)
                filter = filter is null ? sqlExpressionFactory.IsNotNull(element) : sqlExpressionFactory.AndAlso(sqlExpressionFactory.IsNotNull(element), filter);
            var where = filter is null ? null : (SqlExpression)Visit(filter);

            // count(DISTINCT …) where two rows can read as one element: repeats another tool wrote in an array,
            // or a date series' sentinel beside the extreme it stands for.
            // count is a bigint: LongCount reads it as it is, and Count as an integer (#739).
            var counted = sqlExpressionFactory.Function(
                "count", [Counted(element, folds)], nullable: false,
                argumentsPropagateNullability: [false], typeof(long), placeholder.Type == typeof(long) ? placeholder.TypeMapping : null);
            SqlExpression projection = placeholder.Name == ExistsPlaceholder
                ? new SqlConstantExpression(1, typeMappingSource.FindMapping(typeof(int)))
                : placeholder.Type == typeof(long)
                    ? counted
                    : sqlExpressionFactory.Convert(counted, typeof(int), placeholder.TypeMapping);

            var select = new SelectExpression(
                alias: null,
                tables: [table],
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

        /// <summary>
        /// <c>ARRAY((SELECT DISTINCT ON (vdN.x) vdN.x FROM unnest(set) WITH ORDINALITY AS vdN(x) WHERE vdN.x IS NOT NULL
        /// ORDER BY vdN.x, vdN.ordinality))</c>: the first copy of each value, as the set loads and as
        /// <see cref="ValueSetSqlGuard"/>'s canonical subquery keeps it. Without it a predicate that sees what equality
        /// does not, <c>v.ToString() == "1.00"</c> over a column another tool wrote <c>{1.0,1.00}</c>, matched the
        /// second copy, which the loaded set doesn't have (#743).
        /// </summary>
        private SqlExpression FirstCopies(SqlExpression array, SetElementSource source)
        {
            var alias = "vd" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var x     = new ColumnExpression("x", alias, source.ElementClrType, source.ElementTypeMapping, nullable: true);
            var test  = typeMappingSource.FindMapping(typeof(bool))!;
            var select = new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression(alias, array, x.Name, withOrdinality: true)],
                predicate: new SqlUnaryExpression(ExpressionType.NotEqual, x, typeof(bool), test),
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(new SqlFragmentExpression($"DISTINCT ON ({alias}.{x.Name}) {alias}.{x.Name}", x.Type, source.ElementTypeMapping), "")],
                distinct: false,
                orderings:
                [
                    new OrderingExpression(x, ascending: true),
                    new OrderingExpression(new ColumnExpression("ordinality", alias, typeof(long), typeMappingSource.FindMapping(typeof(long)), nullable: false), ascending: true)
                ],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());
            return new SqlFunctionExpression(
                "ARRAY", [new ScalarSubqueryExpression(select)], nullable: false, argumentsPropagateNullability: [false],
                array.Type, array.TypeMapping);
        }
    }

    /// <summary><c>count</c>'s argument: <c>*</c>, or the element with <c>DISTINCT</c> where two rows can read as one.</summary>
    private static SqlExpression Counted(SqlExpression element, bool folds)
        => !folds                                   ? new SqlFragmentExpression("*", typeof(object), null)
         : element is ColumnExpression { } column   ? new SqlFragmentExpression($"DISTINCT {column.TableAlias}.{column.Name}", typeof(object), null)
         : new DistinctExpression(element);

    /// <summary>Names the element placeholders of one depth as the question's column.</summary>
    private sealed class ElementNamer(int depth, SqlExpression column) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: ElementPlaceholder, Arguments: [SqlConstantExpression { Value: int level }] } && level == depth
                   ? column
                   : base.VisitExtension(node);
    }
}
