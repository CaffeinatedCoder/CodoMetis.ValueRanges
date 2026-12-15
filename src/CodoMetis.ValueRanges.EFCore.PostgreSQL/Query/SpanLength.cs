using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// A <c>Length</c> that is a span, a <see cref="TimeSpan"/> or a NodaTime <c>Duration</c>, in SQL (#967): its
/// <c>Total*</c> members are computed as memory computes them, and a query that multiplies or divides it is refused.
/// </summary>
/// <remarks>
/// <para>
/// <b>How a length is known.</b> <see cref="ValueRangesMemberTranslator"/> types a span length with a copy of the
/// interval mapping, made here (<see cref="Marked"/>) and known by identity, which EF Core passes on to a value built
/// from it and to the column of a subquery that projects it. EF Core keeps a node's mapping when it types the expression
/// around it, so the length stays marked in the second branch of a <c>CASE</c> or a <c>COALESCE</c> too. <see cref="Reached"/> looks for it along the way a span
/// flows: through the nodes typed as a span, not into a predicate or a number.
/// </para>
/// <para>
/// <b>Scaling is refused</b> (<see cref="Check"/>). PostgreSQL multiplies and divides an <c>interval</c> by a number at
/// the microsecond, rounding half away from zero, where memory computes ticks in <see cref="double"/> and truncates
/// (<see cref="TimeSpan"/>) or computes nanoseconds (<c>Duration</c>); above 2^53 ticks memory drifts where PostgreSQL
/// does not; and where memory overflows, PostgreSQL returns a value, which Npgsql reads past
/// <see cref="TimeSpan.MaxValue"/> as a negative <see cref="TimeSpan"/>. Measured over 17 lengths and 23 factors on
/// PostgreSQL 16 and 18, between a fifth and a half of the rows differed without an error. No SQL computes what memory
/// computes over the whole domain, so a <c>Length</c> multiplied or divided by anything, in either order, directly or
/// through a <c>CASE</c>, a <c>COALESCE</c>, a sum or a subquery, is refused while the command is built, in a filter,
/// a projection or an <c>ExecuteUpdate</c> setter alike. A constant was refused before, by Npgsql's
/// <see cref="InvalidCastException"/> (npgsql/efcore.pg#4189); this refusal comes first and says what to do.
/// </para>
/// <para>
/// <b>Totals are exact</b> (<see cref="Total"/>). Npgsql computes <c>TotalDays</c> as
/// <c>date_part('epoch', x) / 86400.0</c>, rounding twice where memory rounds once. Over a length the member is
/// computed from the exact microseconds, <c>pg_catalog.extract('epoch', x)</c>, in the <see cref="double"/> operations
/// the span type performs (<see cref="SpanTotals"/>), which PostgreSQL rounds as .NET does.
/// </para>
/// <para>
/// A <see cref="TimeSpan"/> or a <c>Duration</c> column that is not a length is left to Npgsql, which scales and
/// totals it as for any column.
/// </para>
/// </remarks>
internal static class SpanLength
{
    /// <summary>What a marked mapping stands for: the totals of its span type and the range whose length it types.</summary>
    internal sealed record Mark(SpanTotals Totals, string RangeName);

    private static readonly ConditionalWeakTable<RelationalTypeMapping, Mark> Marks = new();

    private static readonly ConditionalWeakTable<RelationalTypeMapping, ConcurrentDictionary<string, RelationalTypeMapping>> Copies = new();

    /// <summary>The span types a length has been marked with: <see cref="TimeSpan"/>, and <c>Duration</c> with the satellite.</summary>
    private static readonly ConcurrentDictionary<Type, byte> SpanTypes = new() { [typeof(TimeSpan)] = 0 };

    /// <summary>
    /// The mapping a length of <paramref name="rangeName"/> is typed with: a copy of <paramref name="interval"/>, which
    /// binds and writes what it does, made once per mapping and range.
    /// </summary>
    public static RelationalTypeMapping Marked(RelationalTypeMapping interval, SpanTotals totals, string rangeName)
        => Copies.GetOrCreateValue(interval).GetOrAdd(rangeName, _ =>
        {
            var copy = (RelationalTypeMapping)interval.WithComposedConverter(null);
            if (ReferenceEquals(copy, interval))
                throw new InvalidOperationException($"The interval mapping of {rangeName}.Length could not be copied.");

            SpanTypes.TryAdd(totals.ClrType, 0);
            Marks.AddOrUpdate(copy, new Mark(totals, rangeName));
            return copy;
        });

    private static bool IsSpan(Type type) => SpanTypes.ContainsKey(Nullable.GetUnderlyingType(type) ?? type);

    /// <summary>
    /// The length <paramref name="value"/> is computed from, where it is a span computed from one, or
    /// <see langword="null"/>. A column is followed into the subquery that projects it where
    /// <paramref name="tables"/> are known.
    /// </summary>
    public static Mark? Reached(SqlExpression? value, IReadOnlyDictionary<string, List<TableExpressionBase>>? tables = null)
    {
        if (value is null || !IsSpan(value.Type)) return null;
        var finder = new LengthFinder(tables);
        finder.Visit(value);
        return finder.Found;
    }

    /// <summary>Walks the nodes typed as a span, and the columns that hold one, for a marked mapping.</summary>
    /// <remarks>
    /// It stops at a node that is not a span: a predicate, or a number taken from a length such as its
    /// <c>TotalSeconds</c>, which runs as the number it is (docs/efcore.md#what-runs-where). A column is followed into
    /// the row source that holds it: a subquery's projection, both arms of a set operation, the position of a
    /// <c>VALUES</c> row; a mapped table holds what is stored; any other row source is searched whole.
    /// </remarks>
    private sealed class LengthFinder : ExpressionVisitor
    {
        private readonly Dictionary<string, List<TableExpressionBase>> _tables = new(StringComparer.Ordinal);

        private readonly HashSet<(string, string)> _followed = [];

        public LengthFinder(IReadOnlyDictionary<string, List<TableExpressionBase>>? tables)
        {
            if (tables is not null)
                foreach (var (alias, list) in tables) _tables[alias] = [.. list];
        }

        public Mark? Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (Found is not null || node is not SqlExpression sql || !IsSpan(sql.Type)) return node;

            if (sql.TypeMapping is { } mapping && Marks.TryGetValue(mapping, out var mark))
            {
                Found = mark;
                return node;
            }

            if (node is ColumnExpression column)
            {
                Follow(column);
                return node;
            }

            // A subquery's value is its projection, over its own row sources.
            if (node is ScalarSubqueryExpression { Subquery: var subquery })
            {
                var tables = new TableFinder();
                tables.Visit(subquery);
                foreach (var (alias, list) in tables.ByAlias) _tables.TryAdd(alias, list);

                foreach (var projection in subquery.Projection) Visit(projection.Expression);
                return node;
            }

            return base.Visit(node);
        }

        private void Follow(ColumnExpression column)
        {
            if (!_followed.Add((column.TableAlias, column.Name)) || !_tables.TryGetValue(column.TableAlias, out var candidates)) return;

            foreach (var table in candidates)
            {
                switch (table)
                {
                    case SelectExpression select:
                        Project(select, column.Name);
                        break;
                    case SetOperationBase operation:
                        Project(operation.Source1, column.Name);
                        Project(operation.Source2, column.Name);
                        break;
                    case ValuesExpression { RowValues: { } rows } values:
                        var position = values.ColumnNames.ToList().IndexOf(column.Name);
                        foreach (var row in rows)
                            if (position >= 0 && position < row.Values.Count) Visit(row.Values[position]);
                            else new TableWalker(this).Visit(row);
                        break;
                    case TableExpression:
                        // A mapped table's column holds what is stored, which is no length.
                        break;
                    default:
                        // A function's table, a VALUES from a parameter, raw SQL, a kind nobody has listed: which part of it
                        // the column comes from is its own to know, so a length anywhere in it counts.
                        new TableWalker(this).Visit(table);
                        break;
                }
            }
        }

        private void Project(SelectExpression select, string column)
        {
            foreach (var projection in select.Projection)
                if (projection.Alias == column) Visit(projection.Expression);
        }
    }

    /// <summary>Hands every span inside a row source to the <see cref="LengthFinder"/>, however deep.</summary>
    private sealed class TableWalker(LengthFinder finder) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            if (finder.Found is not null) return node;
            if (node is SqlExpression { Type: var type } && IsSpan(type)) finder.Visit(node);
            return finder.Found is not null ? node : base.Visit(node);
        }
    }

    /// <summary>
    /// Refuses a query that multiplies or divides a span length, anywhere in <paramref name="queryExpression"/>; returns
    /// it unchanged otherwise. Runs from <see cref="ValueRangesParameterBasedSqlProcessorFactory"/>, where the tables of
    /// the command are known, before any SQL is written.
    /// </summary>
    public static Expression Check(Expression queryExpression, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings)
    {
        var tables = new TableFinder();
        tables.Visit(queryExpression);
        new ScalingFinder(tables.ByAlias).Visit(queryExpression);
        return new TotalsRewriter(tables.ByAlias, sql, mappings).Visit(queryExpression);
    }

    /// <summary>
    /// Computes as memory does a <c>Total*</c> member that Npgsql translated because the member translator could not see
    /// the length (#967 review): one read through a column whose row source has another span first, a <c>VALUES</c>
    /// row, a <c>UNION</c> arm, a <c>CASE</c> branch of a subquery or a <c>GROUP BY</c> key.
    /// </summary>
    /// <remarks>
    /// Npgsql writes a <see cref="TimeSpan"/>'s and a <c>Duration</c>'s <c>TotalDays</c>, <c>TotalHours</c>,
    /// <c>TotalMinutes</c> and <c>TotalMilliseconds</c> as <c>date_part('epoch', x) / k</c> with k 86400, 3600, 60 and
    /// 0.001, and <c>TotalSeconds</c> as <c>date_part('epoch', x)</c> (EFCore.PG v11.0.0,
    /// <c>NpgsqlTimeSpanMemberTranslator</c> and <c>NpgsqlNodaTimeMemberTranslatorPlugin</c>). Where <c>x</c> reaches a
    /// length, here, where the command's row sources are known, the shape is replaced by <see cref="Total"/>, which is
    /// exact for any span the value may also hold. Any other <c>date_part</c> is left as it is.
    /// </remarks>
    private sealed class TotalsRewriter(
        IReadOnlyDictionary<string, List<TableExpressionBase>> tables, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings)
        : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlBinaryExpression { OperatorType: ExpressionType.Divide, Right: SqlConstantExpression { Value: double divisor } } divide
             && NpgsqlEpoch(divide.Left) is { } divided && Member(divisor) is { } name && Exact(divided, name, divide.Type) is { } total)
                return total;

            if (Epoch(node) is { } seconds && Exact(seconds, nameof(TimeSpan.TotalSeconds), node.Type) is { } totalSeconds)
                return totalSeconds;

            return base.VisitExtension(node);
        }

        private static SqlExpression? Epoch(Expression node)
            => node is SqlFunctionExpression { Name: "date_part", Arguments: [SqlConstantExpression { Value: "epoch" }, var span] } ? span : null;

        /// <summary>The span of a <c>date_part('epoch', x)</c> Npgsql wrote for a member, not one your query's <c>TotalSeconds</c> is.</summary>
        private static SqlExpression? NpgsqlEpoch(Expression node)
            => node is SqlExpression { TypeMapping: { } mapping } && SecondsMarks.TryGetValue(mapping, out _) ? null : Epoch(node);

        private static string? Member(double divisor)
            => divisor switch
            {
                86400 => nameof(TimeSpan.TotalDays),
                3600  => nameof(TimeSpan.TotalHours),
                60    => nameof(TimeSpan.TotalMinutes),
                0.001 => nameof(TimeSpan.TotalMilliseconds),
                _     => null
            };

        private SqlExpression? Exact(SqlExpression span, string name, Type type)
            => Reached(span, tables) is { } mark && mark.Totals.Find(name) is { } total
                   ? Total((SqlExpression)Visit(span), total, type, sql, mappings)
                   : null;
    }

    private sealed class ScalingFinder(IReadOnlyDictionary<string, List<TableExpressionBase>> tables) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is SqlBinaryExpression { OperatorType: ExpressionType.Multiply or ExpressionType.Divide or ExpressionType.Modulo } binary
             && (Reached(binary.Left, tables) ?? Reached(binary.Right, tables)) is { } mark)
                throw Scaled(mark, binary.OperatorType);

            return base.VisitExtension(node);
        }
    }

    /// <summary>The tables of a command by alias, which EF Core keeps unique over the whole command.</summary>
    private sealed class TableFinder : ExpressionVisitor
    {
        public Dictionary<string, List<TableExpressionBase>> ByAlias { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitExtension(Expression node)
        {
            if (node is TableExpressionBase { Alias: { } alias } table and not JoinExpressionBase)
            {
                if (!ByAlias.TryGetValue(alias, out var list)) ByAlias.Add(alias, list = []);
                list.Add(table);
            }

            return base.VisitExtension(node);
        }
    }

    private static InvalidOperationException Scaled(Mark mark, ExpressionType op)
    {
        var span = mark.Totals.ClrType.Name;
        var verb = op == ExpressionType.Multiply ? "multiplied" : "divided";
        return new InvalidOperationException(
            $"{mark.RangeName}.Length is {verb} in a query. PostgreSQL scales an interval at the microsecond and does not stop "
          + $"where a {span} overflows, so the answer would differ from memory without an error. Read the length and scale "
          + $"the {span} in memory, or compare the length with a {span} scaled the other way, "
          + $"as in 'Length > limit * 2' for 'Length / 2 > limit' (#967).");
    }

    /// <summary>The copies of the <c>double</c> mapping that mark a <c>TotalSeconds</c> your query asked for itself.</summary>
    private static readonly ConditionalWeakTable<RelationalTypeMapping, RelationalTypeMapping> SecondsCopies = new();

    private static readonly ConditionalWeakTable<RelationalTypeMapping, object> SecondsMarks = new();

    /// <summary>
    /// The totals of a span type whose length a registered range measures: <see cref="SpanTotals.TimeSpan"/>, and
    /// NodaTime's <c>Duration</c> with the satellite; <see langword="null"/> for any other type.
    /// </summary>
    public static SpanTotals? TotalsOf(Type? type)
        => type == typeof(TimeSpan)
               ? SpanTotals.TimeSpan
               : RangeTypeRegistry.Definitions.Select(definition => definition.ElapsedLength?.Totals).FirstOrDefault(totals => totals?.ClrType == type);

    /// <summary>
    /// <c>TotalSeconds</c> of a span that is not known to be a length here: the tree Npgsql builds for it,
    /// <c>date_part('epoch', x)</c>, so the SQL is Npgsql's, typed with a marked copy of the <c>double</c> mapping.
    /// </summary>
    /// <remarks>
    /// <see cref="TotalsRewriter"/> reads Npgsql's <c>TotalHours</c> as <c>date_part('epoch', x) / 3600</c>, which
    /// is also the tree of <c>x.TotalSeconds / 3600.0</c>, and memory's <c>TotalSeconds / 3600.0</c> is not always
    /// the same <see cref="double"/> as <c>TotalHours</c> (#967 review). The mark tells your own <c>TotalSeconds</c>
    /// apart: it is computed as <c>TotalSeconds</c> and divided as you wrote it. The argument nullability is the one
    /// each of Npgsql's translators gives: the instance propagates for a <see cref="TimeSpan"/>, not for a
    /// <c>Duration</c> (EFCore.PG v11.0.0).
    /// </remarks>
    public static SqlExpression Seconds(SqlExpression instance, Type returnType, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings)
    {
        var mapping = SecondsCopies.GetValue(mappings.FindMapping(typeof(double))!, source =>
        {
            var copy = (RelationalTypeMapping)source.WithComposedConverter(null);
            SecondsMarks.AddOrUpdate(copy, copy);
            return copy;
        });

        var timeSpan = (Nullable.GetUnderlyingType(instance.Type) ?? instance.Type) == typeof(TimeSpan);
        return sql.Function(
            "date_part", [sql.Constant("epoch"), instance], nullable: true, argumentsPropagateNullability: [false, timeSpan], returnType, mapping);
    }

    /// <summary>
    /// <paramref name="total"/> of <paramref name="instance"/>, a span computed from a length, as memory computes it.
    /// </summary>
    /// <remarks>
    /// <code>
    /// m = pg_catalog.extract('epoch', x) * 1000000                      -- the exact microseconds, a numeric
    /// Ticks:              CAST(m * 10 AS double precision) / A
    /// DaysAndNanoseconds: CAST(d AS double precision) * A + CAST(n * 1000 AS double precision) / B
    ///                     with n = ((m % 86400000000) + 86400000000) % 86400000000, d = (m - n) / 86400000000
    /// </code>
    /// The days are rounded down and the microsecond of the day is never negative, as in a <c>Duration</c>. Each cast
    /// from <c>numeric</c> rounds to the nearest <see cref="double"/>, as a conversion from <see cref="long"/> does.
    /// </remarks>
    public static SqlExpression Total(
        SqlExpression instance, SpanTotal total, Type returnType, ISqlExpressionFactory sql, IRelationalTypeMappingSource mappings)
    {
        var numeric = mappings.FindMapping(typeof(decimal))!;
        var float8  = mappings.FindMapping(typeof(double))!;
        var result  = returnType;

        var micro = sql.Multiply(
            sql.Function(
                "pg_catalog", "extract", [sql.Constant("epoch"), instance],
                nullable: true, argumentsPropagateNullability: [false, true], typeof(decimal?), numeric),
            Number(1_000_000m));

        SqlExpression value = total.Kind switch
        {
            SpanTotalKind.Ticks => sql.Divide(Double(sql.Multiply(micro, Number(10m))), sql.Constant(total.A, float8)),
            SpanTotalKind.DaysAndNanoseconds => DaysAndNanoseconds(),
            _ => throw new UnreachableException($"No formula for {total.Kind}.")
        };

        return value;

        SqlExpression DaysAndNanoseconds()
        {
            var day    = Number(86_400_000_000m);
            var micros = sql.Modulo(sql.Add(sql.Modulo(micro, day), day), day);
            var days   = sql.Divide(sql.Subtract(micro, micros), day);

            return sql.Add(
                sql.Multiply(Double(days), sql.Constant(total.A, float8)),
                sql.Divide(Double(sql.Multiply(micros, Number(1_000m))), sql.Constant(total.B, float8)));
        }

        SqlExpression Number(decimal value) => sql.Constant(value, numeric);

        SqlExpression Double(SqlExpression value) => sql.Convert(value, result, float8);
    }
}
