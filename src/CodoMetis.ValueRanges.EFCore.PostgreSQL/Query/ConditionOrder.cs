using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

#pragma warning disable EF1001 // the nodes Npgsql builds, as in DecimalConversion

/// <summary>
/// Whether PostgreSQL may run the conditions of a statement in another order without another answer (#1078).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL runs conditions by their estimated cost, wherever it moved them. The exact conversion costs more than a cast, so in
/// <c>r.Prices.Contains((decimal)r.Weight) &amp;&amp; r.Total / r.Count &gt; 1m</c> the division would run before the range that excludes a
/// <c>Count</c> of zero, and raise. No SQL keeps the order in every statement, so such a statement keeps PostgreSQL's cast.
/// </para>
/// <para>
/// <b>Two things together make one:</b> a conversion in a place PostgreSQL can move, and a node in such a place that can raise. The
/// places are every table in <c>FROM</c> with all it holds, <c>WHERE</c>, <c>HAVING</c>, <c>GROUP BY</c>, <c>ORDER BY</c> and <c>LIMIT</c>.
/// What the statement or a scalar subquery shows, and what an <c>UPDATE</c> writes, is computed for the rows that are left
/// (<see cref="Places"/>). The whole statement decides, because PostgreSQL moves a condition into and out of subqueries.
/// </para>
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
    {
        var places = Places.Of(statement);
        return places.All(place => ReferenceEquals(convert(place), place)) || !places.Any(place => Raises.In(place, convert));
    }

    /// <summary>The parts of a statement PostgreSQL can run in another order than they are written in.</summary>
    private sealed class Places : ExpressionVisitor
    {
        private readonly List<Expression> _places = [];

        public static List<Expression> Of(Expression statement)
        {
            var places = new Places();
            places.Visit(statement);
            return places._places;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is not SelectExpression select) return base.VisitExtension(node);

            _places.AddRange([.. select.Tables, .. select.GroupBy, .. select.Orderings]);
            _places.AddRange(((SqlExpression?[])[select.Predicate, select.Having, select.Offset, select.Limit]).OfType<Expression>());

            // A subquery in what is shown has places of its own.
            foreach (var shown in select.Projection) Visit(shown.Expression);
            return node;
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
                TableExpressionBase table                     => !IsHarmless(table),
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
                   TableExpression mapped                                                                                 => mapped.Table is ITable,
                   SelectExpression or JoinExpressionBase or SetOperationBase or ValuesExpression or PgUnnestExpression   => true,
                   TableValuedFunctionExpression { IsBuiltIn: true, Name: "unnest" }                                      => true,
                   _                                                                                                      => false
               };

        private static bool IsHarmless(SqlExpression value)
            => value switch
               {
                   // A virtual generated column is computed where it is read.
                   ColumnExpression column                                                  => column.Column is not IColumn { ComputedColumnSql: not null, IsStored: not true },
                   SqlFragmentExpression fragment                                           => fragment.Sql is "*" or "1",
                   // A pattern that ends in its escape character raises.
                   LikeExpression like                                                      => like is { Pattern: SqlConstantExpression { Value: string pattern }, EscapeChar: null } && !pattern.Contains('\\'),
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
                                                                                             || Harmless.Rounding.Contains(function.Name) && arguments is [var rounded, var digits] && Of(rounded) is StoreKind.Numeric && Of(digits) is StoreKind.Integer,
                   _                                                                        => Harmless.Nodes.Contains(value.GetType())
               };

        /// <summary>An unknown type is zero, which every set of flags holds.</summary>
        private static bool IsAdmitted(SqlExpression value, StoreKind admitted) => Of(value) is not StoreKind.Other and var kind && admitted.HasFlag(kind);

        private static bool AreComparable(SqlExpression left, SqlExpression right)
            => Of(left) is not StoreKind.Other and var one && Of(right) is not StoreKind.Other and var other && (one == other || Harmless.Numbers.HasFlag(one) && Harmless.Numbers.HasFlag(other));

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

        /// <summary>A number a <c>decimal</c> holds. A column of a derived table can be a <c>double</c> cast there.</summary>
        private static bool IsStored(SqlExpression value) => value is ColumnExpression { Column: not null } or SqlParameterExpression or SqlConstantExpression || value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: ColumnExpression column } && Of(column) is StoreKind.Integer;

        /// <summary>
        /// Whether PostgreSQL brings a <c>double</c> cast to <c>numeric</c> back to <c>double precision</c>, to compare it with one or pick
        /// between them. Where the conversion makes both <c>numeric</c> there is no such step.
        /// </summary>
        private bool Narrows(SqlExpression value)
        {
            if (!IsMixed(value, Casts.In)) return false;
            return convert(value) is not SqlExpression converted || ReferenceEquals(converted, value) || Met(converted).Count == 0 || IsMixed(converted, _ => true);

            static bool IsMixed(SqlExpression node, Func<SqlExpression, bool> asked)
                => Met(node) is var met && met.Any(one => Of(one) is StoreKind.Double or StoreKind.Real) && met.Any(one => Of(one) is StoreKind.Numeric && asked(one));

            static IReadOnlyList<SqlExpression> Met(SqlExpression node)
                => node switch
                   {
                       SqlBinaryExpression { OperatorType: not (ExpressionType.AndAlso or ExpressionType.OrElse) } binary => [binary.Left, binary.Right],
                       InExpression { Values: { } values } membership                                                    => [membership.Item, .. values],
                       InExpression { Subquery.Projection: [var only] } inner                                            => [inner.Item, only.Expression],
                       CaseExpression choice                                                                             => [.. choice.WhenClauses.Select(clause => clause.Result), .. choice.ElseResult is { } otherwise ? [otherwise] : Array.Empty<SqlExpression>()],
                       SqlFunctionExpression { Arguments: { Count: > 1 } arguments }                                     => arguments,
                       _                                                                                                 => []
                   };
        }

        /// <summary>
        /// What PostgreSQL computes a value in. Its CLR type does not say: a <c>decimal</c> can be kept as <c>real</c>. Nor does its mapping
        /// where it is computed or picked, which has its first operand's.
        /// </summary>
        private static StoreKind Of(SqlExpression value)
        {
            var held = value.TypeMapping is { StoreType: var name } ? StoreKinds.Of(name) : StoreKind.Other;
            return held is not StoreKind.Other && IsFractional(value.Type) && Harmless.Numbers.HasFlag(held) ? DecimalConversion.StoreKindOf(value) : held;
        }

        private static bool IsFractional(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var one && (one == typeof(decimal) || one == typeof(double) || one == typeof(float));

        /// <summary>A cast <c>double</c> among what a value is computed from, or a column of a derived table, which can be one.</summary>
        private sealed class Casts : ExpressionVisitor
        {
            private bool _found;

            public static bool In(SqlExpression value)
            {
                var casts = new Casts();
                casts.Visit(value);
                return casts._found;
            }

            protected override Expression VisitExtension(Expression node)
            {
                _found |= node is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var from } && Of(from) is StoreKind.Double or StoreKind.Real || node is ColumnExpression { Column: null };
                return _found ? node : base.VisitExtension(node);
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
        ["atan"] = StoreKind.Double | StoreKind.Real, ["atan2"] = StoreKind.Double | StoreKind.Real,
        ["scale"] = StoreKind.Numeric, ["trim_scale"] = StoreKind.Numeric,
        ["lower"] = StoreKind.Range | StoreKind.Multirange | StoreKind.Text, ["upper"] = StoreKind.Range | StoreKind.Multirange | StoreKind.Text,
        ["isempty"] = StoreKind.Range | StoreKind.Multirange,
        ["lower_inc"] = StoreKind.Range | StoreKind.Multirange, ["upper_inc"] = StoreKind.Range | StoreKind.Multirange,
        ["lower_inf"] = StoreKind.Range | StoreKind.Multirange, ["upper_inf"] = StoreKind.Range | StoreKind.Multirange,
        ["cardinality"] = StoreKind.Array, ["length"] = StoreKind.Text
    };

    /// <summary>Those that take a <c>numeric</c> and a number of digits as well.</summary>
    public static readonly IReadOnlySet<string> Rounding = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "round", "trunc" };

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
        typeof(RowNumberExpression), typeof(JsonScalarExpression), typeof(PgNewArrayExpression), typeof(PgArrayIndexExpression), typeof(PgAnyExpression)
    };

    /// <summary>A constant other than zero. The least integer divided by -1 has no room either.</summary>
    public static bool IsDivisor(SqlExpression value) => value is SqlConstantExpression { Value: decimal and not 0m or int and not (0 or -1) or long and not (0L or -1L) or short and not ((short)0 or (short)-1) };
}
