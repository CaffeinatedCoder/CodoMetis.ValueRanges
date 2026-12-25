using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

#pragma warning disable EF1001 // the nodes Npgsql builds, as in DecimalConversion

/// <summary>
/// Whether PostgreSQL may run the parts of a statement in another order than before without another answer (#1078).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL chooses a plan, and the order of the conditions in it, by estimated cost. The exact conversion costs more than a cast, so
/// in <c>r.Prices.Contains((decimal)r.Weight) &amp;&amp; r.Total / r.Count &gt; 1m</c> the division would run before the range that excludes a
/// <c>Count</c> of zero, and raise. No SQL keeps the order in every statement, so such a statement keeps PostgreSQL's cast.
/// </para>
/// <para>
/// <b>Two things together make one.</b> The first is a conversion, wherever a select holds it (<see cref="Converted"/>). One that is only
/// shown counts too: it is computed for the same rows in every plan, but a parallel plan divides its cost, so PostgreSQL turns to
/// one sooner. Such a plan runs a subquery that reads no outer row before the first row (<c>Gather</c>, <c>Params Evaluated</c>), and it reads
/// a joined table as a whole (<c>Parallel Hash Join</c>) where a <c>Nested Loop</c> read the rows it needed. Only a value an <c>UPDATE</c>
/// writes doesn't count: PostgreSQL never runs one in parallel, so its cost is the same in every plan.
/// </para>
/// <para>
/// The second is a node that can raise, in a place PostgreSQL may compute for a row that is dropped later (<see cref="Places"/>):
/// </para>
/// <list type="bullet">
/// <item>every table in <c>FROM</c> with all it holds, <c>WHERE</c>, <c>HAVING</c>, <c>GROUP BY</c>, <c>ORDER BY</c>, <c>LIMIT</c> and <c>OFFSET</c>. The
/// whole statement decides, because PostgreSQL moves a condition into and out of subqueries;</item>
/// <item>every subquery with all it holds, also one that is shown or written, because of the <c>Gather</c> above;</item>
/// <item>what is shown beside a <c>HAVING</c>: the argument of an aggregate is computed for every group (<c>HashAggregate</c> with a
/// <c>Filter</c>), unless PostgreSQL moves the condition into <c>WHERE</c>, which it doesn't do with the subquery a rounded value is written as;</item>
/// <item>what is shown beside a <c>LIMIT</c> or <c>OFFSET</c>: below a <c>Sort</c> it is computed for every row that is found
/// (<c>Limit</c> over <c>Sort</c> over <c>Bitmap Heap Scan</c>), where an <c>Index Scan</c> stopped at the last one;</item>
/// <item>an aggregate that is shown over joined tables: PostgreSQL 19 can aggregate one of them before the join drops its rows. No such
/// plan was seen with a conversion in the statement, on 19.0.</item>
/// </list>
/// <para>
/// Anything else that is shown is computed for the rows that are left, in every plan, because it stands above the last condition:
/// </para>
/// <list type="bullet">
/// <item>without a <c>LIMIT</c>, <c>DISTINCT</c> and <c>ORDER BY</c> drop no row that has a value of its own: <c>HashAggregate</c> and <c>Sort</c>
/// read all that the scan or join left;</item>
/// <item>an aggregate over one table without a <c>HAVING</c> reads the rows <c>WHERE</c> and the joins left (<c>Partial Aggregate</c> over the filtered scan);</item>
/// <item>a <c>UNION</c>, <c>EXCEPT</c> or <c>INTERSECT</c> and a window function whose number is asked stand in a derived table, which is a place;</item>
/// <item>a value an <c>UPDATE</c> writes is computed above the scan or join (<c>Update</c> over <c>Seq Scan</c>), and a <c>DELETE</c> shows nothing.</item>
/// </list>
/// <para>
/// <b>What can raise is everything <see cref="Harmless"/> does not list.</b> A view, raw SQL and a table function are queries nobody here
/// has read, so they can. A view mapped with <c>ToTable</c> looks like a table: that is the documented limit (<c>docs/efcore.md</c>).
/// </para>
/// </remarks>
internal static class ConditionOrder
{
    /// <param name="statement">The statement before the conversion.</param>
    /// <param name="convert">The conversion: it returns the very node it was given where it changes nothing.</param>
    public static bool IsFree(Expression statement, Func<Expression, Expression?> convert)
        => Converted(statement).All(part => ReferenceEquals(convert(part), part)) || !Places(statement).Any(place => Raises.In(place, convert));

    /// <summary>The parts of a statement whose cost PostgreSQL chooses a plan by.</summary>
    private static IEnumerable<Expression> Converted(Expression statement)
        => statement is UpdateExpression update ? [update.SelectExpression, .. update.ColumnValueSetters.SelectMany(setter => Subqueries.Of(setter.Value))] : [statement];

    /// <summary>The parts of a statement PostgreSQL may compute for a row that is dropped later.</summary>
    private static IEnumerable<Expression> Places(Expression statement)
        => statement switch
           {
               UpdateExpression update => [.. Places(update.SelectExpression), .. update.ColumnValueSetters.SelectMany(setter => Subqueries.Of(setter.Value))],
               DeleteExpression delete => Places(delete.SelectExpression),
               SelectExpression select =>
               [
                   .. select.Tables, .. select.GroupBy, .. select.Orderings, .. ((SqlExpression?[])[select.Predicate, select.Having, select.Offset, select.Limit]).OfType<Expression>(),
                   .. IsEarly(select) ? select.Projection : select.Projection.SelectMany(shown => Subqueries.Of(shown.Expression))
               ],
               _ => [statement]
           };

    /// <summary>Whether what a select shows may be computed for a row it drops: beside a <c>HAVING</c> or a <c>LIMIT</c>, and an aggregate over joined tables.</summary>
    private static bool IsEarly(SelectExpression select)
        => select is not { Having: null, Limit: null, Offset: null }
        || !ReadsOneTable(select) && select.Projection.Any(shown => Aggregates.In(shown.Expression));

    /// <summary>EF Core computes a grouping key in a derived table. A subquery in <c>WHERE</c> is a join to PostgreSQL.</summary>
    private static bool ReadsOneTable(SelectExpression select)
        => (select.Tables is [TableExpression] || select.Tables is [SelectExpression derived] && ReadsOneTable(derived)) && (select.Predicate is null || Subqueries.Of(select.Predicate).Count == 0);

    /// <summary>The queries a value asks, each whole.</summary>
    private sealed class Subqueries : ExpressionVisitor
    {
        private readonly List<Expression> _found = [];

        public static List<Expression> Of(SqlExpression value)
        {
            var subqueries = new Subqueries();
            subqueries.Visit(value);
            return subqueries._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is not (SelectExpression or ScalarSubqueryExpression)) return base.VisitExtension(node);

            _found.Add(node);
            return node;
        }
    }

    /// <summary>An aggregate of the query itself, not of a subquery in it: without a <c>GROUP BY</c> it makes one row.</summary>
    private sealed class Aggregates : ExpressionVisitor
    {
        private bool _found;

        public static bool In(SqlExpression value)
        {
            var aggregates = new Aggregates();
            aggregates.Visit(value);
            return aggregates._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is SqlFunctionExpression function && DecimalSql.IsAggregate(function);
            return _found || node is SelectExpression ? node : base.VisitExtension(node);
        }
    }

    private sealed class Raises(Func<Expression, Expression?> convert) : ExpressionVisitor
    {
        private bool _found;

        /// <summary>The ranges a <c>CASE</c> builds only where their bounds are in order, as <c>CreateFinite</c> does.</summary>
        private readonly HashSet<Expression> _ordered = new(ReferenceEqualityComparer.Instance);

        public static bool In(Expression place, Func<Expression, Expression?> convert)
        {
            var raises = new Raises(convert);
            raises.Visit(place);
            return raises._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (_found) return node;
            if (node is CaseExpression choice)
                _ordered.UnionWith(choice.WhenClauses.Where(clause => clause is { Test: SqlBinaryExpression { OperatorType: ExpressionType.LessThanOrEqual } order, Result: SqlFunctionExpression { Name: "numrange", Arguments: [var from, var to, ..] } } && order.Left.Equals(from) && order.Right.Equals(to)).Select(clause => clause.Result));

            _found = node switch
            {
                TableExpressionBase table                     => !IsHarmless(table) || Narrows(table),
                SqlExpression value when _ordered.Contains(value) => false,
                SqlExpression value                           => !IsHarmless(value) || Narrows(value),
                ProjectionExpression or OrderingExpression    => false,
                _                                             => true
            };
            return _found ? node : base.VisitExtension(node);
        }

        /// <summary>A mapped table and what is built from tables. A view, raw SQL and a function are not listed.</summary>
        private static bool IsHarmless(TableExpressionBase table)
            => table switch
               {
                   TableExpression mapped                                                             => mapped.Table is ITable,
                   SelectExpression select                                                            => IsCount(select.Limit) && IsCount(select.Offset),
                   JoinExpressionBase or SetOperationBase or ValuesExpression or PgUnnestExpression   => true,
                   TableValuedFunctionExpression { IsBuiltIn: true, Name: "unnest" }                  => true,
                   _                                                                                  => false
               };

        /// <summary><c>LIMIT</c> and <c>OFFSET</c> raise for a negative number, which a column can hold.</summary>
        private static bool IsCount(SqlExpression? rows) => rows is null or SqlConstantExpression or SqlParameterExpression;

        private static bool IsHarmless(SqlExpression value)
            => value switch
               {
                   // A virtual generated column is computed where it is read.
                   ColumnExpression column                                                  => column.Column is not IColumn { ComputedColumnSql: not null, IsStored: not true },
                   SqlFragmentExpression fragment                                           => fragment.Sql is "*" or "1",
                   LikeExpression like                                                      => IsClosed(like),
                   JsonScalarExpression scalar                                              => IsReadable(scalar),
                   PgAnyExpression any                                                      => any.OperatorType is PgAnyOperatorType.Equal && (any.Array is PgNewArrayExpression { Expressions: var written } ? written.All(one => AreComparable(any.Item, one)) : AreElementsComparable(any.Item, any.Array)),
                   ScalarSubqueryExpression { Subquery: var one }                           => one.Limit is SqlConstantExpression { Value: 1 } || one is { GroupBy.Count: 0, Projection: [var only] } && Aggregates.In(only.Expression),
                   SqlUnaryExpression { OperatorType: ExpressionType.Convert } cast         => IsWide(cast),
                   // IS NULL and IS NOT NULL.
                   SqlUnaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.Not } => true,
                   SqlUnaryExpression { OperatorType: ExpressionType.Negate } negated       => IsAdmitted(negated.Operand, Harmless.Negated),
                   SqlBinaryExpression { OperatorType: ExpressionType.AndAlso or ExpressionType.OrElse } => true,
                   SqlBinaryExpression { OperatorType: ExpressionType.Divide or ExpressionType.Modulo } quotient => IsAdmitted(quotient, Harmless.Divided) && Of(quotient) == Of(quotient.Left) && Of(quotient) == Of(quotient.Right) && Harmless.IsDivisor(quotient.Right),
                   SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply } sum => IsAdmitted(sum, Harmless.Computed) && Of(sum) == Of(sum.Left) && Of(sum) == Of(sum.Right) || IsDigits(sum),
                   SqlBinaryExpression comparison                                           => Harmless.Comparisons.Contains(comparison.OperatorType) && AreComparable(comparison.Left, comparison.Right),
                   PgBinaryExpression operation                                             => Harmless.RangeOperators.TryGetValue(operation.OperatorType, out var admitted) && IsAdmitted(operation.Left, admitted) && Of(operation.Right) is not StoreKind.Other,
                   SqlFunctionExpression { Name: "power", IsBuiltIn: true, Arguments: [SqlConstantExpression { Value: 10m }, var exponent] } => IsDigits(exponent),
                   SqlFunctionExpression { Name: FiniteFloatSql.ColumnOperand } stored      => stored.Arguments is [ColumnExpression { Column: not null }],
                   SqlFunctionExpression { IsBuiltIn: true, Arguments: { } arguments } function => Harmless.Functions.TryGetValue(function.Name, out var admitted) && arguments.All(argument => argument is SqlFragmentExpression || IsAdmitted(argument, admitted))
                                                                                             // The digits of round and trunc.
                                                                                             || Harmless.Rounding.Contains(function.Name) && arguments is [var rounded, var digits] && Of(rounded) is StoreKind.Numeric && IsDigits(digits),
                   _                                                                        => Harmless.Nodes.Contains(value.GetType())
               };

        /// <summary>
        /// Whether no pattern ends in its escape character, which raises. <c>EF.Functions.Like</c> writes <c>ESCAPE ''</c>, which is none.
        /// <c>StartsWith("50%")</c> writes <c>'50\%%'</c>, and a backslash at the end twice.
        /// </summary>
        private static bool IsClosed(LikeExpression like)
            => like.EscapeChar is SqlConstantExpression { Value: "" }
            || like is { EscapeChar: null, Pattern: SqlConstantExpression { Value: string pattern } } && (pattern.Length - pattern.TrimEnd('\\').Length) % 2 == 0;

        /// <summary>An unknown type is zero, which every set of flags holds.</summary>
        private static bool IsAdmitted(SqlExpression value, StoreKind admitted) => Of(value) is not StoreKind.Other and var kind && admitted.HasFlag(kind);

        private static bool AreComparable(SqlExpression left, SqlExpression right)
            => Of(left) is not StoreKind.Other and var one && Of(right) is not StoreKind.Other and var other && (one == other || Harmless.Numbers.HasFlag(one) && Harmless.Numbers.HasFlag(other));

        /// <summary>Elements of one type with the value, or stored numbers both, which PostgreSQL compares in <c>double precision</c> where one is.</summary>
        private static bool AreElementsComparable(SqlExpression value, SqlExpression array)
            => Of(value) is not StoreKind.Other and var one && Of(array) is StoreKind.Array && StoreKinds.Of(array.TypeMapping!.StoreType[..^2]) is not StoreKind.Other and var other
            && (one == other || Harmless.Numbers.HasFlag(one) && Harmless.Numbers.HasFlag(other) && IsStored(value) && array is ColumnExpression { Column: not null } or SqlParameterExpression or SqlConstantExpression);

        /// <summary>
        /// Whether an integer is a number of digits, as <c>DecimalRange.Length</c> counts them: those of a number, a small constant, and
        /// sums of these. A <c>numeric</c> cast from the largest <c>double</c> has 309.
        /// </summary>
        private static bool IsDigits(SqlExpression value)
            => value switch
               {
                   SqlConstantExpression { Value: int and >= -100 and <= 100 }                                                    => true,
                   SqlFunctionExpression { Name: "scale", IsBuiltIn: true, Arguments: [var number] }                              => Of(number) is StoreKind.Numeric,
                   SqlFunctionExpression { Name: "length", IsBuiltIn: true, Arguments: [SqlUnaryExpression { OperatorType: ExpressionType.Convert } text] } => Of(text.Operand) is StoreKind.Numeric,
                   SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract } sum                        => IsDigits(sum.Left) && IsDigits(sum.Right),
                   _                                                                                                              => false
               };

        /// <summary>Whether a cast has room for every value of what it casts.</summary>
        private static bool IsWide(SqlUnaryExpression cast)
        {
            var (from, to) = (cast.Operand, cast.TypeMapping?.StoreType);
            if (from is SqlConstantExpression { Value: null } || from.TypeMapping?.StoreType == to) return true;
            // More rows in one group than an int counts, where Count() throws in memory too.
            if (from is SqlFunctionExpression { Name: "count" or "COUNT", IsBuiltIn: true } && to == "integer") return true;

            return Of(cast) switch
            {
                // numeric(10,2) has no room for 1e9. The conversion of a double drops the scale.
                StoreKind.Numeric                   => Harmless.Casts.Contains((Of(from), StoreKind.Numeric)) && (to == "numeric" || DecimalConversion.IsConversion(cast)),
                // 15 digits of the largest double are more than a double holds, and a product has more digits still.
                StoreKind.Double or StoreKind.Real  => Harmless.Casts.Contains((Of(from), Of(cast))) && (Of(from) is not StoreKind.Numeric || IsStored(from)),
                StoreKind.Integer                   => (from.TypeMapping?.StoreType, to) is ("smallint", "integer" or "bigint") or ("integer", "bigint"),
                StoreKind.Text                      => to == "text" && Harmless.Casts.Contains((Of(from), StoreKind.Text)),
                _                                   => false
            };
        }

        /// <summary>
        /// Whether a value read from a document's text has room in its type for all its property holds. <c>numeric(10,2)</c> has none for
        /// 1e9, and a range that ends with the largest <c>int</c> none for the next one.
        /// </summary>
        private static bool IsReadable(JsonScalarExpression scalar)
        {
            var type = Harmless.Provided(scalar.TypeMapping);
            return Of(scalar) switch
            {
                StoreKind.Numeric                   => scalar.TypeMapping!.StoreType == "numeric",
                StoreKind.Double                    => type == typeof(double) || type == typeof(float),
                StoreKind.Real                      => type == typeof(float),
                StoreKind.Integer                   => type == typeof(int) || type == typeof(short) || type == typeof(byte) || scalar.TypeMapping!.StoreType == "bigint" && type == typeof(long),
                StoreKind.Text or StoreKind.Plain   => true,
                _                                   => false
            };
        }

        /// <summary>
        /// A number a <c>decimal</c> holds, or one picked from such. A column of a derived table can be a <c>double</c> cast there, and a
        /// product has more digits.
        /// </summary>
        private static bool IsStored(SqlExpression value)
            => value switch
               {
                   ColumnExpression { Column: not null } or SqlParameterExpression or SqlConstantExpression               => true,
                   JsonScalarExpression scalar                                                                            => IsReadable(scalar),
                   SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: ColumnExpression column }          => Of(column) is StoreKind.Integer,
                   SqlFunctionExpression { IsBuiltIn: true, Arguments: { } picked } pick when Harmless.Picks.Contains(pick.Name) => picked.All(IsStored),
                   CaseExpression choice                                                                                  => choice.WhenClauses.All(clause => IsStored(clause.Result)) && (choice.ElseResult is null || IsStored(choice.ElseResult)),
                   _                                                                                                      => false
               };

        /// <summary>
        /// Whether PostgreSQL brings two values to one type that has no room for one of them: a <c>numeric</c> beside a <c>double precision</c>
        /// or <c>real</c> becomes one, to compare it or to pick between them. Where the conversion makes both <c>numeric</c> there is no such
        /// step. Between arrays the types must be the same.
        /// </summary>
        private bool Narrows(SqlExpression value)
        {
            var met = Met(value);
            if (met.Any(one => Of(one) is StoreKind.Array) && met.Select(one => one.TypeMapping?.StoreType).Distinct().Count() > 1) return true;
            if (!IsMixed(met, one => !IsStored(one))) return false;
            return convert(value) is not SqlExpression converted || ReferenceEquals(converted, value) || Met(converted).Count == 0 || IsMixed(Met(converted), _ => true);

            static IReadOnlyList<SqlExpression> Met(SqlExpression node)
                => node switch
                   {
                       SqlBinaryExpression { OperatorType: not (ExpressionType.AndAlso or ExpressionType.OrElse) } binary => [binary.Left, binary.Right],
                       InExpression { Values: { } values } membership                                                    => [membership.Item, .. values],
                       InExpression { Subquery.Projection: [var only] } inner                                            => [inner.Item, only.Expression],
                       PgAnyExpression { Array: PgNewArrayExpression written } any                                       => [any.Item, .. written.Expressions],
                       PgNewArrayExpression made                                                                         => made.Expressions,
                       CaseExpression choice                                                                             => [.. choice.WhenClauses.Select(clause => clause.Result), .. choice.ElseResult is { } otherwise ? [otherwise] : Array.Empty<SqlExpression>()],
                       SqlFunctionExpression { Arguments: { Count: > 1 } arguments }                                     => arguments,
                       _                                                                                                 => []
                   };
        }

        /// <summary>The same for a column of a <c>VALUES</c> list, and one of a <c>UNION</c>, <c>EXCEPT</c> or <c>INTERSECT</c>: it has one type for all its rows.</summary>
        private bool Narrows(TableExpressionBase table)
            => Columns(table).Any(column => IsMixed(column, one => !IsStored(one)))
            && (convert(table) is not TableExpressionBase converted || Columns(converted).Any(column => IsMixed(column, _ => true)));

        private static IEnumerable<IReadOnlyList<SqlExpression>> Columns(TableExpressionBase table)
            => table switch
               {
                   ValuesExpression { RowValues: [var first, ..] rows } => Enumerable.Range(0, first.Values.Count).Select(at => rows.Select(row => row.Values[at]).ToList()),
                   SetOperationBase both                                => both.Source1.Projection.Zip(both.Source2.Projection, IReadOnlyList<SqlExpression> (one, other) => [one.Expression, other.Expression]),
                   _                                                    => []
               };

        private static bool IsMixed(IReadOnlyList<SqlExpression> met, Func<SqlExpression, bool> asked)
            => met.Any(one => Of(one) is StoreKind.Double or StoreKind.Real) && met.Any(one => Of(one) is StoreKind.Numeric && asked(one));

        /// <summary>
        /// What PostgreSQL computes a value in. Its CLR type does not say: a <c>decimal</c> can be kept as <c>real</c>. Nor does its mapping
        /// where it is computed or picked, which has its first operand's.
        /// </summary>
        private static StoreKind Of(SqlExpression value)
        {
            var held = value.TypeMapping is { StoreType: var name } ? StoreKinds.Of(name) : StoreKind.Other;
            // A BigInteger has more digits than anything the list was shown for.
            if (held is StoreKind.Numeric && !Harmless.IsBounded(value.TypeMapping!)) return StoreKind.Other;

            return held is not StoreKind.Other && IsFractional(value.Type) && Harmless.Numbers.HasFlag(held) ? DecimalConversion.StoreKindOf(value) : held;
        }

        private static bool IsFractional(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var one && (one == typeof(decimal) || one == typeof(double) || one == typeof(float));
    }
}

/// <summary>What PostgreSQL holds a value as, by its store type.</summary>
[Flags]
internal enum StoreKind
{
    /// <summary>Any other: nothing is known about its operators, so it is admitted nowhere.</summary>
    Other = 0,
    Numeric = 1, Double = 2, Real = 4, Integer = 8, Text = 16,

    /// <summary><c>boolean</c>, <c>uuid</c>, <c>date</c>, <c>time</c> and the timestamps: compared and picked only.</summary>
    Plain = 32,
    Range = 64, Multirange = 128, Array = 256
}

internal static class StoreKinds
{
    /// <param name="storeType">As the mapping writes it, with its precision or length: <c>numeric(10,2)</c>, <c>timestamp(3) with time zone</c>.</param>
    public static StoreKind Of(string storeType)
    {
        if (storeType.EndsWith("[]", StringComparison.Ordinal)) return Of(storeType[..^2]) is StoreKind.Other or StoreKind.Array ? StoreKind.Other : StoreKind.Array;

        var (from, to) = (storeType.IndexOf('('), storeType.IndexOf(')'));
        return (from < 0 || to < from ? storeType : storeType.Remove(from, to - from + 1)) switch
        {
            "numeric" or "decimal"              => StoreKind.Numeric,
            "double precision" or "float8"      => StoreKind.Double,
            "real" or "float4"                  => StoreKind.Real,
            "smallint" or "integer" or "bigint" => StoreKind.Integer,
            "text" or "character varying"       => StoreKind.Text,
            "boolean" or "uuid" or "date" or "time without time zone" or "timestamp without time zone" or "timestamp with time zone"                                                  => StoreKind.Plain,
            "numrange" or "int4range" or "int8range" or "daterange" or "tsrange" or "tstzrange" or "float8range" or "float4range"                                                   => StoreKind.Range,
            "nummultirange" or "int4multirange" or "int8multirange" or "datemultirange" or "tsmultirange" or "tstzmultirange" or "float8multirange" or "float4multirange" => StoreKind.Multirange,
            // A domain has checks of its own, and money overflows.
            _                                                                                                                                                                         => StoreKind.Other
        };
    }
}

/// <summary>
/// What cannot raise, whatever values its operands hold, and the store types it was shown for (<see cref="ConditionOrder"/>).
/// <c>HarmlessListTests</c> runs every entry over every type it admits at the extremes, and fails for an entry it has no row for.
/// </summary>
/// <remarks>
/// A value is one its CLR type can hold, so a <c>numeric</c> column holds 29 digits at most. <c>numeric</c> itself holds 131,072, which no
/// sum or product a query writes can reach. An operator over <c>double precision</c>, <c>real</c> or an integer overflows, and is not listed.
/// </remarks>
internal static class Harmless
{
    public const StoreKind Numbers = StoreKind.Numeric | StoreKind.Double | StoreKind.Real | StoreKind.Integer;

    private const StoreKind Any = Numbers | StoreKind.Text | StoreKind.Plain | StoreKind.Range | StoreKind.Multirange | StoreKind.Array;

    /// <summary>The built-in functions, by the store types of all their arguments.</summary>
    public static readonly IReadOnlyDictionary<string, StoreKind> Functions = new Dictionary<string, StoreKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["coalesce"] = Any, ["nullif"] = Any, ["greatest"] = Any, ["least"] = Any, ["count"] = Any,
        ["min"] = Numbers | StoreKind.Text, ["max"] = Numbers | StoreKind.Text,
        ["sum"] = StoreKind.Numeric | StoreKind.Integer, ["avg"] = StoreKind.Numeric | StoreKind.Integer,
        ["abs"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real, ["sign"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real,
        ["round"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real, ["trunc"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real,
        ["floor"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real, ["ceiling"] = StoreKind.Numeric | StoreKind.Double | StoreKind.Real,
        // The conversion casts a float's result back to real, which has no room for the atan2 of the least and the greatest one.
        ["atan"] = StoreKind.Double | StoreKind.Real, ["atan2"] = StoreKind.Double,
        ["scale"] = StoreKind.Numeric, ["trim_scale"] = StoreKind.Numeric,
        ["lower"] = StoreKind.Range | StoreKind.Multirange | StoreKind.Text, ["upper"] = StoreKind.Range | StoreKind.Multirange | StoreKind.Text,
        ["isempty"] = StoreKind.Range | StoreKind.Multirange,
        ["lower_inc"] = StoreKind.Range | StoreKind.Multirange, ["upper_inc"] = StoreKind.Range | StoreKind.Multirange,
        ["lower_inf"] = StoreKind.Range | StoreKind.Multirange, ["upper_inf"] = StoreKind.Range | StoreKind.Multirange,
        ["cardinality"] = StoreKind.Array, ["length"] = StoreKind.Text
    };

    /// <summary>Those that take a <c>numeric</c> and a number of digits as well.</summary>
    public static readonly IReadOnlySet<string> Rounding = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "round", "trunc" };

    /// <summary>Those that hand back one of their arguments.</summary>
    public static readonly IReadOnlySet<string> Picks = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "coalesce", "nullif", "greatest", "least", "min", "max" };

    /// <summary><c>+</c>, <c>-</c> and <c>*</c>, both operands of one type. Everything narrower overflows.</summary>
    public const StoreKind Computed = StoreKind.Numeric;

    /// <summary><c>/</c> and <c>%</c> by a constant (<see cref="IsDivisor"/>). A <c>double precision</c> raises where the quotient is too small.</summary>
    public const StoreKind Divided = StoreKind.Numeric | StoreKind.Integer;

    /// <summary><c>-x</c>. The least integer has no positive one.</summary>
    public const StoreKind Negated = StoreKind.Numeric | StoreKind.Double | StoreKind.Real;

    /// <summary>Two values of one type, or two numbers.</summary>
    public static readonly IReadOnlySet<ExpressionType> Comparisons = new HashSet<ExpressionType>
        { ExpressionType.Equal, ExpressionType.NotEqual, ExpressionType.LessThan, ExpressionType.LessThanOrEqual, ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual };

    /// <summary>By the store types of the left operand. <c>+</c> and <c>-</c> of ranges raise where the result has a gap.</summary>
    public static readonly IReadOnlyDictionary<PgExpressionType, StoreKind> RangeOperators = new Dictionary<PgExpressionType, StoreKind>
    {
        [PgExpressionType.Contains] = StoreKind.Range | StoreKind.Multirange | StoreKind.Array, [PgExpressionType.ContainedBy] = Numbers | StoreKind.Plain | StoreKind.Range | StoreKind.Multirange | StoreKind.Array,
        [PgExpressionType.Overlaps] = StoreKind.Range | StoreKind.Multirange | StoreKind.Array,
        [PgExpressionType.RangeIsStrictlyLeftOf] = StoreKind.Range | StoreKind.Multirange, [PgExpressionType.RangeIsStrictlyRightOf] = StoreKind.Range | StoreKind.Multirange,
        [PgExpressionType.RangeDoesNotExtendLeftOf] = StoreKind.Range | StoreKind.Multirange, [PgExpressionType.RangeDoesNotExtendRightOf] = StoreKind.Range | StoreKind.Multirange,
        [PgExpressionType.RangeIsAdjacentTo] = StoreKind.Range | StoreKind.Multirange, [PgExpressionType.RangeIntersect] = StoreKind.Range | StoreKind.Multirange,
        [PgExpressionType.RangeUnion] = StoreKind.Multirange, [PgExpressionType.RangeExcept] = StoreKind.Multirange
    };

    /// <summary>The casts with room for every value, by the store types from and to. An integer to a wider one is told by its name.</summary>
    public static readonly IReadOnlySet<(StoreKind From, StoreKind To)> Casts = new HashSet<(StoreKind, StoreKind)>
    {
        (StoreKind.Integer, StoreKind.Numeric), (StoreKind.Numeric, StoreKind.Numeric), (StoreKind.Double, StoreKind.Numeric), (StoreKind.Real, StoreKind.Numeric),
        (StoreKind.Integer, StoreKind.Double), (StoreKind.Real, StoreKind.Double), (StoreKind.Numeric, StoreKind.Double),
        (StoreKind.Integer, StoreKind.Real), (StoreKind.Numeric, StoreKind.Real),
        (StoreKind.Integer, StoreKind.Text), (StoreKind.Numeric, StoreKind.Text), (StoreKind.Double, StoreKind.Text), (StoreKind.Real, StoreKind.Text)
    };

    /// <summary>The nodes that only read, pick or test what they hold, whatever that is.</summary>
    public static readonly IReadOnlySet<Type> Nodes = new HashSet<Type>
    {
        typeof(SqlConstantExpression), typeof(SqlParameterExpression), typeof(CaseExpression), typeof(InExpression), typeof(ExistsExpression), typeof(DistinctExpression), typeof(RowValueExpression),
        typeof(RowNumberExpression), typeof(PgNewArrayExpression), typeof(PgArrayIndexExpression)
    };

    /// <summary>What a mapping hands the database, after its converter.</summary>
    public static Type? Provided(CoreTypeMapping? mapping) => (mapping?.Converter?.ProviderClrType ?? mapping?.ClrType) is { } type ? Nullable.GetUnderlyingType(type) ?? type : null;

    /// <summary>Whether a <c>numeric</c> holds what a number type of .NET with a largest value holds.</summary>
    public static bool IsBounded(CoreTypeMapping mapping) => Provided(mapping) is var type && (type == typeof(decimal) || type == typeof(double) || type == typeof(float) || type == typeof(ulong) || type == typeof(long) || type == typeof(int));

    /// <summary>A constant other than zero. The least integer divided by -1 has no room either.</summary>
    public static bool IsDivisor(SqlExpression value) => value is SqlConstantExpression { Value: decimal and not 0m or int and not (0 or -1) or long and not (0L or -1L) or short and not ((short)0 or (short)-1) };
}
