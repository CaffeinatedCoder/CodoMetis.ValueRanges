using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The finite-only rule of the float families where a converter cannot hold it: tested in SQL, at the place the
/// value is used (#827).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FiniteFloat"/> refuses a <c>NaN</c> or an infinity when a value is bound or inlined, as the converter of
/// the float mappings. That reaches a bare parameter or constant only. An operand that is computed,
/// <c>r.Plain + @p</c>, <c>@values[r.Id % 2]</c>, <c>GREATEST(r.Plain, @p)</c>, already has a mapping of its own, and
/// the value inside it took that one: the query ran, PostgreSQL sorted the <c>NaN</c> above every number, and an
/// <c>ExecuteUpdate</c> stored it, after which no row of the table loaded.
/// </para>
/// <para>
/// So a computed operand is wrapped, <c>CASE WHEN abs(x) &gt;= 'Infinity' THEN (message || x::text)::float8 ELSE x
/// END</c>. <c>NaN</c> sorts above <c>Infinity</c>, so the one comparison finds all three values, and NULL passes.
/// The message holds <c>x</c>: PostgreSQL folds a constant cast while planning and would raise for every query. The
/// cast fails as <c>invalid input syntax</c> (<c>22P02</c>) and carries the message. Where the value came from is
/// not asked, and nothing is recognized in the tree. A bare parameter or constant keeps its refusal before the
/// query runs. The one operand left as it is in a query is a column of a mapped table: a row another tool wrote
/// answers in PostgreSQL's order, as documented (#232). A column of anything else is a computed value under
/// another name, the element of a list (<c>unnest(@values)</c>, <c>VALUES (@p), (r."Plain")</c>), a grouping key or
/// a derived table's <c>x."Plain" + @p</c>, and is wrapped; EF Core gives a column that only passes a mapped
/// table's column on the same <see cref="ColumnExpression.Column"/>, so that one is still read as stored.
/// </para>
/// <para>
/// A value <c>ExecuteUpdate</c> writes into a float range, range set or set column is tested as a whole as well,
/// with the expressions the guide gives for a CHECK constraint, a bare column included: there a <c>NaN</c> is not
/// an answer in PostgreSQL's order but a row that never loads again.
/// </para>
/// <para>
/// The operand is written twice, once in the test and once as the value, so a volatile function in it runs twice.
/// A condition PostgreSQL settles the row with first spares it the error, as for every raise in SQL (#807).
/// </para>
/// </remarks>
internal static class FiniteFloatSql
{
    /// <summary>
    /// <paramref name="operand"/>, an element of a float range or set operator, raising where it is computed and is
    /// not a finite number. Any other operand comes back as it is.
    /// </summary>
    public static SqlExpression Operand(
        SqlExpression                operand,
        string                       elementStoreType,
        ISqlExpressionFactory        sql,
        IRelationalTypeMappingSource typeMappingSource)
    {
        if (Plain(elementStoreType, typeMappingSource) is not { } plain
         || (Nullable.GetUnderlyingType(operand.Type) ?? operand.Type) != plain.ClrType
         || Bare(operand) is SqlParameterExpression or SqlConstantExpression or ColumnExpression { Column: not null })
            return operand;

        return sql.Case(
            [new CaseWhenClause(NotFinite(operand, plain, sql), Raise(FiniteFloat.OperandsAre(plain.ClrType), operand, plain, sql, typeMappingSource))],
            operand);
    }

    /// <summary>
    /// <paramref name="expression"/> with every value an <c>UPDATE</c> writes into a float range, range set or set
    /// column raising where it holds a <c>NaN</c> or an infinity.
    /// </summary>
    public static Expression Setters(Expression expression, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        if (expression is not UpdateExpression update) return expression;

        var serialized = new Serialized(sql, typeMappingSource);
        var setters = update.ColumnValueSetters
                            .Select(setter => setter.Value is { } value ? setter with { Value = Written((SqlExpression)serialized.Visit(value), sql, typeMappingSource) } : setter)
                            .ToList();
        return setters.SequenceEqual(update.ColumnValueSetters) ? update : update.Update(update.SelectExpression, setters);
    }

    /// <summary>
    /// Tests the float range, range set or set a setter serializes into a JSON document, <c>to_jsonb(value)</c>, as
    /// one written to a column: <c>Float64Range.CreateUnboundedStart(r.Plain)</c> over a column that holds a
    /// <c>NaN</c> would put it into the document, and the row would never load again. The provider writes the
    /// setter as <c>jsonb_set</c>, <c>jsonb_set_lax</c> or with <c>COALESCE(…, 'null'::jsonb)</c> around the value,
    /// by its version and the server version set; <c>to_jsonb</c> is in each of them.
    /// </summary>
    private sealed class Serialized(ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var value] } function
            && Written(value, sql, typeMappingSource) is var tested && !ReferenceEquals(tested, value)
                ? function.Update(function.Instance, [tested])
                : base.VisitExtension(node);
    }

    private static SqlExpression Written(SqlExpression value, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        // A bare parameter or constant passes the mapping's converter, which refuses it before the statement runs.
        if (Bare(value) is SqlParameterExpression or SqlConstantExpression)
            return value;

        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        SqlExpression Text(SqlExpression of) => sql.Convert(of, typeof(string), text);

        SqlExpression? holdsOne = null;
        if (RangeTypeRegistry.TryGetByClrType(value.Type, out var ranges, out var isSet) && Plain(ranges.ElementStoreType, typeMappingSource) is { } bound)
        {
            // A range: both bounds; lower and upper are NULL for an absent side and for the empty range. A range
            // set: its text, because lower and upper are its outer bounds only, and a finite float never prints
            // these letters.
            holdsOne = isSet
                ? sql.Function(
                    "regexp_like", [Text(value), sql.Constant("(nan|inf)", text), sql.Constant("i", text)],
                    nullable: true, argumentsPropagateNullability: [true, false, false], typeof(bool))
                : sql.OrElse(
                    NotFinite(Bound("lower"), bound, sql),
                    NotFinite(Bound("upper"), bound, sql));

            SqlExpression Bound(string of)
                => sql.Function(of, [value], nullable: true, argumentsPropagateNullability: [true], bound.ClrType, bound);
        }
        else if (SetTypeRegistry.TryGetByClrType(value.Type, out var sets) && Plain(sets.ElementStoreType, typeMappingSource) is not null)
        {
            // An array: no element in common with the three values.
            holdsOne = sql.Function(
                "arrayoverlap",
                [value, new SqlFragmentExpression($"'{{NaN,Infinity,-Infinity}}'::{sets.ArrayStoreType}", value.Type, value.TypeMapping)],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(bool));
        }

        if (holdsOne is null) return value;

        var message = sql.Add(
            sql.Constant($"{value.Type.Name} holds finite numbers only; ExecuteUpdate would store ", text), Text(value), text);
        return sql.Case([new CaseWhenClause(holdsOne, sql.Convert(message, value.Type, value.TypeMapping))], value);
    }

    /// <summary><c>abs(x) &gt;= 'Infinity'</c>: true for both infinities and for <c>NaN</c>, which sorts above them.</summary>
    private static SqlExpression NotFinite(SqlExpression value, RelationalTypeMapping plain, ISqlExpressionFactory sql)
        => sql.GreaterThanOrEqual(
            sql.Function("abs", [value], nullable: true, argumentsPropagateNullability: [true], plain.ClrType, plain),
            new SqlFragmentExpression($"'Infinity'::{plain.StoreType}", plain.ClrType, plain));

    /// <summary>The message and the value, cast to the value's type: the cast fails and carries both.</summary>
    private static SqlExpression Raise(
        string message, SqlExpression value, RelationalTypeMapping plain, ISqlExpressionFactory sql, IRelationalTypeMappingSource typeMappingSource)
    {
        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        return sql.Convert(sql.Add(sql.Constant(message, text), sql.Convert(value, typeof(string), text), text), plain.ClrType, plain);
    }

    /// <summary>The provider's own mapping for a float element store type, and none for any other.</summary>
    private static RelationalTypeMapping? Plain(string elementStoreType, IRelationalTypeMappingSource typeMappingSource)
        => elementStoreType switch
        {
            "double precision" => typeMappingSource.FindMapping(typeof(double), "double precision"),
            "real"             => typeMappingSource.FindMapping(typeof(float), "real"),
            _                  => null
        };

    private static SqlExpression Bare(SqlExpression expression)
    {
        while (expression is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand }) expression = operand;
        return expression;
    }
}
