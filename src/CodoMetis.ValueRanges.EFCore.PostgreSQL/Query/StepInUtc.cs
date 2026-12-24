using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// The text an interval is made of is Npgsql's own node, and internal (EF1001).
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Makes a step of days or months from a <c>timestamptz</c> a step in UTC, as memory steps:
/// <c>((x AT TIME ZONE 'UTC') + INTERVAL '1 days') AT TIME ZONE 'UTC'</c> (#1056, #1013 on <c>main</c>).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL adds the days and months of an interval on the session's clock, so across a daylight-saving change the
/// day after <c>2026-03-28 12:00+00</c> is <c>11:00+00</c> in a Berlin session, without an error. Every such step is one node
/// in the finished statement, whatever wrote it, <c>AddDays</c>, <c>+ Length</c> or <c>Shift</c>, so it is found there.
/// </para>
/// <para>
/// Npgsql steps a plain column the same way. Two steps on one clock agree whichever clock it is, so a statement makes all
/// its steps alike: in UTC once one of them is this library's, and as Npgsql writes them where none is. Made in UTC alone, a
/// step that met a range no longer equalled the same step of another row, another alias or a parameter.
/// </para>
/// <para>
/// A step is this library's where what it steps from, or the span, was read out of a range, range set or value set, or where
/// its result, or what is computed of it (<c>.Hour</c>, a difference), meets such a value: as an operand beside it, an argument
/// of a function over it, an entry of one list with it, or a side of one set operation. Both are followed through derived
/// tables (<see cref="RowSources"/>).
/// </para>
/// <para>
/// A step that can have no day in it, such as <c>AddHours</c>, is the same in every zone and is left as it is.
/// </para>
/// </remarks>
internal static class StepInUtc
{
    /// <summary>
    /// <paramref name="statement"/> with every step made in UTC, where one of them is this library's.
    /// Where <paramref name="converted"/>, <see cref="TimestampAtUtc"/> brings a <c>timestamp</c> and a <c>timestamptz</c> column
    /// together in UTC, so a step of the two is made there too: on the session's clock it was an hour off across a change (#1055).
    /// </summary>
    public static Expression Rewrite(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource, bool converted = false, HashSet<Expression>? kept = null)
    {
        var finder = new Finder(statement, converted, kept);
        return !finder.Found || finder.Steps.Count == 0 ? statement : new Rewriter(finder.Steps, finder.Kinds, sql, typeMappingSource).Visit(statement)!;
    }

    /// <summary>Finds the steps, and whether one is this library's. Every answer is kept by node: a tree whose nodes are shared is walked once.</summary>
    private sealed class Finder : ExpressionVisitor
    {
        private readonly bool                                         _converted;

        /// <summary>What stays in the session's time zone, as a derived column that is read as local time only (#1055).</summary>
        private readonly HashSet<Expression>?                         _kept;

        private readonly TimestampAtUtc.Kinds                         _kinds;
        private readonly Dictionary<string, List<TableExpressionBase>> _sources;
        private readonly Dictionary<Expression, bool>                  _library = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Expression>                           _visited = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Expression>                           _reached = new(ReferenceEqualityComparer.Instance);

        /// <summary>What the values of the statement hold, those of derived tables' columns among them.</summary>
        public TimestampAtUtc.Kinds Kinds => _kinds;

        public HashSet<Expression> Steps { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether one of <see cref="Steps"/> is this library's.</summary>
        public bool Found { get; private set; }

        public Finder(Expression statement, bool converted, HashSet<Expression>? kept)
        {
            _kept      = kept;
            _converted = converted;
            _kinds     = TimestampAtUtc.Kinds.In(statement);
            _sources   = RowSources.ByAlias(statement);
            Visit(statement);
        }

        public override Expression? Visit(Expression? node)
        {
            // A step in ToUniversalTime() of a value of both kinds is made where that brings the two together (#1055).
            if (node is null || !_visited.Add(node) || _kept?.Contains(node) == true || TimestampAtUtc.StaysInTheSessionsZone(node, _kinds)) return node;

            switch (node)
            {
                case InExpression { Subquery: { Projection: [var looked, ..] } } membership:
                    Meet([membership.Item, looked.Expression]);
                    break;

                case SetOperationBase { Source1: var first, Source2: var second }:
                    for (var i = 0; i < Math.Min(first.Projection.Count, second.Projection.Count); i++)
                        Meet([first.Projection[i].Expression, second.Projection[i].Expression]);
                    break;

                case ValuesExpression { RowValues: { } rows } values:
                    for (var i = 0; i < values.ColumnNames.Count; i++) Meet([.. rows.Select(row => row.Values[i])]);
                    break;

                case SqlExpression expression and not ScalarSubqueryExpression:
                    if (IsStep(expression, out var step))
                    {
                        Steps.Add(step);
                        Found |= IsLibrary(step.Left) || IsLibrary(step.Right);
                    }

                    Meet(Parts(expression), IsOwn(expression));
                    break;
            }

            return base.Visit(node);
        }

        /// <summary>Values that come together in one node: a step one of them is computed from is this library's where another is.</summary>
        private void Meet(IReadOnlyList<SqlExpression> values, bool own = false)
        {
            if (Found) return;
            // A clock time and a moment are converted in UTC where they meet, and the step of either is made there too (#1055).
            own |= _converted && values.Where(IsValue).Select(_kinds.Of).ToList() is var held && held.Contains(true) && held.Contains(false);
            if (!own && !values.Any(value => IsValue(value) && IsLibrary(value))) return;
            foreach (var value in values)
                if (IsValue(value)) Reach(value);
        }

        private void Reach(SqlExpression value)
        {
            if (Found || !_reached.Add(value)) return;
            if (IsStep(value, out _))
            {
                Found = true;
                return;
            }

            foreach (var part in From(value))
                if (IsValue(part)) Reach(part);
        }

        /// <summary>Whether <paramref name="value"/> is, or is made of, a value of this library.</summary>
        private bool IsLibrary(SqlExpression value)
        {
            if (_library.TryGetValue(value, out var known)) return known;

            _library[value] = false; // a source that reads itself has no other answer
            return _library[value] = IsOwn(value) || _converted && IsConverted(value) || From(value).Any(part => IsValue(part) && IsLibrary(part));
        }

        /// <summary>Whether <paramref name="value"/> brings a <c>timestamp</c> and a <c>timestamptz</c> together: in one node, or in the rows of a derived column.</summary>
        private bool IsConverted(SqlExpression value)
            => _kinds.Mixes(value) || value is ColumnExpression column && From(column).Select(_kinds.Of).ToList() is var held && held.Contains(true) && held.Contains(false);

        /// <summary>What <paramref name="value"/> is made of, through a subquery and a derived table's column.</summary>
        private IReadOnlyList<SqlExpression> From(SqlExpression value) => value switch
        {
            ScalarSubqueryExpression { Subquery.Projection: [var only, ..] } => [only.Expression],
            ColumnExpression column => _sources.TryGetValue(column.TableAlias, out var tables)
                                           ? [.. tables.SelectMany(table => table is TableValuedFunctionExpression { Arguments: { } arguments }
                                                                                ? arguments.OfType<SqlExpression>()
                                                                                : RowSources.Of(table, column.Name) ?? [])]
                                           : [],
            _ => Parts(value)
        };

        /// <summary>Whether <paramref name="expression"/> adds an interval that can have days or months to a timestamp with a time zone.</summary>
        private bool IsStep(SqlExpression expression, out SqlBinaryExpression step)
        {
            step = (expression as SqlBinaryExpression)!;
            return step is { OperatorType: ExpressionType.Add or ExpressionType.Subtract }
                && _kinds.Of(step.Left) == true && _kinds.Of(step.Right) is null && CanHaveDays(step.Right);
        }
    }

    private static bool IsOwn(SqlExpression value) => value.TypeMapping is { } mapping && (ConvertedElement.IsOwn(mapping) || StoredInfinityPart.WasOwn(value));

    /// <summary>Whether an expression is a value and not a test: what a condition asks to pick a value is no part of it.</summary>
    private static bool IsValue(SqlExpression value) => value.Type != typeof(bool) && value.Type != typeof(bool?);

    /// <summary>
    /// Whether an interval can have days or months in it. One of hours or less cannot: PostgreSQL keeps its fields apart, and
    /// never makes a day of 24 hours by itself.
    /// </summary>
    private static bool CanHaveDays(SqlExpression interval) => interval switch
    {
        // What AddHours(1) and AddHours(n) write: INTERVAL '1 hours', CAST(n::text || ' hours' AS interval), n * INTERVAL '1 milliseconds'.
        SqlFragmentExpression { Sql: var text }                                   => !OfHoursOrLess(text),
        SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var text } => CanHaveDays(text),
        // Npgsql joins the number and its unit with a node of its own from 10.0.4 on, and with a plain addition of texts before.
        PgUnknownBinaryExpression { Right: SqlConstantExpression { Value: string unit } } => !OfHoursOrLess(unit + "'"),
        SqlBinaryExpression { OperatorType: ExpressionType.Add, Right: SqlConstantExpression { Value: string unit } } => !OfHoursOrLess(unit + "'"),
        SqlBinaryExpression { OperatorType: ExpressionType.Multiply, Right: SqlFragmentExpression { Sql: var text } } => !OfHoursOrLess(text),
        SqlConstantExpression { Value: TimeSpan span }                            => span.Days != 0,
        _                                                                         => true
    };

    /// <summary>Whether an interval is of months or years, as <c>AddMonths(n)</c> and <c>AddYears(n)</c> write it.</summary>
    private static bool CanHaveMonths(SqlExpression interval) => interval switch
    {
        SqlFragmentExpression { Sql: var text }                                                      => IsOfMonths(text),
        SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var text }               => CanHaveMonths(text),
        PgUnknownBinaryExpression { Right: SqlConstantExpression { Value: string unit } }            => IsOfMonths(unit + "'"),
        SqlBinaryExpression { OperatorType: ExpressionType.Add, Right: SqlConstantExpression { Value: string unit } } => IsOfMonths(unit + "'"),
        _                                                                                             => false
    };

    private static bool IsOfMonths(string text) => text.EndsWith(" months'", StringComparison.Ordinal) || text.EndsWith(" years'", StringComparison.Ordinal);

    private static bool OfHoursOrLess(string text)
        => HoursOrLess.Any(unit => text.EndsWith(unit, StringComparison.Ordinal));

    private static readonly string[] HoursOrLess = [" hours'", " mins'", " secs'", " milliseconds'", " microseconds'"];

    /// <summary>The expressions directly under <paramref name="expression"/>.</summary>
    private static List<SqlExpression> Parts(SqlExpression expression)
    {
        var children = new Children();
        children.Visit(expression);
        return children.Found;
    }

    private sealed class Children : ExpressionVisitor
    {
        private bool _inside;

        public List<SqlExpression> Found { get; } = [];

        public override Expression? Visit(Expression? node)
        {
            if (_inside)
            {
                if (node is SqlExpression child) Found.Add(child);
                return node;
            }

            _inside = true;
            return base.Visit(node);
        }
    }

    /// <summary>Writes the steps. The mapping of a node says its type, so what stands around a step stays as it is.</summary>
    private sealed class Rewriter(HashSet<Expression> steps, TimestampAtUtc.Kinds kinds, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping              _timestamp = typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone")!;
        private readonly RelationalTypeMapping              _interval  = typeMappingSource.FindMapping(typeof(TimeSpan), "interval")!;
        private readonly Dictionary<Expression, Expression> _written   = new(ReferenceEqualityComparer.Instance);

        public override Expression? Visit(Expression? node)
        {
            if (node is null) return null;
            if (_written.TryGetValue(node, out var known)) return known;

            var written = base.Visit(node)!;
            if (steps.Contains(node) && written is SqlBinaryExpression step) written = InUtc(step);
            return _written[node] = written;
        }

        /// <summary>
        /// The clock time a <see cref="DateTimeOffset"/> made of a <see cref="DateTime"/> has: that one's, or of one of both kinds its clock time in UTC, which
        /// <see cref="TimestampAtUtc"/> brings together. <see langword="null"/> for any other.
        /// </summary>
        private SqlExpression? ClockOf(SqlExpression offset)
        {
            var made = StoredInfinityPart.IsAConvertedDateTime(offset) ? ((SqlUnaryExpression)offset).Operand : LocalClockValue.In(offset) is not null ? offset : null;
            return made is null ? null
                 : (LocalClockValue.In(made) ?? made) is var clock && kinds.Of(clock) == false ? clock
                 : kinds.Mixes(clock) ? TimestampAtUtc.Converted(clock, _timestamp, sql, kinds: kinds)
                 : null;
        }

        private SqlExpression InUtc(SqlBinaryExpression step)
        {
            // A step from a step goes on from its clock time.
            var from = step.Left is AtTimeZoneExpression { Operand: SqlBinaryExpression { TypeMapping: var held } before } && held == _timestamp
                           ? before
                           : TimestampAtUtc.Converted(step.Left, _timestamp, sql, kinds: kinds);
            // (DateTimeOffset)bound has the local time's offset, and AddMonths() counts on that clock and keeps the offset: the days it comes to are counted there
            // and added in UTC. Counted in UTC, a time within the offset of a month's end ended in another month (#1055).
            var by = step.Right;
            if (CanHaveMonths(by) && ClockOf(step.Left) is { } clock && !TimestampAtUtc.SessionClock.ProcessIsInUtc)
                by = new SqlBinaryExpression(ExpressionType.Subtract, new SqlBinaryExpression(step.OperatorType, clock, by, clock.Type, _timestamp), clock, typeof(TimeSpan), _interval);
            var operation = ReferenceEquals(by, step.Right) ? step.OperatorType : ExpressionType.Add;

            // What comes back is a timestamptz, whatever the step was declared as: a step of a node of both kinds is declared as
            // its first arm, and typed so, the comparison around it converted it again (#1092).
            var zoned = typeMappingSource.FindMapping(step.Type, "timestamp with time zone") ?? step.TypeMapping!;
            return TimestampAtUtc.Converted(new SqlBinaryExpression(operation, from, by, step.Type, _timestamp), zoned, sql, TimestampAtUtc.Declared(step), kinds);
        }
    }
}
