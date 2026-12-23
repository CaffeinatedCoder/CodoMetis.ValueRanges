using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Everything <see cref="Harmless"/> lists is run over every store type it is admitted for, at the extremes, and does not raise (#1078).
/// One entry too many and a statement is converted that raises for a row the published order excluded. The entries are read from the
/// list's own fields, so one without a row here fails.
/// </summary>
[TestClass]
public class HarmlessListTests
{
    private const string Magnitudes = "SELECT s * m * power(2::float8, e) FROM generate_series(-1074, 1023) e, unnest('{1,1.9999999999999998}'::float8[]) m, unnest('{1,-1}'::int[]) s WHERE e > -1022 OR m = 1";

    /// <summary>The store types of each kind, with their extremes. A <c>numeric</c> is one a <c>decimal</c> holds, or a <c>double</c> cast to it.</summary>
    private static readonly (StoreKind Kind, string Type, string Few, string? Many)[] Types =
    [
        (StoreKind.Numeric, "numeric", "0,0.00,1,-1,2.5,79228162514264337593543950335,-79228162514264337593543950335,0.0000000000000000000000000001,-0.0000000000000000000000000001,NaN,Infinity,-Infinity,179769313486232e294,494065645841247e-338", $"SELECT x::numeric FROM ({Magnitudes}) q(x)"),
        (StoreKind.Double, "double precision", "0,-0,1,-1,0.5,1.7976931348623157e308,-1.7976931348623157e308,5e-324,NaN,Infinity,-Infinity", Magnitudes),
        (StoreKind.Real, "real", "0,-0,1,-1,0.5,3.4028235e38,-3.4028235e38,1e-45,NaN,Infinity,-Infinity", "SELECT (s * m * power(2::float8, e))::real FROM generate_series(-149, 127) e, unnest('{1,1.9999998807907104}'::float8[]) m, unnest('{1,-1}'::int[]) s WHERE e >= -126 OR m = 1"),
        (StoreKind.Integer, "smallint", "0,1,-1,32767,-32768", null), (StoreKind.Integer, "integer", "0,1,-1,2147483647,-2147483648", null), (StoreKind.Integer, "bigint", "0,1,-1,9223372036854775807,-9223372036854775808", null),
        (StoreKind.Text, "text", "a,5,x y,\"\"", "SELECT repeat(chr(233), n) FROM generate_series(0, 300) n"), (StoreKind.Text, "character varying", "a,5", null),
        (StoreKind.Plain, "boolean", "t,f", null), (StoreKind.Plain, "uuid", "00000000-0000-0000-0000-000000000000,ffffffff-ffff-ffff-ffff-ffffffffffff", null), (StoreKind.Plain, "date", "infinity,-infinity,0001-01-01,9999-12-31,2000-01-01", null),
        (StoreKind.Plain, "time without time zone", "00:00,23:59:59.999999,24:00", null), (StoreKind.Plain, "timestamp without time zone", "infinity,-infinity,0001-01-01,9999-12-31 23:59:59.999999", null), (StoreKind.Plain, "timestamp with time zone", "infinity,-infinity,0001-01-01+00,9999-12-31 23:59:59.999999+00", null),
        .. Ranges("numrange", "nummultirange", "0,79228162514264337593543950335,-79228162514264337593543950335,NaN,Infinity"), .. Ranges("int4range", "int4multirange", "0,2147483646,-2147483648"), .. Ranges("int8range", "int8multirange", "0,9223372036854775806,-9223372036854775808"),
        .. Ranges("daterange", "datemultirange", "-infinity,0001-01-01,9999-12-31,infinity"), .. Ranges("tsrange", "tsmultirange", "-infinity,0001-01-01,9999-12-31,infinity"), .. Ranges("tstzrange", "tstzmultirange", "-infinity,0001-01-01+00,9999-12-31+00,infinity"),
        .. Ranges("float8range", "float8multirange", "0,1.7976931348623157e308,-1.7976931348623157e308,Infinity"), .. Ranges("float4range", "float4multirange", "0,3.4028235e38,-3.4028235e38,Infinity"),
        (StoreKind.Array, "numeric[]", "\"{}\",\"{1,NULL,NaN}\",\"{79228162514264337593543950335}\"", null), (StoreKind.Array, "integer[]", "\"{}\",\"{1,NULL}\"", null), (StoreKind.Array, "text[]", "\"{}\",\"{a,NULL}\"", null)
    ];

    private static IEnumerable<(StoreKind, string, string, string?)> Ranges(string range, string multirange, string bounds)
    {
        var values = bounds.Split(',');
        List<string> texts = ["empty", "(,)", .. values.Select(value => $"[{value},)"), .. values.Select(value => $"(,{value})"), .. values.Where(value => value is not ("NaN" or "infinity")).Select(value => $"[{value},{value}]")];
        yield return (StoreKind.Range, range, string.Join(',', texts.Select(text => $"\"{text}\"")), null);
        yield return (StoreKind.Multirange, multirange, string.Join(',', texts.Where(text => text != "empty").Select(text => $"\"{{{text}}}\"").Append("\"{}\"")), null);
    }

    [TestMethod]
    public async Task EveryEntry_NeverRaises_AtTheExtremes()
    {
        ContainerLifecycle.RequireServer();
        await using var connection = new NpgsqlConnection(await CompositionDatabase.Create("harmless"));
        await connection.OpenAsync();
        await Run("CREATE TYPE float8range AS RANGE (subtype = float8); CREATE TYPE float4range AS RANGE (subtype = float4)");
        foreach (var (at, type) in Types.Index())
            await Run($"CREATE TABLE few{at} AS SELECT v::{type.Type} AS v FROM unnest('{{{type.Few.Replace("'", "''")},NULL}}'::text[]) v; CREATE TABLE many{at} AS SELECT v FROM few{at}{(type.Many is null ? "" : $" UNION ALL ({type.Many})")}");
        // What a decimal property holds, and what one kept as a double does.
        await Run("CREATE TABLE stored AS SELECT v FROM few0 WHERE v = 0 OR abs(v) BETWEEN 0.0000000000000000000000000001 AND 79228162514264337593543950335 OR v IS NULL");

        var (found, rows) = (new List<string>(), new HashSet<string>());
        foreach (var (entry, sql) in Statements())
        {
            rows.Add(entry);
            try { await Run(sql); }
            catch (PostgresException e) { found.Add($"{entry}: {e.SqlState} {e.MessageText} in {sql}"); }
        }

        var missing = Entries().Where(entry => !rows.Contains(entry)).ToList();
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found.Take(20)));
        Assert.IsEmpty(missing, $"listed and not shown: {string.Join(", ", missing)}");
        Assert.IsGreaterThan(400, rows.Count + Statements().Count());
        NpgsqlConnection.ClearPool(connection);

        async Task Run(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The names of all entries, one for each kind they are admitted for, from the list's fields.</summary>
    private static IEnumerable<string> Entries()
    {
        foreach (var field in typeof(Harmless).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (field.Name == "Any") continue;
            var entries = field.GetValue(null) switch
            {
                StoreKind kinds                                       => Each(kinds).Select(kind => $"{kind}"),
                IReadOnlyDictionary<string, StoreKind> functions      => functions.SelectMany(one => Each(one.Value).Select(kind => $"{one.Key} {kind}")),
                IReadOnlyDictionary<PgExpressionType, StoreKind> ones => ones.SelectMany(one => Each(one.Value).Select(kind => $"{one.Key} {kind}")),
                IReadOnlySet<(StoreKind From, StoreKind To)> casts    => casts.Select(one => $"{one.From} {one.To}"),
                IReadOnlySet<string> names                            => names,
                IReadOnlySet<ExpressionType> operators                => operators.Select(one => $"{one}"),
                IReadOnlySet<Type> nodes                              => nodes.Select(one => one.Name),
                var other                                             => throw new AssertFailedException($"{field.Name} is a {other?.GetType().Name}: give its entries a row here.")
            };
            foreach (var entry in entries) yield return $"{field.Name} {entry}";
        }
    }

    private static IEnumerable<StoreKind> Each(StoreKind kinds) => Enum.GetValues<StoreKind>().Where(kind => kind is not StoreKind.Other && kinds.HasFlag(kind));

    private static IEnumerable<(string Entry, string Sql)> Statements()
    {
        var tables = Types.Select((type, at) => (type.Kind, type.Type, Few: $"few{at}", Many: $"many{at}")).ToList();

        foreach (var (name, admitted) in Harmless.Functions)
            foreach (var type in tables.Where(type => admitted.HasFlag(type.Kind)))
                yield return ($"{nameof(Harmless.Functions)} {name} {type.Kind}", name.ToLowerInvariant() switch
                {
                    "coalesce" or "nullif" or "greatest" or "least" or "atan2" => $"SELECT count({name}(x.v, y.v)), count({name}(y.v, x.v)) FROM {type.Many} x, {type.Few} y",
                    "count" or "min" or "max" or "sum" or "avg"                => $"SELECT {name}(v) FROM {type.Many}; SELECT {name}(DISTINCT v) FROM {type.Few}"
                                                                                  // A sum that holds an infinity is one, and hides that the others have no room.
                                                                                  + (type.Kind is StoreKind.Numeric or StoreKind.Double or StoreKind.Real ? $"; SELECT {name}(v) FROM {type.Many} x, generate_series(1, 9) WHERE v > 0 AND v < 'Infinity'" : ""),
                    _                                                         => $"SELECT count({name}(v)) FROM {type.Many}"
                }
                // MathF computes in double precision, and the result is cast back.
                + (type.Kind is StoreKind.Real && name.ToLowerInvariant() is "abs" or "sign" or "round" or "trunc" or "floor" or "ceiling" or "atan" or "atan2" ? $"; SELECT count({name}(x.v{(name == "atan2" ? ", y.v" : "")})::real) FROM {type.Many} x, {type.Few} y" : ""));

        foreach (var name in Harmless.Rounding)
            yield return ($"{nameof(Harmless.Rounding)} {name}", $"SELECT count({name}(x.v, y.v)) FROM {Of("numeric").Many} x, {Of("integer").Few} y");

        // The largest decimal has room in a double precision and in a real, and so has one of two.
        foreach (var name in Harmless.Picks)
            yield return ($"{nameof(Harmless.Picks)} {name}", name is "min" or "max" ? $"SELECT {name}(v)::float8, {name}(v)::real FROM stored" : $"SELECT count({name}(x.v, y.v)::float8), count({name}(x.v, y.v)::real) FROM stored x, stored y");

        var numbers = tables.Where(type => Harmless.Numbers.HasFlag(type.Kind)).Select(type => type.Kind is StoreKind.Numeric ? type with { Few = "stored", Many = "stored" } : type).ToList();
        foreach (var (operation, symbol) in new[] { (ExpressionType.Equal, "="), (ExpressionType.NotEqual, "<>"), (ExpressionType.LessThan, "<"), (ExpressionType.LessThanOrEqual, "<="), (ExpressionType.GreaterThan, ">"), (ExpressionType.GreaterThanOrEqual, ">=") })
        {
            foreach (var type in tables) yield return ($"{nameof(Harmless.Comparisons)} {operation}", $"SELECT count(x.v {symbol} y.v) FROM {type.Many} x, {type.Few} y");
            foreach (var one in numbers)
                foreach (var other in numbers)
                    yield return ($"{nameof(Harmless.Numbers)} {one.Kind}", $"SELECT count(x.v {symbol} y.v) FROM {one.Many} x, {other.Few} y");
        }

        foreach (var kind in Each(Harmless.Computed))
            foreach (var type in tables.Where(type => type.Kind == kind))
                yield return ($"{nameof(Harmless.Computed)} {kind}", $"SELECT count(x.v + y.v), count(x.v - y.v), count(x.v * y.v), count((x.v * y.v * x.v - y.v) * x.v * y.v * x.v) FROM {type.Many} x, {type.Few} y");
        foreach (var type in tables.Where(type => Harmless.Negated.HasFlag(type.Kind)))
            yield return ($"{nameof(Harmless.Negated)} {type.Kind}", $"SELECT count(-v) FROM {type.Many}");
        foreach (var type in tables.Where(type => Harmless.Divided.HasFlag(type.Kind)))
            foreach (var divisor in type.Kind is StoreKind.Numeric ? new[] { "3.0", "-0.7", "0.0000000000000000000000000001", "79228162514264337593543950335.0" } : ["2", "-2", "32767"])
                yield return ($"{nameof(Harmless.Divided)} {type.Kind}", $"SELECT count(v / {divisor}), count(v % {divisor}) FROM {type.Many}");

        foreach (var (operation, symbol, within) in new[]
                 {
                     (PgExpressionType.Contains, "@>", false), (PgExpressionType.ContainedBy, "<@", true), (PgExpressionType.Overlaps, "&&", false), (PgExpressionType.RangeIsStrictlyLeftOf, "<<", false), (PgExpressionType.RangeIsStrictlyRightOf, ">>", false),
                     (PgExpressionType.RangeDoesNotExtendLeftOf, "&>", false), (PgExpressionType.RangeDoesNotExtendRightOf, "&<", false), (PgExpressionType.RangeIsAdjacentTo, "-|-", false), (PgExpressionType.RangeIntersect, "*", false),
                     (PgExpressionType.RangeUnion, "+", false), (PgExpressionType.RangeExcept, "-", false)
                 })
        {
            foreach (var type in tables.Where(type => type.Kind is StoreKind.Range or StoreKind.Multirange or StoreKind.Array && Harmless.RangeOperators[operation].HasFlag(type.Kind)))
                yield return ($"{nameof(Harmless.RangeOperators)} {operation} {type.Kind}", $"SELECT count(x.v {symbol} y.v) FROM {type.Few} x, {type.Few} y");
            if (operation is not (PgExpressionType.Contains or PgExpressionType.ContainedBy)) continue;
            foreach (var (element, range) in new[] { ("numeric", "numrange"), ("numeric", "nummultirange"), ("double precision", "float8range"), ("real", "float4range"), ("integer", "int4range"), ("bigint", "int8multirange"), ("date", "daterange"), ("timestamp without time zone", "tsrange"), ("timestamp with time zone", "tstzmultirange") })
                yield return ($"{nameof(Harmless.RangeOperators)} {operation} {(within ? Of(element) : Of(range)).Kind}", within ? $"SELECT count(x.v <@ y.v) FROM {Of(element).Many} x, {Of(range).Few} y" : $"SELECT count(y.v @> x.v) FROM {Of(element).Many} x, {Of(range).Few} y");
        }

        foreach (var (from, to) in Harmless.Casts)
            foreach (var type in from is StoreKind.Numeric && to is not StoreKind.Text ? numbers.Where(type => type.Kind == from) : tables.Where(type => type.Kind == from))
                yield return ($"{nameof(Harmless.Casts)} {from} {to}", $"SELECT count(v::{tables.First(type => type.Kind == to).Type}) FROM {type.Many}");
        yield return ("integers to wider ones", $"SELECT count(v::integer), count(v::bigint) FROM {Of("smallint").Few}; SELECT count(v::bigint) FROM {Of("integer").Few}");

        var (numeric, range4) = (Of("numeric"), Of("numrange"));
        foreach (var (node, sql) in new[]
                 {
                     ("SqlConstantExpression", "SELECT 1.5"), ("SqlParameterExpression", "SELECT 1.5"), ("CaseExpression", $"SELECT count(CASE WHEN x.v > y.v THEN x.v ELSE y.v END) FROM {numeric.Many} x, {numeric.Few} y"),
                     ("InExpression", $"SELECT count(v IN (1.0, NULL, 'NaN')), count(v IN (SELECT v FROM {numeric.Few})), count(v NOT IN (SELECT v FROM {numeric.Few})) FROM {numeric.Many}"), ("ExistsExpression", $"SELECT count(*) FROM {numeric.Few} x WHERE EXISTS (SELECT 1 FROM {numeric.Many} y WHERE y.v = x.v)"),
                     ("DistinctExpression", $"SELECT count(DISTINCT v) FROM {numeric.Many}"), ("RowValueExpression", $"SELECT count(*) FROM (VALUES (1, 'NaN'::numeric), (NULL, 'Infinity')) q(a, b) WHERE (a, b) IS NOT NULL"), ("RowNumberExpression", $"SELECT count(q.n) FROM (SELECT row_number() OVER (PARTITION BY v ORDER BY v) AS n FROM {numeric.Many}) q"),
                     ("PgNewArrayExpression", $"SELECT count(ARRAY[x.v, y.v]) FROM {numeric.Many} x, {numeric.Few} y"),
                     ("PgArrayIndexExpression", $"SELECT count(a.v[i.v]) FROM {Of("numeric[]").Few} a, {Of("integer").Few} i")
                 })
            yield return ($"{nameof(Harmless.Nodes)} {node}", sql);

        // What the rule tells by its shape.
        yield return ("a range of ordered bounds", $"SELECT count(CASE WHEN x.v <= y.v THEN numrange(x.v, y.v, '[]') ELSE 'empty'::numrange END), count(CASE WHEN x.v <= y.v THEN numrange(x.v, y.v, '()') END) FROM {numeric.Many} x, {numeric.Few} y");
        yield return ("a number of digits", $"SELECT count(power(10.0, 29 - length(trunc(v)::text))), count(power(10.0, scale(v) + length(v::text))), count(28 - length(v::text) - scale(v)) FROM {numeric.Many}");
        yield return ("a pattern that does not end in its escape", $"SELECT count(v LIKE '%5%'), count(v LIKE '_%'), count(v LIKE '%\\\\'), count(v LIKE 'x\\%%') FROM {Of("text").Many}; SELECT count(v LIKE p ESCAPE '') FROM (VALUES ('x\\'), ('\\'), ('x\\\\\\'), ('x')) x(v), (VALUES ('x\\'), ('\\'), ('_\\'), ('%'), (NULL)) y(p)");
        yield return ("one of an array", $"SELECT count(x.v = ANY(a.v)) FROM {numeric.Many} x, {Of("numeric[]").Few} a; SELECT count(x.v = ANY(a.v)) FROM {Of("double precision").Many} x, {Of("numeric[]").Few} a; SELECT count(x.v = ANY(ARRAY[y.v, 1.5])) FROM stored x, stored y");
        foreach (var (type, text) in new[]
                 {
                     ("numeric", "79228162514264337593543950335,-0.0000000000000000000000000001"), ("double precision", "1.7976931348623157E+308,-5E-324,NaN,Infinity,3.4028235E+38"), ("real", "3.4028235E+38,-1E-45,NaN,-Infinity"), ("smallint", "-32768,255"), ("integer", "-2147483648,2147483647"),
                     ("bigint", "9223372036854775807,-2147483648"), ("text", "5"), ("character varying(2)", "long"), ("boolean", "true"), ("uuid", "ffffffff-ffff-ffff-ffff-ffffffffffff"), ("date", "0001-01-01,9999-12-31"), ("time without time zone", "23:59:59.9999999"), ("timestamp without time zone", "0001-01-01T00:00:00,9999-12-31T23:59:59.9999999"), ("timestamp with time zone", "9999-12-31T23:59:59.9999999+00:00,0001-01-01T00:00:00Z")
                 })
            yield return ("a value of a document", $"SELECT count(CAST(j ->> 'x' AS {type})) FROM (SELECT jsonb_build_object('x', v) FROM unnest('{{{text},NULL}}'::text[]) v UNION ALL SELECT '{{}}'::jsonb UNION ALL SELECT NULL) q(j)");
        yield return ("a constant LIMIT", "SELECT count(*) FROM (SELECT 1 LIMIT 0 OFFSET 5) q");
        yield return ("one row", $"SELECT count((SELECT y.v FROM {numeric.Many} y WHERE y.v > x.v ORDER BY y.v LIMIT 1)), count((SELECT max(y.v) FROM {numeric.Few} y WHERE y.v > x.v)) FROM {numeric.Few} x");

        (StoreKind Kind, string Type, string Few, string Many) Of(string type) => tables.Single(table => table.Type == type);
    }

    /// <summary>What is left out raises: a reason that has gone would leave a question at 15 digits for nothing.</summary>
    [TestMethod]
    public async Task WhatIsLeftOut_Raises()
    {
        ContainerLifecycle.RequireServer();
        await using var connection = new NpgsqlConnection(await CompositionDatabase.Create("left_out"));
        await connection.OpenAsync();
        var found = new List<string>();

        foreach (var (what, state, sql) in new[]
                 {
                     ("a sum of doubles", "22003", "SELECT sum(v) FROM (VALUES (1.7976931348623157e308::float8), (1.7976931348623157e308)) q(v)"), ("a sum of reals", "22003", "SELECT sum(v) FROM (VALUES (3.4028235e38::real), (3.4028235e38)) q(v)"), ("an average of doubles", "22003", "SELECT avg(v) FROM (VALUES (1.7976931348623157e308::float8), (1.7976931348623157e308)) q(v)"),
                     ("a sum of integers cast back", "22003", "SELECT sum(v)::integer FROM (VALUES (2147483647), (1)) q(v)"), ("the absolute value of the least integer", "22003", "SELECT abs((-2147483648)::integer)"), ("the least integer negated", "22003", "SELECT -((-2147483648)::integer)"), ("the least integer divided by -1", "22003", "SELECT (-2147483648)::integer / -1"),
                     ("a sum of two integers", "22003", "SELECT 2147483647 + 1"), ("a product of doubles", "22003", "SELECT 1e300::float8 * 1e300::float8"), ("a double divided by a constant", "22003", "SELECT 5e-324::float8 / 3"), ("a product of numbers without an end", "22003", "SELECT power(10::numeric, 100000) * power(10::numeric, 100000)"),
                     ("a cast to a number with a precision", "22003", "SELECT 1234567890123::numeric(10,2)"), ("a cast to an unsigned number", "22003", "SELECT 1e21::numeric(20,0)"), ("a cast to an integer", "22003", "SELECT 1e10::numeric::integer"), ("a cast to a smaller integer", "22003", "SELECT 2147483648::bigint::integer"),
                     ("a cast of many digits to double", "22003", "SELECT power(10::numeric, 400)::float8"), ("a cast of a double to real", "22003", "SELECT 1e300::float8::real"), ("the atan2 of two reals as a real", "22003", "SELECT atan2(1e-45::real, 3.4e38::real)::real"), ("a product beside a double", "22003", "SELECT power(10::numeric, 400) > 1::float8"), ("a pick between a product and a real", "22003", "SELECT greatest(1::real, 1e50::numeric)"),
                     ("a document's number with a precision", "22003", """SELECT ('{"x":1234567890123}'::jsonb ->> 'x')::numeric(10,2)"""), ("a document's range that ends with the largest int", "22003", """SELECT ('{"x":"[1,2147483647]"}'::jsonb ->> 'x')::int4range"""), ("a document's double as a real", "22003", """SELECT ('{"x":1e300}'::jsonb ->> 'x')::real"""),
                     ("a negative OFFSET", "2201X", "SELECT 1 OFFSET -1"), ("a negative LIMIT", "2201W", "SELECT 1 LIMIT -1"), ("a pattern that ends with its escape", "22025", "SELECT '5x' LIKE '5\\'"), ("such a pattern in an array", "22025", "SELECT '5x' LIKE ANY (ARRAY['5\\'])"), ("a range with its bounds exchanged", "22000", "SELECT numrange(9, 1)"),
                     ("ranges with a gap", "22000", "SELECT int4range(1, 2) + int4range(5, 6)"), ("a range with a piece cut out", "22000", "SELECT int4range(1, 9) - int4range(3, 4)"), ("two rows for one", "21000", "SELECT (SELECT v FROM generate_series(1, 2) v)")
                 })
            try
            {
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteScalarAsync();
                found.Add($"{what}: no longer raises");
            }
            catch (PostgresException e) when (e.SqlState == state) { }
            catch (PostgresException e) { found.Add($"{what}: {e.SqlState} {e.MessageText}"); }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        NpgsqlConnection.ClearPool(connection);
    }

    [TestMethod]
    public void AConstantDivisor_IsNeitherZeroNorMinusOneOfIntegers()
    {
        foreach (var (value, isDivisor) in new (object, bool)[] { (0m, false), (0.00m, false), (3m, true), (-1m, true), (0, false), (-1, false), (2, true), (0L, false), (-1L, false), (-2L, true), (2.0, false) })
            Assert.AreEqual(isDivisor, Harmless.IsDivisor(new Microsoft.EntityFrameworkCore.Query.SqlExpressions.SqlConstantExpression(value, value.GetType(), null)), value.ToString());
    }
}
