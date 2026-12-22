using System.Linq.Expressions;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

#pragma warning disable EF1001 // the nodes Npgsql builds, as in DecimalConversion

/// <summary>
/// Keeps the order in which PostgreSQL runs the conditions of a filter, after <see cref="DecimalConversion"/> converted a value in
/// one of them (#1074).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL runs the conditions on a row by their estimated cost, and two of one cost as they are written. In
/// <c>r.Prices.Contains((decimal)r.Weight) &amp;&amp; r.Total / r.Count &gt; 1m</c> the cast cost one operator, so the range excluded the rows
/// whose <c>Count</c> is zero before the division ran. The exact conversion costs sixty, and the division would run first and raise.
/// </para>
/// <para>
/// <b>So a converted value costs what it did.</b> It is computed in <c>LEFT JOIN LATERAL (SELECT …) AS vc0 ON TRUE</c>, which leaves
/// nothing in the plan: PostgreSQL pulls it up, and a filter counts a value from under an outer join as nothing. In its place stands
/// <c>numeric_uplus(vc0.x)</c>, the unary plus, once for each operator, function and cast of the value it replaces
/// (<see cref="Costs"/>). The filter then has the cost, the order, the plan and the indexes it had, wherever PostgreSQL moves it.
/// </para>
/// <para>
/// <b>Where PostgreSQL does not pull a derived table up</b>, a <c>DISTINCT</c>, a <c>UNION</c> or a <c>GROUP BY</c>, it moves the conditions
/// on it inside, but none with the value of a join beside it. There the value is computed inside, as one more column
/// (<see cref="Showing"/>).
/// </para>
/// <para>
/// <b>Where no join can stand</b> the value stays in the condition: the target of an <c>UPDATE</c> or <c>DELETE</c>, which a
/// <c>LATERAL</c> can't read; a value over an aggregate, which a <c>FROM</c> can't hold; one over both sides of a left join; and one over
/// the outer and the inner row of an <c>EXISTS</c>, which would no longer become a join; and one that can raise beside another table, for a
/// join is computed as its table is read (<see cref="Safe"/>). There the conditions PostgreSQL ran together
/// are one, <c>CASE WHEN a AND b THEN TRUE ELSE FALSE END</c>, in the order of their cost. Only a condition an index or a hash join
/// can answer stays outside (<see cref="IsPlain"/>): it can't raise.
/// </para>
/// </remarks>
internal sealed class PublishedOrder(IRelationalTypeMappingSource mappings, IReadOnlyDictionary<SqlExpression, ConvertedValue> converted) : ExpressionVisitor
{
    private readonly RelationalTypeMapping _bool = mappings.FindMapping(typeof(bool))!;

    /// <summary>The queries around the node being visited, the innermost last.</summary>
    private readonly List<Scope> _scopes = [];

    /// <summary>The converted values that stay where they are, and the query whose conditions they are among.</summary>
    private readonly Dictionary<SqlExpression, Scope> _kept = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the argument of a table function is visited.</summary>
    private bool _isArgument;

    /// <summary>The tables the condition being visited reads, in the query around it; <see langword="null"/> for what a query shows.</summary>
    private HashSet<string>? _reads;

    private Dictionary<string, Dictionary<string, ColumnExpression>> _columns = [];

    private Dictionary<string, List<TableExpressionBase>> _tables = [];

    private int _count;

    public Expression Of(Expression statement)
    {
        if (converted.Count == 0) return statement;
        _columns = Columns.Of(statement);
        _tables  = FiniteFloatSql.TablesOf(statement);
        return Visit(statement)!;
    }

    private enum Stage
    {
        /// <summary>The condition of a join, or a query beside earlier tables.</summary>
        Table,

        /// <summary>A WHERE, or what a derived table shows, which PostgreSQL may move into the filter around it.</summary>
        Filter,

        /// <summary>Computed after the filter.</summary>
        Result
    }

    private sealed class Scope(SelectExpression select, bool isTarget, bool isDerived)
    {
        public List<string?> Aliases { get; } = [.. select.Tables.Select(table => Bare(table).Alias)];

        public IReadOnlyList<TableExpressionBase> Tables => select.Tables;

        /// <summary>The query of an <c>UPDATE</c> or <c>DELETE</c>: a join can't read the table it changes.</summary>
        public bool IsTarget => isTarget;

        public bool IsDerived => isDerived;

        public Stage Stage { get; set; }

        /// <summary>The table whose join is visited.</summary>
        public int Table { get; set; }

        /// <summary>The joins to add, by the table they stand before.</summary>
        public List<(int Before, OuterApplyExpression Join)> Added { get; } = [];

        /// <summary>The values to compute beside a joined table, which its own condition reads.</summary>
        public Dictionary<int, List<OuterApplyExpression>> Beside { get; } = [];

        public Dictionary<(SqlExpression Published, Type Type, int At), ColumnExpression> Values { get; } = [];

        /// <summary>The tables as they are written so far.</summary>
        public List<TableExpressionBase> Written { get; } = [];
    }

    protected override Expression VisitExtension(Expression node)
    {
        switch (node)
        {
            case UpdateExpression update:
                return update.Update(Query(update.SelectExpression, isTarget: true, isDerived: false), [.. update.ColumnValueSetters.Select(setter => setter with { Value = (SqlExpression)Visit(setter.Value) })]);

            case DeleteExpression delete:
                return delete.Update(delete.Table, Query(delete.SelectExpression, isTarget: true, isDerived: false));

            case SelectExpression select:
                return Query(select, isTarget: false, isDerived: false);

            case SqlExpression value when converted.TryGetValue(value, out var was):
                return Placed(value, was) ?? value;

            case TableValuedFunctionExpression function:
                _isArgument = true;
                var called = base.VisitExtension(function);
                _isArgument = false;
                return called;

            default:
                return base.VisitExtension(node);
        }
    }

    private SelectExpression Query(SelectExpression select, bool isTarget, bool isDerived)
    {
        select = KeysInWhere(select);
        var scope = new Scope(select, isTarget, isDerived);
        _scopes.Add(scope);

        var tables = scope.Written;
        for (scope.Table = 0; scope.Table < select.Tables.Count; scope.Table++) Add(select.Tables[scope.Table], scope);

        scope.Stage = Stage.Filter;
        var where = select.Predicate is null ? null : Together(scope, Each(select.Predicate), condition => string.Join(' ', condition.Tables.Order(StringComparer.Ordinal)));

        // What a grouped query shows is computed from its groups, and a column of a join is no key of them.
        var isGrouped = select.GroupBy.Count > 0 || select.Having is not null || select.Projection.Any(shown => Aggregates.In(shown.Expression));
        scope.Stage = Stage.Result;
        var having = select.Having is null ? null : Together(scope, Each(select.Having), condition => RunsInWhere(condition.Value) ? null : "");
        var keys   = select.GroupBy.Select(key => (SqlExpression)Visit(key)).ToList();

        if (isDerived && !isGrouped) scope.Stage = Stage.Filter;
        var reads = _reads;
        _reads = null;
        var shows  = select.Projection.Select(shown => shown.Update((SqlExpression)Visit(shown.Expression))).ToList();
        var orders = select.Orderings.Select(order => order.Update((SqlExpression)Visit(order.Expression))).ToList();

        _reads = reads;
        foreach (var (before, join) in scope.Added.OrderByDescending(added => added.Before)) tables.Insert(before, join);
        _scopes.RemoveAt(_scopes.Count - 1);
        return select.Update(tables, where, keys, having, shows, orders, select.Offset, select.Limit);
    }

    private SqlExpression Each(SqlExpression filter)
    {
        var reads = _reads;
        var visited = All(Conditions(filter).Select(condition =>
        {
            _reads = Sources.Of(condition);
            return (SqlExpression)Visit(condition);
        }).ToList());
        _reads = reads;
        return visited;
    }

    /// <summary>
    /// PostgreSQL runs a HAVING condition without an aggregate in the WHERE. A converted one is written there, where a join can compute its
    /// value, and the others with it, so they keep their order.
    /// </summary>
    private SelectExpression KeysInWhere(SelectExpression select)
    {
        if (select.Having is null || select.GroupBy.Count == 0) return select;
        var (moved, left) = (new List<SqlExpression>(), new List<SqlExpression>());
        foreach (var condition in Conditions(select.Having))
            (RunsInWhere(condition) ? moved : left).Add(condition);
        return moved.Any(Holds)
                   ? select.Update([.. select.Tables], All(select.Predicate is null ? moved : [select.Predicate, .. moved]), [.. select.GroupBy], left.Count == 0 ? null : All(left), [.. select.Projection], [.. select.Orderings], select.Offset, select.Limit)
                   : select;

        bool Holds(SqlExpression condition) => Inside.Of(condition, converted.ContainsKey);
    }

    /// <summary>Whether PostgreSQL moves a HAVING condition into the WHERE: it holds no aggregate, no query and no function that may answer anew.</summary>
    private bool RunsInWhere(SqlExpression condition) => !Aggregates.In(condition) && !Queries.In(condition) && DecimalConversion.IsRepeatable(condition, converted);

    private void Add(TableExpressionBase table, Scope scope)
    {
        var bare = Derived(Bare(table));
        scope.Written.Add(With(table, bare));
        if (table is not PredicateJoinExpressionBase { JoinPredicate: var on }) return;

        // On the rows of the joined table alone it runs before the join, and all others with it.
        var condition = Together(scope, Each(on), one => one.Tables.Count == 1 && one.Tables.Contains(bare.Alias!) ? "joined" : "join");
        var written   = (PredicateJoinExpressionBase)scope.Written[scope.Table];
        bare = written.Table;
        if (scope.Beside.TryGetValue(scope.Table, out var beside))
        {
            var shown = _columns.GetValueOrDefault(bare.Alias!)?.Values.Select(column => new ProjectionExpression(column, column.Name)) ?? [];
            bare = DecimalSql.Select(bare.Alias, [bare, .. beside], [.. shown, .. beside.Select(value => new ProjectionExpression(Value(value, "x"), value.Table.Alias!))]);
        }

        scope.Written[scope.Table] = written.Update(bare, condition);
    }

    private TableExpressionBase Derived(TableExpressionBase table)
        => table switch
           {
               SelectExpression select => Query(select, isTarget: false, isDerived: true),
               SetOperationBase set    => set.Update(Query(set.Source1, isTarget: false, isDerived: true), Query(set.Source2, isTarget: false, isDerived: true)),
               _                       => (TableExpressionBase)Visit(table)
           };

    /// <summary>
    /// The value from a join of the query whose rows it is computed from, at the cost it had, or <see langword="null"/> where it stays.
    /// </summary>
    private SqlExpression? Placed(SqlExpression value, ConvertedValue was)
    {
        if (_scopes.Count == 0) return null;
        _kept[value] = _scopes[^1];
        var read = Sources.Of(value);
        if (read.Count == 0 || Aggregates.In(value) || Plus(value.Type, was) is null || was.Cost >= Costs.Query) return null;

        var at    = _scopes.FindLastIndex(scope => scope.Aliases.Any(alias => alias is not null && read.Contains(alias)));
        var inner = _scopes[^1];
        if (at < 0) return null;

        // Computed after the filter of its query, a value costs nothing there. A query inside it computes the value for itself.
        var owner = _scopes[at];

        // PostgreSQL writes a function in SQL into the query and drops an argument it does not use, but none that holds a query. The value
        // is computed then, and the condition around it runs with the others of its row.
        if (_isArgument && Queries.In(value))
        {
            _kept[value] = owner;
            return null;
        }

        if (owner.Stage is Stage.Result && !owner.IsTarget && owner != inner && inner.Tables.Count > 0) owner = inner;
        else if (!read.IsSubsetOf(owner.Aliases!))
        {
            // Over the rows of two queries: beside a table it is a join in any case, but in EXISTS it would keep that from being one.
            if (!inner.IsDerived || owner != inner) return null;
        }

        if (owner.IsTarget || owner.Stage is Stage.Result) return null;

        // Beside a table, a value of a join is computed as its rows are read: before the join, and before the conditions on it. In the
        // condition of these rows alone it is computed there. So one that can raise is, and in no table the condition moves into or whose rows are counted first.
        if (!Safe.Is(was.Published) && (_reads is not null && !_reads.IsSubsetOf(read) || read.Any(alias => owner.Aliases.IndexOf(alias) is var one and >= 0 && Bare(owner.Written[one]) is var from && (IsGathered(from) || from is SelectExpression { Limit: not null } or SelectExpression { Offset: not null })))) return null;

        // Read from a derived table alone, it is computed in there.
        if (read.Count == 1 && owner.Aliases.IndexOf(read.Single()) is var single and >= 0 && Bare(owner.Written[single]) is SelectExpression or SetOperationBase)
        {
            if (owner.Values.TryGetValue((was.Published, value.Type, single), out var known)) return Padded(known, was);
            var name = Name();
            if (Showing(Bare(owner.Written[single]), value, name) is { } showing)
            {
                owner.Written[single] = With(owner.Written[single], showing);
                return Padded(owner.Values[(was.Published, value.Type, single)] = new ColumnExpression(name, read.Single(), value.Type, value.TypeMapping, nullable: true), was);
            }

            if (IsGathered(Bare(owner.Written[single]))) return null;
        }
        else if (read.Any(alias => owner.Aliases.IndexOf(alias) is var one and >= 0 && IsGathered(Bare(owner.Written[one])))) return null;

        if (owner.Stage is Stage.Filter) return Padded(Added(owner, value, was, owner.Tables.Count), was);

        var earlier = owner.Aliases.Take(owner.Table).ToHashSet();
        if (owner.Table > 0 && read.All(alias => !owner.Aliases.Contains(alias) || earlier.Contains(alias))) return Padded(Added(owner, value, was, owner.Table), was);
        return read.Count == 1 && read.Contains(owner.Aliases[owner.Table]!) && owner == inner ? Padded(Beside(owner, value, was), was) : null;
    }

    private ColumnExpression Added(Scope owner, SqlExpression value, ConvertedValue was, int before)
    {
        if (owner.Values.TryGetValue((was.Published, value.Type, 1000 + before), out var known)) return known;
        var join = Join(value);
        owner.Added.Add((before, join));
        return owner.Values[(was.Published, value.Type, 1000 + before)] = Value(join, "x");
    }

    private ColumnExpression Beside(Scope owner, SqlExpression value, ConvertedValue was)
    {
        if (owner.Values.TryGetValue((was.Published, value.Type, -1 - owner.Table), out var known)) return known;
        var join = Join(value);
        if (!owner.Beside.TryGetValue(owner.Table, out var beside)) owner.Beside[owner.Table] = beside = [];
        beside.Add(join);
        return owner.Values[(was.Published, value.Type, -1 - owner.Table)] = new ColumnExpression(join.Table.Alias!, owner.Aliases[owner.Table]!, value.Type, value.TypeMapping, nullable: true);
    }

    private OuterApplyExpression Join(SqlExpression value) => new(DecimalSql.Select(Name(), [], [new ProjectionExpression(value, "x")]));

    private string Name() => "vc" + _count++.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static ColumnExpression Value(OuterApplyExpression join, string name)
    {
        var select = (SelectExpression)join.Table;
        return new ColumnExpression(name, select.Alias!, select.Projection[0].Type, select.Projection[0].Expression.TypeMapping, nullable: true);
    }

    /// <summary>The unary plus of its type for each operator, function and cast the published value had.</summary>
    private static SqlExpression Padded(ColumnExpression value, ConvertedValue was)
    {
        SqlExpression padded = value;
        for (var i = 0; i < was.Cost; i++) padded = DecimalSql.Function(Plus(value.Type, was)!, value.Type, value.TypeMapping, padded);
        return padded;
    }

    /// <summary>The function of the unary plus of a type.</summary>
    private static string? Plus(Type type, ConvertedValue was)
        => (Nullable.GetUnderlyingType(type) ?? type) switch
           {
               var number when number == typeof(decimal) => was.IsDouble ? "float8up" : "numeric_uplus",
               var number when number == typeof(double)  => "float8up",
               var number when number == typeof(float)   => "float4up",
               var number when number == typeof(long)    => "int8up",
               var number when number == typeof(int)     => "int4up",
               var number when number == typeof(short)   => "int2up",
               _                                         => null
           };

    /// <summary>One condition of a filter.</summary>
    private sealed record Condition(SqlExpression Value, int Position, int Cost, HashSet<string> Tables);

    /// <summary>
    /// The conditions of a filter. Those that hold a value left in place are one with the others PostgreSQL ran at the same
    /// <paramref name="level"/>, on the same rows of the same tables.
    /// </summary>
    private SqlExpression Together(Scope scope, SqlExpression filter, Func<Condition, string?> level)
    {
        var conditions = Conditions(filter).Select((condition, at) => new Condition(condition, at, Costs.Of(condition, converted, Inside.Of(condition, converted.ContainsKey) ? 1 : 100), Sources.Of(condition))).ToList();
        if (!conditions.Any(Stays)) return filter;

        var result = conditions.ToDictionary(condition => condition.Position, condition => condition.Value);
        foreach (var same in conditions.Where(condition => Stays(condition) || !IsPlain(condition.Value)).GroupBy(level))
        {
            var ordered = same.OrderBy(condition => condition.Cost).ThenBy(condition => condition.Position).ToList();
            if (same.Key is null || ordered.Count == 1 || !ordered.Any(Stays)) continue;
            foreach (var condition in ordered) result.Remove(condition.Position);
            result[same.Max(condition => condition.Position)] = new CaseExpression(
                [new CaseWhenClause(All(ordered.Select(condition => condition.Value)), new SqlConstantExpression(true, typeof(bool), _bool))], new SqlConstantExpression(false, typeof(bool), _bool));
        }

        return All(result.OrderBy(condition => condition.Key).Select(condition => condition.Value));

        bool Stays(Condition condition) => Inside.Of(condition.Value, value => _kept.TryGetValue(value, out var among) && among == scope, isDeep: true);
    }

    /// <summary>
    /// A condition an index, a hash join or a merge join can answer, which raises for no row: one operator of these between columns of
    /// tables and values that read no column. Any other can raise, or nobody has looked at it.
    /// </summary>
    private bool IsPlain(SqlExpression condition)
    {
        return PlainKinds.Contains(condition.GetType()) && condition switch
        {
            SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.Not, Operand: var only } => IsBare(only),
            SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } compared
                => IsBare(compared.Left) && IsBare(compared.Right),
            PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps or PgExpressionType.TextSearchMatch } asked
                => IsBare(asked.Left) && IsBare(asked.Right),
            LikeExpression { Match: var match, Pattern: var pattern, EscapeChar: null } => IsBare(match) && Sources.Of(pattern).Count == 0,
            InExpression { Item: var item, Values: { } values }                       => IsBare(item) && values.All(value => Sources.Of(value).Count == 0),
            InExpression { Item: var item, ValuesParameter: not null }                => IsBare(item),
            PgAnyExpression { Item: var item, Array: var array }                      => IsBare(item) && Sources.Of(array).Count == 0,
            ColumnExpression                                                          => IsBare(condition),
            _                                                                         => false
        };

        bool IsBare(SqlExpression value) => value is ColumnExpression column ? IsStored(column, []) : Sources.Of(value).Count == 0;

        // A column of a derived table is judged by what it is computed from.
        bool IsStored(ColumnExpression column, HashSet<(string, string)> seen)
            => _tables.TryGetValue(column.TableAlias, out var from)
            && from.All(table => table is TableExpression || RowSources.Of(table, column.Name) is { } sources && seen.Add((column.TableAlias, column.Name)) && sources.All(source => source is ColumnExpression inner && IsStored(inner, seen)));
    }

    /// <summary>
    /// A derived table PostgreSQL does not pull up. It moves a condition into one, and none with the value of a join beside it. Raw SQL is one
    /// unless it only selects columns from a table, and so is a function of the consumer's own, which PostgreSQL may write into the query.
    /// </summary>
    private static bool IsGathered(TableExpressionBase table)
        => table is SetOperationBase or TableValuedFunctionExpression { IsBuiltIn: false } || table is FromSqlExpression raw && !OneTable.IsMatch(raw.Sql) || table is SelectExpression select && (select.IsDistinct || select.GroupBy.Count > 0 || select.Having is not null || HasWindow(select));

    /// <summary><c>SELECT * FROM "Rows" WHERE …</c>: columns of one table, and none of the words that gather, order, limit or lock its rows.</summary>
    private static readonly Regex OneTable = new(
        @"^(?!.*\b(distinct|union|intersect|except|group|having|limit|offset|fetch|for|window|over|with|order|tablesample)\b)\s*select\s+(\*|[\w"".]+(\s*,\s*[\w"".]+)*)\s+from\s+[\w"".]+(\s+(as\s+)?[\w""]+)?(\s+where\s.*)?\s*;?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static bool HasWindow(SelectExpression select) => select.Projection.Any(shown => Inside.Of(shown.Expression, node => node is RowNumberExpression));

    /// <summary>
    /// The derived table with the value computed inside, as one more column. It depends on columns the table shows, so it adds no row to a
    /// <c>DISTINCT</c>, a <c>UNION</c> or a <c>GROUP BY</c>. <see langword="null"/> where it can't be: over an aggregate, a window function or
    /// what may answer anew.
    /// </summary>
    private TableExpressionBase? Showing(TableExpressionBase table, SqlExpression value, string name)
    {
        switch (table)
        {
            case SelectExpression select:
                return Shown(select, column => IndexOf(select, column));
            case SetOperationBase set:
                return Shown(set.Source1, column => IndexOf(set.Source1, column)) is { } first && Shown(set.Source2, column => IndexOf(set.Source1, column)) is { } second
                           ? set.Update(first, second)
                           : null;
            default:
                return null;
        }

        SelectExpression? Shown(SelectExpression select, Func<string, int> at)
        {
            if (HasWindow(select) || select.GroupBy.Count == 0 && (select.Having is not null || select.Projection.Any(shown => Aggregates.In(shown.Expression)))) return null;
            var computed = new Computed(table.Alias!, column => at(column) is var index and >= 0 && index < select.Projection.Count ? select.Projection[index].Expression : null);
            var inside   = (SqlExpression)computed.Visit(value);
            if (computed.Failed || Aggregates.In(inside)) return null;

            var tables = select.Tables.ToList();
            var read   = Sources.Of(inside);
            SqlExpression shown = inside;
            if (read.Count > 0 && tables.Count > 0)
            {
                var from = read.Count == 1 ? tables.FindIndex(one => Bare(one).Alias is { } alias && read.Contains(alias)) : -1;
                if (from >= 0 && IsGathered(Bare(tables[from])))
                {
                    if (Showing(Bare(tables[from]), inside, name) is not { } deeper) return null;
                    tables[from] = With(tables[from], deeper);
                    shown        = new ColumnExpression(name, deeper.Alias!, value.Type, value.TypeMapping, nullable: true);
                }
                else
                {
                    var join = Join(inside);
                    tables.Add(join);
                    shown = Value(join, "x");
                }
            }

            return select.Update(
                tables, select.Predicate, select.GroupBy.Count == 0 ? [] : [.. select.GroupBy, shown], select.Having,
                [.. select.Projection, new ProjectionExpression(shown, name)], [.. select.Orderings], select.Offset, select.Limit);
        }
    }

    /// <summary>The place of a column in what a query shows. The arms of a set operation have the same places; the first one names them.</summary>
    private static int IndexOf(SelectExpression select, string column)
    {
        for (var i = 0; i < select.Projection.Count; i++)
            if (select.Projection[i].Alias == column) return i;
        return -1;
    }

    private static TableExpressionBase With(TableExpressionBase table, TableExpressionBase derived)
        => table switch
           {
               PredicateJoinExpressionBase conditional => conditional.Update(derived, conditional.JoinPredicate),
               JoinExpressionBase join                 => join.Update(derived),
               _                                       => derived
           };

    /// <summary>A value over a derived table's columns, over what these are computed from.</summary>
    private sealed class Computed(string alias, Func<string, SqlExpression?> source) : ExpressionVisitor
    {
        public bool Failed { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            // An element of an array or of a document is written after a column's name, and after nothing else.
            if (node is PgArrayIndexExpression { Array: ColumnExpression array } && array.TableAlias == alias && source(array.Name) is not ColumnExpression
             || node is JsonScalarExpression { Json: ColumnExpression document } && document.TableAlias == alias && source(document.Name) is not ColumnExpression)
            {
                Failed = true;
                return node;
            }

            if (node is not ColumnExpression column || column.TableAlias != alias) return base.VisitExtension(node);
            if (source(column.Name) is { } from && DecimalConversion.IsRepeatable(from, null)) return from;
            Failed = true;
            return node;
        }
    }

    /// <summary>The kinds of node a condition can be to stay outside. One nobody has listed is never plain.</summary>
    internal static readonly IReadOnlySet<Type> PlainKinds = new HashSet<Type>
    {
        typeof(SqlUnaryExpression), typeof(SqlBinaryExpression), typeof(PgBinaryExpression), typeof(LikeExpression), typeof(InExpression), typeof(PgAnyExpression), typeof(ColumnExpression)
    };

    private static TableExpressionBase Bare(TableExpressionBase table) => table is JoinExpressionBase join ? join.Table : table;

    private static IEnumerable<SqlExpression> Conditions(SqlExpression filter)
        => filter is SqlBinaryExpression { OperatorType: ExpressionType.AndAlso } both ? Conditions(both.Left).Concat(Conditions(both.Right)) : [filter];

    private SqlExpression All(IEnumerable<SqlExpression> conditions)
        => conditions.Aggregate((left, right) => new SqlBinaryExpression(ExpressionType.AndAlso, left, right, typeof(bool), _bool));

    /// <summary>The tables a value reads, without those of a query inside it.</summary>
    private sealed class Sources : ExpressionVisitor
    {
        private readonly HashSet<string> _read = [], _own = [];

        public static HashSet<string> Of(Expression value)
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

    /// <summary>Whether a node of a condition is one that is asked for, in a query inside it only where <c>isDeep</c> says so.</summary>
    private sealed class Inside(Func<SqlExpression, bool> asked, bool isDeep) : ExpressionVisitor
    {
        private bool _found;

        public static bool Of(SqlExpression value, Func<SqlExpression, bool> asked, bool isDeep = false)
        {
            var inside = new Inside(asked, isDeep);
            inside.Visit(value);
            return inside._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is SqlExpression value && asked(value);
            return _found || node is SelectExpression && !isDeep ? node : base.VisitExtension(node);
        }
    }

    /// <summary>
    /// Whether a value raises for no row: columns, constants and parameters, cast to a type that holds them all, and added, multiplied,
    /// picked and rounded as <c>numeric</c>. Any other can raise, a quotient of two columns first of all.
    /// </summary>
    private sealed class Safe : ExpressionVisitor
    {
        private bool _is = true;

        public static bool Is(SqlExpression value)
        {
            var safe = new Safe();
            safe.Visit(value);
            return safe._is;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _is &= node switch
            {
                ColumnExpression or SqlConstantExpression or SqlParameterExpression                                                                          => true,
                SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast                                                                          => Holds(Bare(cast.Type), Bare(cast.Operand.Type)),
                SqlUnaryExpression { OperatorType: ExpressionType.Negate or ExpressionType.Not or ExpressionType.Equal or ExpressionType.NotEqual } unary => !IsInteger(unary.Type),
                SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply } sum                      => Bare(sum.Type) == typeof(decimal),
                SqlBinaryExpression { OperatorType: ExpressionType.Divide or ExpressionType.Modulo, Right: SqlConstantExpression { Value: decimal by } }   => by != 0m,
                SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual }
                                                                                                                                                             => true,
                CaseExpression                                                                                                                            => true,
                SqlFunctionExpression { IsBuiltIn: true, Name: var name }                                                                                  => Functions.Contains(name),
                _                                                                                                                                         => false
            };
            return _is ? base.VisitExtension(node) : node;
        }

        private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase) { "coalesce", "greatest", "least", "nullif", "round", "trunc", "floor", "ceiling", "ceil", "sign" };

        private static Type Bare(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        private static bool IsInteger(Type type) => Bare(type) is var bare && (bare == typeof(int) || bare == typeof(long) || bare == typeof(short) || bare == typeof(byte) || bare == typeof(sbyte));

        private static bool Holds(Type to, Type from) => to == from || to == typeof(decimal) && (IsInteger(from) || from == typeof(double) || from == typeof(float)) || to == typeof(double) && from == typeof(float);
    }

    private static class Queries
    {
        public static bool In(SqlExpression value) => Inside.Of(value, node => node is ScalarSubqueryExpression or ExistsExpression or InExpression { Subquery: not null });
    }

    private static class Aggregates
    {
        public static bool In(SqlExpression value) => Found(value);

        // A converted value over an aggregate holds it in a query of its own, where it still belongs to the query around it.
        private static bool Found(Expression value)
        {
            var finder = new Finder();
            finder.Visit(value);
            return finder.Found;
        }

        private sealed class Finder : ExpressionVisitor
        {
            public bool Found { get; private set; }

            protected override Expression VisitExtension(Expression node)
            {
                Found |= node is SqlFunctionExpression function && DecimalSql.IsAggregate(function);
                return Found || node is SelectExpression { Tables.Count: > 0 } select && select.Tables.Any(table => Bare(table) is not SelectExpression) ? node : base.VisitExtension(node);
            }
        }
    }

    /// <summary>The columns a statement reads of each table.</summary>
    private sealed class Columns : ExpressionVisitor
    {
        private readonly Dictionary<string, Dictionary<string, ColumnExpression>> _found = [];

        public static Dictionary<string, Dictionary<string, ColumnExpression>> Of(Expression statement)
        {
            var columns = new Columns();
            columns.Visit(statement);
            return columns._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column)
            {
                if (!_found.TryGetValue(column.TableAlias, out var known)) _found[column.TableAlias] = known = new(StringComparer.Ordinal);
                known.TryAdd(column.Name, column);
            }

            return base.VisitExtension(node);
        }
    }
}

/// <summary>
/// What a converted value was: the published SQL of it, and what that cost. <c>IsDouble</c> where it is a <c>decimal</c> PostgreSQL still
/// picks in <c>double precision</c>.
/// </summary>
internal sealed record ConvertedValue(SqlExpression Published, int Cost, bool IsDouble = false);

/// <summary>
/// The cost PostgreSQL gives a value or a condition: one for each operator, function and cast that reads a column,
/// <c>ownFunction</c> for one of the consumer's own, and more than all of these for a query. Only the server knows what a function of the
/// consumer's own costs, 1 where it is inlined or written in C and else 100: beside a converted value it is taken for the first, so that
/// this condition runs before the others, and in another for the second. AND, OR, CASE, COALESCE,
/// a test for NULL and an aggregate, which is computed before, cost nothing.
/// </summary>
internal sealed class Costs(IReadOnlyDictionary<SqlExpression, ConvertedValue>? converted, int ownFunction) : ExpressionVisitor
{
    public const int Query = 10_000;

    private int _cost;

    public static int Of(SqlExpression value, IReadOnlyDictionary<SqlExpression, ConvertedValue>? converted = null, int ownFunction = 100)
    {
        var costs = new Costs(converted, ownFunction);
        costs.Visit(value);
        return costs._cost;
    }

    protected override Expression VisitExtension(Expression node)
    {
        if (node is not SqlExpression value || value is ColumnExpression or SqlConstantExpression or SqlParameterExpression or SqlFragmentExpression) return node;
        if (converted?.TryGetValue(value, out var was) == true)
        {
            _cost += was.Cost;
            return node;
        }

        if (value is ScalarSubqueryExpression or ExistsExpression or InExpression { Subquery: not null } || value is SqlFunctionExpression { Name: var name } && name.StartsWith("valueranges_", StringComparison.Ordinal))
        {
            _cost += Query;
            return node;
        }

        // A value without a column is computed once, before the query runs.
        if (value is SqlFunctionExpression aggregate && DecimalSql.IsAggregate(aggregate) || !Reads.Column(value)) return node;
        _cost += value switch
        {
            SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse }                                        => 0,
            SqlUnaryExpression { OperatorType: ExpressionType.Not or ExpressionType.Equal or ExpressionType.NotEqual } or CaseExpression or PgNewArrayExpression => 0,
            SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast                                                             => Cast(cast.Operand, cast),
            SqlFunctionExpression { IsBuiltIn: false }                                                                                  => ownFunction,
            // date_part takes a timestamp, to which PostgreSQL casts a date.
            SqlFunctionExpression { Name: "date_part", Arguments: [_, { TypeMapping.StoreType: "date" }] }                                => 2,
            SqlFunctionExpression { Name: "COALESCE" } first                                                                            => Mixed(first.Arguments!),
            SqlFunctionExpression { Name: "GREATEST" or "LEAST" } picked                                                                => 1 + Mixed(picked.Arguments!),
            SqlBinaryExpression both                                                                                                    => 1 + Mixed([both.Left, both.Right]),
            InExpression { Values: { } values }                                                                                        => Math.Max(1, values.Count / 2),
            _                                                                                                                           => 1
        };
        return base.VisitExtension(node);
    }

    /// <summary>A cast is one function, none between two names of one type, and one more where the type has a length or a scale.</summary>
    private static int Cast(SqlExpression from, SqlExpression to)
    {
        var (one, other) = (from.TypeMapping?.StoreTypeNameBase, to.TypeMapping?.StoreTypeNameBase);

        // An array of values that are cast already.
        if (to.TypeMapping?.StoreType.EndsWith("[]", StringComparison.Ordinal) == true) return 0;
        var scaled = to.TypeMapping is { StoreTypeNameBase: "numeric", Precision: not null } && from.TypeMapping?.StoreType != to.TypeMapping.StoreType ? 1 : 0;
        return (one == other || Name(one) == Name(other) ? 0 : IsText(one) != IsText(other) ? 2 : 1) + scaled;

        // Through its text: one function writes it, and one reads it.
        static bool IsText(string? type) => type is "text" or "character varying" or "character";


        static string? Name(string? type) => type switch { "float8" => "double precision", "float4" => "real", "decimal" => "numeric", _ => type };
    }

    /// <summary>The casts PostgreSQL adds itself: a <c>numeric</c> beside a <c>double precision</c> or a <c>real</c> is cast to it.</summary>
    private static int Mixed(IReadOnlyList<SqlExpression> values)
    {
        var typed = values.Where(value => value is not SqlConstantExpression and not SqlParameterExpression && Reads.Column(value)).Select(DecimalConversion.IsBinaryNumber).ToList();
        return typed.Contains(true) ? typed.Count(binary => binary is false) : 0;
    }

    private sealed class Reads : ExpressionVisitor
    {
        private bool _column;

        public static bool Column(Expression value)
        {
            var reads = new Reads();
            reads.Visit(value);
            return reads._column;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _column |= node is ColumnExpression;
            return _column ? node : base.VisitExtension(node);
        }
    }
}
