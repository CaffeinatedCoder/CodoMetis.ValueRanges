using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// ANY, ALL, ARRAY[…] and a row value are Npgsql's own nodes, and internal (EF1001): they are where Npgsql brings a bound
// and a column's elements to one type, which nothing else shows.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Converts between <c>timestamp</c>, which a <c>DateTimeRange</c> and a <c>DateTimeSet</c> hold, and <c>timestamptz</c>,
/// as which Npgsql stores a <see cref="DateTime"/> by default, in UTC: <c>x AT TIME ZONE 'UTC'</c> (#1026).
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL converts the pair by itself, in the session's time zone, where memory compares ticks: in a Berlin session
/// <c>Walls.Contains(r.Utc)</c> was false for the value the set holds, and <c>Walls.Add(r.Utc)</c> stored one an hour later.
/// Npgsql refuses the pair between its own columns (<c>NotSupportedException</c>), but does not know the mapping of a
/// range's bound or a set's element.
/// </para>
/// <para>
/// An operand of a range or set operation is converted where it is mapped (<see cref="Operand"/>). What EF Core builds
/// itself, a comparison, a list, <c>??</c>, a condition and a setter, is converted in the finished statement
/// (<see cref="Rewrite"/>), and only where one side comes from the library: a pair of plain columns is Npgsql's own. In
/// a list or a set operation such a pair is converted too where the statement reads a bound or an element, because what
/// reads the list compares it with one.
/// </para>
/// </remarks>
internal static class TimestampAtUtc
{
    /// <summary><paramref name="value"/> as the element a range or set holds under <paramref name="element"/>.</summary>
    public static SqlExpression Operand(SqlExpression value, RelationalTypeMapping? element, ISqlExpressionFactory sql)
        => element is not null && Kinds.None.Of(value) is { } held && Kind(element) is { } wanted && held != wanted
               ? AtUtc(value, element, sql)
               : value;

    /// <summary><paramref name="statement"/> with every mixed pair EF Core built over a bound or an element converted in UTC.</summary>
    public static Expression Rewrite(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        // The first step of the processor, so every later one meets the part a query means and no placeholder (#1011).
        statement = TemporalOrigin.Resolve(statement, sql, typeMappingSource);
        // A step from a bound is made in UTC before anything below compares it.
        statement = StepInUtc.Rewrite(statement, sql, typeMappingSource);
        return FromLibrary(statement) ? new Rewriter(Kinds.In(statement), sql, typeMappingSource).Visit(statement) : statement;
    }

    internal static SqlExpression AtUtc(SqlExpression value, RelationalTypeMapping mapping, ISqlExpressionFactory sql)
        => new AtTimeZoneExpression(value, sql.ApplyDefaultTypeMapping(sql.Constant("UTC")), value.Type, mapping);

    /// <summary>Whether a timestamp store type carries a time zone; <see langword="null"/> for any other type.</summary>
    private static bool? Kind(RelationalTypeMapping? mapping)
    {
        var name = mapping?.StoreType ?? "";
        if (name.IndexOf('(') is var open and >= 0 && name.IndexOf(')') is var close && close > open) name = name[..open].TrimEnd() + name[(close + 1)..];
        return name.ToLowerInvariant() switch
        {
            "timestamp with time zone" or "timestamptz"    => true,
            "timestamp without time zone" or "timestamp"   => false,
            _                                              => null
        };
    }

    /// <summary>
    /// What kind of timestamp an expression of a statement is. Its mapping does not say: the difference of two timestamps
    /// is an interval, and Npgsql gives it the mapping and the CLR type of its left side, which every sum, list and derived
    /// column built over it then declares too. So a span is followed from where it is made to where it is used.
    /// </summary>
    internal sealed class Kinds : ExpressionVisitor
    {
        /// <summary>Without a statement: no derived table is known.</summary>
        public static readonly Kinds None = new();

        private readonly HashSet<(string Table, string Column)> _spans = [];

        public static Kinds In(Expression statement)
        {
            var kinds = new Kinds();
            int found;
            do
            {
                // A derived table over another is known once the inner one is.
                found = kinds._spans.Count;
                kinds.Visit(statement);
            } while (kinds._spans.Count > found);

            return kinds;
        }

        /// <summary>Whether <paramref name="value"/> is a timestamp with a time zone or without one; <see langword="null"/> for anything else.</summary>
        public bool? Of(SqlExpression value) => Kind(value.TypeMapping) is { } declared && !IsSpan(value) ? declared : null;

        private bool IsSpan(SqlExpression? value)
            => value switch
            {
                // A timestamp less a timestamp is a span, and so is a span with one more or one less; a timestamp with a span is not.
                // The left side is asked once: asked again for each kind, a chain of n subtractions would take 2^n steps.
                SqlBinaryExpression { OperatorType: ExpressionType.Subtract } difference
                    => IsSpan(difference.Left) ? Of(difference.Right) is null : Kind(difference.Left.TypeMapping) is not null && Of(difference.Right) is not null,
                SqlBinaryExpression arithmetic                          => IsSpan(arithmetic.Left) && Of(arithmetic.Right) is null,
                SqlUnaryExpression unary                                => IsSpan(unary.Operand),
                CaseExpression condition                                => condition.WhenClauses.Any(clause => IsSpan(clause.Result)) || IsSpan(condition.ElseResult),
                SqlFunctionExpression { Name: "COALESCE" or "GREATEST" or "LEAST" or "max" or "min" or "sum" or "avg", Arguments: { } arguments } => arguments.Any(IsSpan),
                ScalarSubqueryExpression { Subquery.Projection: [var only] } => IsSpan(only.Expression),
                ColumnExpression column                                 => _spans.Contains((column.TableAlias, column.Name)),
                _                                                       => false
            };

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case SelectExpression { Alias: { } alias } select: Project(alias, select);                break;
                case SetOperationBase operation:                   Project(operation.Alias, operation.Source1); Project(operation.Alias, operation.Source2); break;
                case ValuesExpression { RowValues: { } rows } values:
                    foreach (var row in rows)
                        for (var column = 0; column < row.Values.Count; column++)
                            if (IsSpan(row.Values[column])) _spans.Add((values.Alias, values.ColumnNames[column]));
                    break;
            }

            return base.Visit(node);
        }

        private void Project(string table, SelectExpression select)
        {
            foreach (var projection in select.Projection)
                if (IsSpan(projection.Expression)) _spans.Add((table, projection.Alias));
        }
    }

    /// <summary>
    /// Every node that brings two values to one type, with the pairs it brings together. What a derived table's column
    /// is declared as comes from its first arm, so the arms of a set operation and the rows of <c>VALUES</c> are
    /// brought to that type, or a comparison outside would convert what PostgreSQL already has.
    /// </summary>
    private sealed class Rewriter(Kinds kinds, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => base.VisitExtension(node) switch
            {
                SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                                                 or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual or ExpressionType.Subtract } pair => Pair(pair),
                InExpression { Values: { } values } list       => list.Update(list.Item, null, [.. Like(list.Item, values)], null),
                InExpression { Subquery: { } rows } membership  => Membership(membership, rows),
                PgAnyExpression any                            => any.Update(Element(any.Array, any.Item), any.Array),
                PgAllExpression all                            => all.Update(Element(all.Array, all.Item), all.Array),
                PgBinaryExpression { OperatorType: PgExpressionType.Contains or PgExpressionType.ContainedBy or PgExpressionType.Overlaps } arrays
                    => arrays.Update(Array(arrays.Right, arrays.Left), Array(arrays.Left, arrays.Right)),
                SqlFunctionExpression { Arguments: { } arguments } function => Function(function, arguments),
                CaseExpression condition                       => Condition(condition),
                ValuesExpression { RowValues: [var first, ..] rows } values
                    => values.Update([.. rows.Select(row => row.Update([.. row.Values.Select((value, column) => Converted(first.Values[column], value))]))]),
                SetOperationBase operation                     => operation.Update(operation.Source1, Projected([.. operation.Source1.Projection.Select(p => p.Expression)], operation.Source2)),
                UpdateExpression update                        => Setters(update),
                var other                                      => other
            };

        private SqlBinaryExpression Pair(SqlBinaryExpression pair)
        {
            if (pair is { Left: PgRowValueExpression left, Right: PgRowValueExpression right } && left.Values.Count == right.Values.Count)
            {
                var members = left.Values.Zip(right.Values, Both).ToList();
                return pair.Update(left.Update([.. members.Select(m => m.Left)]), right.Update([.. members.Select(m => m.Right)]));
            }

            var (one, other) = Both(pair.Left, pair.Right);
            return pair.Update(one, other);
        }

        /// <summary>
        /// Two values brought to one type. The bound is converted, not the column beside it, whose index stays usable; a
        /// value that reads no column, as <c>now()</c>, is converted instead of the bound, for an index on that.
        /// </summary>
        private (SqlExpression Left, SqlExpression Right) Both(SqlExpression left, SqlExpression right)
            => (kinds.Of(left), kinds.Of(right)) switch
            {
                (false, true) when Mixed(left, right) => ReadsAColumn(right) ? (As(left, right), right) : (left, As(right, left)),
                (true, false) when Mixed(left, right) => ReadsAColumn(left) ? (left, As(right, left)) : (As(left, right), right),
                _                                     => (left, right)
            };

        private SqlFunctionExpression Function(SqlFunctionExpression function, IReadOnlyList<SqlExpression> arguments)
            => (function.Name, arguments) switch
            {
                ("COALESCE" or "GREATEST" or "LEAST", _) when Zoned(function, arguments) is { } zoned
                                                                        => new SqlFunctionExpression(function.Name, [.. arguments.Select(a => Converted(zoned, a))],
                                                                               function.IsNullable, function.ArgumentsPropagateNullability!, function.Type, zoned),
                ("COALESCE" or "GREATEST" or "LEAST", _)                => function.Update(function.Instance, [.. Like(function, arguments)]),
                ("array_position" or "array_append" or "array_remove", [var array, var item, ..])
                                                                        => function.Update(function.Instance, [array, Element(array, item), .. arguments.Skip(2)]),
                ("array_prepend", [var item, var array])                => function.Update(function.Instance, [Element(array, item), array]),
                ("array_cat", [var left, var right])                    => function.Update(function.Instance, [Array(right, left), Array(left, right)]),
                _                                                       => function
            };

        private CaseExpression Condition(CaseExpression condition)
        {
            SqlExpression[] results = [.. condition.WhenClauses.Select(clause => clause.Result), .. condition.ElseResult is { } rest ? new[] { rest } : []];
            var converted = Like(condition, results).ToArray();
            return condition.Update(
                condition.Operand,
                [.. condition.WhenClauses.Select((clause, index) => converted[index] == clause.Result ? clause : new CaseWhenClause(clause.Test, converted[index]))],
                condition.ElseResult is null ? null : converted[^1]);
        }

        /// <summary>
        /// A value looked up in a subquery. The side that holds the bounds is converted, so a column on the other, or one
        /// the subquery reads, keeps its index.
        /// </summary>
        private InExpression Membership(InExpression membership, SelectExpression rows)
        {
            var projected = rows.Projection[0].Expression;
            if (!Mixed(membership.Item, projected)) return membership;
            return FromLibrary(membership.Item) || !ReadsAColumn(membership.Item)
                       ? membership.Update(Converted(projected, membership.Item), rows, null, null)
                       : membership.Update(membership.Item, Projected([membership.Item], rows), null, null);
        }

        /// <summary><paramref name="select"/>, projecting each value as the kind of timestamp <paramref name="targets"/> has in its place.</summary>
        private SelectExpression Projected(IReadOnlyList<SqlExpression> targets, SelectExpression select)
        {
            if (targets.Count != select.Projection.Count) return select;

            var projections = select.Projection.Select((projection, index) => projection.Update(Converted(targets[index], projection.Expression))).ToList();
            if (projections.SequenceEqual(select.Projection)) return select;

            // SELECT DISTINCT orders by what it projects only.
            var orderings = select.Orderings.Select(
                ordering => select.Projection.Select((projection, index) => (projection, index)).FirstOrDefault(p => p.projection.Expression.Equals(ordering.Expression)) is { projection: not null, index: var at }
                                ? ordering.Update(projections[at].Expression)
                                : ordering).ToList();
            return select.Update(select.Tables, select.Predicate, select.GroupBy, select.Having, projections, orderings, select.Offset, select.Limit);
        }

        private UpdateExpression Setters(UpdateExpression update)
            => update.Update(
                update.SelectExpression,
                [.. update.ColumnValueSetters.Select(setter => Document(setter.Column, Array(setter.Column, One(setter.Column, setter.Value))) is var value && value == setter.Value
                                                                   ? setter
                                                                   : new ColumnValueSetter(setter.Column, value))]);

        /// <summary>
        /// A bound written into a <c>timestamptz</c> property of a JSON document: <c>to_jsonb</c> of a <c>timestamp</c>
        /// writes no offset, and SQL then reads the property in the session's time zone.
        /// </summary>
        private SqlExpression Document(ColumnExpression column, SqlExpression value)
        {
            if (value is not SqlFunctionExpression { Arguments: { } arguments } function || JsonDocumentCopy.Into(function) is not var (@base, _)) return value;

            var written = arguments[2];
            if (JsonDocumentCopy.WrittenTo(column, function) is { } property && Kind(property.GetRelationalTypeMapping()) == true
             && written is SqlFunctionExpression { Name: "to_jsonb", Arguments: [var scalar] } json && kinds.Of(scalar) == false && FromLibrary(scalar))
                written = json.Update(json.Instance, [AtUtc(scalar, property.GetRelationalTypeMapping(), sql)]);

            return function.Update(function.Instance, [Document(column, @base), arguments[1], written, .. arguments.Skip(3)]);
        }

        /// <summary>
        /// The <c>timestamptz</c> mapping of an <c>Instant</c> that legacy timestamps declare a <c>timestamp</c>, where a bound in
        /// <paramref name="function"/> is a <c>timestamptz</c>: <c>MissI ?? r.Moments.UpperBound()</c>. Npgsql's parts of an
        /// <c>Instant</c>, <c>InUtc().Hour</c>, read the value as a <c>timestamptz</c> (<c>x AT TIME ZONE 'UTC'</c>), as the
        /// value was in 10.7.0, where PostgreSQL resolved the pair to it. Brought to the <c>timestamp</c> it is declared as, it
        /// was read in the session's time zone (review of PR #1102). The plain side is converted in UTC, its legacy meaning.
        /// </summary>
        private RelationalTypeMapping? Zoned(SqlFunctionExpression function, IReadOnlyList<SqlExpression> arguments)
            => kinds.Of(function) == false && (Nullable.GetUnderlyingType(function.Type) ?? function.Type).FullName == "NodaTime.Instant"
            && arguments.Any(a => kinds.Of(a) == true && FromLibrary(a))
                   ? typeMappingSource.FindMapping(Nullable.GetUnderlyingType(function.Type) ?? function.Type, "timestamp with time zone")
                   : null;

        /// <summary><paramref name="values"/>, each as the type <paramref name="target"/> is declared as, so what reads it stays right.</summary>
        private IEnumerable<SqlExpression> Like(SqlExpression target, IReadOnlyList<SqlExpression> values)
        {
            var any = FromLibrary(target) || values.Any(FromLibrary);
            return values.Select(value => any ? Converted(target, value) : value);
        }

        private SqlExpression One(SqlExpression target, SqlExpression value) => Mixed(target, value) ? Converted(target, value) : value;

        /// <summary><paramref name="item"/> as an element of <paramref name="array"/>.</summary>
        private SqlExpression Element(SqlExpression array, SqlExpression item)
            => Mixed(array, item) ? Converted(ElementOf(array.TypeMapping), item) : item;

        /// <summary>An array written out, <c>ARRAY[…]</c>, with its elements as those of <paramref name="target"/>.</summary>
        private SqlExpression Array(SqlExpression target, SqlExpression value)
            => value is PgNewArrayExpression array && ElementOf(target.TypeMapping) is { } wanted && Kind(wanted) is { } zone
            && Kind(ElementOf(array.TypeMapping)) is { } held && held != zone && FromLibrary(array)
                   ? new PgNewArrayExpression([.. array.Expressions.Select(element => Converted(wanted, element))], array.Type, target.TypeMapping)
                   : value;

        private RelationalTypeMapping? ElementOf(RelationalTypeMapping? array)
            => array?.StoreType is { } store && store.EndsWith("[]", StringComparison.Ordinal) ? typeMappingSource.FindMapping(typeof(DateTime), store[..^2]) : null;

        private SqlExpression Converted(SqlExpression target, SqlExpression value) => kinds.Of(target) is null ? value : Converted(target.TypeMapping, value);

        private SqlExpression Converted(RelationalTypeMapping? target, SqlExpression value)
            => Kind(target) is { } wanted && kinds.Of(value) is { } held && held != wanted ? As(value, target!) : value;

        private static bool Mixed(SqlExpression left, SqlExpression right) => FromLibrary(left) || FromLibrary(right);

        private SqlExpression As(SqlExpression value, SqlExpression target) => As(value, target.TypeMapping!);

        private SqlExpression As(SqlExpression value, RelationalTypeMapping target)
            => AtUtc(value, typeMappingSource.FindMapping(value.Type, target.StoreType) ?? target, sql);

        private static bool ReadsAColumn(SqlExpression expression)
        {
            var finder = new ColumnFinder();
            finder.Visit(expression);
            return finder.Found;
        }
    }

    private static bool FromLibrary(Expression expression)
    {
        var finder = new OwnFinder();
        finder.Visit(expression);
        return finder.Found;
    }

    private sealed class ColumnFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is ColumnExpression or ScalarSubqueryExpression;
            return Found ? node : base.Visit(node);
        }
    }

    /// <summary>Whether an expression reads a value the library mapped: a bound, an element, a value bound as one.</summary>
    private sealed class OwnFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (Found) return node;
            if (node is SqlExpression { TypeMapping: { } mapping } && Kind(mapping) is not null && ConvertedElement.IsOwn(mapping)) Found = true;
            return Found ? node : base.Visit(node);
        }
    }
}
