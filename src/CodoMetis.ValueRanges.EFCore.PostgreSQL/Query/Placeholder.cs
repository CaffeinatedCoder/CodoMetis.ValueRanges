using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The functions PostgreSQL does not have that the translators emit for a step of
/// <see cref="ValueRangesParameterBasedSqlProcessorFactory"/> to replace. One that is still there after the last step was
/// missed by its own, and is refused before any SQL is written: sent, it fails with <c>42883</c> and a name that tells the
/// reader nothing (#1018).
/// </summary>
internal static class Placeholder
{
    /// <summary><paramref name="statement"/>, unless it still holds a placeholder.</summary>
    public static Expression Refuse(Expression statement) => new Finder().Visit(statement);

    private sealed class Finder : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
            => node is SqlFunctionExpression { Name: var name }
            && name.StartsWith("valueranges_", StringComparison.Ordinal) && name.EndsWith("_without_sql_guard", StringComparison.Ordinal)
                   ? throw new InvalidOperationException(
                       $"The placeholder '{name}' of CodoMetis.ValueRanges was left in the finished SQL, so the query is not sent. This is a "
                     + "bug in CodoMetis.ValueRanges: please report it with the query.")
                   : base.VisitExtension(node);
    }
}
