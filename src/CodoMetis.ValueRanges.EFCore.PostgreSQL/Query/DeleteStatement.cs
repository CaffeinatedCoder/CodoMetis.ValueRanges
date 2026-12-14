using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// Npgsql's PgDeleteExpression, and the constructors of EF Core's SelectExpression and DeleteExpression that take an
// alias manager and tags, are internal (EF1001): they are the only way to hand the steps the delete as EF Core built it
// and to give the provider back its own node. Acknowledged here.
#pragma warning disable EF1001

/// <summary>
/// Shows every step of the SQL processor a delete's table and its <c>USING</c> items (#849).
/// </summary>
/// <remarks>
/// <para>
/// Npgsql's processor turns EF Core's <see cref="DeleteExpression"/> into its own <see cref="PgDeleteExpression"/>
/// before the steps of <see cref="ValueRangesParameterBasedSqlProcessorFactory"/> run: the joined tables become
/// <c>USING</c> items and the join predicates part of the <c>WHERE</c>. That node shows a visitor its predicate only.
/// Its table and its <c>USING</c> items were seen by no step: a float column was tested as a computed value, which
/// raised on a stored <c>NaN</c>, a <c>NaN</c> compared with a float length inside a joined subquery was not refused
/// and the statement deleted every joined row, a collation the <c>SELECT</c> refuses was let through, and a joined
/// <c>Union</c>, <c>Count</c> or <c>ToRangeSet()</c> reached the server as its placeholder.
/// </para>
/// <para>
/// So <see cref="Open"/> gives the steps the delete as EF Core's node again, its table and every <c>USING</c> item as
/// the tables of its <see cref="SelectExpression"/>, which every visitor walks and every step already reads, and
/// <see cref="Close"/> gives the provider back its own node after the last step. Fixing it once, here, rather than in
/// each step that reads a table, is the point: a step added later sees the delete as it sees a query.
/// </para>
/// </remarks>
internal static class DeleteStatement
{
    /// <summary><paramref name="expression"/>, with Npgsql's <c>DELETE</c> as EF Core's <see cref="DeleteExpression"/>.</summary>
    public static Expression Open(Expression expression)
        => expression is PgDeleteExpression delete
               ? new DeleteExpression(
                   delete.Table,
                   new SelectExpression(
                       alias: null,
                       tables: [delete.Table, .. delete.FromItems],
                       predicate: delete.Predicate,
                       groupBy: [],
                       having: null,
                       projections: [],
                       distinct: false,
                       orderings: [],
                       offset: null,
                       limit: null,
                       sqlAliasManager: new SqlAliasManager()),
                   delete.Tags)
               : expression;

    /// <summary>
    /// <paramref name="expression"/>, with a <see cref="DeleteExpression"/> <see cref="Open"/> made as Npgsql's node:
    /// every table but the target a <c>USING</c> item, in the order the steps left them.
    /// </summary>
    /// <remarks>
    /// Npgsql's node holds a target, <c>USING</c> items, a predicate and tags, nothing else. A step that left anything
    /// else, or replaced the target in one of the two places it stands, has changed what would be sent in a way this
    /// cannot give back, so it refuses rather than drop the change.
    /// </remarks>
    public static Expression Close(Expression expression)
    {
        if (expression is not DeleteExpression delete) return expression;

        var select = delete.SelectExpression;
        if (select.Projection.Count > 0 || select.GroupBy.Count > 0 || select.Having is not null || select.Orderings.Count > 0
         || select.Offset is not null || select.Limit is not null || select.IsDistinct
         || select.Tables.FirstOrDefault() is not TableExpression target || !ReferenceEquals(target, delete.Table))
            throw new InvalidOperationException(
                "A step of the SQL processor changed a DELETE into a form PostgreSQL's DELETE ... USING cannot hold. This is a bug in CodoMetis.ValueRanges.");

        return new PgDeleteExpression(target, [.. select.Tables.Skip(1)], select.Predicate, delete.Tags);
    }
}
