using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// A subquery is built from EF Core's immutable SelectExpression constructor, and an element of an array and an aggregate's FILTER
// are Npgsql's own nodes, all internal (EF1001): nothing public builds or shows them once translation is over.
#pragma warning disable EF1001

/// <summary>
/// The SQL that gives a <c>double</c> or <c>float</c> the <see cref="decimal"/> the running .NET gives it, digits and scale, and that rounds
/// and divides converted values as <see cref="decimal"/> does (#1074).
/// </summary>
internal sealed class DecimalSql(IRelationalTypeMappingSource mappings)
{
    /// <summary>
    /// Whether the running .NET converts every digit of a <c>double</c> to <see cref="decimal"/>, as .NET 11 does and .NET 10 does
    /// not. Asked of the runtime by converting one, since a package built for .NET 10 runs on both. The value is no constant: the
    /// compiler would convert it with the runtime it runs on.
    /// </summary>
    public static readonly bool IsExact = (decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A) != 0.1m;

    /// <summary>
    /// The magnitudes below which a <see cref="decimal"/> has fewer than the seven digits .NET 10 keeps of a <c>float</c>, and the
    /// widths of <c>to_char</c>'s digits before each and after the last.
    /// </summary>
    private const string SingleThresholds = "'{1.0000000000000001e-28,1e-27,1e-26,1e-25,1.0000000000000001e-24,1.0000000000000001e-23,1e-22}'::float8[]";

    private const string SingleWidths = "('{19,2,3,4,5,6,7,8}'::int[])";

    /// <summary>The largest <c>double</c> below 2^96 has a <see cref="decimal"/>; the one named here and every one above it have none.</summary>
    private const string Limit = "7.922816251426434e28";

    /// <summary>
    /// The smallest <c>double</c> at which a <see cref="decimal"/> has another number of significant digits: from 1e-28 to 1 a
    /// digit more at each power of ten, since it holds 28 fraction digits; from there one less where 29 digits no longer fit 96
    /// bits, at 7.92281625142643375935439503355 times a power of ten, and 29 again at the next power.
    /// </summary>
    private const string Thresholds =
        "'{1.0000000000000001e-28,1e-27,1e-26,1e-25,1.0000000000000001e-24,1.0000000000000001e-23,1e-22,1.0000000000000001e-21,1.0000000000000001e-20,"
      + "1.0000000000000001e-19,1e-18,1e-17,1.0000000000000001e-16,1e-15,1.0000000000000002e-14,1e-13,1.0000000000000002e-12,1.0000000000000001e-11,"
      + "1e-10,1e-09,1e-08,1.0000000000000001e-07,1.0000000000000002e-06,1e-05,0.0001,0.001,0.01,0.1,1,7.922816251426434,10,79.22816251426434,100,"
      + "792.2816251426434,1000,7922.816251426434,10000,79228.16251426435,100000,792281.6251426435,1000000,7922816.251426434,10000000,79228162.51426435,"
      + "100000000,792281625.1426435,1000000000,7922816251.4264345,10000000000,79228162514.26434,100000000000,792281625142.6434,1000000000000,"
      + "7922816251426.435,10000000000000,79228162514264.34,100000000000000,792281625142643.5,1000000000000000,7922816251426434,1e16,"
      + "7.922816251426435e16,1e17,7.922816251426435e17,1e18,7.922816251426434e18,1e19,7.922816251426434e19,1e20,7.922816251426434e20,1e21,"
      + "7.922816251426434e21,1e22,7.922816251426435e22,1.0000000000000001e23,7.922816251426434e23,1.0000000000000001e24,7.922816251426434e24,1e25,"
      + "7.922816251426434e25,1e26,7.922816251426434e26,1e27,7.922816251426434e27,1.0000000000000002e28,7.922816251426434e28}'::float8[]";

    /// <summary>The width of <c>to_char</c>'s digits before each threshold and after the last, <c>9.</c> included.</summary>
    private static readonly string Widths =
        "('{" + string.Join(',', (int[])[30, .. Enumerable.Range(2, 29), .. Enumerable.Range(0, 57).Select(i => i % 2 == 0 ? 29 : 30)]) + "}'::int[])";

    /// <summary>The powers of ten from 1 to 1e28: the bucket is the number of digits before the point.</summary>
    private static readonly string Powers = "'{" + string.Join(',', Enumerable.Range(0, 29).Select(power => "1e" + power.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "}'::float8[]";

    /// <summary>The alias of the subquery that names a value once, as <c>vd.x</c>, or <c>vd.x</c> and <c>vd.y</c>.</summary>
    private const string Alias = "vd";

    private readonly RelationalTypeMapping _bool   = mappings.FindMapping(typeof(bool))!;
    private readonly RelationalTypeMapping _int    = mappings.FindMapping(typeof(int))!;
    private readonly RelationalTypeMapping _text   = mappings.FindMapping(typeof(string), "text")!;
    // Named float8, so the SQL generator writes the cast (see FiniteFloatSql.Tested).
    private readonly RelationalTypeMapping _float8 = mappings.FindMapping(typeof(double), "float8")!;

    /// <summary><c>numeric</c> without a precision.</summary>
    public RelationalTypeMapping Numeric { get; } = mappings.FindMapping(typeof(decimal), "numeric")!;

    /// <summary>
    /// The <see cref="decimal"/> the running .NET converts <paramref name="value"/> to. .NET 11 takes the exact binary value of a
    /// <c>double precision</c> or a <c>real</c>, rounded once, half to even, to the digits a <see cref="decimal"/> holds. .NET 10
    /// rounds a <c>real</c> to seven digits the same way; a <c>double precision</c> it converts as PostgreSQL does, which the caller
    /// leaves as it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>to_char(x, '9.99…EEEE')</c> prints as many
    /// digits of the exact value as the format asks for, rounded half to even by the C library; without <c>EEEE</c> it stops at
    /// 15. So the digits a <see cref="decimal"/> of that magnitude holds are looked up and printed. Held against .NET over
    /// 700,000 values (<c>DecimalConversionParityTests</c> holds a generated part of them).
    /// </para>
    /// <para>
    /// The scale matters as well: the text shows it, and of two equal values <c>Math.Min</c> returns one. A value a
    /// <see cref="decimal"/> holds with digits to spare has the scale it needs, <c>1.25</c>; any other has them all,
    /// <c>2.3333333333333334813630699500</c>. It has digits to spare when it is a whole number once multiplied by 2 to one less than
    /// the fraction digits it may have, because a binary fraction of k digits has k decimal ones.
    /// </para>
    /// <para>
    /// A value outside <see cref="decimal"/>'s range, where .NET throws, a <c>NaN</c> and an infinity are cast as before: a query may
    /// meet one in a row its filter leaves out in memory, so it must not raise.
    /// </para>
    /// </remarks>
    /// <param name="value">What is converted.</param>
    /// <param name="single">Whether it is a <c>real</c>.</param>
    /// <param name="type">The type the result is declared as.</param>
    /// <param name="mapping">Its mapping, <c>numeric</c> where none is given.</param>
    /// <returns><see langword="null"/> where the value can't be moved into the subquery that names it (<see cref="Movable"/>).</returns>
    public SqlExpression? AsDotNet(SqlExpression value, bool single, Type type, RelationalTypeMapping? mapping)
    {
        // The value stands thirteen times in the SQL. One that is more than a column or a small sum is named once in a subquery,
        // which also keeps a conversion inside a conversion from multiplying.
        Func<SqlExpression, SqlExpression> converted = IsExact ? Converted : Seven;
        return Size.Of(value) <= 5 ? converted(value) : Movable(value) is { } moved ? Named(moved, x => converted(x)) : null;

        SqlExpression Seven(SqlExpression x)
        {
            var magnitude = Function("abs", x.Type, x.TypeMapping, x);
            var width     = new PgArrayIndexExpression(Fragment(SingleWidths, typeof(int[])), Binary(ExpressionType.Add, Function("width_bucket", typeof(int), _int, Cast(magnitude, typeof(double), _float8), Fragment(SingleThresholds, typeof(double[]))), Fragment("1", typeof(int), _int), typeof(int), _int), nullable: true, typeof(int), _int);
            var format    = Function("concat", typeof(string), _text, Function("rpad", typeof(string), _text, Fragment("'9.'", typeof(string), _text), width, Fragment("'9'", typeof(string), _text)), Fragment("'EEEE'", typeof(string), _text));
            return new CaseExpression(
                [new CaseWhenClause(Binary(ExpressionType.LessThan, magnitude, Fragment(Limit, x.Type, x.TypeMapping), typeof(bool), _bool), Function("trim_scale", type, mapping ?? Numeric, Function("round", typeof(decimal), Numeric, Printed(x, format), Fragment("28", typeof(int), _int))))],
                Cast(x, type, mapping ?? Numeric));
        }

        SqlExpression Converted(SqlExpression x)
        {
            var magnitude = Function("abs", x.Type, x.TypeMapping, x);
            var wide      = single ? Cast(magnitude, typeof(double), _float8) : (SqlExpression)magnitude;
            var before    = Function("width_bucket", typeof(int), _int, wide, Fragment(Powers, typeof(double[])));
            var shifted   = Binary(ExpressionType.Multiply, x, Function("power", typeof(double), _float8, Fragment("2::float8", typeof(double), _float8), Binary(ExpressionType.Subtract, Fragment("28", typeof(int), _int), before, typeof(int), _int)), typeof(double), _float8);
            var bucket    = Function("width_bucket", typeof(int), _int, wide, Fragment(Thresholds, typeof(double[])));
            var width     = new PgArrayIndexExpression(Fragment(Widths, typeof(int[])), Binary(ExpressionType.Add, bucket, Fragment("1", typeof(int), _int), typeof(int), _int), nullable: true, typeof(int), _int);
            var format    = Function("concat", typeof(string), _text, Function("rpad", typeof(string), _text, Fragment("'9.'", typeof(string), _text), width, Fragment("'9'", typeof(string), _text)), Fragment("'EEEE'", typeof(string), _text));

            return new CaseExpression(
                [
                    // NaN is above every number in PostgreSQL.
                    new CaseWhenClause(Is(ExpressionType.GreaterThanOrEqual, magnitude, Limit), Cast(x, type, mapping ?? Numeric)),
                    // Below the last digit of a decimal: half of it is rounded to even, to zero.
                    new CaseWhenClause(Is(ExpressionType.LessThanOrEqual, magnitude, "5e-29"), Fragment("0", type, mapping ?? Numeric)),
                    new CaseWhenClause(Is(ExpressionType.LessThan, magnitude, "1.0000000000000001e-28"), Binary(ExpressionType.Multiply, Cast(Function("sign", x.Type, x.TypeMapping, x), type, Numeric), Fragment("0.0000000000000000000000000001", type, Numeric), type, mapping ?? Numeric)),
                    new CaseWhenClause(
                        Binary(ExpressionType.Equal, shifted, Function("trunc", typeof(double), _float8, shifted), typeof(bool), _bool),
                        Function("trim_scale", type, mapping ?? Numeric, Printed(x, Fragment("'9.9999999999999999999999999999EEEE'", typeof(string), _text))))
                ],
                // Rounded up to the next power of ten, to_char prints a digit less: below 1 all 28 fraction digits are written.
                Binary(
                    ExpressionType.Add,
                    Printed(x, format),
                    new CaseExpression([new CaseWhenClause(Is(ExpressionType.LessThan, magnitude, "1"), Fragment("0.0000000000000000000000000000", type, Numeric))], Fragment("0", type, Numeric)),
                    type, mapping ?? Numeric));

            SqlBinaryExpression Is(ExpressionType comparison, SqlExpression left, string right) => Binary(comparison, left, Fragment(right, left.Type, left.TypeMapping), typeof(bool), _bool);
        }

        SqlExpression Printed(SqlExpression x, SqlExpression format) => Cast(Function("to_char", typeof(string), _text, x, format), type, mapping ?? Numeric);
    }

    /// <summary>
    /// <paramref name="value"/>, a sum, difference or product <c>numeric</c> computes exactly, as <see cref="decimal"/> rounds it:
    /// half to even at the largest scale whose digits fit 96 bits, 28 at most, and unchanged where they fit already.
    /// <see langword="null"/> where the value can't be moved into the subquery that names it (<see cref="Movable"/>).
    /// </summary>
    /// <remarks>
    /// A converted value has up to 29 digits, so <c>(decimal)r.Weight * 1.1m</c> has 30 in <c>numeric</c>, which Npgsql refuses to
    /// read (<see cref="OverflowException"/>), and which is not the number memory compares. <c>DecimalRange.Length</c> rounds by
    /// the same rule (#669).
    /// </remarks>
    public SqlExpression? Fitted(SqlExpression value)
        => Movable(value) is { } moved ? Named(moved, _ => Fragment(Fit("vd.x"), value.Type, Numeric)) : null;

    /// <summary>
    /// <paramref name="quotient"/> as <see cref="decimal"/> divides: 28 fraction digits at most, half to even, without zeros at the
    /// end but for the scale the dividend has more than the divisor, <c>1.00m / 2m</c> is <c>0.50</c>. An infinity and a <c>NaN</c> have no
    /// scale, and stay what they are.
    /// </summary>
    public SqlExpression? Divided(SqlBinaryExpression quotient)
        => Movable(quotient) is SqlBinaryExpression { Left: var dividend, Right: var divisor }
               ? Subquery(
                   [new ProjectionExpression(dividend, "x"), new ProjectionExpression(divisor, "y")],
                   Fragment(
                       "(SELECT CASE WHEN vq.z * vd.y = vd.x THEN COALESCE(round(trim_scale(vq.z), greatest(scale(trim_scale(vq.z)), "
                     + $"{Scale(dividend, "vd.x")} - {Scale(divisor, "vd.y")})), vq.z) ELSE trim_scale(vq.z) END "
                     + $"FROM (SELECT {Fit("vp.p")} AS z FROM (SELECT round(vd.x, 60) / vd.y AS p) AS vp OFFSET 0) AS vq)", quotient.Type, Numeric))
               : null;

    /// <summary>
    /// <paramref name="remainder"/> with <see cref="decimal"/>'s scale: .NET hands back a dividend smaller than the divisor as it is,
    /// <c>0.5m % 7.125m</c> is <c>0.5</c>, where <c>numeric</c> gives it the digits of the divisor.
    /// </summary>
    public SqlExpression? Remainder(SqlBinaryExpression remainder)
        => Movable(remainder) is SqlBinaryExpression { Left: var dividend, Right: var divisor }
               ? Subquery(
                   [new ProjectionExpression(dividend, "x"), new ProjectionExpression(divisor, "y")],
                   Fragment($"CASE WHEN abs(vd.x) < abs(vd.y) THEN round(vd.x, {Scale(dividend, "vd.x")}) ELSE COALESCE(round(vd.x % vd.y, greatest({Scale(dividend, "vd.x")}, {Scale(divisor, "vd.y")})), vd.x % vd.y) END", remainder.Type, Numeric))
               : null;

    /// <summary>The average of <paramref name="values"/>: .NET divides their sum by their number.</summary>
    public SqlExpression? Average(SqlExpression values, Type type)
        => Fitted(Function("sum", type, Numeric, values)) is { } sum
               ? Divided(Binary(ExpressionType.Divide, sum, Cast(Function("count", typeof(long), mappings.FindMapping(typeof(long))!, values), type, Numeric), type, Numeric))
               : null;

    /// <summary>EF Core writes the constant <c>3m</c> as <c>3.0</c>, which has a digit more than the <see cref="decimal"/>.</summary>
    private static string Scale(SqlExpression operand, string name)
        => operand is SqlConstantExpression { Value: decimal constant } ? constant.Scale.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"scale({name})";

    /// <summary><paramref name="value"/> rounded half to even, as <c>Math.Round</c> and <c>Convert.ToInt32</c> round a <see cref="decimal"/>; <c>round(numeric)</c> goes away from zero.</summary>
    public SqlExpression? HalfEven(SqlExpression value, SqlExpression? digits)
        => Movable(value) is { } moved && (digits is null || Movable(digits) is not null)
               ? Subquery(
                   [new ProjectionExpression(moved, "x"), new ProjectionExpression(digits ?? Fragment("0", typeof(int), _int), "y")],
                   Fragment("CASE WHEN scale(vd.x) <= vd.y THEN vd.x WHEN (abs(vd.x) * power(10.0, vd.y) + 0.5) % 2.0 = 1.0 THEN trunc(vd.x, vd.y) ELSE round(vd.x, vd.y) END", value.Type, Numeric))
               : null;

    private static string Fit(string x)
        => $"CASE WHEN abs({x}) >= 79228162514264337593543950335.5 THEN {x} ELSE (SELECT CASE WHEN scale({x}) <= vk.k THEN {x} "
         + $"WHEN (abs({x}) * power(10.0, vk.k) + 0.5) % 2.0 = 1.0 THEN trunc({x}, vk.k) ELSE round({x}, vk.k) END "
         + $"FROM (SELECT vn.n - (abs({x}) * power(10.0, vn.n) >= 79228162514264337593543950335.5)::int AS k "
         + $"FROM (SELECT 29 - length(trunc(abs({x}))::text) AS n) AS vn) AS vk) END";

    /// <summary>
    /// <paramref name="value"/> in a form that means the same inside a subquery, or <see langword="null"/>. An aggregate belongs to
    /// the query whose columns it reads, so <c>count(*)</c> would count the subquery's one row: it is written over a column the
    /// value holds, <c>count(r."Weight" IS NULL)</c>, which counts the same rows. Where there is no column, as beside
    /// <c>sum(1)</c>, there is no such form.
    /// </summary>
    public SqlExpression? Movable(SqlExpression value)
    {
        var aggregates = new Aggregates();
        aggregates.Visit(value);
        if (aggregates.Untied.Count == 0) return value;
        return aggregates.Column is { } column && aggregates.Untied.All(IsCountOfRows)
                   ? (SqlExpression)new Tied(aggregates.Untied, new SqlUnaryExpression(ExpressionType.Equal, column, typeof(bool), _bool)).Visit(value)
                   : null;

        static bool IsCountOfRows(SqlFunctionExpression aggregate) => aggregate is { Name: "count" or "COUNT", Arguments: [SqlFragmentExpression { Sql: "*" }] };
    }

    /// <summary>
    /// <c>(SELECT &lt;result&gt; FROM (SELECT &lt;value&gt; AS x OFFSET 0) AS vd)</c>. The alias is always the same one, so two equal
    /// expressions stay equal, as a grouping key and its projection must be; <paramref name="value"/> can't see it, so a nested one
    /// is not mistaken for it. <c>OFFSET 0</c> keeps PostgreSQL from writing the value into every place it is used.
    /// </summary>
    public ScalarSubqueryExpression Named(SqlExpression value, Func<ColumnExpression, SqlExpression> result)
        => Subquery([new ProjectionExpression(value, "x")], result(new ColumnExpression("x", Alias, value.Type, value.TypeMapping, nullable: true)));

    private ScalarSubqueryExpression Subquery(IReadOnlyList<ProjectionExpression> values, SqlExpression result)
        => new(Select(null, [Select(Alias, [], values, Fragment("0", typeof(int), _int))], [new ProjectionExpression(result, "")]));

    public static SelectExpression Select(string? alias, IReadOnlyList<TableExpressionBase> tables, IReadOnlyList<ProjectionExpression> projections, SqlExpression? offset = null)
        => new(
            alias,
            tables,
            predicate: null,
            groupBy: [],
            having: null,
            projections: projections,
            distinct: false,
            orderings: [],
            offset: offset,
            limit: null,
            sqlAliasManager: new SqlAliasManager());

    public static SqlUnaryExpression Cast(SqlExpression value, Type type, RelationalTypeMapping mapping) => new(ExpressionType.Convert, value, type, mapping);

    private static SqlBinaryExpression Binary(ExpressionType operation, SqlExpression left, SqlExpression right, Type type, RelationalTypeMapping? mapping) => new(operation, left, right, type, mapping);

    public static SqlFunctionExpression Function(string name, Type type, RelationalTypeMapping? mapping, params SqlExpression[] arguments)
        => new(name, arguments, nullable: true, argumentsPropagateNullability: [.. arguments.Select(_ => true)], type, mapping);

    public static SqlFragmentExpression Fragment(string sql, Type type, RelationalTypeMapping? mapping = null) => new(sql, type, mapping);

    private static readonly HashSet<string> AggregateNames = new(StringComparer.OrdinalIgnoreCase) { "sum", "avg", "min", "max", "count" };

    public static bool IsAggregate(SqlFunctionExpression function) => function.IsBuiltIn && AggregateNames.Contains(function.Name);

    /// <summary>The aggregates of an expression that read no column of the query around it, in their arguments or their FILTER, and a column it holds.</summary>
    private sealed class Aggregates : ExpressionVisitor
    {
        public List<SqlFunctionExpression> Untied { get; } = [];

        public ColumnExpression? Column { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            switch (node)
            {
                // Its aggregates are its own, or tied already.
                case SelectExpression:
                    Column ??= OuterColumn.Of(node);
                    return node;

                case ColumnExpression column:
                    Column ??= column;
                    return node;

                case SqlFunctionExpression function when IsAggregate(function):
                    var read = (function.Arguments ?? []).Append(function is PgFunctionExpression { AggregatePredicate: { } filter } ? filter : null)
                                                         .Select(part => part is null ? null : OuterColumn.Of(part)).FirstOrDefault(column => column is not null);
                    Column ??= read;
                    if (read is null) Untied.Add(function);
                    return node;

                default:
                    return base.VisitExtension(node);
            }
        }
    }

    /// <summary>A column an expression reads that no table inside it has.</summary>
    private sealed class OuterColumn : ExpressionVisitor
    {
        private readonly HashSet<string>        _inside  = new(StringComparer.Ordinal);
        private readonly List<ColumnExpression> _columns = [];

        public static ColumnExpression? Of(Expression expression)
        {
            var finder = new OuterColumn();
            finder.Visit(expression);
            return finder._columns.FirstOrDefault(column => !finder._inside.Contains(column.TableAlias));
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is TableExpressionBase { Alias: { } alias }) _inside.Add(alias);
            if (node is ColumnExpression column) _columns.Add(column);
            return base.VisitExtension(node);
        }
    }

    private sealed class Tied(List<SqlFunctionExpression> counts, SqlExpression tie) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SelectExpression ? node
             : node is SqlFunctionExpression function && counts.Contains(function) ? function.Update(function.Instance, [tie])
             : base.VisitExtension(node);
    }

    /// <summary>How many nodes an expression has. A subquery, and a value PostgreSQL has to look up in a document or an array, counts as many.</summary>
    private sealed class Size : ExpressionVisitor
    {
        private int _nodes;

        public static int Of(Expression value)
        {
            var size = new Size();
            size.Visit(value);
            return size._nodes;
        }

        protected override Expression VisitExtension(Expression node)
        {
            _nodes += node is SelectExpression or JsonScalarExpression or PgArrayIndexExpression ? 100 : 1;
            return _nodes > 100 ? node : base.VisitExtension(node);
        }
    }
}
