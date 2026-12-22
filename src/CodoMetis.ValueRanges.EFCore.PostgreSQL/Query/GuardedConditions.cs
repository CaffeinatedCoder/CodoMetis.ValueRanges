using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

#pragma warning disable EF1001 // the nodes Npgsql builds, as in DecimalConversion

/// <summary>
/// Keeps a condition in front of the one it guards, after <see cref="DecimalConversion"/> made it dear (#1074).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL runs the conditions of a filter by their estimated cost, whatever order they are written in. In
/// <c>r.Prices.Contains((decimal)r.Weight) &amp;&amp; r.Total / r.Count &gt; 1m</c> the cast cost as little as the division and ran
/// first. The exact conversion costs a hundred times that, so the division runs first and raises for the rows the range excluded.
/// The second condition becomes <c>CASE WHEN &lt;guard&gt; THEN &lt;condition&gt; ELSE FALSE END</c>, which PostgreSQL runs in that
/// order. The guard also stays where it was, so its index is used.
/// </para>
/// <para>
/// <b>Which condition guards which.</b> A converted one that can't raise guards every condition that can. One that can raise guards
/// what is written after it, as in memory. It also guards one written before it that is not converted, where PostgreSQL ran it first
/// for its lower cost: such a query answered, and still does.
/// </para>
/// <para>
/// <b>A guard that may answer anew is written once.</b> One that holds <c>random()</c> or a function of the consumer's own stands
/// only in the CASE, and what it guards follows it there: <c>CASE WHEN &lt;guard&gt; THEN &lt;one&gt; AND &lt;other&gt; ELSE FALSE END</c>.
/// </para>
/// <para>
/// <b>Only a filter needs it:</b> the conditions joined by AND at the top of a WHERE, a HAVING or a join. False and NULL are the same
/// there. Below an OR, a NOT or in a projection PostgreSQL keeps the written order.
/// </para>
/// </remarks>
internal sealed class GuardedConditions(IRelationalTypeMappingSource mappings)
{
    private readonly RelationalTypeMapping _bool = mappings.FindMapping(typeof(bool))!;

    /// <summary>The queries a converted condition filters, itself or a derived table in it: a condition from outside must not get in.</summary>
    private readonly HashSet<TableExpressionBase> _filtered = new(ReferenceEqualityComparer.Instance);

    /// <summary>What each condition was, by what became of it.</summary>
    private readonly Dictionary<SqlExpression, Condition> _known = new(ReferenceEqualityComparer.Instance);

    /// <summary>One condition of a filter: before the conversion, and after it.</summary>
    private sealed record Condition(SqlExpression Before, SqlExpression After, int Position, bool IsGrouped)
    {
        public bool IsConverted { get; } = !ReferenceEquals(Before, After);

        /// <summary>Whether running it for a row the guard excludes can raise.</summary>
        public bool CanRaise { get; } = !Harmless.Is(Before);

        /// <summary>An <c>EXISTS</c> or <c>IN</c> that PostgreSQL makes a join, which runs after the filters. A HAVING keeps it.</summary>
        public bool IsJoin { get; } = !IsGrouped && (Before is SqlUnaryExpression { OperatorType: ExpressionType.Not, Operand: var denied } ? denied : Before) is ExistsExpression or InExpression { Subquery: not null };

        public int Cost { get; } = Costs.Of(Before);

        public HashSet<string> Tables { get; } = Sources.Of(Before);

        /// <summary>Whether it can stand in a CASE and in front of it: it gives the same answer both times.</summary>
        public bool IsRepeatable { get; } = DecimalConversion.IsRepeatable(Before);

        /// <summary>
        /// Whether it stands in front of <paramref name="other"/>. One with a query in it was dearer than any other, so it ran
        /// last and isn't written twice. The cost of a function of the consumer's own is taken for the default, the highest.
        /// </summary>
        public bool Guards(Condition other)
            => this != other && IsConverted && (Cost < Costs.Query || other.Cost >= Costs.Query) && (!CanRaise || Position < other.Position || !other.IsConverted && Cost < other.Cost);
    }

    /// <summary><paramref name="after"/>, the converted <paramref name="before"/>, with each guard in front of what it guards.</summary>
    public SelectExpression Of(SelectExpression before, SelectExpression after)
    {
        // The rows of an inner join pass its condition and the WHERE alike, so PostgreSQL runs both together. Where a right join adds
        // rows they don't, so each stands alone.
        var together = !after.Tables.Any(table => table is not (InnerJoinExpression or LeftJoinExpression or CrossJoinExpression or CrossApplyExpression or OuterApplyExpression) && table is JoinExpressionBase);
        var filters  = new List<List<Condition>> { new() };
        var joined   = new List<Condition>?[after.Tables.Count];
        for (var i = 0; i < after.Tables.Count; i++)
        {
            if (after.Tables[i] is not PredicateJoinExpressionBase join || before.Tables[i] is not PredicateJoinExpressionBase original) continue;
            if (!together || join is not InnerJoinExpression) filters.Add([]);
            joined[i] = Split(original.JoinPredicate, join.JoinPredicate, together && join is InnerJoinExpression ? filters[0] : filters[^1], false);
        }

        var where  = after.Predicate is null ? null : Split(before.Predicate!, after.Predicate, filters[0], false);
        var groups = new List<Condition>();
        var having = after.Having is null ? null : Split(before.Having!, after.Having, groups, true);

        var conditions = filters.SelectMany(filter => filter).Concat(groups).ToList();
        var raises     = conditions.Any(condition => condition.CanRaise);
        if (!conditions.Any(condition => condition.IsConverted) && !after.Tables.Any(IsFiltered))
        {
            foreach (var condition in conditions) _known[condition.After] = condition;
            return after;
        }

        var following  = filters.Append(groups).SelectMany(Following).ToDictionary(pair => pair.Key, pair => pair.Value);
        var tables     = after.Tables.Select((table, index) =>
        {
            if (raises) table = Fenced(table);
            return joined[index] is { } own && table is PredicateJoinExpressionBase join ? join.Update(join.Table, Joined(own, filters.First(filter => filter.Contains(own[0])), following) ?? new SqlConstantExpression(true, typeof(bool), _bool)) : table;
        }).ToList();

        var result = after.Update(
            tables, Joined(where, filters[0], following), [.. after.GroupBy], Joined(having, groups, following), [.. after.Projection], [.. after.Orderings], after.Offset, after.Limit);
        if (conditions.Any(condition => condition.IsConverted) || tables.Any(IsFiltered)) _filtered.Add(result);
        return result;
    }

    private List<Condition> Split(SqlExpression before, SqlExpression after, List<Condition> filter, bool isGrouped)
    {
        var own = new List<Condition>();
        Add(before, after);
        filter.AddRange(own);
        return own;

        void Add(SqlExpression one, SqlExpression other)
        {
            if (one is SqlBinaryExpression { OperatorType: ExpressionType.AndAlso } first && other is SqlBinaryExpression { OperatorType: ExpressionType.AndAlso } second)
            {
                Add(first.Left, second.Left);
                Add(first.Right, second.Right);
            }
            else own.Add(new Condition(one, other, filter.Count + own.Count, isGrouped));
        }
    }

    /// <summary>
    /// The conditions that follow a guard written once, by that guard: all it guards, in the order
    /// they are written. A condition over more tables runs after it anyway, once they are joined.
    /// </summary>
    private static IEnumerable<KeyValuePair<Condition, List<Condition>>> Following(List<Condition> filter)
    {
        foreach (var same in filter.GroupBy(condition => condition.IsGrouped ? "" : string.Join(' ', condition.Tables.Order(StringComparer.Ordinal))))
        {
            var ordered = same.Where(condition => condition.CanRaise && !condition.IsJoin).OrderBy(condition => condition.Position).ToList();
            var first   = ordered.FirstOrDefault(condition => condition is { IsConverted: true, IsRepeatable: false });
            var behind  = ordered.Where(condition => first?.Guards(condition) == true).ToList();
            if (behind.Count > 0) yield return new(first!, behind);
        }
    }

    private SqlExpression? Joined(List<Condition>? own, List<Condition> filter, Dictionary<Condition, List<Condition>> following)
        => own?.Where(condition => !following.Values.Any(behind => behind.Contains(condition)))
               .Select(condition => following.TryGetValue(condition, out var behind) ? Behind(Guarded(condition, filter), All(behind.Select(one => Guarded(one, filter)))) : Guarded(condition, filter))
               .ToList() is { Count: > 0 } left ? All(left) : null;

    private SqlExpression All(IEnumerable<SqlExpression> conditions)
        => conditions.Aggregate((left, right) => new SqlBinaryExpression(ExpressionType.AndAlso, left, right, typeof(bool), _bool));

    private SqlExpression Guarded(Condition condition, List<Condition> filter)
    {
        // A guard over more tables ran later than the condition, once they were joined. The groups are there before any HAVING.
        var guards = filter.Where(guard => guard.Guards(condition) && (condition.IsGrouped || guard.Tables.IsSubsetOf(condition.Tables)) && guard.IsRepeatable)
                           .OrderBy(guard => guard.CanRaise).ThenBy(guard => guard.Position).ToList();
        var result = guards.Count == 0 ? condition.After
                   : !condition.CanRaise ? condition.After
                   : condition.IsJoin    ? Within(condition.After, guards)
                                         : Behind(All(guards.Select(guard => guard.After)), condition.After);
        _known[result] = condition;
        return result;
    }

    private CaseExpression Behind(SqlExpression guard, SqlExpression condition)
        => new([new CaseWhenClause(guard, condition)], new SqlConstantExpression(false, typeof(bool), _bool));

    /// <summary>
    /// <c>EXISTS</c> and <c>IN</c> become a join, and a condition inside that reads nothing but the outer row is then run beside the
    /// outer guard.
    /// </summary>
    private SqlExpression Within(SqlExpression condition, List<Condition> guards)
    {
        switch (condition)
        {
            case SqlUnaryExpression { OperatorType: ExpressionType.Not } not:
                return not.Update(Within(not.Operand, guards));
            case ExistsExpression exists when Inside(exists.Subquery) is { } inside:
                return exists.Update(inside);
            case InExpression { Subquery: { } subquery } membership when Inside(subquery) is { } inside:
                return membership.Update(membership.Item, inside);
            default:
                return condition;
        }

        SelectExpression? Inside(SelectExpression select)
        {
            if (select.Predicate is null) return null;
            var aliases = select.Tables.Select(table => Bare(table).Alias).ToHashSet();
            var found   = false;
            var inside  = Visit(select.Predicate);
            return found ? select.Update([.. select.Tables], inside, [.. select.GroupBy], select.Having, [.. select.Projection], [.. select.Orderings], select.Offset, select.Limit) : null;

            SqlExpression Visit(SqlExpression value)
            {
                if (value is SqlBinaryExpression { OperatorType: ExpressionType.AndAlso } both) return both.Update(Visit(both.Left), Visit(both.Right));
                if (!_known.TryGetValue(value, out var known) || !known.CanRaise || known.Tables.Overlaps(aliases!)) return value;
                var outer = guards.Where(guard => guard.Tables.IsSubsetOf(known.Tables)).ToList();
                if (outer.Count == 0) return value;
                found = true;
                return Behind(All(outer.Select(guard => guard.After)), value);
            }
        }
    }

    private static TableExpressionBase Bare(TableExpressionBase table) => table is JoinExpressionBase join ? join.Table : table;

    private bool IsFiltered(TableExpressionBase table)
        => Bare(table) switch
           {
               SetOperationBase set => IsFiltered(set.Source1) || IsFiltered(set.Source2),
               var query            => _filtered.Contains(query)
           };

    /// <summary>
    /// A derived table whose filter holds a guard, with <c>OFFSET 0</c>: PostgreSQL moves a condition on a <c>DISTINCT</c>, a
    /// <c>UNION</c> or a plain derived table into it, beside the guard, and not past an <c>OFFSET</c>.
    /// </summary>
    private TableExpressionBase Fenced(TableExpressionBase table)
    {
        if (!IsFiltered(table)) return table;
        switch (table)
        {
            case JoinExpressionBase join:
                return join is PredicateJoinExpressionBase predicate ? predicate.Update(Fenced(join.Table), predicate.JoinPredicate) : join.Update(Fenced(join.Table));
            case SetOperationBase set:
                return set.Update(FencedArm(set.Source1), FencedArm(set.Source2));
            case SelectExpression { Limit: null, Offset: null } select:
                return select.Update([.. select.Tables], select.Predicate, [.. select.GroupBy], select.Having, [.. select.Projection], [.. select.Orderings], new SqlConstantExpression(0, typeof(int), mappings.FindMapping(typeof(int))), null);
            default:
                return table;
        }
    }

    /// <summary>
    /// The same for one side of a set operation, <c>SELECT vg.x FROM (… OFFSET 0) AS vg</c>: EF Core writes a side without the
    /// parentheses an <c>OFFSET</c> needs there.
    /// </summary>
    private SelectExpression FencedArm(SelectExpression arm)
    {
        if (!IsFiltered(arm)) return arm;
        if (arm.Tables is [SetOperationBase inner] && !_filtered.Contains(arm)) return arm.Update([Fenced(inner)], arm.Predicate, [.. arm.GroupBy], arm.Having, [.. arm.Projection], [.. arm.Orderings], arm.Offset, arm.Limit);
        var fenced = new SelectExpression(
            "vg", [.. arm.Tables], arm.Predicate, [.. arm.GroupBy], arm.Having, [.. arm.Projection], arm.IsDistinct, [.. arm.Orderings],
            arm.Offset ?? (arm.Limit is null ? new SqlConstantExpression(0, typeof(int), mappings.FindMapping(typeof(int))) : null), arm.Limit, new SqlAliasManager());
        return DecimalSql.Select(arm.Alias, [fenced], [.. arm.Projection.Select(one => new ProjectionExpression(new ColumnExpression(one.Alias, "vg", one.Type, one.Expression.TypeMapping, nullable: true), one.Alias))]);
    }

    private static bool IsAggregate(Expression node) => node is SqlFunctionExpression { IsBuiltIn: true, Name: var name } && Aggregates.Contains(name);

    private static readonly HashSet<string> Aggregates = new(StringComparer.OrdinalIgnoreCase)
        { "sum", "avg", "min", "max", "count", "bool_and", "bool_or", "string_agg", "array_agg", "range_agg", "range_intersect_agg" };

    /// <summary>The tables a condition reads, without those of a query inside it.</summary>
    private sealed class Sources : ExpressionVisitor
    {
        private readonly HashSet<string> _read = [], _own = [];

        public static HashSet<string> Of(SqlExpression value)
        {
            var sources = new Sources();
            sources.Visit(value);
            sources._read.ExceptWith(sources._own);
            return sources._read;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column) _read.Add(column.TableAlias);
            if (node is TableExpressionBase { Alias: { } alias }) _own.Add(alias);
            return base.VisitExtension(node);
        }
    }

    /// <summary>
    /// Whether a condition raises for no row: built from columns, constants and parameters by comparisons and functions known to take
    /// every value. Any other can raise, a function of the consumer's own as well. Such a condition loses no index behind a guard:
    /// what an index on a column can answer is listed.
    /// </summary>
    private sealed class Harmless : ExpressionVisitor
    {
        private bool _is = true;

        public static bool Is(SqlExpression value)
        {
            var harmless = new Harmless();
            harmless.Visit(value);
            return harmless._is;
        }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                case ColumnExpression or SqlConstantExpression or SqlParameterExpression or SqlFragmentExpression { Sql: "*" } or TableExpression:
                    return node;

                case SqlFunctionExpression { IsBuiltIn: true, Name: var name } when IsAggregate(node) || name.StartsWith("valueranges_", StringComparison.Ordinal):
                    return node;

                case SqlFunctionExpression { IsBuiltIn: true, Name: var name } when Functions.Contains(name):
                case SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual }:
                case SqlUnaryExpression { OperatorType: ExpressionType.Not or ExpressionType.Equal or ExpressionType.NotEqual }:
                case PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps or PgExpressionType.RangeIsStrictlyLeftOf or PgExpressionType.RangeIsStrictlyRightOf or PgExpressionType.RangeDoesNotExtendLeftOf or PgExpressionType.RangeDoesNotExtendRightOf or PgExpressionType.RangeIsAdjacentTo }:
                case LikeExpression or PgILikeExpression or InExpression or CaseExpression or JsonScalarExpression or PgArrayIndexExpression or PgNewArrayExpression or PgAnyExpression or DistinctExpression:
                case ScalarSubqueryExpression or ExistsExpression or TableExpressionBase or ProjectionExpression or OrderingExpression:
                    return base.VisitExtension(node);

                case SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast when Widens(cast.Operand.Type, cast.Type):
                    return base.VisitExtension(node);

                default:
                    _is = false;
                    return node;
            }
        }

        private static bool Widens(Type from, Type to)
        {
            (from, to) = (Nullable.GetUnderlyingType(from) ?? from, Nullable.GetUnderlyingType(to) ?? to);
            return from == to || to == typeof(string) || Rank(from) > 0 && Rank(to) > Rank(from) || Rank(from) > 0 && to == typeof(decimal);
        }

        private static int Rank(Type type)
            => type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) ? 1
             : type == typeof(int)                                                   ? 2
             : type == typeof(long)                                                  ? 3
             : type == typeof(decimal)                                               ? 4
             : type == typeof(float)                                                 ? 5
             : type == typeof(double)                                                ? 6 : 0;

        private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
        {
            "coalesce", "greatest", "least", "nullif", "trunc", "floor", "ceiling", "ceil", "round", "sign", "length", "cardinality",
            "lower", "upper", "isempty", "lower_inc", "upper_inc", "lower_inf", "upper_inf"
        };
    }

    /// <summary>
    /// The cost PostgreSQL gives a condition: one for each operator, function and cast that reads a column, a hundred for one
    /// of the consumer's own, and more than all of these for a query. AND, OR, CASE and COALESCE cost nothing.
    /// </summary>
    private sealed class Costs : ExpressionVisitor
    {
        public const int Query = 10_000;

        private int _cost;

        public static int Of(SqlExpression value)
        {
            var costs = new Costs();
            costs.Visit(value);
            return costs._cost;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlExpression value and not (ColumnExpression or SqlConstantExpression or SqlParameterExpression))
            {
                if (node is ScalarSubqueryExpression or ExistsExpression or InExpression { Subquery: not null })
                {
                    _cost += Query;
                    return node;
                }

                // A value without a column is computed once, before the query runs, and an aggregate before any HAVING.
                if (Sources.Of(value).Count == 0 || IsAggregate(node)) return node;
                _cost += value switch
                {
                    SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse }                                    => 0,
                    SqlUnaryExpression { OperatorType: ExpressionType.Not or ExpressionType.Equal or ExpressionType.NotEqual } or CaseExpression => 0,
                    SqlFunctionExpression { IsBuiltIn: false }                                                                              => 100,
                    SqlFunctionExpression { Name: "COALESCE" }                                                                              => 0,
                    _                                                                                                                       => 1
                };
            }

            return base.VisitExtension(node);
        }
    }
}
