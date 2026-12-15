using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Translates the three calls <see cref="StoredInfinityPartRewriter"/> writes around a part of a temporal value read out of
/// a range, range set or value set (#940).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>
///     <see cref="StoredInfinityPartRewriter.AsProviderValue{T}"/>: the value, typed with the provider's own mapping for its
///     <c>date</c>, <c>timestamp</c> or <c>timestamptz</c> store type. A bound, an element and <c>Clamp</c> carry the library's element
///     mapping, so that an operand compared with them binds as the library stores it; Npgsql's part translators switch on
///     their own mappings, and threw <c>UnreachableException</c> or <c>InvalidCastException</c> on it at every value (a
///     <c>date</c> bound only where it is a bare <c>lower(x)</c>, with the infinity conversions off). A
///     function (<c>lower(x)</c>, an element) is rebuilt with that mapping and the non-nullable type, which changes no SQL
///     text; any other expression is cast.
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.Finite{T}"/>: the finite value of the store type a stored infinity stands for,
///     <c>CAST('9999-12-31' AS date)</c>.
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.AsStored{T}"/>:
///     <c>CASE WHEN v = CAST('0001-01-01' AS date) THEN '-infinity' WHEN v = CAST('9999-12-31' AS date) THEN 'infinity' ELSE v END</c>,
///     for each extreme whose finite value is exactly the extreme (<see cref="StoredInfinity.Extreme.Exact"/>), in
///     <c>v</c>'s store type. Nothing where none is.
///   </item>
/// </list>
/// </remarks>
internal sealed class StoredInfinityPartTranslator(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
    : IMethodCallTranslator
{
    /// <inheritdoc />
    public SqlExpression? Translate(
        SqlExpression?                             instance,
        MethodInfo                                 method,
        IReadOnlyList<SqlExpression>               arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (!method.IsGenericMethod || method.DeclaringType != typeof(StoredInfinityPartRewriter))
            return null;

        var generic = method.GetGenericMethodDefinition();
        var type    = method.GetGenericArguments()[0];

        if (generic == StoredInfinityPartRewriter.AsProviderValueMethod)
            return ProviderValue(arguments[0], type);

        if (generic == StoredInfinityPartRewriter.FiniteMethod
         && arguments is [var value, SqlConstantExpression { Value: { } extreme }]
         && (StoredInfinity.For(type, value.TypeMapping?.StoreType) ?? StoredInfinity.For(type)) is { } extremes
         && (Equals(extreme, extremes.Min.Value) ? extremes.Min : extremes.Max) is { Text: { } text }
         && typeMappingSource.FindMapping(type, extremes.StoreType) is { } mapping)
            return Finite(text, type, mapping);

        if (generic == StoredInfinityPartRewriter.AsStoredMethod)
        {
            var result = arguments[0];
            // Npgsql types some results with another CLR type than the member's (DateTimeOffset.DateTime is AT TIME ZONE,
            // typed as the DateTimeOffset): such a result is never a finite extreme of its own.
            if (result.Type != type || result.TypeMapping is not { StoreType: var storeType } resultMapping
             || StoredInfinity.For(type, storeType) is not { } stored)
                return result;

            var clauses = new[] { stored.Min, stored.Max }
                         .Where(extreme => extreme is { Exact: true, Text: not null })
                         .Select(extreme => new CaseWhenClause(
                              sqlExpressionFactory.Equal(result, Finite(extreme.Text!, type, resultMapping)),
                              sqlExpressionFactory.Constant(extreme.Value, type, resultMapping)))
                         .ToList();
            return clauses.Count == 0 ? result : sqlExpressionFactory.Case(clauses, result);
        }

        throw MissingArm.For(method);
    }

    /// <summary><c>CAST('text' AS store type)</c>, typed with <paramref name="mapping"/>.</summary>
    private SqlExpression Finite(string text, Type type, RelationalTypeMapping mapping)
        => sqlExpressionFactory.Convert(sqlExpressionFactory.Constant(text, typeMappingSource.FindMapping(typeof(string))), type, mapping);

    /// <summary>
    /// <paramref name="value"/> typed as Npgsql's part translators expect it: with the provider's mapping, and as
    /// <paramref name="type"/> rather than the nullable a bound is (a <c>DateOnly?</c> fails their test for <c>DateOnly</c>).
    /// </summary>
    private SqlExpression ProviderValue(SqlExpression value, Type type)
    {
        if (value.TypeMapping is not { StoreType: "date" or "timestamp without time zone" or "timestamp with time zone" } mapping
         || typeMappingSource.FindMapping(type, mapping.StoreType) is not { } provider
         || provider.GetType() == mapping.GetType() && value.Type == type)
            return value;

        return value is SqlFunctionExpression { Schema: null, Instance: null, IsNiladic: false } function
            && function.GetType() == typeof(SqlFunctionExpression)
                   ? new SqlFunctionExpression(
                       function.Name, function.Arguments!, function.IsNullable, function.ArgumentsPropagateNullability!, type, provider)
                   : sqlExpressionFactory.Convert(value, type, provider);
    }
}
