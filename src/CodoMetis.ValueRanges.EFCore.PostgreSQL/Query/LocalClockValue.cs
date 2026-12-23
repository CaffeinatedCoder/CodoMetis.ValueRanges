using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Hands a value of both kinds of timestamp, <c>r.Open.LowerBound() ?? r.CreatedAt</c>, as 10.8.0 did to the members of
/// <see cref="DateTime"/> that read a clock time as local time (#1055).
/// </summary>
/// <remarks>
/// <para>
/// The value comes back as one <c>timestamptz</c>, whose <see cref="DateTime.Kind"/> is <see cref="DateTimeKind.Utc"/> for every row, so a clock
/// time in it no longer says that it is one. <see cref="TimestampAtUtc"/> converts it in UTC, which keeps its ticks, and
/// that is right for all that reads the ticks. <c>ToFileTime()</c>, <c>ToUniversalTime()</c>, the conversion to <see cref="DateTimeOffset"/> and
/// <see cref="TimeZoneInfo"/>'s methods take a clock time for local time instead. PostgreSQL's own conversion in the session's time
/// zone is that where the session and the process share one, so these members are given the value converted so.
/// </para>
/// <para>
/// Only what brings both kinds together is: the SQL of any other value is the same with and without the call of
/// <see cref="Of{T}"/>, which is taken out of the finished statement (<see cref="Remove"/>).
/// </para>
/// </remarks>
internal static class LocalClockValue
{
    /// <summary>The function a marked value is until <see cref="Remove"/> takes it out. PostgreSQL has none, so it fails closed.</summary>
    public const string Placeholder = "valueranges_local_clock_value_without_sql_guard";

    /// <summary>Stands for <paramref name="value"/> in a query, for <see cref="Translator"/>.</summary>
    public static T Of<T>(T value) => value;

    /// <summary>
    /// Stands for <paramref name="value"/>, <c>test ? r.CreatedAt : bound</c>, whose member is asked. EF Core asks it of each arm by itself, where
    /// nothing says that the other is a bound: a column's last value has no year in SQL, and the query failed (#1055).
    /// </summary>
    public static T Whole<T>(T value) => value;

    private static readonly MethodInfo OfMethod = typeof(LocalClockValue).GetMethod(nameof(Of))!;

    private static readonly MethodInfo WholeMethod = typeof(LocalClockValue).GetMethod(nameof(Whole))!;

    /// <summary><paramref name="query"/> with the values those members read marked, where it asks a type of this library something.</summary>
    public static Expression Mark(Expression query)
    {
        var library = new LibrarySearch();
        library.Visit(query);
        return library.Found ? new Marker().Visit(query) : query;
    }

    /// <summary><paramref name="statement"/> without the marks.</summary>
    public static Expression Remove(Expression statement) => new Remover().Visit(statement)!;

    /// <summary>What <paramref name="expression"/> marks, or <see langword="null"/> where it is no mark.</summary>
    public static SqlExpression? In(Expression? expression)
        => expression is SqlFunctionExpression { Name: Placeholder, Arguments: [var value] } ? value : null;

    /// <summary>Whether <paramref name="expression"/> is a mark in a query.</summary>
    public static bool IsMarked(Expression expression) => !ReferenceEquals(Unmarked(expression), expression);

    /// <summary>Whether <paramref name="value"/> itself is <c>test ? a : b</c>: not a conversion of one, or a step.</summary>
    public static bool IsACondition(Expression value)
    {
        while (true)
        {
            switch (value)
            {
                case UnaryExpression { NodeType: ExpressionType.Convert, Operand: var converted }:           value = converted; break;
                case MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } nullable }: value = nullable;  break;
                default:                                                                                      return value is ConditionalExpression;
            }
        }
    }

    /// <summary>What <paramref name="expression"/> marks in a query, or itself.</summary>
    public static Expression Unmarked(Expression expression)
        => expression is MethodCallExpression { Method: { IsGenericMethod: true } method, Arguments: [var value] } && (method.GetGenericMethodDefinition() == OfMethod || method.GetGenericMethodDefinition() == WholeMethod) ? value : expression;

    private sealed class Marker : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            var method  = visited.Method;
            if (method.DeclaringType == typeof(DateTime) && visited.Object is { } instance
             && (method.Name is nameof(DateTime.ToUniversalTime) or nameof(DateTime.ToFileTime) || method.Name == nameof(ToString) && visited.Arguments is [ConstantExpression { Value: "U" }, ..]))
                return visited.Update(Marked(instance), visited.Arguments);

            // With no zone of its own given, a clock time is the process's.
            if (method.DeclaringType == typeof(TimeZoneInfo) && visited.Arguments is [{ } value, ..] && Underlying(value.Type) == typeof(DateTime)
             && (method.Name, visited.Arguments.Count) is (nameof(TimeZoneInfo.ConvertTimeToUtc), 1) or (nameof(TimeZoneInfo.ConvertTime) or nameof(TimeZoneInfo.ConvertTimeBySystemTimeZoneId), 2)
                                                       or (nameof(TimeZoneInfo.GetUtcOffset), 1))
                return visited.Update(visited.Object!, [Marked(value), .. visited.Arguments.Skip(1)]);

            return visited;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            var visited = base.VisitMember(node);
            // Under the legacy timestamp behaviour a condition is read as 10.8.0 read it.
            return !TimestampAtUtc.Legacy && visited is MemberExpression { Expression: { } instance } access && StoredInfinity.For(Underlying(instance.Type)) is not null
                && Nullable.GetUnderlyingType(instance.Type) is null && IsACondition(instance) && DatePartInMemory.ReadsAPlace(instance)
                       ? access.Update(Expression.Call(WholeMethod.MakeGenericMethod(instance.Type), instance))
                       : visited;
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            var visited = base.VisitUnary(node);
            return visited is UnaryExpression { NodeType: ExpressionType.Convert, Operand: { } clock } cast && Underlying(cast.Type) == typeof(DateTimeOffset) && Underlying(clock.Type) == typeof(DateTime)
                       ? cast.Update(Marked(clock))
                       : visited;
        }

        protected override Expression VisitNew(NewExpression node)
        {
            var visited = base.VisitNew(node);
            return visited is NewExpression { Arguments: [{ } clock] } created && created.Type == typeof(DateTimeOffset) && clock.Type == typeof(DateTime)
                       ? created.Update([Marked(clock)])
                       : visited;
        }

        private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        private static Expression Marked(Expression value)
            => IsAClockTime(value) || new ChoiceSearch().Finds(value) ? Expression.Call(OfMethod.MakeGenericMethod(value.Type), value) : value;
    }

    /// <summary>Whether a query reads a range, a multirange or a value set, of a satellite too: each implements an interface of the core.</summary>
    private sealed class LibrarySearch : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            Found |= node is not null && IsOfTheLibrary(node.Type);
            return Found ? node : base.Visit(node);
        }

        // A multirange implements none.
        private static bool IsOfTheLibrary(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RangeSet<,>) || type.GetInterfaces().Any(i => i.Assembly == typeof(IRange<>).Assembly);
    }

    /// <summary>Whether an expression picks one of several values, which may be of both kinds: <c>??</c>, <c>?:</c>, an array written out.</summary>
    private sealed class ChoiceSearch : ExpressionVisitor
    {
        private bool _found;

        public bool Finds(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is BinaryExpression { NodeType: ExpressionType.Coalesce } or ConditionalExpression or NewArrayExpression or InlineQueryRootExpression;
            return _found ? node : base.Visit(node);
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> is the clock time of a moment, <c>x.At.DateTime</c> or <c>DateTime.SpecifyKind(…)</c>. Of a <c>timestamp(3) with time
    /// zone</c> Npgsql declares it as a moment, and drops the conversion around it as one between equal types. A step of it is no such value.
    /// </summary>
    private static bool IsAClockTime(Expression value)
    {
        while (value is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var converted } && Nullable.GetUnderlyingType(value.Type) == converted.Type) value = converted;
        return value is MethodCallExpression { Method: { Name: nameof(DateTime.SpecifyKind) } method } && method.DeclaringType == typeof(DateTime)
            || value is MemberExpression { Member.Name: nameof(DateTimeOffset.DateTime), Expression.Type: var of } && of == typeof(DateTimeOffset);
    }

    private sealed class Remover : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => In(node) is { } value ? Visit(value) : base.Visit(node);
    }

    /// <summary>Translates <see cref="Of{T}"/> into <see cref="Placeholder"/>.</summary>
    internal sealed class Translator(ISqlExpressionFactory sqlExpressionFactory) : IMethodCallTranslator
    {
        /// <inheritdoc />
        public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        {
            if (!method.IsGenericMethod) return null;
            if (method.GetGenericMethodDefinition() == WholeMethod) return arguments[0];
            if (method.GetGenericMethodDefinition() != OfMethod) return null;
            var value = sqlExpressionFactory.ApplyDefaultTypeMapping(arguments[0]);
            return new SqlFunctionExpression(Placeholder, [value], nullable: true, argumentsPropagateNullability: [true], value.Type, value.TypeMapping);
        }
    }
}
