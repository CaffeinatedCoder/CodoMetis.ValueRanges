using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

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
/// (<see cref="Rewrite"/>), and only where one side comes from the library: a pair of plain columns is Npgsql's own.
/// </para>
/// </remarks>
internal static class TimestampAtUtc
{
    /// <summary><paramref name="value"/> as the element a range or set holds under <paramref name="element"/>.</summary>
    public static SqlExpression Operand(SqlExpression value, RelationalTypeMapping? element, ISqlExpressionFactory sql)
        => element is not null && Kind(value.TypeMapping) is { } held && Kind(element) is { } wanted && held != wanted
               ? AtUtc(value, element, sql)
               : value;

    /// <summary><paramref name="statement"/> with every mixed pair EF Core built over a bound or an element converted in UTC.</summary>
    public static Expression Rewrite(Expression statement, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
        => new Rewriter(sql, typeMappingSource).Visit(statement);

    private static SqlExpression AtUtc(SqlExpression value, RelationalTypeMapping mapping, ISqlExpressionFactory sql)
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

    private sealed class Rewriter(ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => base.VisitExtension(node) switch
            {
                SqlBinaryExpression { OperatorType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                                                 or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } comparison => Comparison(comparison),
                InExpression { Values: { } values } list                                              => list.Update(list.Item, null, [.. Like(list.Item, values)], null),
                SqlFunctionExpression { Name: "COALESCE" or "GREATEST" or "LEAST", Arguments: { } arguments } function
                    => function.Update(function.Instance, [.. Like(function, arguments)]),
                CaseExpression condition                                                              => Condition(condition),
                UpdateExpression update                                                               => Setters(update),
                var other                                                                             => other
            };

        /// <summary>The bound is converted, not the column beside it, whose index stays usable.</summary>
        private Expression Comparison(SqlBinaryExpression comparison)
            => (Kind(comparison.Left.TypeMapping), Kind(comparison.Right.TypeMapping)) switch
            {
                (false, true) when Mixed(comparison.Left, comparison.Right) => comparison.Update(As(comparison.Left, comparison.Right), comparison.Right),
                (true, false) when Mixed(comparison.Left, comparison.Right) => comparison.Update(comparison.Left, As(comparison.Right, comparison.Left)),
                _                                                           => comparison
            };

        private CaseExpression Condition(CaseExpression condition)
        {
            SqlExpression[] results = [.. condition.WhenClauses.Select(clause => clause.Result), .. condition.ElseResult is { } rest ? [rest] : Array.Empty<SqlExpression>()];
            var converted = Like(condition, results).ToArray();
            return condition.Update(
                condition.Operand,
                [.. condition.WhenClauses.Select((clause, index) => converted[index] == clause.Result ? clause : new CaseWhenClause(clause.Test, converted[index]))],
                condition.ElseResult is null ? null : converted[^1]);
        }

        private UpdateExpression Setters(UpdateExpression update)
            => update.Update(
                update.SelectExpression,
                [.. update.ColumnValueSetters.Select(setter => Like(setter.Column, [setter.Value]).Single() is var value && value == setter.Value
                                                                   ? setter
                                                                   : new ColumnValueSetter(setter.Column, value))]);

        /// <summary><paramref name="values"/>, each as the type <paramref name="target"/> is declared as, so what reads it stays right.</summary>
        private IEnumerable<SqlExpression> Like(SqlExpression target, IReadOnlyList<SqlExpression> values)
        {
            var any = FromLibrary(target) || values.Any(FromLibrary);
            return values.Select(value => any && Kind(target.TypeMapping) is { } wanted && Kind(value.TypeMapping) is { } held && held != wanted ? As(value, target) : value);
        }

        private static bool Mixed(SqlExpression left, SqlExpression right) => FromLibrary(left) || FromLibrary(right);

        private SqlExpression As(SqlExpression value, SqlExpression target)
            => AtUtc(value, typeMappingSource.FindMapping(value.Type, target.TypeMapping!.StoreType) ?? target.TypeMapping!, sql);

        private static bool FromLibrary(SqlExpression expression)
        {
            var finder = new OwnFinder();
            finder.Visit(expression);
            return finder.Found;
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
