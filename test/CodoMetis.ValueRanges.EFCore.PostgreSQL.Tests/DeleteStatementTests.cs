using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

// TableExpression, SelectExpression's constructor and Npgsql's PgDeleteExpression are internal (EF1001): the nodes
// DeleteStatement takes apart and builds again, built here by hand to hand it what no step legitimately leaves.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <see cref="DeleteStatement"/> hands the SQL steps Npgsql's <c>DELETE</c> as EF Core's node and gives it back
/// (#849). What it gives back must be what the steps left, or it must refuse: a change it dropped would be a check
/// that ran on SQL that was never sent.
/// </summary>
[TestClass]
public sealed class DeleteStatementTests
{
    [TestMethod]
    public void OpenThenClose_GivesBackNpgsqlsNode_WithEveryPart()
    {
        var (target, joined, predicate, sql) = Parts();
        var tags = new HashSet<string> { "a tag" };
        var delete = new PgDeleteExpression(target, [joined], predicate, tags);

        var opened = DeleteStatement.Open(delete);
        var open   = Assert.IsInstanceOfType<DeleteExpression>(opened);
        Assert.AreSame(target, open.Table);
        CollectionAssert.AreEqual(new TableExpressionBase[] { target, joined }, open.SelectExpression.Tables.ToList());
        Assert.AreSame(predicate, open.SelectExpression.Predicate);

        var closed = Assert.IsInstanceOfType<PgDeleteExpression>(DeleteStatement.Close(opened));
        Assert.AreSame(target, closed.Table);
        CollectionAssert.AreEqual(new TableExpressionBase[] { joined }, closed.FromItems.ToList());
        Assert.AreSame(predicate, closed.Predicate);
        CollectionAssert.AreEquivalent(tags.ToList(), closed.Tags.ToList());

        // A query or an update is not a delete, and passes both ways unchanged.
        var select = Select([target], predicate, sql);
        Assert.AreSame(select, DeleteStatement.Open(select));
        Assert.AreSame(select, DeleteStatement.Close(select));
    }

    /// <summary>
    /// Every form a step could leave that <c>DELETE … USING</c> cannot hold: Close refuses it rather than dropping the
    /// part, and a target table a step replaced, in the statement or among its tables, the same.
    /// </summary>
    [TestMethod]
    public void Close_RefusesWhatADeleteCannotHold()
    {
        var (target, joined, predicate, sql) = Parts();
        var one       = sql.Constant(1);
        var ordering  = new OrderingExpression(one, ascending: true);
        var renamed   = new TableExpression(target.Alias!, target.Table);
        var otherName = new TableExpression("x", target.Table);

        foreach (var (name, delete) in new (string, DeleteExpression)[]
                 {
                     ("a projection", Delete(target, Select([target, joined], predicate, sql, projections: [new ProjectionExpression(one, "p")]))),
                     ("a grouping", Delete(target, Select([target, joined], predicate, sql, groupBy: [one]))),
                     ("a HAVING", Delete(target, Select([target, joined], predicate, sql, having: sql.Constant(true)))),
                     ("an ordering", Delete(target, Select([target, joined], predicate, sql, orderings: [ordering]))),
                     ("an OFFSET", Delete(target, Select([target, joined], predicate, sql, offset: one))),
                     ("a LIMIT", Delete(target, Select([target, joined], predicate, sql, limit: one))),
                     ("DISTINCT", Delete(target, Select([target, joined], predicate, sql, distinct: true))),
                     ("no table", Delete(target, Select([], predicate, sql))),
                     ("the target not first", Delete(target, Select([joined, target], predicate, sql))),
                     ("the target replaced among the tables", Delete(target, Select([renamed, joined], predicate, sql))),
                     ("the target replaced in the statement", Delete(renamed, Select([target, joined], predicate, sql))),
                     ("another table first", Delete(target, Select([otherName, joined], predicate, sql)))
                 })
        {
            var error = Assert.ThrowsExactly<InvalidOperationException>(() => DeleteStatement.Close(delete), name);
            StringAssert.Contains(error.Message, "DELETE ... USING cannot hold", name);
        }
    }

    private static DeleteExpression Delete(TableExpression target, SelectExpression select)
        => new(target, select, new HashSet<string>());

    private static SelectExpression Select(
        IReadOnlyList<TableExpressionBase> tables, SqlExpression? predicate, ISqlExpressionFactory sql,
        IReadOnlyList<ProjectionExpression>? projections = null, IReadOnlyList<SqlExpression>? groupBy = null, SqlExpression? having = null,
        IReadOnlyList<OrderingExpression>? orderings = null, SqlExpression? offset = null, SqlExpression? limit = null, bool distinct = false)
        => new(
            alias: null,
            tables: tables,
            predicate: predicate,
            groupBy: groupBy ?? [],
            having: having,
            projections: projections ?? [],
            distinct: distinct,
            orderings: orderings ?? [],
            offset: offset,
            limit: limit,
            sqlAliasManager: new SqlAliasManager());

    /// <summary>A target table, a joined table of the same entity, a predicate over both, and the factory that built it.</summary>
    private static (TableExpression Target, TableExpression Joined, SqlExpression Predicate, ISqlExpressionFactory Sql) Parts()
    {
        using var context = new TestDbContext();
        var sql   = context.GetService<ISqlExpressionFactory>();
        var table = context.Model.FindEntityType(typeof(Booking))!.GetTableMappings().First().Table;
        var (target, joined) = (new TableExpression("b", table), new TableExpression("b0", table));
        var id = context.GetService<IRelationalTypeMappingSource>().FindMapping(typeof(int));
        var predicate = sql.Equal(
            new ColumnExpression("Id", "b", typeof(int), id, nullable: false),
            new ColumnExpression("Id", "b0", typeof(int), id, nullable: false));
        return (target, joined, predicate, sql);
    }
}
