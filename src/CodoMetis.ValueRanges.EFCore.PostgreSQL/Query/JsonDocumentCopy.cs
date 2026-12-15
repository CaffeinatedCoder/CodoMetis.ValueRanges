using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// The SelectExpression constructor that takes its tables is EF Core-internal (EF1001): the test of every element of a
// copied document is a subquery over jsonb_path_query, built after EF Core's own passes, as ValueSetSqlGuard builds its
// canonical subqueries (#972).
#pragma warning disable EF1001

/// <summary>
/// A JSON document, or a part of one, that an <c>ExecuteUpdate</c> setter copies whole: the JSON column of another row
/// (<c>r.Doc = o.Doc</c>), or a complex property or collection inside it (<c>r.Doc.Items = o.Doc.Items</c>), which EF
/// Core writes as it is (#920). The ranges, range sets and sets it holds are found through the model, as JSON paths
/// from the copied value, so the guards can look at their text there.
/// </summary>
internal static class JsonDocumentCopy
{
    /// <summary>
    /// The JSON paths, from a copied value, of every property inside it whose mapping writes the literal of a type
    /// <paramref name="wanted"/> accepts (<see cref="WrittenAs"/>), with that type, through nested complex properties and complex collections. The value is what a setter writes at
    /// <paramref name="keys"/> of the JSON column <paramref name="target"/>: the whole column for no keys
    /// (<c>r.Doc = o.Doc</c>), or the part <c>jsonb_set</c> replaces (<c>r.Doc.Items = o.Doc.Items</c>). The target
    /// says what the value holds, where the value itself may be a derived table's column, which carries no model.
    /// Empty where the target is not a JSON column of a complex property, or the part holds no such property.
    /// </summary>
    public static IReadOnlyList<(string Path, IProperty Property, Type Written)> Paths(ColumnExpression target, IReadOnlyList<string> keys, Func<Type, bool> wanted)
    {
        if (target.Column is not { } container) return [];

        // The complex property stored in that JSON column, declared on an entity type.
        var type = container.Table.ComplexTypeMappings
                            .Select(mapping => mapping.TypeBase)
                            .OfType<IComplexType>()
                            .FirstOrDefault(complex => complex.ComplexProperty.DeclaringType is IEntityType && complex.GetContainerColumnName() == target.Name);
        if (type is null) return [];

        // Follow the keys to the copied part: a complex property, a complex collection, or an element of one.
        var collection = type.ComplexProperty.IsCollection;
        foreach (var key in keys)
        {
            if (collection && int.TryParse(key, out _))
            {
                collection = false;
                continue;
            }

            if (type.GetComplexProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == key) is not { } next)
                return [];
            type = next.ComplexType;
            collection = next.IsCollection;
        }

        var found = new List<(string, IProperty, Type)>();
        Collect(type, collection ? "$[*]" : "$", wanted, found);
        return found;
    }

    /// <summary>
    /// The document a <c>jsonb_set(base, '{keys}', value)</c> writes into and the keys it writes at;
    /// <see langword="null"/> for any other node. For several setters of one column EF Core nests the calls, and the
    /// base of the outer one is the inner one.
    /// Npgsql writes <c>jsonb_set_lax</c> instead where the value may be null, as a part of a nullable JSON column
    /// (<c>r.Doc.Items = o.Maybe.Items</c>), and it is followed the same way.
    /// </summary>
    /// <remarks>
    /// The base is the setter's own column where only parts are written, and the value of a whole-document setter where
    /// EF Core merges one with part setters of the same column: <c>r.Doc = o.Doc</c> and <c>r.Doc.Range =
    /// o.Doc.Range</c> are written as <c>jsonb_set(o."Doc", '{Range}', …)</c>.
    /// </remarks>
    public static (SqlExpression Base, IReadOnlyList<string> Keys)? Into(SqlFunctionExpression function)
    {
        // EF Core hands the path over as its own segments; an array index stands for an element, whatever its value.
        if (function is not { Name: "jsonb_set" or "jsonb_set_lax", Arguments: [var @base, SqlConstantExpression { Value: IEnumerable<PathSegment> segments }, ..] }) return null;
        return (@base, segments.Select(segment => segment.PropertyName ?? "0").ToList());
    }

    /// <summary>
    /// A setter's value tested as a document it writes whole (#920): a parameter or a constant is left as it is, EF
    /// Core serialized it from memory; a <c>jsonb_set</c> chain over the target column itself writes parts only, which
    /// the part test sees one by one; a chain over anything else, another row's document or a part of one, has that
    /// base tested as a whole document, followed through the chain; and any other value is tested by
    /// <paramref name="documented"/>.
    /// <see langword="null"/> where nothing changes.
    /// </summary>
    public static SqlExpression? Whole(ColumnExpression target, SqlExpression value, Func<SqlExpression, SqlExpression?> documented)
        => value switch
        {
            SqlParameterExpression or SqlConstantExpression => null,
            SqlFunctionExpression function when Into(function) is var (@base, _)
                => @base is ColumnExpression column && column.Name == target.Name && column.TableAlias == target.TableAlias
                       ? null
                       : Whole(target, @base, documented) is { } tested ? function.Update(function.Instance, [tested, .. function.Arguments!.Skip(1)]) : null,
            _ => documented(value)
        };

    private static void Collect(IComplexType type, string prefix, Func<Type, bool> wanted, List<(string, IProperty, Type)> found)
    {
        foreach (var property in type.GetProperties())
            if (WrittenAs(property) is { } written && wanted(written))
                found.Add(($"{prefix}.{Quoted(property.GetJsonPropertyName() ?? property.Name)}", property, written));

        foreach (var complex in type.GetComplexProperties())
            Collect(complex.ComplexType, $"{prefix}.{Quoted(complex.GetJsonPropertyName() ?? complex.Name)}{(complex.IsCollection ? "[*]" : "")}", wanted, found);
    }

    /// <summary>
    /// The range, range set or set type whose literal a property's mapping writes into a JSON document: the property's
    /// own type where its mapping is the one the registry holds for that type, or the type the library's mapping is
    /// for (<see cref="Internal.IStoreTextMapping{T}"/>) where a converter of the consumer's goes through it.
    /// <see langword="null"/> where the mapping is another, as for a property with a value converter to text, whose
    /// document holds the converter's text and not a literal the guards could read (#972): the property's CLR type
    /// does not say what the document holds, its mapping does.
    /// </summary>
    internal static Type? WrittenAs(IProperty property)
    {
        if (property.FindTypeMapping() is not RelationalTypeMapping mapping) return null;

        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        var own  = Internal.RangeTypeRegistry.TryGetByClrType(type, out var ranges, out var isSet) ? (isSet ? ranges.RangeSetTypeMapping : ranges.RangeTypeMapping)
                 : Internal.SetTypeRegistry.TryGetByClrType(type, out var sets) ? sets.SetTypeMapping
                 : null;
        if (own is not null) return own.GetType() == mapping.GetType() ? type : null;

        return FiniteFloatSql.StoredType(mapping) is { } stored && FiniteFloatSql.PassesThrough(mapping.Converter, stored) ? stored : null;
    }

    /// <summary>A key in a JSON path, quoted, inside a SQL string literal.</summary>
    private static string Quoted(string key) => "\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("'", "''") + "\"";

    /// <summary>
    /// <paramref name="value"/>, which a setter writes at <paramref name="keys"/> of the JSON column
    /// <paramref name="target"/>, raising where an element of a property the target's model holds there has text that
    /// <paramref name="refuses"/> refuses; <see langword="null"/> where the target holds no such property there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One <c>WHEN</c> per property, over every element its path finds, each item of a collection (<c>[*]</c>) included:
    /// <c>(SELECT t FROM jsonb_path_query(value, '&lt;path&gt;') AS a, jsonb_extract_path_text(a, VARIADIC '{}') WHERE
    /// &lt;refused t&gt; LIMIT 1) IS NOT NULL</c>, written with the element's text in place of <c>t</c>. A test that is
    /// not a pattern, such as whether PostgreSQL reads the text as the property's store type (#972), needs the element
    /// in SQL, where a <c>jsonpath</c> filter has only its own operators. Its result names the property's own type and
    /// quotes the first element refused, never the document, which may hold anything (#920): <paramref name="raise"/>
    /// turns <c>'&lt;Type&gt; &lt;refusal&gt;' || element</c> into a cast that fails with it.
    /// </para>
    /// <para>
    /// The value is looked at as <c>jsonb</c>, because <c>jsonb_path_query</c> takes nothing else: a column declared
    /// <c>json</c> is cast, and the branch that raises is <c>to_json</c> there, so both branches of the <c>CASE</c> are
    /// the value's own type. Npgsql maps a JSON column as one of the two; any other store type is refused, as one this
    /// test cannot be written for, rather than written untested.
    /// </para>
    /// <para>
    /// The subquery's alias is <paramref name="alias"/> and a number, past EF Core's alias pass: EF Core's own are a
    /// letter and a number, and a subquery's alias is its own scope, so two setters' tests may share one.
    /// </para>
    /// <para>
    /// A part a <c>jsonb_set</c> writes into <paramref name="into"/> reaches the row only where the parent of its keys
    /// there is a JSON object: <c>jsonb_set</c> creates the last key alone, so on a NULL base the result is NULL, and a
    /// parent that is missing, a JSON null or a string leaves the base as it was (#1002). Each <c>WHEN</c> asks that
    /// first, <c>WHEN COALESCE(jsonb_typeof(jsonb_extract_path(into, VARIADIC ARRAY['k1',…]::text[])), '') =
    /// 'object' AND (…) IS NOT NULL</c>, which is never NULL, so the subqueries after it do not run where the part
    /// cannot land and the value is written no more often than without it. A key list with an array index is tested
    /// as it is. The keys are string literals with only <c>'</c> doubled, as Npgsql writes a
    /// path it cannot write as <c>'{k1,k2}'</c>, so they read as its own path does under every
    /// <c>standard_conforming_strings</c>. The base is the document as EF Core built it (<see cref="AsBuilt"/>):
    /// asked of the base another guard has tested, the test would run that guard's subqueries once more for every
    /// part above it.
    /// </para>
    /// </remarks>
    public static SqlExpression? Refused(
        ColumnExpression target,
        IReadOnlyList<string> keys,
        SqlExpression value,
        Func<Type, IProperty, Func<SqlExpression, SqlExpression, SqlExpression>?> refuses,
        string refusal,
        Func<SqlExpression, SqlExpression> raise,
        string alias,
        SqlExpression? into = null)
    {
        var paths = Paths(target, keys, _ => true).Where(found => refuses(found.Written, found.Property) is not null).ToList();
        if (paths.Count == 0) return null;

        var (document, serialize) = value.TypeMapping?.StoreType switch
        {
            "jsonb" => (value, "to_jsonb"),
            "json"  => ((SqlExpression)new SqlUnaryExpression(ExpressionType.Convert, value, typeof(string), Jsonb), "to_json"),
            var other => throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"ExecuteUpdate copies a JSON document into '{target.Name}' as '{other ?? "(no store type)"}', which CodoMetis.ValueRanges cannot test for the ranges and sets it holds. Declare the column jsonb or json."))
        };

        // Where the part a jsonb_set writes cannot reach the row, nothing is asked (#1002).
        var reaches = Reaches(keys, into);
        var clauses = paths.Select((found, index) =>
        {
            var element = FirstRefused(document, found.Path, refuses(found.Written, found.Property)!, alias + index.ToString(CultureInfo.InvariantCulture));
            var message = new SqlFunctionExpression(
                "concat",
                [new SqlFragmentExpression(Literal($"{found.Property.ClrType.Name} {refusal}"), typeof(string), null), element],
                nullable: false, argumentsPropagateNullability: [false, false], typeof(string), null);
            SqlExpression refused = new SqlUnaryExpression(ExpressionType.NotEqual, element, typeof(bool), Bool);
            return new CaseWhenClause(
                reaches is null ? refused : new SqlBinaryExpression(ExpressionType.AndAlso, reaches, refused, typeof(bool), Bool),
                new SqlFunctionExpression(serialize, [raise(message)], nullable: true, argumentsPropagateNullability: [true], value.Type, value.TypeMapping));
        }).ToList();
        return Test(new CaseExpression(clauses, value));
    }

    /// <summary>
    /// <c>COALESCE(jsonb_typeof(jsonb_extract_path(into, VARIADIC ARRAY['k1',…]::text[])), '') = 'object'</c>, whether the part a
    /// <c>jsonb_set</c> writes at <paramref name="keys"/> of <paramref name="into"/> reaches the row; for one key, of
    /// <paramref name="into"/> itself. <see langword="null"/> where the value is no part, or its keys hold an array
    /// index, which is tested as it is.
    /// </summary>
    private static SqlExpression? Reaches(IReadOnlyList<string> keys, SqlExpression? into)
    {
        if (into is null || keys.Count == 0 || keys.Any(key => int.TryParse(key, out _))) return null;

        // A setter below this one in the chain that writes beside the parent or below it leaves the parent's type as it
        // was, so the test looks past it rather than build that document once more for every part above it. A jsonb_set
        // whose value is NULL makes the whole document NULL, so its value must not be; jsonb_set_lax never does. A
        // setter that writes the parent or above it, or through an array index, decides the parent, and stays.
        var parentKeys = keys.Take(keys.Count - 1).ToList();
        var built      = AsBuilt(into);
        var written    = new List<SqlExpression>();
        while (built is SqlFunctionExpression { Name: "jsonb_set" or "jsonb_set_lax", Arguments: [var below, SqlConstantExpression { Value: IEnumerable<PathSegment> segments }, var value, ..] } layer
            && segments.Select(segment => segment.PropertyName).ToList() is var path
            && path.All(key => key is not null)
            && !(path.Count <= parentKeys.Count && path.SequenceEqual(parentKeys.Take(path.Count))))
        {
            if (layer.Name == "jsonb_set") written.Add(value);
            built = below;
        }

        var parent = built.TypeMapping?.StoreType == "json" ? new SqlUnaryExpression(ExpressionType.Convert, built, typeof(string), Jsonb) : built;
        if (keys.Count > 1)
            parent = new SqlFunctionExpression(
                "jsonb_extract_path",
                [parent, new SqlFragmentExpression($"VARIADIC ARRAY[{string.Join(",", keys.Take(keys.Count - 1).Select(Literal))}]::text[]", typeof(string), null)],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(string), Jsonb);
        // Never NULL, so the AND stops at it wherever the part cannot land, a NULL base included.
        var type = new SqlFunctionExpression("jsonb_typeof", [parent], nullable: true, argumentsPropagateNullability: [true], typeof(string), Text);
        SqlExpression reaches = new SqlBinaryExpression(
            ExpressionType.Equal,
            new SqlFunctionExpression("COALESCE", [type, new SqlFragmentExpression("''", typeof(string), Text)], nullable: false, argumentsPropagateNullability: [false, false], typeof(string), Text),
            new SqlFragmentExpression("'object'", typeof(string), Text),
            typeof(bool),
            Bool);
        foreach (var value in written)
            reaches = new SqlBinaryExpression(ExpressionType.AndAlso, reaches, new SqlUnaryExpression(ExpressionType.NotEqual, value, typeof(bool), Bool), typeof(bool), Bool);
        s_reaches.AddOrUpdate(reaches, s_reaches);
        return reaches;
    }

    // The reach tests Reaches writes. Their base is a copy of the document a setter writes into, which a guard that runs
    // later must not test again: its own test of the setter is where that document is written.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlExpression, object> s_reaches = new();

    /// <summary>
    /// Whether <paramref name="expression"/> is the reach test of a part (#1002). A guard's visitor leaves it as it is:
    /// its base is a copy of the document the setter writes into, and testing the copy would only run that guard's
    /// subqueries once more for every part above it.
    /// </summary>
    internal static bool IsReach(Expression expression) => expression is SqlExpression sql && s_reaches.TryGetValue(sql, out _);

    // The CASEs Refused writes: each gives back the value it tests, its ELSE, wherever it does not raise.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseExpression, object> s_tests = new();

    private static CaseExpression Test(CaseExpression test)
    {
        s_tests.AddOrUpdate(test, s_tests);
        return test;
    }

    /// <summary>
    /// The document a <c>jsonb_set</c> chain writes, as EF Core built it: every test <see cref="Refused"/> put into the
    /// chain, a part's or a merged base's, is given back as the value it tests, which is what it writes where it does
    /// not raise (#1002). A test that raises makes the statement fail wherever it is, so the document the chain writes
    /// is the same either way.
    /// </summary>
    internal static SqlExpression AsBuilt(SqlExpression document)
        => document switch
        {
            CaseExpression { ElseResult: { } value } test when s_tests.TryGetValue(test, out _) => AsBuilt(value),
            SqlFunctionExpression { Arguments: [var @base, var path, var value, ..] arguments } function when Into(function) is not null
                => function.Update(function.Instance, [AsBuilt(@base), path, AsBuilt(value), .. arguments.Skip(3)]),
            _ => document
        };

    /// <summary>
    /// <c>(SELECT COALESCE(jsonb_extract_path_text(a.a, VARIADIC '{}'), a.a::text) FROM jsonb_path_query(document,
    /// '&lt;path&gt;') AS a WHERE &lt;refused&gt; LIMIT 1)</c>: the first element at <paramref name="path"/> that
    /// <paramref name="refused"/> refuses, NULL where none is. <paramref name="refused"/> is handed the element and its
    /// text, which is NULL for a JSON <c>null</c>; the result quotes a string's text and any other element as JSON, so
    /// a refused JSON <c>null</c> is quoted as <c>null</c>.
    /// </summary>
    private static ScalarSubqueryExpression FirstRefused(SqlExpression document, string path, Func<SqlExpression, SqlExpression, SqlExpression> refused, string alias)
    {
        var found = new ColumnExpression(alias, alias, typeof(string), Jsonb, nullable: true);
        var text  = new SqlFunctionExpression(
            "jsonb_extract_path_text",
            [found, new SqlFragmentExpression("VARIADIC '{}'::text[]", typeof(string), null)],
            nullable: true, argumentsPropagateNullability: [true, false], typeof(string), Text);
        var quoted = new SqlFunctionExpression(
            "COALESCE", [text, new SqlUnaryExpression(ExpressionType.Convert, found, typeof(string), Text)],
            nullable: true, argumentsPropagateNullability: [false, false], typeof(string), Text);
        var select = new SelectExpression(
            alias: null,
            tables: [new TableValuedFunctionExpression(alias, "jsonb_path_query", [document, new SqlFragmentExpression($"'{path}'::jsonpath", typeof(string), null)])],
            predicate: refused(found, text),
            groupBy: [],
            having: null,
            projections: [new ProjectionExpression(quoted, "")],
            distinct: false,
            orderings: [],
            offset: null,
            limit: new SqlConstantExpression(1, typeof(int), Int),
            sqlAliasManager: new SqlAliasManager());
        return new ScalarSubqueryExpression(select);
    }

    /// <summary><c>regexp_like(text, '&lt;pattern&gt;', 'i')</c>, for the tests the guards hand to <see cref="Refused"/>.</summary>
    public static SqlExpression Matches(SqlExpression text, string pattern)
        => new SqlFunctionExpression(
            "regexp_like", [text, new SqlFragmentExpression(Literal(pattern), typeof(string), null), new SqlFragmentExpression("'i'", typeof(string), null)],
            nullable: true, argumentsPropagateNullability: [true, false, false], typeof(bool), Bool);

    /// <summary>
    /// <c>pg_input_is_valid(text, '&lt;storeType&gt;') = FALSE</c>: whether PostgreSQL refuses <paramref name="text"/> as
    /// a value of <paramref name="storeType"/>, without raising. NULL for a NULL text. PostgreSQL 16 added it, which is
    /// the lowest server this package supports.
    /// </summary>
    public static SqlExpression Unreadable(SqlExpression text, string storeType)
        => new SqlBinaryExpression(
            ExpressionType.Equal,
            new SqlFunctionExpression(
                "pg_input_is_valid", [text, new SqlFragmentExpression(Literal(storeType), typeof(string), null)],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(bool), Bool),
            new SqlFragmentExpression("FALSE", typeof(bool), Bool),
            typeof(bool),
            Bool);

    private static readonly StringTypeMapping Jsonb = new("jsonb", null);

    private static readonly StringTypeMapping Text = new("text", System.Data.DbType.String);

    private static readonly BoolTypeMapping Bool = new("boolean");

    private static readonly IntTypeMapping Int = new("integer");

    /// <summary><paramref name="text"/> as a SQL string literal.</summary>
    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
