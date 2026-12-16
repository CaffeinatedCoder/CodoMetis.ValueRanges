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
/// as PostgreSQL prints it under <c>DateStyle = ISO</c> and <c>TimeZone = UTC</c>, whatever the session's
/// <c>DateStyle</c>, <c>TimeZone</c> or <c>extra_float_digits</c> says (#938).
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
/// <c>infinity</c>), and a <c>timestamptz</c> bound is taken at UTC first and given <c>+00</c>. The result is the
/// range's own text under <c>ISO</c> and <c>UTC</c>, byte for byte, quotes included, which is what the statement stored
/// under those settings before. A range set is written range by range, in its stored order.
/// </para>
/// <para>
/// <b>The statement's own literals are read by the session too.</b> With <c>standard_conforming_strings = off</c> a
/// backslash in a string literal starts an escape, so nothing written here holds one: the bound text is shaped with
/// <c>LIKE</c>, <c>strpos</c>, <c>replace</c> and <c>left</c>, never with a regular expression and its <c>\1</c>.
/// </para>
/// <para>
/// <b>The value is evaluated once.</b> A column, a parameter or a constant is read where it is needed; anything else,
/// such as a scalar subquery or a <c>CASE</c>, is evaluated once per row as <c>(SELECT … FROM unnest(ARRAY[value]) AS
/// vtN(x))</c>, and the text is built from <c>vtN.x</c>.
/// </para>
/// <para>
/// A float range has no text in SQL that does not follow the session: <c>float8out</c> keeps 15 + <c>extra_float_digits</c>
/// significant digits (6 + it for <c>real</c>) when the setting is below 1, and so does the cast to <c>numeric</c>.
/// There a float range or range set is refused, <c>22P02</c> naming the setting, where one of its bounds prints as
/// another number (<c>CAST(CAST(b AS text) AS double precision) &lt;&gt; b</c>), and written as <c>to_jsonb</c> prints
/// it where every bound reads back as itself.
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
        private readonly RelationalTypeMapping _int  = typeMappingSource.FindMapping(typeof(int))!;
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
                    => function.Update(function.Instance, [Once(value, typeof(string), _text, x => isSet ? SetText(x, definition) : RangeText(x, definition))]),
                "double precision" or "real"
                    => Once(value, function.Type, function.TypeMapping, x => Rounding(function, x, definition, isSet)),
                // Printed alike under every DateStyle, TimeZone, IntervalStyle, extra_float_digits and lc_* setting
                // (SessionTextGridTests): written as to_jsonb prints them.
                "integer" or "bigint" or "numeric" or "time without time zone" => visited,
                // A range type registered later over another element type: its text may follow the session, so the
                // statement is refused until it is measured and given an arm here (#871's rule, #938).
                var other => throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"ExecuteUpdate writes a {LastDateUpdateRefusal.Spelled(value.Type)} into a JSON document, a range over '{other}', which CodoMetis.ValueRanges does not know how PostgreSQL prints under every session setting. Write it with SaveChanges."))
            };
        }

        /// <summary>
        /// The range type a value is, where it is written as its own store type; <see langword="null"/> otherwise. A type of
        /// the consumer's own that a converter stores as one is that range (#892).
        /// </summary>
        private static (IRangeTypeDefinition Definition, bool IsSet)? Written(SqlExpression value)
            => RangeTypeRegistry.TryGetByClrType((value.TypeMapping is { } mapping ? JsonDocumentCopy.WrittenAs(mapping, value.Type) : null) ?? value.Type, out var definition, out var isSet)
            && value is not SqlConstantExpression { Value: null }
            // A guard's raise, CAST(concat('…', value) AS daterange), fails as it is.
            && (value is not SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand.Type: var from } || from != typeof(string))
            && FiniteFloatSql.HeldAs(value, isSet ? definition.MultirangeStoreType : definition.RangeStoreType)
                ? (definition, isSet)
                : null;

        /// <summary>
        /// <paramref name="build"/> over the value, evaluated once: a column, a parameter or a constant as it is, anything
        /// else as <c>(SELECT &lt;build(vtN.x)&gt; FROM unnest(ARRAY[value]) AS vtN(x))</c>, one row, NULL where the
        /// value is.
        /// </summary>
        private SqlExpression Once(SqlExpression value, Type type, RelationalTypeMapping? mapping, Func<SqlExpression, SqlExpression> build)
        {
            if (value is ColumnExpression or SqlParameterExpression or SqlConstantExpression) return build(value);

            var alias = Alias();
            var x     = new ColumnExpression("x", alias, value.Type, value.TypeMapping, nullable: true);
            // The array's store type is the value's own, so the generator can write ARRAY[value]::daterange[].
            var store = value.TypeMapping?.StoreType ?? throw new InvalidOperationException($"No store type for the {LastDateUpdateRefusal.Spelled(value.Type)} an ExecuteUpdate writes into a JSON document.");
            var array = new PgNewArrayExpression([value], value.Type.MakeArrayType(), new StringTypeMapping(store + "[]", null));
            var select = new SelectExpression(
                alias: null,
                tables: [new PgUnnestExpression(alias, array, x.Name, withOrdinality: false)],
                predicate: null,
                groupBy: [],
                having: null,
                projections: [new ProjectionExpression(build(x), "")],
                distinct: false,
                orderings: [],
                offset: null,
                limit: null,
                sqlAliasManager: new SqlAliasManager());
            return new ScalarSubqueryExpression(select);
        }

        /// <summary>
        /// <c>CASE WHEN v IS NULL THEN NULL WHEN isempty(v) THEN 'empty' ELSE concat(&lt;[ or (&gt;, &lt;lower&gt;, ',',
        /// &lt;upper&gt;, &lt;] or )&gt;) END</c>.
        /// </summary>
        private SqlExpression RangeText(SqlExpression range, IRangeTypeDefinition definition)
            => new CaseExpression(
                [
                    new CaseWhenClause(IsNull(range), new SqlConstantExpression(null, typeof(string), _text)),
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
            var alias = Alias();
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
                [new CaseWhenClause(IsNull(set), new SqlConstantExpression(null, typeof(string), _text))],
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
        /// One bound as the range prints it under <c>ISO</c> and <c>UTC</c>, from the ISO text <c>to_jsonb</c> gives a
        /// single value: <c>2026-01-02</c>, <c>"0044-03-15 BC"</c>, <c>infinity</c>; <c>"2026-01-02 10:00:00.5"</c>;
        /// <c>"2026-01-02 10:00:00.5+00"</c>, <c>"0044-03-15 10:00:00+00 BC"</c>. NULL for an unbounded end. No literal
        /// holds a backslash.
        /// </summary>
        private SqlExpression Bound(SqlExpression bound, string storeType)
        {
            var utc = storeType == "timestamp with time zone";
            var iso = Function(
                "jsonb_extract_path_text",
                [
                    Function("to_jsonb", [utc ? Function("timezone", [Text("UTC"), bound], typeof(DateTime), null) : bound], typeof(string), null),
                    new SqlFragmentExpression("VARIADIC '{}'::text[]", typeof(string), null)
                ],
                typeof(string), _text);

            SqlExpression Quoted(SqlExpression text, string suffix) => Concat([Text("\""), text, Text(suffix + "\"")]);
            SqlExpression Spaced(SqlExpression text) => Function("replace", [text, Text("T"), Text(" ")], typeof(string), _text);
            var hasTime = new SqlBinaryExpression(
                ExpressionType.GreaterThan, Function("strpos", [iso, Text("T")], typeof(int), _int), new SqlConstantExpression(0, typeof(int), _int), typeof(bool), _bool);

            return storeType switch
            {
                "date" => new CaseExpression([new CaseWhenClause(Like(iso, "% %"), Quoted(iso, ""))], iso),
                "timestamp without time zone" => new CaseExpression([new CaseWhenClause(hasTime, Quoted(Spaced(iso), ""))], iso),
                "timestamp with time zone" => new CaseExpression(
                    [
                        new CaseWhenClause(
                            Like(iso, "% BC"),
                            Quoted(Spaced(Function("left", [iso, new SqlConstantExpression(-3, typeof(int), _int)], typeof(string), _text)), "+00 BC")),
                        new CaseWhenClause(hasTime, Quoted(Spaced(iso), "+00"))
                    ],
                    iso),
                // VisitExtension hands over only the three store types above.
                var other => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"No bound text for the store type '{other}'."))
            };
        }

        /// <summary>
        /// <c>CASE WHEN current_setting('extra_float_digits')::int &lt; 1 AND &lt;a bound that reads back as another
        /// number&gt; THEN to_jsonb(CAST('…' AS float8range)) ELSE to_jsonb(v) END</c>: the cast fails and carries the
        /// refusal. For a range set, the bound test runs over its ranges, <c>EXISTS (SELECT 1 FROM unnest(m) …)</c>.
        /// </summary>
        private SqlExpression Rounding(SqlFunctionExpression function, SqlExpression value, IRangeTypeDefinition definition, bool isSet)
        {
            var rounding = new SqlFragmentExpression("CAST(current_setting('extra_float_digits') AS integer) < 1", typeof(bool), _bool);
            SqlExpression changed;
            if (isSet)
            {
                var alias = Alias();
                var r     = new ColumnExpression("r", alias, definition.RangeClrType, definition.RangeTypeMapping, nullable: false);
                var select = new SelectExpression(
                    alias: null,
                    tables: [new PgUnnestExpression(alias, value, r.Name, withOrdinality: false)],
                    predicate: Changed(r, definition),
                    groupBy: [],
                    having: null,
                    projections: [new ProjectionExpression(new SqlConstantExpression(1, typeof(int), _int), "")],
                    distinct: false,
                    orderings: [],
                    offset: null,
                    limit: null,
                    sqlAliasManager: new SqlAliasManager());
                changed = new ExistsExpression(select, _bool);
            }
            else
            {
                changed = Changed(value, definition);
            }

            var name    = LastDateUpdateRefusal.Spelled(isSet ? definition.RangeSetClrType : definition.RangeClrType); // RangeSet<Float64Range, Double>, not RangeSet`2, on this line
            var message = Text(
                $"{name} has a bound that PostgreSQL prints as another number while extra_float_digits is below 1, and ExecuteUpdate "
              + "would store that text in the JSON document. Set extra_float_digits to 1 or more, or write the value with SaveChanges; "
              + "extra_float_digits = ");
            var setting = new SqlFragmentExpression("current_setting('extra_float_digits')", typeof(string), _text);
            var raise   = new SqlUnaryExpression(ExpressionType.Convert, Concat([message, setting]), value.Type, value.TypeMapping);

            return new CaseExpression(
                [new CaseWhenClause(And(rounding, changed), function.Update(function.Instance, [raise]))],
                function.Update(function.Instance, [value]));
        }

        /// <summary>
        /// <c>CAST(CAST(lower(r) AS text) AS double precision) &lt;&gt; lower(r) OR …upper(r)…</c>: a bound the session
        /// prints as another number. NULL, not true, for an unbounded end and the empty range.
        /// </summary>
        private SqlExpression Changed(SqlExpression range, IRangeTypeDefinition definition)
        {
            var element = typeMappingSource.FindMapping(definition.ElementClrType, definition.ElementStoreType)!;
            SqlExpression Reread(string name)
            {
                var bound = Function(name, [range], definition.ElementClrType, element);
                var text  = new SqlUnaryExpression(ExpressionType.Convert, bound, typeof(string), _text);
                return new SqlBinaryExpression(
                    ExpressionType.NotEqual,
                    new SqlUnaryExpression(ExpressionType.Convert, text, definition.ElementClrType, element),
                    bound, typeof(bool), _bool);
            }

            return new SqlBinaryExpression(ExpressionType.OrElse, Reread("lower"), Reread("upper"), typeof(bool), _bool);
        }

        private string Alias() => "vt" + (_aliases++).ToString(CultureInfo.InvariantCulture);

        private SqlExpression IsNull(SqlExpression value) => new SqlUnaryExpression(ExpressionType.Equal, value, typeof(bool), _bool);

        private SqlExpression Like(SqlExpression text, string pattern) => new LikeExpression(text, Text(pattern), null, _bool);

        private SqlExpression And(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(ExpressionType.AndAlso, left, right, typeof(bool), _bool);

        private SqlExpression Concat(IReadOnlyList<SqlExpression> parts)
            => new SqlFunctionExpression("concat", parts, nullable: false, argumentsPropagateNullability: parts.Select(_ => false).ToArray(), typeof(string), _text);

        private static SqlFunctionExpression Function(string name, IReadOnlyList<SqlExpression> arguments, Type type, RelationalTypeMapping? mapping)
            => new(name, arguments, nullable: true, argumentsPropagateNullability: arguments.Select(_ => true).ToArray(), type, mapping);

        private SqlExpression Text(string text) => new SqlConstantExpression(text, typeof(string), _text);
    }
}
