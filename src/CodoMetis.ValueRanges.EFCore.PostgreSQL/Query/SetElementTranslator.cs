using System.Reflection;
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

        // range.Values() and range.Values(step), as the set of a question (#651): the range, mapped as its own
        // type, and the step, which the expander hands to generate_series.
        if (method.IsGenericMethod
         && (method.GetGenericMethodDefinition() == SetElements.SeriesMethod || method.GetGenericMethodDefinition() == SetElements.SteppedSeriesMethod))
        {
            if (!SetElementSource.TryResolve(method.ReturnType, typeMappingSource, out var series))
                throw MissingArm.For(method, method.ReturnType);

            SqlExpression[] operands = arguments switch
            {
                [var of]           => [sqlExpressionFactory.ApplyTypeMapping(of, series.SetTypeMapping)],
                [var of, var step] => [sqlExpressionFactory.ApplyTypeMapping(of, series.SetTypeMapping), sqlExpressionFactory.ApplyDefaultTypeMapping(step)],
                _                  => throw MissingArm.For(method)
            };
            return new SqlFunctionExpression(
                SetElementSubquery.SeriesPlaceholder, operands, nullable: true, argumentsPropagateNullability: operands.Select(_ => false).ToArray(),
                method.ReturnType, series.SetTypeMapping);
        }

        // range.Split(step), as the set of a question (#652): the range, and the step, a number as itself, or a span bound
        // as a whole number of its units (SplitStep), so that the database steps by what memory steps by.
        if (method.IsGenericMethod && method.GetGenericMethodDefinition() == SetElements.PiecesMethod)
        {
            if (!SetElementSource.TryResolve(method.ReturnType, typeMappingSource, out var pieces) || arguments is not [var whole, var step])
                throw MissingArm.For(method, method.ReturnType);

            var stepMapping = pieces.Range!.SplitStep is { } split
                                  ? (RelationalTypeMapping)typeMappingSource.FindMapping(split.Units.ProviderClrType)!.WithComposedConverter(split.Units)
                                  : null;
            SqlExpression[] operands =
            [
                sqlExpressionFactory.ApplyTypeMapping(whole, pieces.SetTypeMapping),
                stepMapping is null ? sqlExpressionFactory.ApplyDefaultTypeMapping(step) : sqlExpressionFactory.ApplyTypeMapping(step, stepMapping)
            ];
            return new SqlFunctionExpression(
                SetElementSubquery.PiecesPlaceholder, operands, nullable: true, argumentsPropagateNullability: [false, false],
                method.ReturnType, pieces.SetTypeMapping);
        }

        var setType = method.GetGenericArguments()[0];
        if (!SetElementSource.TryResolve(setType, typeMappingSource, out var source))
            throw MissingArm.For(method, setType);

        if (method.GetGenericMethodDefinition() == SetElements.ElementMethod)
            return new SqlFunctionExpression(
                SetElementSubquery.ElementPlaceholder, [sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0])], nullable: false, argumentsPropagateNullability: [false],
                method.ReturnType, source.ElementTypeMapping);

        if (arguments is not [var set, var depth, var predicate])
            throw MissingArm.For(method);

        // What the NULL test reads: the mapped set, or for a series or pieces their range, which is NULL exactly when they are.
        var ofRange = source.Kind is SetElementKind.Series or SetElementKind.Pieces;
        var mapped = ofRange
                         ? set is SqlFunctionExpression { Name: SetElementSubquery.SeriesPlaceholder or SetElementSubquery.PiecesPlaceholder, Arguments: [var range, ..] }
                               ? range
                               : throw MissingArm.For(method, set.Type)
                         : sqlExpressionFactory.ApplyTypeMapping(set, source.SetTypeMapping);
        var operand     = ofRange ? set : mapped;
        var generic     = method.GetGenericMethodDefinition();
        var placeholder = generic == SetElements.ExistsMethod || generic == SetElements.NoneMethod
                              ? SetElementSubquery.ExistsPlaceholder
                              : generic == SetElements.CountMethod || generic == SetElements.LongCountMethod
                                  ? SetElementSubquery.CountPlaceholder
                                  : throw MissingArm.For(method);

        var call = new SqlFunctionExpression(
            placeholder, [operand, sqlExpressionFactory.ApplyDefaultTypeMapping(depth), sqlExpressionFactory.ApplyDefaultTypeMapping(predicate)], nullable: placeholder == SetElementSubquery.CountPlaceholder,
            argumentsPropagateNullability: [false, false, false], method.ReturnType,
            typeMappingSource.FindMapping(method.ReturnType));

        // All is "no element is a counterexample", and false over a NULL set like Any: the NULL test sits
        // outside the negation, where EF Core cannot turn it into "IS NULL OR".
        return placeholder == SetElementSubquery.ExistsPlaceholder
                   ? sqlExpressionFactory.AndAlso(
                       sqlExpressionFactory.IsNotNull(mapped),
                       generic == SetElements.NoneMethod ? sqlExpressionFactory.Not(call) : call)
                   : sqlExpressionFactory.Case(
                       [new CaseWhenClause(sqlExpressionFactory.IsNull(mapped), sqlExpressionFactory.Constant(null, method.ReturnType, call.TypeMapping))],
                       call);
    }
}
