using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// A JSON document, or a part of one, that an <c>ExecuteUpdate</c> setter copies whole: the JSON column of another row
/// (<c>r.Doc = o.Doc</c>), or a complex property or collection inside it (<c>r.Doc.Items = o.Doc.Items</c>), which EF
/// Core writes as it is (#920). The ranges, range sets and sets it holds are found through the model, as JSON paths
/// from the copied value, so the guards can look at their text there.
/// </summary>
internal static class JsonDocumentCopy
{
    /// <summary>
    /// The JSON paths, from a copied value, of every property inside it whose CLR type <paramref name="wanted"/>
    /// accepts, through nested complex properties and complex collections. The value is what a setter writes at
    /// <paramref name="keys"/> of the JSON column <paramref name="target"/>: the whole column for no keys
    /// (<c>r.Doc = o.Doc</c>), or the part <c>jsonb_set</c> replaces (<c>r.Doc.Items = o.Doc.Items</c>). The target
    /// says what the value holds, where the value itself may be a derived table's column, which carries no model.
    /// Empty where the target is not a JSON column of a complex property, or the part holds no such property.
    /// A property under one of the <paramref name="overwritten"/> keys is left out: a part setter of the same statement
    /// writes over it (#979).
    /// </summary>
    public static IReadOnlyList<(string Path, IProperty Property)> Paths(
        ColumnExpression target, IReadOnlyList<string> keys, Func<Type, bool> wanted, IReadOnlyList<IReadOnlyList<string>>? overwritten = null)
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

            if (type.GetComplexProperties().FirstOrDefault(property => Key(property) == key) is not { } next)
                return [];
            type = next.ComplexType;
            collection = next.IsCollection;
        }

        var found = new List<(string Path, IReadOnlyList<string> Keys, IProperty Property)>();
        Collect(type, collection ? "$[*]" : "$", collection ? ["*"] : [], wanted, found);

        // Only a key list of property names marks a part as written over; one with an array index writes one element,
        // and the path stands for every element, so it is tested as it is.
        var over = (overwritten ?? []).Where(written => written.Count > 0 && written.All(key => !int.TryParse(key, out _))).ToList();
        return [.. found.Where(path => !over.Any(written => path.Keys.Take(written.Count).SequenceEqual(written)))
                        .Select(path => (path.Path, path.Property))];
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
    /// o.Doc.Range</c> are written as <c>jsonb_set(o."Doc", '{Range}', …)</c>. EF Core 10 writes that merge too.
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
    /// <remarks>
    /// A base is tested without the parts the chain's setters write over it (#979): in <c>r.Doc = o.Outer.Inner</c>
    /// with <c>r.Doc.Items = o.Doc.Items</c>, the items of <c>o.Outer.Inner</c> never reach the row, and 10.7.0 wrote
    /// such a statement into a row that loads. The part written is tested on its own.
    /// </remarks>
    public static SqlExpression? Whole(
        ColumnExpression target, SqlExpression value, Func<SqlExpression, IReadOnlyList<IReadOnlyList<string>>, SqlExpression?> documented)
        => Whole(target, value, [], documented);

    private static SqlExpression? Whole(
        ColumnExpression target,
        SqlExpression value,
        IReadOnlyList<IReadOnlyList<string>> overwritten,
        Func<SqlExpression, IReadOnlyList<IReadOnlyList<string>>, SqlExpression?> documented)
        => value switch
        {
            SqlParameterExpression or SqlConstantExpression => null,
            SqlFunctionExpression function when Into(function) is var (@base, keys)
                => @base is ColumnExpression column && column.Name == target.Name && column.TableAlias == target.TableAlias
                       ? null
                       : Whole(target, @base, [.. overwritten, keys], documented) is { } tested
                           ? function.Update(function.Instance, [tested, .. function.Arguments!.Skip(1)])
                           : null,
            _ => documented(value, overwritten)
        };

    private static void Collect(
        IComplexType type, string prefix, IReadOnlyList<string> keys, Func<Type, bool> wanted, List<(string, IReadOnlyList<string>, IProperty)> found)
    {
        foreach (var property in type.GetProperties())
            if (wanted(property.ClrType))
            {
                var name = property.GetJsonPropertyName() ?? property.Name;
                found.Add(($"{prefix}.{Quoted(name)}", [.. keys, name], property));
            }

        foreach (var complex in type.GetComplexProperties())
        {
            var name = Key(complex);
            Collect(
                complex.ComplexType, $"{prefix}.{Quoted(name)}{(complex.IsCollection ? "[*]" : "")}",
                complex.IsCollection ? [.. keys, name, "*"] : [.. keys, name], wanted, found);
        }
    }

    /// <summary>
    /// The key EF Core reads <paramref name="complex"/> under, and copies it under in <c>ExecuteUpdate</c>: its complex
    /// type's JSON name, which is what the query pipeline asks for (#987).
    /// </summary>
    /// <remarks>
    /// EF Core 10.0.0 keeps <c>HasJsonPropertyName</c> on the complex property, writes the JSON under that name, and
    /// reads and copies it under the complex type's, which is the CLR name there; from 10.0.1 on both are the JSON name
    /// (dotnet/efcore#37009), unless the app turns its switch <c>Microsoft.EntityFrameworkCore.Issue37009</c> back on.
    /// The complex type's name follows each of these, so no EF Core version is compared: a value under the name the
    /// property writes but EF Core never reads cannot keep the row from loading, and is not tested.
    /// </remarks>
    private static string Key(IComplexProperty complex) => complex.ComplexType.GetJsonPropertyName() ?? complex.Name;

    /// <summary>A key in a JSON path, quoted, inside a SQL string literal.</summary>
    private static string Quoted(string key) => "\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("'", "''") + "\"";

    /// <summary>
    /// <paramref name="value"/>, which a setter writes at <paramref name="keys"/> of the JSON column
    /// <paramref name="target"/>, raising where a property the target's model holds there has text that matches its
    /// pattern; <see langword="null"/> where the target holds no such property there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One <c>WHEN</c> per property: <c>jsonb_path_exists(value, '&lt;path&gt; ? (@ like_regex "&lt;pattern&gt;" flag
    /// "i")')</c>. Its result names the property's own type and quotes the first element that matched, never the
    /// document, which may hold anything (#920): <paramref name="raise"/> turns <c>'&lt;Type&gt; &lt;refusal&gt;' ||
    /// element</c> into a cast that fails with it.
    /// </para>
    /// <para>
    /// The value is looked at as <c>jsonb</c>, because <c>jsonb_path_exists</c> takes nothing else: a column declared
    /// <c>json</c> is cast, and the branch that raises is <c>to_json</c> there, so both branches of the <c>CASE</c> are
    /// the value's own type. Npgsql maps a JSON column as one of the two; any other store type is refused, as one this
    /// test cannot be written for, rather than written untested.
    /// </para>
    /// <para>
    /// A part a <c>jsonb_set</c> writes into <paramref name="into"/> reaches the row only where the parent of its keys
    /// there is a JSON object: <c>jsonb_set</c> creates the last key alone, so on a NULL base the result is NULL, and a
    /// parent that is missing, a JSON null or a string leaves the base as it was (#992). The test is asked only there:
    /// <c>CASE jsonb_typeof(jsonb_extract_path(into, VARIADIC ARRAY['k1',…]::text[])) WHEN 'object' THEN … ELSE value
    /// END</c>. A key list with an array index is tested as it is. The keys are string literals with only <c>'</c>
    /// doubled, as Npgsql writes a path it cannot write as <c>'{k1,k2}'</c>, so they read as its own path does under
    /// every <c>standard_conforming_strings</c> (#1002).
    /// </para>
    /// </remarks>
    public static SqlExpression? Refused(
        ColumnExpression target,
        IReadOnlyList<string> keys,
        SqlExpression value,
        Func<Type, string?> pattern,
        string refusal,
        Func<SqlExpression, SqlExpression> raise,
        IReadOnlyList<IReadOnlyList<string>>? overwritten = null,
        SqlExpression? into = null)
    {
        var paths = Paths(target, keys, type => pattern(type) is not null, overwritten);
        if (paths.Count == 0) return null;

        var (document, serialize) = value.TypeMapping?.StoreType switch
        {
            "jsonb" => (value, "to_jsonb"),
            "json"  => ((SqlExpression)new SqlUnaryExpression(ExpressionType.Convert, value, typeof(string), Jsonb), "to_json"),
            var other => throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"ExecuteUpdate copies a JSON document into '{target.Name}' as '{other ?? "(no store type)"}', which CodoMetis.ValueRanges cannot test for the ranges and sets it holds. Declare the column jsonb or json."))
        };

        var clauses = paths.Select(found =>
        {
            var filter  = Filter(found.Path, pattern(found.Property.ClrType)!);
            var element = new SqlFunctionExpression(
                "jsonb_extract_path_text",
                [
                    new SqlFunctionExpression("jsonb_path_query_first", [document, filter], nullable: true, argumentsPropagateNullability: [true, false], typeof(string), null),
                    new SqlFragmentExpression("VARIADIC '{}'::text[]", typeof(string), null)
                ],
                nullable: true, argumentsPropagateNullability: [true, false], typeof(string), null);
            var message = new SqlFunctionExpression(
                "concat",
                [new SqlFragmentExpression(Literal($"{LastDateUpdateRefusal.Spelled(found.Property.ClrType)} {refusal}"), typeof(string), null), element],
                nullable: false, argumentsPropagateNullability: [false, false], typeof(string), null);
            return new CaseWhenClause(
                new SqlFunctionExpression("jsonb_path_exists", [document, filter], nullable: true, argumentsPropagateNullability: [true, false], typeof(bool), null),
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
            new SqlFunctionExpression("jsonb_typeof", [parent], nullable: true, argumentsPropagateNullability: [true], typeof(string), null),
            [new CaseWhenClause(new SqlFragmentExpression("'object'", typeof(string), null), tested)],
            value);
    }

    private static readonly StringTypeMapping Jsonb = new("jsonb", null);

    /// <summary><c>'&lt;path&gt; ? (@ like_regex "&lt;pattern&gt;" flag "i")'::jsonpath</c>.</summary>
    private static SqlFragmentExpression Filter(string path, string pattern)
        => new($"{PathLiteral($"{path} ? (@ like_regex \"{pattern.Replace("\\", "\\\\")}\" flag \"i\")")}::jsonpath", typeof(string), null);

    /// <summary>
    /// A JSON path, its single quotes already doubled, as a SQL string literal. A path that holds a backslash, which
    /// <see cref="Quoted"/> writes for a <c>"</c> or a <c>\</c> in a key, is an escape string, <c>E'…'</c>, with each
    /// backslash doubled: a plain <c>'…'</c> reads its backslashes as escapes with <c>standard_conforming_strings</c>
    /// off, and every whole copy of such a document failed there with 42601 (#1002).
    /// </summary>
    private static string PathLiteral(string path)
        => path.Contains('\\', StringComparison.Ordinal) ? "E'" + path.Replace("\\", "\\\\", StringComparison.Ordinal) + "'" : "'" + path + "'";

    /// <summary><paramref name="text"/> as a SQL string literal.</summary>
    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
