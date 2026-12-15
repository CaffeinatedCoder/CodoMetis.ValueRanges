using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The statement kinds the steps of <see cref="ValueRangesParameterBasedSqlProcessorFactory"/> are written for, and the
/// refusal of any other (#871).
/// </summary>
/// <remarks>
/// <para>
/// Each step decides by the root's node type which statement it is looking at: a <c>SELECT</c> is walked, an
/// <c>UPDATE</c>'s setters are tested, and a step that writes nothing leaves the others alone. A node type a step does
/// not name passed it unseen: Npgsql's own <c>DELETE</c> node did, until #849, and every step missed its tables.
/// </para>
/// <para>
/// So the processor checks the root once, before any step runs: a <c>SELECT</c>, an <c>UPDATE</c>, or a
/// <c>DELETE</c> as <see cref="DeleteStatement.Open"/> gives it. EF Core 11 and Npgsql 11 send no other. A root a
/// later version adds is refused by name instead of passing every step, and the steps' own <c>is not
/// UpdateExpression</c> tests are complete because of it.
/// </para>
/// </remarks>
internal static class Statement
{
    /// <summary><paramref name="root"/>, when it is a statement the steps know; otherwise throws naming its node type.</summary>
    public static Expression Known(Expression root)
        => root switch
        {
            SelectExpression or UpdateExpression or DeleteExpression => root,
            _ => throw new InvalidOperationException(
                $"The SQL guards of CodoMetis.ValueRanges do not know the statement '{root.GetType().Name}' that EF Core "
              + "built, so they cannot check it, and it is not sent. This is a bug in CodoMetis.ValueRanges, or a newer EF "
              + "Core or Npgsql than it supports: please report it with the query.")
        };
}
