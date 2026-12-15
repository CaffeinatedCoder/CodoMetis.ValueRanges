using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Translates the calls <see cref="StoredInfinityPartRewriter"/> writes around a part of a temporal value read out of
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
///     <see cref="StoredInfinityPartRewriter.PartOf{T,TPart}"/>: the part as Npgsql reads it for a plain column, and
///     <c>CASE WHEN isfinite(v) THEN … WHEN v = 'infinity' THEN … WHEN v = '-infinity' THEN … ELSE … END</c> for a value of
///     this library, by where <c>v</c>'s SQL comes from (<see cref="TemporalOrigin"/>).
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.Within{T}"/>: a temporal value a chain computes on the way, held within the
///     finite stand-ins, so a step past the domain gives its edge and the next step goes on from it.
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.AsStored{T}"/>:
///     <c>CASE WHEN v &gt;= CAST('9999-12-31' AS date) THEN 'infinity' WHEN v &lt;= CAST('0001-01-01' AS date) THEN '-infinity' ELSE v END</c>
///     in <c>v</c>'s store type: a temporal result past an extreme's stand-in, or on it where the stand-in is the extreme
///     exactly (<see cref="StoredInfinity.Extreme.Exact"/>) or the result was computed from that extreme, is the extreme.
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

        if (generic == StoredInfinityPartRewriter.PartOfMethod
         && arguments is [var read, var plain, var answered, var atMax, var atMin, SqlConstantExpression { Value: bool hasMax }, SqlConstantExpression { Value: bool hasMin }, SqlConstantExpression { Value: bool setOperation }])
            return TemporalOrigin.Choose(
                read, setOperation, plain, () => Answer(read, type, answered, hasMax ? atMax : null, hasMin ? atMin : null), sqlExpressionFactory);

        if (generic == StoredInfinityPartRewriter.WithinMethod)
            return Within(arguments[0], type);

        if (generic == StoredInfinityPartRewriter.AsStoredMethod
         && arguments is [var stored, SqlConstantExpression { Value: bool fromMax }, SqlConstantExpression { Value: bool fromMin }])
            return AsStored(stored, type, fromMax, fromMin);

        throw MissingArm.For(method);
    }

    /// <summary>
    /// <c>CASE WHEN isfinite(value) THEN part(value) WHEN value = max THEN atMax WHEN value = min THEN atMin ELSE part(value) END</c>:
    /// a finite row tests the value once before its part, and a NULL one reaches the last arm, which is NULL.
    /// </summary>
    private SqlExpression Answer(SqlExpression value, Type type, SqlExpression answered, SqlExpression? atMax, SqlExpression? atMin)
    {
        if (atMax is null && atMin is null) return answered;

        var extremes = StoredInfinity.For(type)!;
        var clauses = new List<CaseWhenClause>
        {
            new(sqlExpressionFactory.Function("isfinite", [value], nullable: true, argumentsPropagateNullability: [true], typeof(bool)), answered)
        };
        if (atMax is not null) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Max.Value, type)), atMax));
        if (atMin is not null) clauses.Add(new CaseWhenClause(sqlExpressionFactory.Equal(value, sqlExpressionFactory.Constant(extremes.Min.Value, type)), atMin));
        return sqlExpressionFactory.Case(clauses, answered);
    }

    /// <summary>The extremes of <paramref name="value"/>'s CLR type in its store type, where <paramref name="value"/> is typed as that CLR type.</summary>
    private static StoredInfinity.Extremes? ExtremesOf(SqlExpression value, Type type)
        => value.Type != type ? null
         : value.TypeMapping is { StoreType: var storeType } ? StoredInfinity.For(type, storeType)
         : StoredInfinity.For(type);

    /// <summary>
    /// <paramref name="value"/>'s mapping, or for a value Npgsql has not typed yet (<c>DateOnly.AddMonths</c> is a
    /// conversion whose mapping it infers later), the provider's mapping for the store type <paramref name="extremes"/> names.
    /// </summary>
    private RelationalTypeMapping? MappingOf(SqlExpression value, Type type, StoredInfinity.Extremes extremes)
        => value.TypeMapping ?? typeMappingSource.FindMapping(type, extremes.StoreType);

    /// <summary>
    /// <c>CASE WHEN v &gt; max THEN max WHEN v &lt; min THEN min ELSE v END</c> over the finite stand-ins: a step past the
    /// domain held at its edge, from which the next step goes on, as memory's documented answer does.
    /// </summary>
    private SqlExpression Within(SqlExpression value, Type type)
    {
        if (ExtremesOf(value, type) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));
        var clauses = new List<CaseWhenClause>();
        if (extremes.Max.Text is { } max)
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.GreaterThan(value, Finite(max, type, mapping)), Finite(max, type, mapping)));
        if (extremes.Min.Text is { } min)
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.LessThan(value, Finite(min, type, mapping)), Finite(min, type, mapping)));
        return clauses.Count == 0 ? value : sqlExpressionFactory.Case(clauses, value);
    }

    /// <summary>
    /// <c>CASE WHEN v &gt;= max THEN 'infinity' WHEN v &lt;= min THEN '-infinity' ELSE v END</c>, where the bound is the
    /// finite stand-in: past it always, on it where the stand-in is the extreme exactly or the value was computed from
    /// that extreme. <c>9999-12-31 23:59:59.999999</c> computed from a finite row stays a finite value. With the infinity
    /// conversions off the extreme is its stand-in, so a value past it is held at it.
    /// </summary>
    private SqlExpression AsStored(SqlExpression value, Type type, bool fromMax, bool fromMin)
    {
        if (ExtremesOf(value, type) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));
        var clauses = new List<CaseWhenClause>();
        if (extremes.Max.Text is { } max)
            clauses.Add(new CaseWhenClause(
                extremes.Max.Exact || fromMax
                    ? sqlExpressionFactory.GreaterThanOrEqual(value, Finite(max, type, mapping))
                    : sqlExpressionFactory.GreaterThan(value, Finite(max, type, mapping)),
                extremes.Infinity ? sqlExpressionFactory.Constant(extremes.Max.Value, type, mapping) : Finite(max, type, mapping)));
        if (extremes.Min.Text is { } min)
            clauses.Add(new CaseWhenClause(
                extremes.Min.Exact || fromMin
                    ? sqlExpressionFactory.LessThanOrEqual(value, Finite(min, type, mapping))
                    : sqlExpressionFactory.LessThan(value, Finite(min, type, mapping)),
                extremes.Infinity ? sqlExpressionFactory.Constant(extremes.Min.Value, type, mapping) : Finite(min, type, mapping)));
        return clauses.Count == 0 ? value : sqlExpressionFactory.Case(clauses, value);
    }

    /// <summary>
    /// <paramref name="value"/> with a cast to <c>date</c> kept in its SQL. <c>date + interval</c> is a <c>timestamp</c> in
    /// PostgreSQL, but Npgsql types the sum it writes for <c>DateOnly.AddMonths</c> with the date's own mapping inside its
    /// <c>CAST(… AS date)</c>; once the cast is typed <c>date</c> too, the SQL generator takes it for a no-op and drops it,
    /// and a final <c>Select</c> reads a <c>timestamp</c> as a <see cref="DateOnly"/> (<c>InvalidCastException</c>). The sum
    /// is retyped as the <c>timestamp</c> it is.
    /// </summary>
    private SqlExpression Typed(SqlExpression value)
        => value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract } sum } cast
        && cast.TypeMapping?.StoreType == "date"
        && !IsWholeNumber(sum.Left.Type) && !IsWholeNumber(sum.Right.Type) // date + integer is a date already
        && typeMappingSource.FindMapping(typeof(DateTime), "timestamp without time zone") is { } timestamp
               ? cast.Update(new SqlBinaryExpression(sum.OperatorType, sum.Left, sum.Right, typeof(DateTime), timestamp))
               : value;

    private static bool IsWholeNumber(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(int) || t == typeof(long) || t == typeof(short));

    /// <summary><c>CAST('text' AS store type)</c>, typed with <paramref name="mapping"/>.</summary>
    private SqlExpression Finite(string text, Type type, RelationalTypeMapping mapping)
        => sqlExpressionFactory.Convert(sqlExpressionFactory.Constant(text, typeMappingSource.FindMapping(typeof(string))), type, mapping);

    /// <summary>
    /// <paramref name="value"/> typed as Npgsql's part translators expect it: with the provider's mapping, and as
    /// <paramref name="type"/> rather than the nullable a bound is (a <c>DateOnly?</c> fails their test for <c>DateOnly</c>).
    /// </summary>
    /// <remarks>A plain value, and a derived table's column already typed so, are the provider's own and stay as they are.</remarks>
    private SqlExpression ProviderValue(SqlExpression value, Type type)
    {
        if (TemporalOrigin.Of(value) == Origin.Plain || value.TypeMapping is not { StoreType: "date" or "timestamp without time zone" or "timestamp with time zone" } mapping
         || typeMappingSource.FindMapping(type, mapping.StoreType) is not { } provider
         || provider.GetType() == mapping.GetType() && value.Type == type)
            return value;

        // A column is renamed to the mapping, which changes no SQL text.
        if (value is ColumnExpression column)
            return new ColumnExpression(column.Name, column.TableAlias, column.Column, type, provider, column.IsNullable);

        return value is SqlFunctionExpression { Schema: null, Instance: null, IsNiladic: false } function
            && function.GetType() == typeof(SqlFunctionExpression)
                   ? new SqlFunctionExpression(
                       function.Name, function.Arguments!, function.IsNullable, function.ArgumentsPropagateNullability!, type, provider)
                   : sqlExpressionFactory.Convert(value, type, provider);
    }
}
