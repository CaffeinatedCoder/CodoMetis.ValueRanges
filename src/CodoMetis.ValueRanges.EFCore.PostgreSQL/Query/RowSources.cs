using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>What a column of a row source is computed from. The row sources by alias are <see cref="FiniteFloatSql.TablesOf"/>.</summary>
internal static class RowSources
{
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
    private static int IndexOf(SelectExpression select, string column)
    {
        for (var i = 0; i < select.Projection.Count; i++)
            if (select.Projection[i].Alias == column) return i;
        return -1;
    }

    private static int IndexOf(ValuesExpression values, string column)
    {
        for (var i = 0; i < values.ColumnNames.Count; i++)
            if (values.ColumnNames[i] == column) return i;
        return -1;
    }
}
