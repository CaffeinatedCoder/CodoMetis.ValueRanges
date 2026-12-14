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
    /// </summary>
    public static IReadOnlyList<(string Path, IProperty Property)> Paths(ColumnExpression target, IReadOnlyList<string> keys, Func<Type, bool> wanted)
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

        var found = new List<(string, IProperty)>();
        Collect(type, collection ? "$[*]" : "$", wanted, found);
        return found;
    }

    /// <summary>
    /// The JSON column and keys a <c>jsonb_set(target, '{keys}', value)</c> writes into, through nested
    /// <c>jsonb_set</c> calls EF Core makes for several setters of one column; <see langword="null"/> for any other node.
    /// Npgsql writes <c>jsonb_set_lax</c> instead where the value may be null, as a part of a nullable JSON column
    /// (<c>r.Doc.Items = o.Maybe.Items</c>), and it is followed the same way.
    /// </summary>
    public static (ColumnExpression Target, IReadOnlyList<string> Keys)? Into(SqlFunctionExpression function)
    {
        // EF Core hands the path over as its own segments; an array index stands for an element, whatever its value.
        if (function is not { Name: "jsonb_set" or "jsonb_set_lax", Arguments: [var target, SqlConstantExpression { Value: IEnumerable<PathSegment> segments }, ..] }) return null;
        while (target is SqlFunctionExpression { Name: "jsonb_set" or "jsonb_set_lax", Arguments: [var inner, ..] }) target = inner;
        return target is ColumnExpression column
            ? (column, segments.Select(segment => segment.PropertyName ?? "0").ToList())
            : null;
    }

    private static void Collect(IComplexType type, string prefix, Func<Type, bool> wanted, List<(string, IProperty)> found)
    {
        foreach (var property in type.GetProperties())
            if (wanted(property.ClrType))
                found.Add(($"{prefix}.{Quoted(property.GetJsonPropertyName() ?? property.Name)}", property));

        foreach (var complex in type.GetComplexProperties())
            Collect(complex.ComplexType, $"{prefix}.{Quoted(complex.GetJsonPropertyName() ?? complex.Name)}{(complex.IsCollection ? "[*]" : "")}", wanted, found);
    }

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
    /// </remarks>
    public static SqlExpression? Refused(
        ColumnExpression target,
        IReadOnlyList<string> keys,
        SqlExpression value,
        Func<Type, string?> pattern,
        string refusal,
        Func<SqlExpression, SqlExpression> raise)
    {
        var paths = Paths(target, keys, type => pattern(type) is not null);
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
        return new CaseExpression(clauses, value);
    }

    private static readonly StringTypeMapping Jsonb = new("jsonb", null);

    /// <summary><c>'&lt;path&gt; ? (@ like_regex "&lt;pattern&gt;" flag "i")'::jsonpath</c>.</summary>
    private static SqlFragmentExpression Filter(string path, string pattern)
        => new($"'{path} ? (@ like_regex \"{pattern.Replace("\\", "\\\\")}\" flag \"i\")'::jsonpath", typeof(string), null);

    /// <summary><paramref name="text"/> as a SQL string literal.</summary>
    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
