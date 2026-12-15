using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// A range set is written range by range in a subquery over its unnest, a SelectExpression over a PgUnnestExpression,
// both internal to EF Core and Npgsql (EF1001), as the guard's own canonical subqueries are. Acknowledged here.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Writes the text of a range or range set that an <c>ExecuteUpdate</c> stores in a JSON document, <c>to_jsonb(range)</c>,
/// as PostgreSQL prints it under its defaults, whatever the session's <c>DateStyle</c>, <c>TimeZone</c> or
/// <c>extra_float_digits</c> says (#938).
/// </summary>
/// <remarks>
/// <para>
/// EF Core writes a range or a range set into a property of a JSON column as <c>to_jsonb(value)</c>, which prints it
/// with the session's output settings. Npgsql sends none of them, so a database or a role that declares one keeps it on
/// every connection: under <c>DateStyle = 'German, DMY'</c> a <c>daterange</c> is stored as <c>[02.01.2026,05.03.2026)</c>,
/// which the library does not load, and which another session reads as other dates; under a <c>TimeZone</c> other than
/// UTC a <c>tstzrange</c> keeps the session's offsets.
/// </para>
/// <para>
/// So the bounds of a date or timestamp range are written one by one: <c>to_jsonb</c> of a single <c>date</c> or
/// <c>timestamp</c> is ISO 8601 under every <c>DateStyle</c> (<c>2026-01-02T10:00:00.5</c>, <c>0044-03-15 BC</c>,
/// <c>infinity</c>), and a <c>timestamptz</c> bound is taken <c>AT TIME ZONE 'UTC'</c> first and given <c>+00</c>.
/// The result is the range's own text under <c>ISO</c> and <c>UTC</c>, byte for byte, quotes included, which is what
/// the statement stored under the defaults before. A range set is written range by range, in its stored order.
/// Measured on PostgreSQL 16 and 18 over every shape and the extremes of each store type.
/// </para>
/// <para>
/// A float range has no text in SQL that does not follow the session: <c>float8out</c> rounds to 15 digits (6 for
/// <c>real</c>) when <c>extra_float_digits</c> is below 1, and so does the cast to <c>numeric</c>. There a float range
/// or range set with a finite bound is refused, <c>22P02</c> naming the setting, rather than stored as another number.
/// An empty value and <c>(,)</c> print alike under every setting and are written.
/// </para>
/// <para>
/// Runs after the guards, which recognize <c>to_jsonb(range)</c> by its shape. A value with a value converter to
/// another store type, such as text, is written as it is.
/// </para>
/// </remarks>
internal static class JsonRangeText
{
    public static Expression Rewrite(Expression queryExpression, IRelationalTypeMappingSource typeMappingSource)
        => new Writer(typeMappingSource).Visit(queryExpression);

    private sealed class Writer(IRelationalTypeMappingSource typeMappingSource) : ExpressionVisitor
    {
        private readonly RelationalTypeMapping _text = typeMappingSource.FindMapping(typeof(string), "text")!;
        private readonly RelationalTypeMapping _bool = typeMappingSource.FindMapping(typeof(bool))!;
        private readonly RelationalTypeMapping _long = typeMappingSource.FindMapping(typeof(long))!;
        private int _aliases;

        protected override Expression VisitExtension(Expression node)
        {
            var visited = base.VisitExtension(node);
            if (visited is not SqlFunctionExpression { Name: "to_jsonb" or "to_json", Arguments: [var value] } function
             || Written(value) is not var (definition, isSet))
                return visited;

            return definition.ElementStoreType switch
            {
                "date" or "timestamp without time zone" or "timestamp with time zone"
                    => function.Update(function.Instance, [isSet ? SetText(value, definition) : RangeText(value, definition)]),
                "double precision" or "real" => Rounding(function, value, definition, isSet),
                _                            => visited
            };
        }

        /// <summary>The range type a value is, where it is written as its own store type; <see langword="null"/> otherwise.</summary>
        private static (IRangeTypeDefinition Definition, bool IsSet)? Written(SqlExpression value)
            => RangeTypeRegistry.TryGetByClrType(value.Type, out var definition, out var isSet)
            && value is not SqlConstantExpression { Value: null }
            // A guard's raise, CAST(concat('…', value) AS daterange), fails as it is.
            && (value is not SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand.Type: var from } || from != typeof(string))
            && FiniteFloatSql.HeldAs(value, isSet ? definition.MultirangeStoreType : definition.RangeStoreType)
                ? (definition, isSet)
                : null;

        /// <summary>
        /// <c>CASE WHEN v IS NULL THEN NULL WHEN isempty(v) THEN 'empty' ELSE concat(&lt;[ or (&gt;, &lt;lower&gt;, ',',
        /// &lt;upper&gt;, &lt;] or )&gt;) END</c>.
        /// </summary>
        private SqlExpression RangeText(SqlExpression range, IRangeTypeDefinition definition)
            => new CaseExpression(
                [
                    new CaseWhenClause(new SqlUnaryExpression(ExpressionType.Equal, range, typeof(bool), _bool), new SqlConstantExpression(null, typeof(string), _text)),
                    new CaseWhenClause(Function("isempty", [range], typeof(bool), _bool), Text("empty"))
                ],
                Bounds(range, definition));

        /// <summary>
        /// <c>CASE WHEN m IS NULL THEN NULL ELSE concat('{', array_to_string(ARRAY((SELECT &lt;range text&gt; FROM
        /// unnest(m) WITH ORDINALITY AS vtN(r) ORDER BY vtN.ordinality)), ','), '}') END</c>: a multirange holds no
        /// empty range, and its ranges come out in the order it prints them.
        /// </summary>
        private SqlExpression SetText(SqlExpression set, IRangeTypeDefinition definition)
        {
            var alias = "vt" + (_aliases++).ToString(CultureInfo.InvariantCulture);
            var r     = new ColumnExpression("r", alias, definition.RangeClrType, definition.RangeTypeMapping, nullable: false);
            var select = new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression(alias, set, r.Name, withOrdinality: true)],
                predicate: null,
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(Bounds(r, definition), "")],
                distinct: false,
                orderings: [new OrderingExpression(new ColumnExpression("ordinality", alias, typeof(long), _long, nullable: false), ascending: true)],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());
            var ranges = new SqlFunctionExpression(
                "ARRAY", [new ScalarSubqueryExpression(select)], nullable: false, argumentsPropagateNullability: [false], typeof(string[]), null);
            var joined = Function("array_to_string", [ranges, Text(",")], typeof(string), _text);

            return new CaseExpression(
                [new CaseWhenClause(new SqlUnaryExpression(ExpressionType.Equal, set, typeof(bool), _bool), new SqlConstantExpression(null, typeof(string), _text))],
                Concat([Text("{"), joined, Text("}")]));
        }

        /// <summary>The bounds of a range that is not empty, an unbounded end as nothing.</summary>
        private SqlExpression Bounds(SqlExpression range, IRangeTypeDefinition definition)
            => Concat(
            [
                new CaseExpression([new CaseWhenClause(Function("lower_inc", [range], typeof(bool), _bool), Text("["))], Text("(")),
                Bound(Function("lower", [range], definition.ElementClrType, null), definition.ElementStoreType),
                Text(","),
                Bound(Function("upper", [range], definition.ElementClrType, null), definition.ElementStoreType),
                new CaseExpression([new CaseWhenClause(Function("upper_inc", [range], typeof(bool), _bool), Text("]"))], Text(")"))
            ]);

        /// <summary>
        /// One bound as the range prints it under <c>ISO</c> and <c>UTC</c>: the ISO text <c>to_jsonb</c> gives a single
        /// value, with a space for its <c>T</c>, <c>+00</c> after the time of a <c>timestamptz</c>, and quoted where it
        /// holds a space. NULL for an unbounded end.
        /// </summary>
        private SqlExpression Bound(SqlExpression bound, string storeType)
        {
            var value = storeType == "timestamp with time zone"
                ? Function("timezone", [Text("UTC"), bound], typeof(DateTime), null)
                : bound;
            var iso = Function(
                "jsonb_extract_path_text",
                [Function("to_jsonb", [value], typeof(string), null), new SqlFragmentExpression("VARIADIC '{}'::text[]", typeof(string), null)],
                typeof(string), _text);

            // 2026-01-02, "0044-03-15 BC", infinity; "2026-01-02 10:00:00.5", "0044-03-15 10:00:00.5 BC";
            // "2026-01-02 10:00:00.5+00", "0044-03-15 10:00:00+00 BC".
            var (pattern, replacement) = storeType switch
            {
                "date"                        => (@"^(.* .*)$", "\"\\1\""),
                "timestamp without time zone" => (@"^([^T]*)T(.*)$", "\"\\1 \\2\""),
                _                             => (@"^([^T]*)T(\S*)(.*)$", "\"\\1 \\2+00\\3\"")
            };
            return Function("regexp_replace", [iso, Text(pattern), Text(replacement)], typeof(string), _text);
        }

        /// <summary>
        /// <c>CASE WHEN current_setting('extra_float_digits')::int &lt; 1 AND &lt;a finite bound&gt; THEN to_jsonb(CAST('…' AS
        /// float8range)) ELSE to_jsonb(v) END</c>: the cast fails and carries the refusal.
        /// </summary>
        private SqlExpression Rounding(SqlFunctionExpression function, SqlExpression value, IRangeTypeDefinition definition, bool isSet)
        {
            var store    = isSet ? definition.MultirangeStoreType : definition.RangeStoreType;
            var rounding = new SqlFragmentExpression("CAST(current_setting('extra_float_digits') AS integer) < 1", typeof(bool), _bool);
            var finite   = isSet
                ? And(NotEqual(value, $"'{{}}'::{store}"), NotEqual(value, $"'{{(,)}}'::{store}"))
                : And(new SqlBinaryExpression(ExpressionType.Equal, Function("isempty", [value], typeof(bool), _bool), new SqlFragmentExpression("FALSE", typeof(bool), _bool), typeof(bool), _bool),
                      NotEqual(value, $"'(,)'::{store}"));

            var name    = isSet ? definition.RangeSetClrType.Name : definition.RangeClrType.Name;
            var message = Text(
                $"{name} cannot be written into a JSON document while extra_float_digits is below 1: PostgreSQL then prints "
              + "its bounds rounded, as another number, and ExecuteUpdate would store that text. Set extra_float_digits to 1 or more, "
              + "or write the value with SaveChanges; extra_float_digits = ");
            var setting = new SqlFragmentExpression("current_setting('extra_float_digits')", typeof(string), _text);
            var raise   = new SqlUnaryExpression(ExpressionType.Convert, Concat([message, setting]), value.Type, value.TypeMapping);

            return new CaseExpression(
                [new CaseWhenClause(And(rounding, finite), function.Update(function.Instance, [raise]))],
                function);
        }

        private SqlExpression NotEqual(SqlExpression value, string literal)
            => new SqlBinaryExpression(ExpressionType.NotEqual, value, new SqlFragmentExpression(literal, value.Type, value.TypeMapping), typeof(bool), _bool);

        private SqlExpression And(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(ExpressionType.AndAlso, left, right, typeof(bool), _bool);

        private SqlExpression Concat(IReadOnlyList<SqlExpression> parts)
            => new SqlFunctionExpression("concat", parts, nullable: false, argumentsPropagateNullability: parts.Select(_ => false).ToArray(), typeof(string), _text);

        private static SqlFunctionExpression Function(string name, IReadOnlyList<SqlExpression> arguments, Type type, RelationalTypeMapping? mapping)
            => new(name, arguments, nullable: true, argumentsPropagateNullability: arguments.Select(_ => true).ToArray(), type, mapping);

        private SqlExpression Text(string text) => new SqlConstantExpression(text, typeof(string), _text);
    }
}
