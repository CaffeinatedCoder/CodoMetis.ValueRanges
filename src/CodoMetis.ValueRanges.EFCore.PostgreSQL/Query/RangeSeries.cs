using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// generate_series is a PgTableValuedFunctionExpression, which is internal to Npgsql (EF1001), as the guard's
// own unnest is. Acknowledged here.
#pragma warning disable EF1001

/// <summary>
/// The values of one discrete range as a row source, <c>generate_series(first, last[, step])</c>, and the
/// expression that reads each row as memory reads the value: what <c>ToInt32Set()</c> and its siblings
/// list for each range of a range set (#650), and what a question asked of <c>Values()</c> walks (#651).
/// </summary>
/// <remarks>
/// <para>
/// A discrete range is stored <c>[first,last+1)</c>, so the series runs from <c>lower(r)</c> to
/// <c>upper(r) - 1</c>. The empty range has no lower bound, so its series has no rows.
/// </para>
/// <para>
/// <b>An unbounded range raises.</b> Memory throws <see cref="NotSupportedException"/>, and
/// <c>generate_series(NULL, …)</c> has no rows, so the bare series would drop the range without an error. The
/// first value is instead memory's message cast to the element type, which fails as <c>invalid input
/// syntax</c> (22P02 for a number, 22007 for a date) when a row reaches it. A step of zero or less raises
/// the same way, as memory throws <see cref="ArgumentOutOfRangeException"/> for it.
/// </para>
/// <para>
/// <b>Dates step as timestamps</b>, by a day, or by the element's span for a type whose element spans several
/// dates (<see cref="CoarseUpperBound"/>: a month, from its first day to the last month's first day), times the
/// step. With Npgsql's infinity conversions on, an extreme is the stored sentinel (<see cref="ExclusiveInfinity"/>):
/// an inclusive <c>infinity]</c> is memory's last date, which the series reaches as the day after
/// <c>Upper</c> and writes as <c>infinity</c>, and an exclusive one ends on <c>Upper</c>, as memory loads it;
/// <c>-infinity</c> likewise, from the day before <c>Lower</c>. A finite last or first date another tool wrote
/// becomes the sentinel too, as memory reads it as the extreme and Npgsql writes it back so, which can make
/// one value twice (<see cref="Series.HasSentinels"/>). Where the day after the first date has no
/// <c>date</c> (NodaTime's, before 4713 BC) a <c>-infinity</c> lower bound raises, as saving memory's answer
/// would. With the conversions off, and on a coarse type, a non-finite bound raises: memory cannot load it.
/// Measured on PostgreSQL 16 and 18.
/// </para>
/// </remarks>
internal static class RangeSeries
{
    /// <summary>
    /// More days than any date range holds: NodaTime's dates run from -9998 to 9999, under 7,305,000 days. A step
    /// of this many days from the last date stays within PostgreSQL's timestamps, which end in 294276.
    /// </summary>
    private const int WidestDays = 8_000_000;

    /// <summary>More months than any month range holds, 20,000 years of them, and as safe a step.</summary>
    private const int WidestMonths = 240_000;

    /// <summary>A range's values as rows.</summary>
    /// <param name="Table">The <c>generate_series</c> call, under its alias.</param>
    /// <param name="Column">The series' own column, <c>alias.x</c>.</param>
    /// <param name="Value">The value as memory reads it: the column, cast back to a date, or a sentinel.</param>
    /// <param name="HasSentinels">
    /// The value maps an extreme, so two rows can read as one value, and a count or a list must fold them.
    /// </param>
    /// <param name="Last">The series' last argument: memory's last value, as the series' own type.</param>
    /// <param name="Step">What the series adds from one row to the next, as the series' own type.</param>
    /// <param name="Read">A value of the series' type as memory reads it, extremes mapped, as <paramref name="Value"/> reads the column.</param>
    /// <param name="Cast">A value of the series' type as the element, extremes not mapped: a bound one step past a value.</param>
    public readonly record struct Series(
        TableExpressionBase Table, ColumnExpression Column, SqlExpression Value, bool HasSentinels,
        SqlExpression Last, SqlExpression Step, Func<SqlExpression, SqlExpression> Read, Func<SqlExpression, SqlExpression> Cast);

    /// <summary>
    /// The series of <paramref name="r"/>, a range of type <paramref name="range"/>, one value apart, or
    /// <paramref name="step"/> values apart: a number for a number, days for a date, months for a month.
    /// </summary>
    public static Series Build(
        SqlExpression r, IRangeTypeDefinition range, string alias, IRelationalTypeMappingSource typeMappingSource, SqlExpression? step = null)
    {
        var boolMapping = typeMappingSource.FindMapping(typeof(bool));
        var intMapping  = typeMappingSource.FindMapping(typeof(int));
        var textMapping = typeMappingSource.FindMapping(typeof(string), "text");
        var element     = typeof(Nullable<>).MakeGenericType(range.ElementClrType);
        var mapping     = range.ElementTypeMapping ?? typeMappingSource.FindMapping(range.ElementClrType, range.ElementStoreType);

        SqlExpression Function(string name, IReadOnlyList<SqlExpression> arguments, Type type, RelationalTypeMapping? resultMapping)
            => new SqlFunctionExpression(name, arguments, nullable: true, argumentsPropagateNullability: arguments.Select(_ => true).ToArray(), type, resultMapping);
        SqlExpression Or(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(ExpressionType.OrElse, left, right, typeof(bool), boolMapping);

        var lower = Function("lower", [r], element, mapping);
        var upper = Function("upper", [r], element, mapping);
        var unbounded = Or(Function("lower_inf", [r], typeof(bool), boolMapping), Function("upper_inf", [r], typeof(bool), boolMapping));

        SqlExpression Raise(string before, string after) => new SqlUnaryExpression(
            ExpressionType.Convert,
            new SqlBinaryExpression(
                ExpressionType.Add,
                new SqlBinaryExpression(
                    ExpressionType.Add, new SqlConstantExpression(before, textMapping),
                    new SqlUnaryExpression(ExpressionType.Convert, r, typeof(string), textMapping), typeof(string), textMapping),
                new SqlConstantExpression(after, textMapping), typeof(string), textMapping),
            element, mapping);

        // Checked first, so a step of zero or less raises on the empty range too, as memory throws before it looks
        // at the range.
        var stepArms = step is null
            ? new List<CaseWhenClause>()
            :
            [
                new CaseWhenClause(
                    new SqlBinaryExpression(
                        ExpressionType.LessThanOrEqual, step, new SqlConstantExpression(0, step.Type, step.TypeMapping), typeof(bool), boolMapping),
                    Raise("Cannot step through the range ('", "'): the step must be greater than zero."))
            ];

        CaseWhenClause NotUnbounded() => new(unbounded, Raise("Cannot enumerate an unbounded range ('", "'): the sequence would not terminate."));
        SqlExpression Constant(object value) => new SqlConstantExpression(value, element, mapping);
        SqlExpression Step(SqlExpression value, ExpressionType direction)
            => new SqlBinaryExpression(direction, value, new SqlConstantExpression(1, intMapping), element, mapping);
        SqlExpression Equal(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(ExpressionType.Equal, left, right, typeof(bool), boolMapping);
        SqlExpression Not(SqlExpression operand) => new SqlUnaryExpression(ExpressionType.Not, operand, typeof(bool), boolMapping);
        SqlExpression Finite(SqlExpression bound) => Function("isfinite", [bound], typeof(bool), boolMapping);
        SqlExpression First(IEnumerable<CaseWhenClause> arms, SqlExpression otherwise) => new CaseExpression([.. stepArms, .. arms], otherwise);

        SqlExpression first, last;
        string? unit = null;
        (SqlExpression? Before, SqlExpression Min, SqlExpression After, SqlExpression Max)? sentinels = null;

        if (range.ElementStoreType != "date")
        {
            first = First([NotUnbounded()], lower);
            last  = Step(upper, ExpressionType.Subtract);
        }
        else if (range.CoarseUpperBound is { } coarse)
        {
            unit  = coarse.Step;
            first = First(
                [
                    NotUnbounded(),
                    new CaseWhenClause(Not(Finite(lower)), Raise("Cannot enumerate the range ('", "') in the database: its first months are before PostgreSQL's first date."))
                ],
                lower);
            last = new CaseExpression(
                [new CaseWhenClause(Not(Finite(upper)), Constant(coarse.Last))],
                new SqlUnaryExpression(
                    ExpressionType.Convert,
                    new SqlBinaryExpression(
                        ExpressionType.Subtract, upper, new SqlFragmentExpression($"INTERVAL '{coarse.Step}'", typeof(object), null),
                        typeof(DateTime), typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone")),
                    element, mapping));
        }
        else if (range.ExclusiveInfinity is { Upper: { } inside } bounds)
        {
            unit = "1 day";
            var min    = Constant(bounds.Min);
            var max    = Constant(bounds.Max);
            var after  = Step(Constant(inside), ExpressionType.Add);
            var before = bounds.Lower is { } lowest ? Step(Constant(lowest), ExpressionType.Subtract) : null;

            first = First(
                [
                    NotUnbounded(),
                    new CaseWhenClause(
                        Equal(lower, min),
                        bounds.Lower is { } lowestValue
                            ? new CaseExpression(
                                [new CaseWhenClause(Function("lower_inc", [r], typeof(bool), boolMapping), before!)], Constant(lowestValue))
                            : Raise("Cannot enumerate the range ('", "') in the database: its first dates are before PostgreSQL's first date.")),
                    new CaseWhenClause(Equal(lower, max), after)
                ],
                lower);

            var lastArms = new List<CaseWhenClause>
            {
                new(Equal(upper, max),
                    new CaseExpression([new CaseWhenClause(Function("upper_inc", [r], typeof(bool), boolMapping), after)], Constant(inside)))
            };
            if (before is not null) lastArms.Add(new CaseWhenClause(Equal(upper, min), before));
            last = new CaseExpression(lastArms, Step(upper, ExpressionType.Subtract));

            sentinels = (before, min, after, max);
        }
        else
        {
            unit  = "1 day";
            first = First(
                [
                    NotUnbounded(),
                    new CaseWhenClause(
                        Or(Not(Finite(lower)), Not(Finite(upper))),
                        Raise("Cannot enumerate the range ('", "') in the database: a bound is infinite, which no date reads as."))
                ],
                lower);
            last = Step(upper, ExpressionType.Subtract);
        }

        // A date steps as a timestamp: generate_series has no date form, and at midnight the cast back loses nothing.
        var timestampMapping = typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone");
        SqlExpression Timestamp(SqlExpression date) => new SqlUnaryExpression(ExpressionType.Convert, date, typeof(DateTime), timestampMapping);

        Expression[] arguments;
        Type seriesType;
        RelationalTypeMapping? seriesMapping;
        SqlExpression increment;
        if (unit is null)
        {
            (seriesType, seriesMapping) = (range.ElementClrType, mapping);
            arguments = step is null ? [first, last] : [first, last, step];
            increment = step ?? new SqlConstantExpression(1, intMapping);
        }
        else
        {
            (seriesType, seriesMapping) = (typeof(DateTime), timestampMapping);
            SqlExpression interval = new SqlFragmentExpression($"INTERVAL '{unit}'", typeof(object), null);
            if (step is not null)
            {
                // A step past the range's end yields only the first value, but the timestamp generate_series
                // computes next would leave PostgreSQL's range (22008), where memory stops. Any step longer than
                // the widest range does the same, so a longer one is cut to that.
                var widest = new SqlConstantExpression(unit == "1 day" ? WidestDays : WidestMonths, step.Type, step.TypeMapping);
                interval = new SqlBinaryExpression(
                    ExpressionType.Multiply,
                    new SqlFunctionExpression("LEAST", [step, widest], nullable: true, argumentsPropagateNullability: [true, true], step.Type, step.TypeMapping),
                    interval, typeof(object), null);
            }
            arguments = [Timestamp(first), Timestamp(last), interval];
            increment = interval;
        }

        SqlExpression Cast(SqlExpression of) => unit is null ? of : new SqlUnaryExpression(ExpressionType.Convert, of, range.ElementClrType, mapping);
        SqlExpression Read(SqlExpression of)
        {
            if (sentinels is not { } extremes) return Cast(of);

            var arms = new List<CaseWhenClause>();
            if (extremes.Before is { } dayBefore) arms.Add(new CaseWhenClause(Equal(of, dayBefore), extremes.Min));
            arms.Add(new CaseWhenClause(Equal(of, extremes.After), extremes.Max));
            return new CaseExpression(arms, Cast(of));
        }

        var x = new ColumnExpression("x", alias, seriesType, seriesMapping, nullable: false);
        var table = new PgTableValuedFunctionExpression(
            alias, "generate_series", arguments, [new PgTableValuedFunctionExpression.ColumnInfo(x.Name)], withOrdinality: false);

        return new Series(table, x, Read(x), sentinels is not null, (SqlExpression)arguments[1], increment, Read, Cast);
    }
}
