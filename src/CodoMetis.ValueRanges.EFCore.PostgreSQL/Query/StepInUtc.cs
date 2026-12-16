using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// ARRAY[…], a row value and the text an interval is made of are Npgsql's own nodes, and internal (EF1001).
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Makes a step of days or months from a <c>timestamptz</c> a step in UTC, as memory steps:
/// <c>((x AT TIME ZONE 'UTC') + INTERVAL '1 days') AT TIME ZONE 'UTC'</c> (#1013).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL adds the days and months of an interval on the session's clock, so across a daylight-saving change the
/// day after <c>2026-03-28 12:00+00</c> is <c>11:00+00</c> in a Berlin session, without an error. Every such step is one node
/// in the finished statement, whatever wrote it, <c>AddDays</c>, <c>+ Length</c> or <c>Shift</c>, so it is found there.
/// </para>
/// <para>
/// Npgsql steps a plain column the same way, and that stays its own. A step is this library's where what it steps from, or
/// the span, was read out of a range, range set or value set, or where its result meets such a value: as an operand beside
/// it, an argument of a function over it, an entry of one list with it, or a side of one set operation. Both are followed
/// through derived tables (<see cref="RowSources"/>).
/// </para>
/// <para>
/// EF Core writes one value of a query wherever the query uses it: <c>x.End</c> in a filter beside a range and in the final
/// <c>Select</c>, or a group's key in <c>GROUP BY</c> and in what is read of it. So where one of them is this library's, every
/// equal step of the statement is.
/// </para>
/// <para>
/// A step that can have no day in it, such as <c>AddHours</c>, is the same in every zone and is left as it is.
/// </para>
/// </remarks>
internal static class StepInUtc
{
    /// <summary><paramref name="statement"/> with every step that is this library's made in UTC.</summary>
    public static Expression Rewrite(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        var finder = new Finder(statement);
        return finder.Steps.Count == 0 ? statement : new Rewriter(finder.Steps, sql, typeMappingSource).Visit(statement)!;
    }

    /// <summary>Finds the steps. Every answer is kept by node: a tree whose nodes are shared is walked once.</summary>
    private sealed class Finder : ExpressionVisitor
    {
        private readonly TimestampAtUtc.Kinds                         _kinds;
        private readonly Dictionary<string, List<TableExpressionBase>> _sources;
        private readonly Dictionary<Expression, bool>                  _library = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Expression>                           _visited = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Expression>                           _reached = new(ReferenceEqualityComparer.Instance);

        private readonly List<SqlExpression>                           _all = [];
        private readonly Dictionary<Expression, Expression>            _traced = new(ReferenceEqualityComparer.Instance);

        public HashSet<Expression> Steps { get; } = new(ReferenceEqualityComparer.Instance);

        public Finder(Expression statement)
        {
            _kinds   = TimestampAtUtc.Kinds.In(statement);
            _sources = RowSources.ByAlias(statement);
            Visit(statement);

            if (Steps.Count == 0 || Steps.Count == _all.Count) return;
            var ours = Steps.Select(step => Traced((SqlExpression)step)).ToHashSet();
            foreach (var step in _all)
                if (!Steps.Contains(step) && ours.Contains(Traced(step))) Steps.Add(step);
        }

        /// <summary><paramref name="value"/> with each column of a derived table replaced by what it is computed from, so one value is one expression in every query of the statement.</summary>
        private SqlExpression Traced(SqlExpression value) => (SqlExpression)new Tracer(this, _traced).Visit(value)!;

        private sealed class Tracer(Finder finder, Dictionary<Expression, Expression> traced) : ExpressionVisitor
        {
            public override Expression? Visit(Expression? node)
            {
                // A query is itself: what it selects from has names of its own.
                if (node is null or TableExpressionBase) return node;
                if (traced.TryGetValue(node, out var known)) return known;

                return traced[node] = node is ColumnExpression column && finder.From(column) is [var only] ? Visit(only)! : base.Visit(node)!;
            }
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null || !_visited.Add(node)) return node;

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
                        _all.Add(step);
                        if (IsLibrary(step.Left) || IsLibrary(step.Right)) Steps.Add(step);
                    }

                    Meet(Parts(expression), IsOwn(expression));
                    break;
            }

            return base.Visit(node);
        }

        /// <summary>Values that come together in one node: where one of them is this library's, the steps of all others are too.</summary>
        private void Meet(IReadOnlyList<SqlExpression> values, bool own = false)
        {
            if (!own && !values.Any(value => (IsOwn(value) || IsValue(value)) && IsLibrary(value))) return;
            foreach (var value in values)
                if (IsValue(value)) Reach(value);
        }

        /// <summary>Takes the steps <paramref name="value"/> is the result of.</summary>
        private void Reach(SqlExpression value)
        {
            if (!_reached.Add(value)) return;
            if (IsStep(value, out var step)) Steps.Add(step);

            foreach (var part in From(value))
                if (IsValue(part)) Reach(part);
        }

        /// <summary>Whether <paramref name="value"/> is, or is made of, a value of this library.</summary>
        private bool IsLibrary(SqlExpression value)
        {
            if (_library.TryGetValue(value, out var known)) return known;

            _library[value] = false; // a source that reads itself has no other answer
            return _library[value] = IsOwn(value)
                                  || value is SqlFunctionExpression { Name: SetElementSubquery.ElementPlaceholder }
                                  || From(value).Any(part => part.Type != typeof(bool) && IsLibrary(part));
        }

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

    private static bool IsOwn(SqlExpression value) => value.TypeMapping is { } mapping && ConvertedElement.IsOwn(mapping);

    /// <summary>Whether a value can be a timestamp: one, or a list or a row value of them.</summary>
    private static bool IsValue(SqlExpression value)
        => value is PgNewArrayExpression or PgRowValueExpression || StoredInfinity.For(Nullable.GetUnderlyingType(value.Type) ?? value.Type) is not null;

    /// <summary>
    /// Whether an interval can have days or months in it. One of hours or less cannot: PostgreSQL keeps its fields apart, and
    /// never makes a day of 24 hours by itself.
    /// </summary>
    private static bool CanHaveDays(SqlExpression interval) => interval switch
    {
        // What AddHours(1) and AddHours(n) write: INTERVAL '1 hours', CAST(n::text || ' hours' AS interval), n * INTERVAL '1 milliseconds'.
        SqlFragmentExpression { Sql: var text }                                   => !OfHoursOrLess(text),
        SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var text } => CanHaveDays(text),
        PgUnknownBinaryExpression { Right: SqlConstantExpression { Value: string unit } } => !OfHoursOrLess(unit + "'"),
        SqlBinaryExpression { OperatorType: ExpressionType.Multiply, Right: SqlFragmentExpression { Sql: var text } } => !OfHoursOrLess(text),
        SqlConstantExpression { Value: TimeSpan span }                            => span.Days != 0,
        _                                                                         => true
    };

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
    private sealed class Rewriter(HashSet<Expression> steps, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping              _timestamp = typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone")!;
        private readonly Dictionary<Expression, Expression> _written   = new(ReferenceEqualityComparer.Instance);

        public override Expression? Visit(Expression? node)
        {
            if (node is null) return null;
            if (_written.TryGetValue(node, out var known)) return known;

            var written = base.Visit(node)!;
            if (steps.Contains(node) && written is SqlBinaryExpression step) written = InUtc(step);
            return _written[node] = written;
        }

        private SqlExpression InUtc(SqlBinaryExpression step)
        {
            // A step from a step goes on from its clock time.
            var from = step.Left is AtTimeZoneExpression { Operand: SqlBinaryExpression { TypeMapping: var held } before } && held == _timestamp
                           ? before
                           : TimestampAtUtc.AtUtc(step.Left, _timestamp, sql);
            return TimestampAtUtc.AtUtc(new SqlBinaryExpression(step.OperatorType, from, step.Right, step.Type, _timestamp), step.TypeMapping!, sql);
        }
    }
}
