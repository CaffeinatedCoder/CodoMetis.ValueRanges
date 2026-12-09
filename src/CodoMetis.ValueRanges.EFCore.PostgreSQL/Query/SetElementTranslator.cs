using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Translates the calls <see cref="SetElementQueryRewriter"/> writes for a question asked of a set's
/// elements into the placeholders <see cref="SetElementSubquery"/> builds after EF Core's alias pass (#95).
/// </summary>
/// <remarks>
/// <para>
/// The element is <see cref="SetElementSubquery.ElementPlaceholder"/>, typed with the set's element mapping,
/// so a comparison against it binds its other operand through that mapping, a wrapper arity's included.
/// <c>Exists</c> and <c>Count</c> carry the set, the depth that names their element, and the predicate.
/// </para>
/// <para>
/// A question over a NULL set answers as every other value set predicate does (#355): <c>Any</c> and
/// <c>All</c> are false (<c>All</c> is <c>x IS NOT NULL AND NOT EXISTS (… WHERE NOT p)</c>), and <c>Count</c> is NULL, as the set's own <c>Count</c> is.
/// </para>
/// </remarks>
internal sealed class SetElementTranslator(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
    : IMethodCallTranslator
{
    /// <inheritdoc />
    public SqlExpression? Translate(
        SqlExpression?                             instance,
        MethodInfo                                 method,
        IReadOnlyList<SqlExpression>               arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger
    )
    {
        if (method.DeclaringType != typeof(SetElements))
            return null;

        var definition = method.GetGenericArguments()[0] is var setType && SetTypeRegistry.TryGetByClrType(setType, out var found)
                             ? found
                             : throw MissingArm.For(method, method.GetGenericArguments()[0]);

        if (method.GetGenericMethodDefinition() == SetElements.ElementMethod)
            return new SqlFunctionExpression(
                SetElementSubquery.ElementPlaceholder, [sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0])], nullable: false, argumentsPropagateNullability: [false],
                method.ReturnType, ElementMapping(definition));

        if (arguments is not [var set, var depth, var predicate])
            throw MissingArm.For(method);

        var mapped      = sqlExpressionFactory.ApplyTypeMapping(set, definition.SetTypeMapping);
        var generic     = method.GetGenericMethodDefinition();
        var placeholder = generic == SetElements.ExistsMethod || generic == SetElements.NoneMethod
                              ? SetElementSubquery.ExistsPlaceholder
                              : generic == SetElements.CountMethod
                                  ? SetElementSubquery.CountPlaceholder
                                  : throw MissingArm.For(method);

        var call = new SqlFunctionExpression(
            placeholder, [mapped, sqlExpressionFactory.ApplyDefaultTypeMapping(depth), sqlExpressionFactory.ApplyDefaultTypeMapping(predicate)], nullable: placeholder == SetElementSubquery.CountPlaceholder,
            argumentsPropagateNullability: [false, false, false], method.ReturnType,
            typeMappingSource.FindMapping(method.ReturnType));

        // All is "no element is a counterexample", and false over a NULL set like Any: the NULL test sits
        // outside the negation, where EF Core cannot turn it into "IS NULL OR".
        return placeholder == SetElementSubquery.ExistsPlaceholder
                   ? sqlExpressionFactory.AndAlso(
                       sqlExpressionFactory.IsNotNull(mapped),
                       generic == SetElements.NoneMethod ? sqlExpressionFactory.Not(call) : call)
                   : sqlExpressionFactory.Case(
                       [new CaseWhenClause(sqlExpressionFactory.IsNull(mapped), sqlExpressionFactory.Constant(null, typeof(int), call.TypeMapping))],
                       call);
    }

    private RelationalTypeMapping? ElementMapping(ISetTypeDefinition definition)
        => definition.ElementTypeMapping ?? typeMappingSource.FindMapping(definition.ElementClrType, definition.ElementStoreType);
}
