using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Expressions.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

// EXTRACT(epoch FROM x) is Npgsql's PgFunctionExpression, internal to it (EF1001), as RangeSplit's generate_series.
#pragma warning disable EF1001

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
                [var of, var step] => [sqlExpressionFactory.ApplyTypeMapping(of, series.SetTypeMapping), sqlExpressionFactory.ApplyDefaultTypeMapping(ConvertedElement.Require(step, null))],
                _                  => throw MissingArm.For(method)
            };
            return new SqlFunctionExpression(
                SetElementSubquery.SeriesPlaceholder, operands, nullable: true, argumentsPropagateNullability: operands.Select(_ => false).ToArray(),
                method.ReturnType, series.SetTypeMapping);
        }

        // range.Split(step), as the set of a question (#652): the range, and the step, a number as itself, or a span bound
        // as a whole number of its units (SplitStep), so that the database steps by what memory steps by. A span read from
        // the row is an interval, which a converter cannot take: its units are counted in SQL instead (#740). A span stored
        // another way (HasConversion<long>() writes bigint) has no epoch to read, so the question cannot be asked in SQL.
        if (method.IsGenericMethod && method.GetGenericMethodDefinition() == SetElements.PiecesMethod)
        {
            if (!SetElementSource.TryResolve(method.ReturnType, typeMappingSource, out var pieces) || arguments is not [var whole, var step])
                throw MissingArm.For(method, method.ReturnType);

            SqlExpression[] operands =
            [
                sqlExpressionFactory.ApplyTypeMapping(whole, pieces.SetTypeMapping),
                pieces.Range!.SplitStep is not { } split
                    ? sqlExpressionFactory.ApplyDefaultTypeMapping(ConvertedElement.Require(step, null))
                    : step is SqlConstantExpression or SqlParameterExpression
                        ? sqlExpressionFactory.ApplyTypeMapping(step, (RelationalTypeMapping)typeMappingSource.FindMapping(split.Units.ProviderClrType)!.WithComposedConverter(split.Units))
                        : Units(sqlExpressionFactory.ApplyDefaultTypeMapping(step), split) is { } units && ConvertedElement.Require(step, null) is not null
                            ? units
                            : throw SetElements.Untranslated()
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
    /// <summary>
    /// <paramref name="interval"/> as a whole number of <paramref name="split"/>'s units: <c>EXTRACT(epoch FROM x)</c>, which
    /// is <c>numeric</c> and exact to the microsecond an interval holds, counts a day as 86,400 seconds, as a span does.
    /// </summary>
    /// <returns><see langword="null"/> when <paramref name="interval"/> is not stored as an <c>interval</c> or a <c>time</c>.</returns>
    private SqlExpression? Units(SqlExpression interval, SplitStep split)
    {
        if (interval.TypeMapping?.StoreTypeNameBase is not ("interval" or "time" or "time without time zone"))
            return null;

        var numeric = typeMappingSource.FindMapping(typeof(decimal), "numeric")!;
        var seconds = PgFunctionExpression.CreateWithArgumentSeparators(
            "EXTRACT", [new SqlFragmentExpression("epoch", typeof(object), null), interval], ["FROM"], nullable: true,
            argumentsPropagateNullability: [false, true], builtIn: true, typeof(decimal), numeric);
        return new SqlBinaryExpression(
            System.Linq.Expressions.ExpressionType.Multiply, seconds,
            new SqlConstantExpression(1_000_000m * split.UnitsPerMicrosecond, numeric), typeof(decimal), numeric);
    }
}
