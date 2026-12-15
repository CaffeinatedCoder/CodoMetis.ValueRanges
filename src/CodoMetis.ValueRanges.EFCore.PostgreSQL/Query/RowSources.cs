using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Where a column of a command comes from: the row sources by alias, and for a column of one the expressions it is
/// computed from. A step that judges or retypes a value where it is used follows a column with it (#1014, #1016).
/// </summary>
/// <remarks>
/// It decides nothing. What a mapped table's column, raw SQL, a function's table or a source nobody has listed means is
/// the step's own to say, so <see cref="Of"/> answers <see langword="null"/> for each of them.
/// </remarks>
internal static class RowSources
{
    /// <summary>
    /// The row sources of <paramref name="command"/> by alias, which EF Core keeps unique over the whole command, the
    /// target of an <c>UPDATE</c> or a <c>DELETE</c> included.
    /// </summary>
    public static Dictionary<string, List<TableExpressionBase>> ByAlias(Expression command)
    {
        var tables = new Tables();
        tables.Visit(command);
        return tables.Found;
    }

    /// <summary>
    /// The expressions <paramref name="column"/> of <paramref name="source"/> is computed from: a subquery's projection,
    /// both arms of a set operation, the column's place in every row of a <c>VALUES</c>. <see langword="null"/> where
    /// the source is of another kind or does not show the column.
    /// </summary>
    public static IReadOnlyList<SqlExpression>? Of(TableExpressionBase source, string column)
        => source switch
        {
            SelectExpression select => IndexOf(select, column) is var at and >= 0 ? [select.Projection[at].Expression] : null,
            SetOperationBase { Source1: var first, Source2: var second }
                => IndexOf(first, column) is var at and >= 0 && at < second.Projection.Count
                       ? [first.Projection[at].Expression, second.Projection[at].Expression]
                       : null,
            ValuesExpression { RowValues: { } rows } values
                => IndexOf(values, column) is var at and >= 0 && rows.All(row => at < row.Values.Count) ? [.. rows.Select(row => row.Values[at])] : null,
            _ => null
        };

    /// <summary>The arms of a set operation have the same columns in the same order; the first one names them.</summary>
    public static int IndexOf(SelectExpression select, string column)
    {
        for (var i = 0; i < select.Projection.Count; i++)
            if (select.Projection[i].Alias == column) return i;
        return -1;
    }

    public static int IndexOf(ValuesExpression values, string column)
    {
        for (var i = 0; i < values.ColumnNames.Count; i++)
            if (values.ColumnNames[i] == column) return i;
        return -1;
    }

    private sealed class Tables : ExpressionVisitor
    {
        public Dictionary<string, List<TableExpressionBase>> Found { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitExtension(Expression node)
        {
            // The target of an UPDATE or a DELETE is not among the children its expression shows a visitor.
            if (node is UpdateExpression { Table: var updated }) Add(updated);
            if (node is DeleteExpression { Table: var deleted }) Add(deleted);

            // A join carries its table's alias; the table itself is visited below it.
            if (node is TableExpressionBase table and not JoinExpressionBase) Add(table);

            return base.VisitExtension(node);
        }

        private void Add(TableExpressionBase table)
        {
            if (table.Alias is not { } alias) return;
            if (!Found.TryGetValue(alias, out var tables)) Found.Add(alias, tables = []);
            if (!tables.Contains(table)) tables.Add(table);
        }
    }
}
