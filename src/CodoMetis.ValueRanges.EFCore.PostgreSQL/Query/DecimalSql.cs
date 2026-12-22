using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// A subquery is built from EF Core's immutable SelectExpression constructor and an element of an array is Npgsql's
// PgArrayIndexExpression, both internal (EF1001): nothing public builds them once translation is over.
#pragma warning disable EF1001

/// <summary>
/// The SQL that gives a <c>double</c> or <c>float</c> the <see cref="decimal"/> the running .NET gives it, and rounds a computed
/// <c>numeric</c> to the digits a <see cref="decimal"/> holds (#1074).
/// </summary>
internal sealed class DecimalSql(IRelationalTypeMappingSource mappings)
{
    /// <summary>
    /// Whether the running .NET converts every digit of a <c>double</c> to <see cref="decimal"/>, as .NET 11 does and .NET 10 does
    /// not. Asked of the runtime by converting one, since a package built for .NET 10 runs on both. The value is no constant: the
    /// compiler would convert it with the runtime it runs on.
    /// </summary>
    public static readonly bool IsExact = (decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A) != 0.1m;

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

    /// <summary>
    /// The width of <c>to_char</c>'s digits before each threshold and after the last, <c>9.</c> included. Below 1e-28 all 29
    /// digits, so the rounding to 28 fraction digits afterwards is the only one.
    /// </summary>
    private static readonly string Widths =
        "('{" + string.Join(',', (int[])[30, .. Enumerable.Range(2, 29), .. Enumerable.Range(0, 57).Select(i => i % 2 == 0 ? 29 : 30)]) + "}'::int[])";

    /// <summary>
    /// The same for the seven digits .NET 10 keeps of a <c>float</c>: fewer below 1e-22, where a <see cref="decimal"/> has no more
    /// than 28 fraction digits.
    /// </summary>
    private const string SingleThresholds = "'{1.0000000000000001e-28,1e-27,1e-26,1e-25,1.0000000000000001e-24,1.0000000000000001e-23,1e-22}'::float8[]";

    private const string SingleWidths = "('{19,2,3,4,5,6,7,8}'::int[])";

    /// <summary>The column <c>x</c> of the subquery that names a value once.</summary>
    private const string Alias = "vd";

    private readonly RelationalTypeMapping  _bool    = mappings.FindMapping(typeof(bool))!;
    private readonly RelationalTypeMapping  _int     = mappings.FindMapping(typeof(int))!;
    private readonly RelationalTypeMapping  _text    = mappings.FindMapping(typeof(string), "text")!;

    /// <summary><c>numeric</c> without a precision.</summary>
    public RelationalTypeMapping Numeric { get; } = mappings.FindMapping(typeof(decimal), "numeric")!;

    /// <summary>
    /// The <see cref="decimal"/> the running .NET converts <paramref name="value"/> to, a <c>double precision</c> or, where
    /// <paramref name="single"/> says so, a <c>real</c>. .NET 11 rounds the exact binary value once, half to even, to the digits a
    /// <see cref="decimal"/> holds. .NET 10 rounds a <c>float</c> to seven digits the same way; a <c>double</c> it converts as
    /// PostgreSQL does, which the caller writes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>to_char(x, '9.99…EEEE')</c> prints as many
    /// digits of the exact value as the format asks for, rounded half to even by the C library; without <c>EEEE</c> it stops at
    /// 15. So the digits a <see cref="decimal"/> of that magnitude holds are looked up and printed. Held against .NET over
    /// 700,000 values (<c>DecimalConversionParityTests</c> holds a generated part of them).
    /// </para>
    /// <para>
    /// <c>trim_scale</c>, because <c>1.25</c> is <c>1.25</c> in .NET and not <c>1.2500000000000000000000000000</c>, which its text
    /// shows. A value outside <see cref="decimal"/>'s range, where .NET throws, a <c>NaN</c> and an infinity are cast as before: a
    /// query may meet one in a row its filter leaves out in memory, so it must not raise.
    /// </para>
    /// </remarks>
    public SqlExpression AsDotNet(SqlExpression value, bool single, Type type, RelationalTypeMapping? mapping)
    {
        var (thresholds, widths) = IsExact || !single ? (Thresholds, Widths) : (SingleThresholds, SingleWidths);

        // The value stands four times in the SQL. One that is more than a column or a small sum is named once in a subquery, which
        // also keeps a conversion inside a conversion from multiplying.
        return Size.Of(value) <= 5
                   ? Converted(value)
                   : Named(value, Converted);

        SqlExpression Converted(SqlExpression x)
        {
            var magnitude = Function("abs", x.Type, x.TypeMapping, x);
            var bucket    = Function("width_bucket", typeof(int), _int, magnitude, Fragment(thresholds, typeof(double[])));
            var width     = new PgArrayIndexExpression(
                Fragment(widths, typeof(int[])), new SqlBinaryExpression(ExpressionType.Add, bucket, Fragment("1", typeof(int), _int), typeof(int), _int), nullable: true, typeof(int), _int);
            var format    = Function("concat", typeof(string), _text, Function("rpad", typeof(string), _text, Fragment("'9.'", typeof(string), _text), width, Fragment("'9'", typeof(string), _text)), Fragment("'EEEE'", typeof(string), _text));
            var digits    = Cast(Function("to_char", typeof(string), _text, x, format), typeof(decimal), Numeric);

            return new CaseExpression(
                [new CaseWhenClause(
                    new SqlBinaryExpression(ExpressionType.LessThan, magnitude, Fragment(Limit, x.Type, x.TypeMapping), typeof(bool), _bool),
                    Function("trim_scale", type, mapping, Function("round", typeof(decimal), Numeric, digits, Fragment("28", typeof(int), _int))))],
                Cast(x, type, mapping ?? Numeric));
        }
    }

    /// <summary>
    /// <paramref name="value"/>, a sum, product or quotient <c>numeric</c> computes exactly, as <see cref="decimal"/> rounds it:
    /// half to even at the largest scale whose digits fit 96 bits, 28 at most, and unchanged where they fit already.
    /// </summary>
    /// <remarks>
    /// A converted value has up to 29 digits, so <c>(decimal)r.Weight * 1.1m</c> has 30 in <c>numeric</c>, which Npgsql refuses to
    /// read (<see cref="OverflowException"/>), and which is not the number memory compares. <c>DecimalRange.Length</c> rounds by
    /// the same rule (#669).
    /// </remarks>
    public SqlExpression Fitted(SqlExpression value)
        => Named(value, _ => Fragment(Fit, value.Type, Numeric));

    private const string Fit =
        "CASE WHEN abs(vd.x) >= 79228162514264337593543950335.5 THEN vd.x ELSE (SELECT CASE WHEN scale(vd.x) <= vk.k THEN vd.x "
      + "WHEN (abs(vd.x) * power(10.0, vk.k) + 0.5) % 2.0 = 1.0 THEN trunc(vd.x, vk.k) ELSE round(vd.x, vk.k) END "
      + "FROM (SELECT vn.n - (abs(vd.x) * power(10.0, vn.n) >= 79228162514264337593543950335.5)::int AS k "
      + "FROM (SELECT 29 - length(trunc(abs(vd.x))::text) AS n) AS vn) AS vk) END";

    /// <summary>A dividend with enough fraction digits that the quotient is rounded once, by <see cref="Fitted"/>.</summary>
    public SqlExpression Dividend(SqlExpression value) => Function("round", value.Type, Numeric, value, Fragment("40", typeof(int), _int));

    public static SqlUnaryExpression Cast(SqlExpression value, Type type, RelationalTypeMapping mapping) => new(ExpressionType.Convert, value, type, mapping);

    /// <summary>
    /// <c>(SELECT &lt;result&gt; FROM (SELECT &lt;value&gt; AS x OFFSET 0) AS vd)</c>. The alias is always the same one, so two equal
    /// expressions stay equal, as a grouping key and its projection must be; <paramref name="value"/> can't see it, so a nested one
    /// is not mistaken for it. <c>OFFSET 0</c> keeps PostgreSQL from writing the value into every place it is used.
    /// </summary>
    private ScalarSubqueryExpression Named(SqlExpression value, Func<ColumnExpression, SqlExpression> result)
        => new(Select(
            null,
            [Select(Alias, [], new ProjectionExpression(value, "x"), Fragment("0", typeof(int), _int))],
            new ProjectionExpression(result(new ColumnExpression("x", Alias, value.Type, value.TypeMapping, nullable: true)), "")));

    private static SelectExpression Select(string? alias, IReadOnlyList<TableExpressionBase> tables, ProjectionExpression projection, SqlExpression? offset = null)
        => new(
            alias,
            tables,
            predicate: null,
            groupBy: [],
            having: null,
            projections: [projection],
            distinct: false,
            orderings: [],
            offset: offset,
            limit: null,
            sqlAliasManager: new SqlAliasManager());

    private static SqlFunctionExpression Function(string name, Type type, RelationalTypeMapping? mapping, params SqlExpression[] arguments)
        => new(name, arguments, nullable: true, argumentsPropagateNullability: [.. arguments.Select(_ => true)], type, mapping);

    private static SqlFragmentExpression Fragment(string sql, Type type, RelationalTypeMapping? mapping = null) => new(sql, type, mapping);

    /// <summary>How many nodes an expression has; a subquery counts as many.</summary>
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
            _nodes += node is SelectExpression ? 100 : 1;
            return _nodes > 100 ? node : base.VisitExtension(node);
        }
    }
}
