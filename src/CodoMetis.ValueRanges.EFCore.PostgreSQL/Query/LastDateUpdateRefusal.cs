using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Refuses an <c>ExecuteUpdate</c> that writes a date range PostgreSQL would store unreadable, as
/// <see cref="ValueRangesSaveChangesInterceptor"/> refuses it at <c>SaveChanges</c> (#627, #710).
/// </summary>
/// <remarks>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, <c>[x, 9999-12-31]</c> is stored as
/// <c>[x, 10000-01-01)</c>, which no date type holds. <c>ExecuteUpdate</c> never passes through the change
/// tracker, so without this the row was written without an error and never loaded again.
/// </para>
/// <para>
/// A setter whose whole value is a constant or a bound parameter is checked before the statement runs; for a
/// parameter the value is read, so the statement is not cached and each execution checks its own value. A
/// setter computed in SQL, such as a range built from other columns, cannot be checked before it runs, and a
/// setter inside a JSON column is not refused, as <c>SaveChanges</c> does not refuse it: the document keeps the
/// literal, which loads. With the conversions on nothing registers a check, and this does nothing.
/// </para>
/// </remarks>
internal static class LastDateUpdateRefusal
{
    /// <summary><paramref name="expression"/> as it is, after refusing a setter that writes an unreadable range.</summary>
    public static Expression Check(Expression expression, ParametersCacheDecorator parameters)
    {
        if (!LastDateRefusal.Any || expression is not UpdateExpression update)
            return expression;

        foreach (var setter in update.ColumnValueSetters)
        {
            switch (Unwrapped(setter.Value))
            {
                case SqlConstantExpression { Value: { } value }:
                    LastDateRefusal.Check(value);
                    break;

                case SqlParameterExpression parameter when RangeTypeRegistry.TryGetByClrType(parameter.Type, out _, out _):
                    LastDateRefusal.Check(parameters.GetAndDisableCaching().GetValueOrDefault(parameter.Name));
                    break;
            }
        }

        return expression;
    }

    private static SqlExpression Unwrapped(SqlExpression value)
    {
        while (value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand })
            value = operand;
        return value;
    }
}
