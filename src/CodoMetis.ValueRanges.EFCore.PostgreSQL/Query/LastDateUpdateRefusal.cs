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
/// A constant or a bound parameter the setter writes is checked before the statement runs: the setter's whole
/// value, a result of a <c>CASE</c> or an argument of <c>COALESCE</c>, and the value a setter of a property inside
/// a JSON column hands to <c>to_jsonb</c> (#731). <c>to_jsonb</c> renders the range as the server canonicalized it,
/// so the document holds <c>10000-01-01</c> as the column would; <c>SaveChanges</c> writes the library's own
/// literal into a document and is not refused there. For a parameter the value is read, so the statement is not
/// cached and each execution checks its own value. A value compared in a condition is not written and is not
/// checked. A setter computed in SQL, such as a range built from other columns, cannot be checked before it runs.
/// With the conversions on nothing registers a check, and this does nothing.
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
            Written(setter.Value, parameters);

        return expression;
    }

    /// <summary>Checks every constant and range parameter <paramref name="value"/> writes as it is.</summary>
    private static void Written(SqlExpression? value, ParametersCacheDecorator parameters)
    {
        switch (value is null ? null : Unwrapped(value))
        {
            case SqlConstantExpression { Value: { } constant }:
                LastDateRefusal.Check(constant);
                break;

            case SqlParameterExpression parameter when RangeTypeRegistry.TryGetByClrType(parameter.Type, out _, out _):
                LastDateRefusal.Check(parameters.GetAndDisableCaching().GetValueOrDefault(parameter.Name));
                break;

            case CaseExpression @case:
                foreach (var clause in @case.WhenClauses) Written(clause.Result, parameters);
                Written(@case.ElseResult, parameters);
                break;

            case SqlFunctionExpression { Name: "COALESCE" or "to_jsonb" or "to_json", Arguments: { } arguments }:
                foreach (var argument in arguments) Written(argument, parameters);
                break;

            // The document, the path and the value: only the value is written as the range.
            case SqlFunctionExpression { Name: "jsonb_set" or "jsonb_set_lax" or "json_set", Arguments: [var document, _, var serialized, ..] }:
                Written(document, parameters);
                Written(serialized, parameters);
                break;
        }
    }

    private static SqlExpression Unwrapped(SqlExpression value)
    {
        while (value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand })
            value = operand;
        return value;
    }
}
