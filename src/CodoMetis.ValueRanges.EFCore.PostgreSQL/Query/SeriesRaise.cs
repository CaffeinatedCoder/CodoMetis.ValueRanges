using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// The message's subquery is built from EF Core's SelectExpression constructor, which is internal (EF1001), as
// SetElementSubquery builds its own. Acknowledged here.
#pragma warning disable EF1001

/// <summary>
/// The error a <c>generate_series</c> argument raises for a range or a step memory refuses:
/// <c>CAST((SELECT 'Cannot split the range (''' || r::text || '''): …') AS numeric)</c>, which fails as <c>invalid input
/// syntax</c> and carries the message (<see cref="RangeSeries"/>, <see cref="RangeSplit"/>).
/// </summary>
/// <remarks>
/// To estimate its rows, PostgreSQL evaluates the arguments of <c>generate_series</c> while it plans, every branch of a
/// <c>CASE</c> whose test it cannot decide included, and stable casts such as <c>range::text</c> too. It does so for
/// <c>integer</c> and <c>bigint</c> on every supported version, and for <c>numeric</c> and the timestamps from 18 on. A
/// message without a column is then a constant whose cast fails before any row is read, for a constant range and a
/// step from the row. PostgreSQL never evaluates a scalar subquery while planning, so the message is one, always:
/// a column is no proof, because PostgreSQL replaces the column of a one-row <c>VALUES</c> by its constant (#1146).
/// </remarks>
internal static class SeriesRaise
{
    /// <summary><paramref name="before"/>, the range <paramref name="r"/> and <paramref name="after"/>, cast to <paramref name="type"/>.</summary>
    public static SqlExpression Build(
        SqlExpression r, string before, string after, Type type, RelationalTypeMapping? mapping, IRelationalTypeMappingSource typeMappingSource)
    {
        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        var message = new SqlBinaryExpression(
            ExpressionType.Add,
            new SqlBinaryExpression(
                ExpressionType.Add, new SqlConstantExpression(before, text),
                new SqlUnaryExpression(ExpressionType.Convert, r, typeof(string), text), typeof(string), text),
            new SqlConstantExpression(after, text), typeof(string), text);
        var select = new SelectExpression(
            alias: null,
            tables: [],
            predicate: null,
            groupBy: [],
            having: null,
            projections: [new ProjectionExpression(message, "")],
            distinct: false,
            orderings: [],
            offset: null,
            limit: null,
            sqlAliasManager: new SqlAliasManager());
        return new SqlUnaryExpression(ExpressionType.Convert, new ScalarSubqueryExpression(select), type, mapping);
    }
}
