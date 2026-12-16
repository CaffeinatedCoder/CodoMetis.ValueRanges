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
    /// <paramref name="wanted"/> accepts (<see cref="WrittenAs(IProperty)"/>), with that type, through nested complex properties and complex collections. The value is what a setter writes at
    /// <paramref name="keys"/> of the JSON column <paramref name="target"/>: the whole column for no keys
    /// (<c>r.Doc = o.Doc</c>), or the part <c>jsonb_set</c> replaces (<c>r.Doc.Items = o.Doc.Items</c>). The target
    /// says what the value holds, where the value itself may be a derived table's column, which carries no model.
    /// Empty where the target is not a JSON column of a complex property, or the part holds no such property.
    /// </summary>
    /// <param name="target">The JSON column the setter writes.</param>
    /// <param name="keys">Where in it, no keys for the whole column.</param>
    /// <param name="wanted">The types looked for.</param>
    /// <param name="elements">
    /// Whether the elements of an array property count, each as one value of its type, also where <paramref name="keys"/>
    /// lead to the array itself (#976).
    /// </param>
    /// <param name="copied">
    /// Whether <paramref name="keys"/> may lead to one property of the consumer's own type whose converter writes a wanted
    /// type (#892): the value is that property of another document. The guards find one of the library's types by itself.
    /// </param>
    public static IReadOnlyList<(string Path, IProperty Property, Type Written)> Paths(
        ColumnExpression target, IReadOnlyList<string> keys, Func<Type, bool> wanted, bool elements = false, bool copied = false)
    {
        if (Stored(target) is not { } type) return [];

        // Follow the keys to the copied part: a complex property, a complex collection, or an element of one.
        var collection = type.ComplexProperty.IsCollection;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (collection && int.TryParse(key, out _))
            {
                collection = false;
                continue;
            }

            if (type.GetComplexProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == key) is not { } next)
                return i == keys.Count - 1 && type.GetProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == key) is { } scalar
                           ? elements && ElementWrittenAs(scalar) is { } element && wanted(element)
                                 ? [("$[*]", scalar, element)]
                           : copied && WrittenAs(scalar) is { } own && own != (Nullable.GetUnderlyingType(scalar.ClrType) ?? scalar.ClrType) && wanted(own)
                                 ? [("$", scalar, own)]
                                 : []
                           : [];
            type = next.ComplexType;
            collection = next.IsCollection;
        }

        var found = new List<(string, IProperty, Type)>();
        Collect(type, collection ? "$[*]" : "$", wanted, elements, found);
        return found;
    }

    /// <summary>
    /// Whether the JSON property <paramref name="element"/> copies, <c>o."Doc" -&gt; 'Conv'</c>, is one whose mapping
    /// writes no literal the guards read into the document (<see cref="WrittenAs(IProperty)"/>), as one with a value converter to
    /// text, on every table column the element's JSON column reads (<see cref="TableColumns"/>): the document holds the
    /// converter's text there, and the copy is written as it is (#1007, #1024). Where a path is not known, or leads to no
    /// property of the model, the element is not taken for one and is tested.
    /// </summary>
    public static bool WritesNoLiteral(JsonScalarExpression element, IReadOnlyDictionary<string, List<TableExpressionBase>> tables)
        => element.Json is ColumnExpression column
        && TableColumns(column, tables, []) is { Count: > 0 } read
        && read.All(stored => PropertyAt(stored, element.Path) is { } property && WrittenAs(property) is null);

    /// <summary>
    /// The table columns <paramref name="column"/> reads, on every path; <see langword="null"/> where one path is not
    /// known, which the caller takes for "not known" and tests.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A column of a table, and one a derived table passes on as it is, carries the table column it reads
    /// (<see cref="ColumnExpression.Column"/>). Where EF Core 11 reads a <c>GroupBy … First()</c> other side of a join
    /// they do not: it copies <c>s5.c -&gt; 'Conv'</c> over two derived tables, <c>(SELECT s4.c AS c FROM (SELECT
    /// s1."Doc" AS c, ROW_NUMBER() OVER(…) …) AS s4 …) AS s5</c>, and neither <c>s5.c</c> nor <c>s1."Doc"</c> carries
    /// one (#1024). Such a column is followed through the command's row sources by its table alias
    /// (<paramref name="tables"/>, which EF Core keeps unique over the command, <see cref="FiniteFloatSql.TablesOf"/>):
    /// to the table's column of that name, or to the projection of that alias's <c>SELECT</c> with the column's name,
    /// through both arms of a set operation, and on from there. A projection that is not a bare column
    /// (<see cref="Bare"/>), a column the table does not have, a source of any other kind, and an alias the command
    /// does not show end the walk with <see langword="null"/>: such a column is tested, never passed.
    /// </para>
    /// <para>
    /// A column already being followed adds nothing, as in <c>FiniteFloatSql</c>'s column decider: the other paths are
    /// still asked, and an empty result is not known either.
    /// </para>
    /// </remarks>
    private static List<IColumnBase>? TableColumns(
        ColumnExpression column, IReadOnlyDictionary<string, List<TableExpressionBase>> tables, HashSet<(string, string)> seen)
    {
        if (column.Column is { } read) return [read];
        if (!seen.Add((column.TableAlias, column.Name))) return [];
        if (!tables.TryGetValue(column.TableAlias, out var sources) || sources.Count == 0) return null;

        var found = new List<IColumnBase>();
        foreach (var source in sources)
        {
            List<IColumnBase>? held = source switch
            {
                TableExpression { Table: var table } => table.FindColumn(column.Name) is { } stored ? [stored] : null,
                SelectExpression select              => Projected(select, column.Name, tables, seen),
                SetOperationBase operation           => Projected(operation.Source1, column.Name, tables, seen) is { } first
                                                     && Projected(operation.Source2, column.Name, tables, seen) is { } second
                                                            ? [.. first, .. second]
                                                            : null,
                _                                    => null
            };
            if (held is null) return null;
            found.AddRange(held);
        }

        return found;
    }

    /// <summary>The table columns the projection of <paramref name="select"/> named <paramref name="name"/> reads, where it passes a column on as it is.</summary>
    private static List<IColumnBase>? Projected(
        SelectExpression select, string name, IReadOnlyDictionary<string, List<TableExpressionBase>> tables, HashSet<(string, string)> seen)
        => Bare(select.Projection.FirstOrDefault(projection => projection.Alias == name)?.Expression) is { } projected ? TableColumns(projected, tables, seen) : null;

    /// <summary>
    /// The column a projection passes on as it is: a bare column, or the whole JSON column, which EF Core projects as a
    /// <see cref="JsonScalarExpression"/> with no path. <see langword="null"/> for anything else, a part of a document
    /// included.
    /// </summary>
    private static ColumnExpression? Bare(SqlExpression? projected)
        => projected switch
        {
            ColumnExpression column                                             => column,
            JsonScalarExpression { Json: ColumnExpression json, Path.Count: 0 } => json,
            _                                                                   => null
        };

    /// <summary>
    /// The property at <paramref name="path"/> of the JSON document in the table column <paramref name="stored"/>, found
    /// through the model by JSON names; <see langword="null"/> where the column is not a JSON column of a complex
    /// property, or the path leads to no property there. What its mapping writes (<see cref="WrittenAs(IProperty)"/>) says what the
    /// document holds there, where the element's CLR type does not (#1007).
    /// </summary>
    private static IProperty? PropertyAt(IColumnBase stored, IReadOnlyList<PathSegment> path)
    {
        if (Stored(stored) is not { } type || path.Count == 0 || path[^1].PropertyName is not { } name)
            return null;

        // An array index stands for an element of a complex collection, whose type is the collection's own.
        foreach (var segment in path.Take(path.Count - 1))
            if (segment.PropertyName is { } key)
            {
                if (type.GetComplexProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == key) is not { } next)
                    return null;
                type = next.ComplexType;
            }

        return type.GetProperties().FirstOrDefault(property => (property.GetJsonPropertyName() ?? property.Name) == name);
    }

    /// <summary>
    /// The complex property stored in the JSON column <paramref name="column"/> reads, declared on an entity type. The
    /// column is matched by the table column it reads, not by its alias, which EF Core renames where a subquery
    /// projects it, as the other side of a <c>Join</c> (#1007).
    /// </summary>
    private static IComplexType? Stored(ColumnExpression column) => column.Column is { } read ? Stored(read) : null;

    /// <summary>The complex property stored in the JSON table column <paramref name="read"/>, declared on an entity type.</summary>
    private static IComplexType? Stored(IColumnBase read)
        => read.Table.ComplexTypeMappings
               .Select(mapping => mapping.TypeBase)
               .OfType<IComplexType>()
               .FirstOrDefault(complex => complex.ComplexProperty.DeclaringType is IEntityType && complex.GetContainerColumnName() == read.Name);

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
    /// The scalar property of the JSON column <paramref name="target"/> that <paramref name="function"/>, a
    /// <c>jsonb_set</c>, writes; <see langword="null"/> where it writes anything else, or the model does not say.
    /// </summary>
    public static IProperty? WrittenTo(ColumnExpression target, SqlFunctionExpression function)
        => target.Column is { } stored && function.Arguments is [_, SqlConstantExpression { Value: IEnumerable<PathSegment> segments }, ..]
               ? PropertyAt(stored, [.. segments])
               : null;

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

    private static void Collect(IComplexType type, string prefix, Func<Type, bool> wanted, bool elements, List<(string, IProperty, Type)> found)
    {
        foreach (var property in type.GetProperties())
            if (WrittenAs(property) is { } written && wanted(written))
                found.Add(($"{prefix}.{Quoted(property.GetJsonPropertyName() ?? property.Name)}", property, written));
            else if (elements && ElementWrittenAs(property) is { } element && wanted(element))
                found.Add(($"{prefix}.{Quoted(property.GetJsonPropertyName() ?? property.Name)}[*]", property, element));

        foreach (var complex in type.GetComplexProperties())
            Collect(complex.ComplexType, $"{prefix}.{Quoted(complex.GetJsonPropertyName() ?? complex.Name)}{(complex.IsCollection ? "[*]" : "")}", wanted, elements, found);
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
        => property.FindTypeMapping() is RelationalTypeMapping mapping ? WrittenAs(mapping, property.ClrType) : null;

    /// <summary>The type whose literal each element of an array property is in the document; <see langword="null"/> for any other property.</summary>
    private static Type? ElementWrittenAs(IProperty property)
        // The mapping's, not the model's: an array configured with Property has no element type there (#976).
        => property.FindTypeMapping()?.ElementTypeMapping is RelationalTypeMapping { ClrType: var type } element ? WrittenAs(element, type) : null;

    /// <summary>
    /// The range, range set or set type whose literal <paramref name="mapping"/> writes for a value of
    /// <paramref name="clrType"/>, as <see cref="WrittenAs(IProperty)"/> decides it for a property: a setter's value
    /// carries the mapping of the property it was read from or is written to (#1025).
    /// </summary>
    internal static Type? WrittenAs(RelationalTypeMapping mapping, Type clrType)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (Own(type) is { } own) return own.GetType() == mapping.GetType() ? type : null;

        // The middle of a composed converter says what a value passes through; the mapping says what it is stored as. A
        // converter the consumer composed through a DateRange to text has the same middle and holds its text.
        return Composed(mapping) is { } stored && Own(stored)?.GetType() == mapping.GetType() ? stored : null;

        static RelationalTypeMapping? Own(Type type)
            => Internal.RangeTypeRegistry.TryGetByClrType(type, out var ranges, out var isSet) ? (isSet ? ranges.RangeSetTypeMapping : ranges.RangeTypeMapping)
             : Internal.SetTypeRegistry.TryGetByClrType(type, out var sets) ? sets.SetTypeMapping
             : null;
    }

    /// <summary>
    /// The type a consumer's converter stores its own type as, where that goes through the library's mapping or an array of
    /// it: the middle of the two converters EF Core composed, <c>Stay -&gt; DateRange -&gt; NpgsqlRange&lt;DateOnly&gt;</c>;
    /// <see langword="null"/> for any other converter, as one to text or to Npgsql's own range. The month types' mappings
    /// are not <see cref="Internal.IStoreTextMapping{T}"/>, so the converter is asked rather than the mapping.
    /// </summary>
    internal static Type? Composed(RelationalTypeMapping? mapping)
        => FiniteFloatSql.IsComposed(mapping?.Converter) && mapping!.Converter!.GetType().GetGenericArguments() is [_, var middle, _] ? middle : null;

    /// <summary>
    /// A JSON path as a SQL string literal. A path whose keys hold a backslash, which <see cref="Quoted"/> writes for a
    /// <c>"</c> or a <c>\</c> in a key, is an escape string, <c>E'…'</c>, with each backslash doubled: a plain
    /// <c>'…'</c> reads its backslashes as escapes with <c>standard_conforming_strings</c> off, and every whole copy of
    /// such a document failed there with 42601 (#1002).
    /// </summary>
    private static string PathLiteral(string path)
        => path.Contains('\\', StringComparison.Ordinal) ? "E'" + path.Replace("\\", "\\\\", StringComparison.Ordinal) + "'" : "'" + path + "'";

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
    /// parent that is missing, a JSON null or a string leaves the base as it was (#1002). The test is asked only there,
    /// so no subquery runs where the part cannot land: <c>CASE jsonb_typeof(jsonb_extract_path(into, VARIADIC
    /// ARRAY['k1',…]::text[])) WHEN 'object' THEN … ELSE value END</c>. A key list with an array index is tested as it
    /// is. The keys are string literals with only <c>'</c> doubled, as Npgsql writes a path it cannot write as
    /// <c>'{k1,k2}'</c>, so they read as its own path does under every <c>standard_conforming_strings</c>.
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
        SqlExpression? into = null,
        bool elements = false)
    {
        var paths = Paths(target, keys, _ => true, elements, copied: value is JsonScalarExpression).Where(found => refuses(found.Written, found.Property) is not null).ToList();
        if (paths.Count == 0) return null;

        var (document, serialize) = value.TypeMapping?.StoreType switch
        {
            "jsonb" => (value, "to_jsonb"),
            "json"  => ((SqlExpression)new SqlUnaryExpression(ExpressionType.Convert, value, typeof(string), Jsonb), "to_json"),
            var other => throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"ExecuteUpdate copies a JSON document into '{target.Name}' as '{other ?? "(no store type)"}', which CodoMetis.ValueRanges cannot test for the ranges and sets it holds. Declare the column jsonb or json."))
        };

        var clauses = paths.Select((found, index) =>
        {
            var element = FirstRefused(document, found.Path, refuses(found.Written, found.Property)!, alias + index.ToString(CultureInfo.InvariantCulture));
            var message = new SqlFunctionExpression(
                "concat",
                [new SqlFragmentExpression(Literal($"{found.Property.ClrType.Name} {refusal}"), typeof(string), null), element],
                nullable: false, argumentsPropagateNullability: [false, false], typeof(string), null);
            return new CaseWhenClause(
                new SqlUnaryExpression(ExpressionType.NotEqual, element, typeof(bool), Bool),
                new SqlFunctionExpression(serialize, [raise(message)], nullable: true, argumentsPropagateNullability: [true], value.Type, value.TypeMapping));
        }).ToList();
        var tested = new CaseExpression(clauses, value);
        if (into is null || keys.Count == 0 || keys.Any(key => int.TryParse(key, out _))) return tested;

        var parent = into.TypeMapping?.StoreType == "json" ? new SqlUnaryExpression(ExpressionType.Convert, into, typeof(string), Jsonb) : into;
        if (keys.Count > 1)
            parent = new SqlFunctionExpression(
                "jsonb_extract_path",
                [parent, new SqlFragmentExpression($"VARIADIC ARRAY[{string.Join(",", keys.Take(keys.Count - 1).Select(Literal))}]::text[]", typeof(string), null)],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(string), Jsonb);
        return new CaseExpression(
            new SqlFunctionExpression("jsonb_typeof", [parent], nullable: true, argumentsPropagateNullability: [true], typeof(string), Text),
            [new CaseWhenClause(new SqlFragmentExpression("'object'", typeof(string), Text), tested)],
            value);
    }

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
            tables: [new TableValuedFunctionExpression(alias, "jsonb_path_query", [document, new SqlFragmentExpression($"{PathLiteral(path)}::jsonpath", typeof(string), null)])],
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
