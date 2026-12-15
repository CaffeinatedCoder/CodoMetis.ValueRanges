using System.Globalization;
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
///     <see cref="StoredInfinityPartRewriter.IsFinite{T}"/>: <c>isfinite(v)</c>, the arm a finite row takes first.
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.Within{T, TPlace}"/>: a temporal value a chain computes on the way, checked
///     against its type's domain, so a step past it fails the statement, as memory throws (<see cref="Checked"/>).
///   </item>
///   <item>
///     <see cref="StoredInfinityPartRewriter.AsStored{T, TPlace}"/>: the result checked so too, and read as the extreme
///     on a stand-in that is the extreme exactly or that it was computed from (<see cref="Checked"/>).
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

        if (generic == StoredInfinityPartRewriter.IsFiniteMethod)
            return sqlExpressionFactory.Function(
                "isfinite", [arguments[0]], nullable: true, argumentsPropagateNullability: [true], typeof(bool));

        if (generic == StoredInfinityPartRewriter.WithinMethod && arguments is [var within, var withinPlace])
            return Checked(within, type, withinPlace, final: false, fromMax: false, fromMin: false);

        if (generic == StoredInfinityPartRewriter.AsStoredMethod
         && arguments is [var stored, SqlConstantExpression { Value: bool fromMax }, SqlConstantExpression { Value: bool fromMin }, var storedPlace])
            return Checked(stored, type, storedPlace, final: true, fromMax, fromMin);

        throw MissingArm.For(method);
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
    /// A value Npgsql types with another CLR type's mapping (<c>Instant.ToDateTimeUtc()</c> is the instant itself, mapped as
    /// an <c>Instant</c>) takes the provider's mapping for <paramref name="type"/> too, so it is read back as that type.
    private RelationalTypeMapping? MappingOf(SqlExpression value, Type type, StoredInfinity.Extremes extremes)
        => value.TypeMapping is { } mapping && mapping.ClrType == type ? mapping : typeMappingSource.FindMapping(type, extremes.StoreType);

    /// <summary>
    /// A temporal value a chain computes from one of the places, checked against its type's domain as memory checks it:
    /// <code>
    /// CASE WHEN v &lt; max AND v &gt; min THEN v                         -- inside the domain, the common case
    ///      WHEN NOT isfinite(v) THEN v                              -- a stored infinity, as it is
    ///      WHEN v &gt; max THEN CAST('… is past the last date … holds' AS store type)   -- fails: memory throws
    ///      WHEN v = max THEN 'infinity'                           -- on the last value: the extreme (final only)
    ///      WHEN v &lt; min THEN CAST('… is before the first date … holds' AS store type)
    ///      WHEN v = min THEN '-infinity'
    ///      ELSE v END
    /// </code>
    /// where <c>max</c> and <c>min</c> are the finite stand-ins. A value on a stand-in is the extreme where the stand-in is
    /// the extreme exactly (<c>9999-12-31</c>) or the value was computed from that extreme (<paramref name="fromMax"/>,
    /// <paramref name="fromMin"/>): <c>DateTime.MaxValue.AddHours(0)</c>. A row's own <c>9999-12-31 23:59:59.999999</c> stays
    /// finite. A value on the way (<paramref name="final"/> <see langword="false"/>) is only checked. With the infinity
    /// conversions off the extremes are their stand-ins, which bound the domain as well.
    /// </summary>
    /// <remarks>
    /// PostgreSQL has no expression that raises an error, and folds a constant cast at planning time, where it would fail
    /// every row. So the text that fails to cast is built from the row: from the step's operands, and guarded by the
    /// place's own value (<paramref name="place"/>), so that it is never a constant. It fails with <c>22007</c>,
    /// <c>invalid input syntax for type date: "9999-12-30 + 2 is past the last date DateOnly holds"</c>.
    /// </remarks>
    private SqlExpression Checked(SqlExpression value, Type type, SqlExpression place, bool final, bool fromMax, bool fromMin)
    {
        if (ExtremesOf(value, type) is not { } extremes || MappingOf(value, type, extremes) is not { } mapping)
            return value;

        value = Typed(sqlExpressionFactory.ApplyTypeMapping(value, mapping));
        if (value.TypeMapping?.ClrType != type)
            value = sqlExpressionFactory.Convert(value, type, mapping); // same store type: no cast is written
        var clauses = new List<CaseWhenClause>();

        // The common case first: strictly inside both stand-ins, the value as it is, after reading it twice.
        SqlExpression? inside = null;
        if (extremes.Max.Text is { } upper) inside = sqlExpressionFactory.LessThan(value, Finite(upper, type, mapping));
        if (extremes.Min.Text is { } lower)
            inside = inside is null
                         ? sqlExpressionFactory.GreaterThan(value, Finite(lower, type, mapping))
                         : sqlExpressionFactory.AndAlso(inside, sqlExpressionFactory.GreaterThan(value, Finite(lower, type, mapping)));
        if (inside is not null)
            clauses.Add(new CaseWhenClause(inside, value));

        if (extremes.Infinity)
            clauses.Add(new CaseWhenClause(sqlExpressionFactory.Not(IsFinite(value)), value));

        void Side(StoredInfinity.Extreme extreme, bool max, bool from)
        {
            if (extreme.Text is not { } text) return;
            var standIn = Finite(text, type, mapping);
            clauses.Add(new CaseWhenClause(
                max ? sqlExpressionFactory.GreaterThan(value, standIn) : sqlExpressionFactory.LessThan(value, standIn),
                Fails(value, type, mapping, place, max)));
            if (final && (extreme.Exact || from))
                clauses.Add(new CaseWhenClause(
                    sqlExpressionFactory.Equal(value, Finite(text, type, mapping)),
                    extremes.Infinity ? sqlExpressionFactory.Constant(extreme.Value, type, mapping) : Finite(text, type, mapping)));
        }

        Side(extremes.Max, max: true, fromMax);
        Side(extremes.Min, max: false, fromMin);
        return clauses.Count == 0 ? value : sqlExpressionFactory.Case(clauses, value);
    }

    private SqlExpression IsFinite(SqlExpression value)
        => sqlExpressionFactory.Function("isfinite", [value], nullable: true, argumentsPropagateNullability: [true], typeof(bool));

    /// <summary>
    /// <c>CAST(&lt;operands&gt; || ' is past the last date … holds' AS store type)</c>: text that never casts, made from the
    /// row, so the statement fails on the rows that reach it and on no other.
    /// </summary>
    private SqlExpression Fails(SqlExpression value, Type type, RelationalTypeMapping mapping, SqlExpression place, bool max)
    {
        var text = typeMappingSource.FindMapping(typeof(string), "text")!;
        var tail = string.Create(CultureInfo.InvariantCulture, $" is {(max ? "past the last" : "before the first")} date {type.Name} holds");

        // format() takes each operand as it is, parenthesised as an argument, and is stable, so the planner never folds it;
        // the place's own value joins in as an empty string all the same, so the text is never a constant.
        var step = value is SqlUnaryExpression { OperatorType: ExpressionType.Convert, Operand: var operand } ? operand : value;
        SqlExpression[] arguments = step is SqlBinaryExpression { OperatorType: ExpressionType.Add or ExpressionType.Subtract } sum
            ? [sqlExpressionFactory.Constant(string.Create(CultureInfo.InvariantCulture, $"%s {(sum.OperatorType == ExpressionType.Add ? "+" : "-")} %s{tail}%s"), text), sum.Left, sum.Right]
            : [sqlExpressionFactory.Constant("%s" + tail + "%s", text), value];
        var guard = sqlExpressionFactory.Case([new CaseWhenClause(sqlExpressionFactory.IsNull(place), sqlExpressionFactory.Constant("", text))], sqlExpressionFactory.Constant("", text));
        var message = sqlExpressionFactory.Function(
            "format", [.. arguments, guard], nullable: true, argumentsPropagateNullability: [.. arguments.Select(_ => false), false], typeof(string), text);
        return sqlExpressionFactory.Convert(message, type, mapping);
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
