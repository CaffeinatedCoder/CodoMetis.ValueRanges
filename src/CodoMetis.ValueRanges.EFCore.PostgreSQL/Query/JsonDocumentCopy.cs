using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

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
    /// </summary>
    public static (ColumnExpression Target, IReadOnlyList<string> Keys)? Into(SqlFunctionExpression function)
    {
        // EF Core hands the path over as its own segments; an array index stands for an element, whatever its value.
        if (function is not { Name: "jsonb_set", Arguments: [var target, SqlConstantExpression { Value: IEnumerable<PathSegment> segments }, ..] }) return null;
        while (target is SqlFunctionExpression { Name: "jsonb_set", Arguments: [var inner, ..] }) target = inner;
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
    /// <c>jsonb_path_exists(value, '&lt;path&gt; ? (@ like_regex "&lt;pattern&gt;" flag "i")')</c>: whether a string at
    /// <paramref name="path"/> matches <paramref name="pattern"/>.
    /// </summary>
    public static SqlExpression Matches(SqlExpression value, string path, string pattern)
        => new SqlFunctionExpression(
            "jsonb_path_exists",
            [value, new SqlFragmentExpression($"'{path} ? (@ like_regex \"{pattern.Replace("\\", "\\\\")}\" flag \"i\")'::jsonpath", typeof(string), null)],
            nullable: true, argumentsPropagateNullability: [true, false], typeof(bool), null);

    /// <summary><paramref name="tests"/> joined with OR, or <see langword="null"/> where there is none.</summary>
    public static SqlExpression? Any(IEnumerable<SqlExpression> tests)
        => tests.Aggregate<SqlExpression, SqlExpression?>(
            null, (all, test) => all is null ? test : new SqlBinaryExpression(ExpressionType.OrElse, all, test, typeof(bool), null));
}
