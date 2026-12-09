using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// generate_series is a PgTableValuedFunctionExpression, which is internal to Npgsql (EF1001), as in RangeSeries.
#pragma warning disable EF1001

/// <summary>
/// The pieces of one range, <c>range.Split(step)</c>, as a row source: one row per piece, and the piece as memory
/// builds it, for a question asked of them (#652).
/// </summary>
/// <remarks>
/// <para>
/// Memory starts piece <c>n</c> at <c>Start + n × step</c>, counted from the start, ends each piece where the next
/// starts, and lets the first keep the range's lower bound and the last its upper bound (<c>RangeSplitting</c>). A
/// boundary at or past where the range stops, or past the element type's last value, makes the piece before it the
/// last. Each row of the series is a boundary, and its piece is built from it.
/// </para>
/// <para>
/// <b>A discrete range</b> (a number, a date, a month) walks memory's values with <see cref="RangeSeries"/>, the
/// series of <c>Values(step)</c>: its unbounded guard, its step check, the date sentinels and the month step are the
/// same. Memory builds a piece as the closed range from a boundary to the day (or the number) before the next, and
/// the last to the range's last value, so the SQL builds it the same way, from the values as memory reads them: an
/// extreme becomes its sentinel, as Npgsql writes it. A month range's last piece is the range cut at the
/// boundary, keeping its stored end, which is where its last month ends.
/// </para>
/// <para>
/// <b>A continuous range</b> (a decimal, a time, a timestamp) walks a series from its start to where it stops, one
/// step apart. A piece is the range intersected with the window from its boundary to the next, unbounded on the
/// side of the first piece's start and of the last piece's end, so those keep the range's own bounds, inclusivity
/// and sentinels included. A time steps as a timestamp on 2000-01-01, so a step past midnight ends the walk rather
/// than wrapping, as memory's <c>TimeOnly</c> does. A timestamp's <c>-infinity</c> starts from memory's first value,
/// 0001-01-01, and its <c>infinity</c> stops before 10000-01-01, which a boundary of whole microseconds reaches
/// only where memory's <c>MaxValue</c> does. NodaTime's first instant is in 9998 BC, before PostgreSQL's first
/// timestamp, so a range from <c>-infinity</c> raises, as does an infinite bound with Npgsql's infinity conversions
/// off, which memory cannot load.
/// </para>
/// <para>
/// <b>The step</b> of a time or timestamp is bound as a whole number of its units (<see cref="SplitStep"/>), and
/// one that is not a whole number of microseconds raises, as PostgreSQL cannot hold memory's boundaries. It steps
/// as an interval of hours and seconds, never days, which a <c>timestamptz</c> would add in the session's time
/// zone. A decimal steps exactly in <c>numeric</c>, where <see cref="decimal"/> rounds a value it cannot hold in 28
/// digits: a range whose boundaries <see cref="decimal"/> cannot hold exactly raises. Measured on PostgreSQL 16 and 18.
/// </para>
/// </remarks>
internal static class RangeSplit
{
    /// <summary>Hours a step is cut to: 2,000,000,000 hours pass any range, and keep a boundary inside PostgreSQL's timestamps.</summary>
    private const int WidestHours = 2_000_000_000;

    private const long MicrosecondsPerHour = 3_600_000_000;

    /// <summary>2^96: <see cref="decimal"/> holds a value exactly when it is below this, times ten to its scale, with a scale of 28 or less.</summary>
    private const string DecimalLimit = "79228162514264337593543950336";

    /// <summary>A range's pieces as rows.</summary>
    /// <param name="Table">The <c>generate_series</c> call, under its alias.</param>
    /// <param name="Piece">The piece the row's boundary starts, as memory builds it.</param>
    /// <param name="Rows">The test that keeps only the boundaries before where the range stops, or <see langword="null"/>.</param>
    public readonly record struct Pieces(TableExpressionBase Table, SqlExpression Piece, SqlExpression? Rows);

    /// <summary>The pieces of <paramref name="r"/>, a range of type <paramref name="range"/>, <paramref name="step"/> apart.</summary>
    public static Pieces Build(
        SqlExpression r, IRangeTypeDefinition range, string alias, IRelationalTypeMappingSource typeMappingSource, SqlExpression step)
        => range.IsDiscrete
               ? Discrete(r, range, alias, typeMappingSource, step)
               : Continuous(r, range, alias, typeMappingSource, step);

    private static Pieces Discrete(
        SqlExpression r, IRangeTypeDefinition range, string alias, IRelationalTypeMappingSource typeMappingSource, SqlExpression step)
    {
        var sql    = new Sql(typeMappingSource);
        var series = RangeSeries.Build(r, range, alias, typeMappingSource, step);
        var x      = series.Column;

        // Whether a piece follows: the next boundary is at most the last value. A number adds in a wider type, where
        // the sum cannot overflow; a date adds the interval RangeSeries cut to stay inside PostgreSQL's timestamps.
        var next = new SqlBinaryExpression(ExpressionType.Add, x, series.Step, x.Type, x.TypeMapping);
        var more = new SqlBinaryExpression(
            ExpressionType.LessThanOrEqual,
            range.ElementStoreType switch
            {
                "integer" => new SqlBinaryExpression(ExpressionType.Add, sql.Cast(x, typeof(long), "bigint"), series.Step, typeof(long), sql.Mapping(typeof(long), "bigint")),
                "bigint"  => new SqlBinaryExpression(ExpressionType.Add, sql.Cast(x, typeof(decimal), "numeric"), series.Step, typeof(decimal), sql.Mapping(typeof(decimal), "numeric")),
                _         => next
            },
            series.Last, typeof(bool), sql.Bool);

        // A month range's last piece keeps the range's stored end, where its last month ends; every other range's
        // ends on its last value, as memory reads it.
        var last = range.CoarseUpperBound is not null
                       ? sql.Intersect(r, range, sql.Range(range, series.Value, null, "[)"))
                       : sql.Range(range, series.Value, series.Read(series.Last), "[]");

        // Every other piece ends where the next starts. Memory builds it closed, to the value before, and an extreme
        // there is its sentinel ([0001-01-01,0001-01-01] is stored [-infinity,-infinity]); a month range's ends at the
        // first day of the next month, as it is stored.
        var middle = range.CoarseUpperBound is not null
                         ? sql.Range(range, series.Value, series.Cast(next), "[)")
                         : sql.Range(
                             range, series.Value,
                             series.Read(new SqlBinaryExpression(
                                 ExpressionType.Subtract, next,
                                 range.ElementStoreType == "date" ? new SqlFragmentExpression("INTERVAL '1 day'", typeof(object), null) : new SqlConstantExpression(1, sql.Mapping(typeof(int), "integer")),
                                 x.Type, x.TypeMapping)),
                             "[]");
        var piece = new CaseExpression([new CaseWhenClause(more, middle)], last);
        return new Pieces(series.Table, piece, null);
    }

    private static Pieces Continuous(
        SqlExpression r, IRangeTypeDefinition range, string alias, IRelationalTypeMappingSource typeMappingSource, SqlExpression step)
    {
        var sql     = new Sql(typeMappingSource);
        var element = typeof(Nullable<>).MakeGenericType(range.ElementClrType);
        var mapping = range.ElementTypeMapping ?? typeMappingSource.FindMapping(range.ElementClrType, range.ElementStoreType);
        var lower   = sql.Function("lower", [r], element, mapping);
        var upper   = sql.Function("upper", [r], element, mapping);

        // The timeline the series walks, and how a value of it reads as the element: a number as itself, a time as a
        // timestamp on 2000-01-01, a timestamp as itself.
        var (lineType, lineStore) = range.ElementStoreType switch
                                    {
                                        "time without time zone" => (typeof(DateTime), "timestamp without time zone"),
                                        var store                => (range.ElementClrType, store)
                                    };
        var lineMapping = range.ElementStoreType == "time without time zone"
                              ? typeMappingSource.FindMapping(typeof(DateTime), lineStore)!
                              : mapping!;
        SqlExpression OnLine(SqlExpression value) => range.ElementStoreType == "time without time zone"
            ? new SqlBinaryExpression(ExpressionType.Add, new SqlFragmentExpression("DATE '2000-01-01'", typeof(object), null), value, lineType, lineMapping)
            : value;
        SqlExpression FromLine(SqlExpression value) => range.ElementStoreType == "time without time zone"
            ? new SqlUnaryExpression(ExpressionType.Convert, value, range.ElementClrType, mapping)
            : value;

        var raises = new List<CaseWhenClause>();
        SqlExpression Raise(string before, string after) => sql.Raise(r, before, after, lineType, lineMapping);

        // The step: zero or less raises first, as memory throws before it looks at the range, then a time step that is
        // not a whole number of microseconds.
        SqlExpression interval;
        if (range.SplitStep is { } split)
        {
            var numeric = sql.Mapping(typeof(decimal), "numeric");
            var units   = sql.Cast(step, typeof(decimal), "numeric");
            raises.Add(new CaseWhenClause(sql.Compare(ExpressionType.LessThanOrEqual, units, sql.Number(0m)), Raise("Cannot split the range ('", "'): the step must be greater than zero.")));
            raises.Add(new CaseWhenClause(
                sql.Compare(ExpressionType.NotEqual, new SqlBinaryExpression(ExpressionType.Modulo, units, sql.Number(split.UnitsPerMicrosecond), typeof(decimal), numeric), sql.Number(0m)),
                Raise("Cannot split the range ('", "') in the database: the step is not a whole number of microseconds, which PostgreSQL cannot hold.")));

            // Hours and seconds, never days: a timestamptz adds a day in the session's time zone. Cut to an interval that
            // passes any range, and at least zero, so that a step the arms above refuse cannot fail first as a cast.
            var micros = new SqlBinaryExpression(ExpressionType.Divide, units, sql.Number(split.UnitsPerMicrosecond), typeof(decimal), numeric);
            var hours  = sql.Function(
                "LEAST",
                [
                    sql.Function("GREATEST", [sql.Function("floor", [new SqlBinaryExpression(ExpressionType.Divide, micros, sql.Number(MicrosecondsPerHour), typeof(decimal), numeric)], typeof(decimal), numeric), sql.Number(0m)], typeof(decimal), numeric),
                    sql.Number(WidestHours)
                ],
                typeof(decimal), numeric);
            var seconds = new SqlBinaryExpression(
                ExpressionType.Divide,
                new SqlBinaryExpression(ExpressionType.Modulo, micros, sql.Number(MicrosecondsPerHour), typeof(decimal), numeric),
                sql.Number(1_000_000m), typeof(decimal), numeric);
            interval = sql.MakeInterval(sql.Cast(hours, typeof(int), "integer"), sql.Cast(seconds, typeof(double), "double precision"));
        }
        else
        {
            raises.Add(new CaseWhenClause(sql.Compare(ExpressionType.LessThanOrEqual, step, new SqlConstantExpression(0m, step.Type, step.TypeMapping)), Raise("Cannot split the range ('", "'): the step must be greater than zero.")));
            interval = step;
        }

        raises.Add(new CaseWhenClause(
            sql.Or(sql.Function("lower_inf", [r], typeof(bool), sql.Bool), sql.Function("upper_inf", [r], typeof(bool), sql.Bool)),
            Raise("Cannot split an unbounded range ('", "'): the sequence would not terminate.")));

        SqlExpression start = OnLine(lower), stop = OnLine(upper);
        if (range.ElementStoreType is "timestamp without time zone" or "timestamp with time zone")
        {
            var keyword = range.ElementStoreType == "timestamp with time zone" ? "TIMESTAMPTZ" : "TIMESTAMP";
            var offset  = range.ElementStoreType == "timestamp with time zone" ? "+00" : "";
            SqlExpression Literal(string text) => new SqlFragmentExpression($"{keyword} '{text}{offset}'", typeof(object), null);
            SqlExpression Is(SqlExpression bound, string infinity) => sql.Compare(ExpressionType.Equal, bound, new SqlFragmentExpression($"{keyword} '{infinity}'", typeof(object), null));

            if (!StoreTemporal.InfinityConversions)
                raises.Add(new CaseWhenClause(
                    sql.Or(sql.Not(sql.Function("isfinite", [lower], typeof(bool), sql.Bool)), sql.Not(sql.Function("isfinite", [upper], typeof(bool), sql.Bool))),
                    Raise("Cannot split the range ('", "') in the database: a bound is infinite, which no value reads as.")));
            else if (range.SplitStep is { FirstValueInDatabase: false })
                raises.Add(new CaseWhenClause(
                    Is(lower, "-infinity"),
                    Raise("Cannot split the range ('", "') in the database: its first pieces are before PostgreSQL's first timestamp.")));

            // Memory reads -infinity as its first value and infinity as its last, which a boundary of whole microseconds
            // is before exactly when it is before 10000-01-01. Both bounds read so: [-infinity,-infinity] is the first value
            // alone, one piece, where a stop left at -infinity is before the start, and the series empty (#742).
            var (firstValue, end) = (Literal("0001-01-01 00:00:00"), Literal("10000-01-01 00:00:00"));
            SqlExpression OnTimeline(SqlExpression bound)
                => new CaseExpression([new CaseWhenClause(Is(bound, "-infinity"), firstValue), new CaseWhenClause(Is(bound, "infinity"), end)], bound);
            (start, stop) = (OnTimeline(lower), OnTimeline(upper));
        }
        else if (range.SplitStep is null)
        {
            // A decimal: numeric steps exactly, where decimal rounds a value it cannot hold in 96 bits at the scale of
            // the start and the step, trailing zeros aside (min_scale: EF Core writes 1m as 1.0, which decimal adds
            // without loss). Memory computes boundary n as Start + n × step, so it holds them all when it holds the start,
            // the last boundary that starts a piece, and each product. The end itself is not a boundary: a step that lands
            // on it computes it in a value decimal holds (#744). A product has the step's scale and is at most the distance
            // to the end; decimal rounds one too wide for its scale, and one too large overflows, where memory adds the step
            // to the boundary before, exactly. So a whole-number step's products never round.
            var numeric   = sql.Mapping(typeof(decimal), "numeric");
            var integer   = sql.Mapping(typeof(int), "integer");
            var stepScale = sql.Function("min_scale", [step], typeof(int), integer);
            var scale     = sql.Function("GREATEST", [sql.Function("min_scale", [lower], typeof(int), integer), stepScale], typeof(int), integer);
            var distance  = new SqlBinaryExpression(ExpressionType.Subtract, upper, lower, typeof(decimal), numeric);
            var remainder = sql.Function("mod", [distance, step], typeof(decimal), numeric);
            var last      = sql.Function(
                "GREATEST",
                [
                    lower,
                    new SqlBinaryExpression(
                        ExpressionType.Subtract, upper,
                        new CaseExpression([new CaseWhenClause(sql.Compare(ExpressionType.Equal, remainder, sql.Number(0m)), step)], remainder),
                        typeof(decimal), numeric)
                ],
                typeof(decimal), numeric);
            var largest = sql.Function(
                "GREATEST", [sql.Function("abs", [lower], typeof(decimal), numeric), sql.Function("abs", [last], typeof(decimal), numeric)], typeof(decimal), numeric);
            SqlExpression TooWide(SqlExpression value, SqlExpression atScale) => sql.Compare(
                ExpressionType.GreaterThanOrEqual,
                new SqlBinaryExpression(ExpressionType.Multiply, value, sql.Function("power", [sql.Number(10m), sql.Cast(atScale, typeof(decimal), "numeric")], typeof(decimal), numeric), typeof(decimal), numeric),
                new SqlFragmentExpression(DecimalLimit, typeof(object), null));
            raises.Add(new CaseWhenClause(
                sql.Or(
                    sql.Or(sql.Compare(ExpressionType.GreaterThan, scale, new SqlConstantExpression(28, integer)), TooWide(largest, scale)),
                    new SqlBinaryExpression(
                        ExpressionType.AndAlso, sql.Compare(ExpressionType.GreaterThan, stepScale, new SqlConstantExpression(0, integer)), TooWide(distance, stepScale),
                        typeof(bool), sql.Bool)),
                Raise("Cannot split the range ('", "') in the database: decimal cannot hold its boundaries exactly, and rounds them.")));
        }

        var first = new CaseExpression(raises, start);
        var x     = new ColumnExpression("x", alias, lineType, lineMapping, nullable: false);
        var table = new PgTableValuedFunctionExpression(
            alias, "generate_series", [first, stop, interval], [new PgTableValuedFunctionExpression.ColumnInfo(x.Name)], withOrdinality: false);

        // A boundary at or past where the range stops starts no piece, except the start of a range of one value.
        var isFirst = sql.Compare(ExpressionType.Equal, x, start);
        var rows    = sql.Or(sql.Compare(ExpressionType.LessThan, x, stop), isFirst);

        var next   = new SqlBinaryExpression(ExpressionType.Add, x, interval, lineType, lineMapping);
        var window = sql.Range(
            range,
            new CaseExpression([new CaseWhenClause(isFirst, sql.Null(range))], FromLine(x)),
            new CaseExpression([new CaseWhenClause(sql.Compare(ExpressionType.LessThan, next, stop), FromLine(next))], sql.Null(range)),
            "[)");

        return new Pieces(table, sql.Intersect(r, range, window), rows);
    }

    /// <summary>The SQL nodes the builders share.</summary>
    private sealed class Sql(IRelationalTypeMappingSource typeMappingSource)
    {
        public RelationalTypeMapping Bool { get; } = typeMappingSource.FindMapping(typeof(bool))!;

        public RelationalTypeMapping Mapping(Type type, string store) => typeMappingSource.FindMapping(type, store)!;

        public SqlExpression Function(string name, IReadOnlyList<SqlExpression> arguments, Type type, RelationalTypeMapping? mapping)
            => new SqlFunctionExpression(name, arguments, nullable: true, argumentsPropagateNullability: arguments.Select(_ => true).ToArray(), type, mapping);

        public SqlExpression Cast(SqlExpression operand, Type type, string store) => new SqlUnaryExpression(ExpressionType.Convert, operand, type, Mapping(type, store));

        public SqlExpression Number(decimal value) => new SqlConstantExpression(value, Mapping(typeof(decimal), "numeric"));

        public SqlExpression Compare(ExpressionType comparison, SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(comparison, left, right, typeof(bool), Bool);

        public SqlExpression Or(SqlExpression left, SqlExpression right) => new SqlBinaryExpression(ExpressionType.OrElse, left, right, typeof(bool), Bool);

        public SqlExpression Not(SqlExpression operand) => new SqlUnaryExpression(ExpressionType.Not, operand, typeof(bool), Bool);

        /// <summary><c>make_interval(0, 0, 0, 0, hours, 0, seconds)</c>: hours and seconds, no days.</summary>
        public SqlExpression MakeInterval(SqlExpression hours, SqlExpression seconds)
        {
            var zero = new SqlConstantExpression(0, Mapping(typeof(int), "integer"));
            return new SqlFunctionExpression(
                "make_interval", [zero, zero, zero, zero, hours, zero, seconds], nullable: true,
                argumentsPropagateNullability: [false, false, false, false, true, false, true], typeof(TimeSpan), Mapping(typeof(TimeSpan), "interval"));
        }

        /// <summary>A NULL bound of the range's element type: the window's open side.</summary>
        public SqlExpression Null(IRangeTypeDefinition range)
            => new SqlConstantExpression(null, typeof(Nullable<>).MakeGenericType(range.ElementClrType),
                                         range.ElementTypeMapping ?? typeMappingSource.FindMapping(range.ElementClrType, range.ElementStoreType));

        /// <summary>The range's constructor, <c>int4range(lower, upper, 'bounds')</c>.</summary>
        public SqlExpression Range(IRangeTypeDefinition range, SqlExpression lower, SqlExpression? upper, string bounds)
            => new SqlFunctionExpression(
                range.RangeStoreType,
                [lower, upper ?? Null(range), new SqlConstantExpression(bounds, Mapping(typeof(string), "text"))],
                nullable: true, argumentsPropagateNullability: [false, false, false], range.RangeClrType, range.RangeTypeMapping);

        /// <summary><c>a * b</c>, the intersection.</summary>
        public SqlExpression Intersect(SqlExpression left, IRangeTypeDefinition range, SqlExpression right)
            => new PgBinaryExpression(PgExpressionType.RangeIntersect, left, right, range.RangeClrType, range.RangeTypeMapping);

        /// <summary>Memory's message, cast to <paramref name="type"/>: it fails as invalid input when a row reaches it.</summary>
        public SqlExpression Raise(SqlExpression r, string before, string after, Type type, RelationalTypeMapping mapping)
        {
            var text = Mapping(typeof(string), "text");
            return new SqlUnaryExpression(
                ExpressionType.Convert,
                new SqlBinaryExpression(
                    ExpressionType.Add,
                    new SqlBinaryExpression(
                        ExpressionType.Add, new SqlConstantExpression(before, text),
                        new SqlUnaryExpression(ExpressionType.Convert, r, typeof(string), text), typeof(string), text),
                    new SqlConstantExpression(after, text), typeof(string), text),
                type, mapping);
        }
    }
}
