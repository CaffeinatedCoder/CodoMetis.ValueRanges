using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// Makes a part of a temporal value a query reads out of a type of this library, <c>r.Stay.UpperBound()!.Value.Month</c>,
/// answer as memory does, at the extremes Npgsql stores as <c>-infinity</c> / <c>infinity</c> (#940) and away from them.
/// </summary>
/// <remarks>
/// <para>
/// <b>The places.</b> A query takes such a value from <c>LowerBound()</c>, <c>UpperBound()</c> and <c>Clamp(…)</c> of a
/// range (through <c>.Value</c>, a cast or <c>GetValueOrDefault()</c>), from <c>LowerBound()</c> and <c>UpperBound()</c>
/// of a range set, and from an element of a value set or a value of a range's <c>Values()</c> in a question over them,
/// which <see cref="SetElementQueryRewriter"/> has made <see cref="SetElements.Element{TSet,T}"/> by the time this runs.
/// A part is a property or method of that value, or a chain of them: <c>Month</c>, <c>Date.Year</c>, <c>InUtc().Day</c>,
/// <c>AddDays(n)</c>. A plain temporal column is none of these places, and is left to Npgsql.
/// </para>
/// <para>
/// <b>At a stored infinity.</b> While its infinity conversions are on, Npgsql writes <see cref="DateOnly.MaxValue"/> and
/// the other temporal extremes (<see cref="StoredInfinity"/>) as <c>infinity</c>, and the server reads nothing from it:
/// its month, day and weekday are NULL, its year is <c>Infinity</c>, which fails a cast to <c>integer</c> (<c>22003</c>),
/// <c>DayNumber</c> fails (<c>22008</c>), and <c>infinity - 1 day</c> is <c>infinity</c>. Yet the stored infinity stands
/// for a known value, whose parts memory answers: 9999-12-31 is in December. So a part becomes
/// <c>value == max ? atMax : value == min ? atMin : part(value)</c>, which EF Core translates to a <c>CASE</c> whose last
/// arm is the SQL the part had before. An arm is memory's answer at that extreme as a constant, at the store's resolution,
/// where every argument of the part is a constant; otherwise the part of the finite value the infinity stands for, which
/// the server computes (<c>DATE '9999-12-31' + @n</c>, <see cref="Finite{T}"/>). No arm is written where memory throws
/// (<c>DateOnly.MaxValue.AddDays(1)</c>), where memory's answer is itself an extreme, which the infinity already reads as
/// (<c>DateTimeOffset.MaxValue.DateTime</c>), or where the store type does not reach the value (NodaTime's first values).
/// </para>
/// <para>
/// <b>Landing on an extreme.</b> A part that computes a temporal value from a finite one can land on an extreme:
/// <c>0001-01-02.AddDays(-1)</c> is the finite <c>0001-01-01</c> on the server, which compares unequal to
/// <see cref="DateOnly.MinValue"/>, sent as <c>-infinity</c>. Its result is read through <see cref="AsStored{T}"/>, which
/// makes a finite value that is exactly an extreme the infinity that extreme is stored as.
/// </para>
/// <para>
/// <b>The bound's mapping.</b> A bound of a <c>tsrange</c> or <c>tstzrange</c>, a value set's element and <c>Clamp</c>
/// carry the library's element mapping, so an operand compared with them binds as the library stores it. Npgsql's part
/// translators know only its own temporal mappings, and failed on it (<c>UnreachableException</c>,
/// <c>InvalidCastException</c>) at every value. The value a part reads is handed to them through
/// <see cref="AsProviderValue{T}"/>, typed with the provider's mapping.
/// </para>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set no extreme is an infinity: no arm is written, and no result is
/// read as one.
/// </para>
/// </remarks>
internal sealed class StoredInfinityPartRewriter : ExpressionVisitor
{
    internal static readonly MethodInfo AsProviderValueMethod = Marker(nameof(AsProviderValue));
    internal static readonly MethodInfo FiniteMethod          = Marker(nameof(Finite));
    internal static readonly MethodInfo AsStoredMethod        = Marker(nameof(AsStored));

    private static MethodInfo Marker(string name)
        => typeof(StoredInfinityPartRewriter).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The value, unchanged. In SQL, the value typed with the provider's mapping (<see cref="StoredInfinityPartTranslator"/>).</summary>
    internal static T AsProviderValue<T>(T value) => value;

    /// <summary>The extreme. In SQL, the finite value of <paramref name="value"/>'s store type that <paramref name="extreme"/> stands for.</summary>
    internal static T Finite<T>(T value, T extreme) => extreme;

    /// <summary>The value, unchanged. In SQL, the value with a finite extreme read as the infinity it is stored as.</summary>
    internal static T AsStored<T>(T value) => value;

    /// <summary>The store's resolution for an answer, beyond the BCL's: the NodaTime satellite adds its types.</summary>
    private static readonly Dictionary<Type, Func<object, object>> StoreValues = new()
    {
        [typeof(TimeSpan)]       = value => new TimeSpan(((TimeSpan)value).Ticks / 10 * 10),
        [typeof(TimeOnly)]       = value => StoreTemporal.Truncate((TimeOnly)value),
        [typeof(DateTime)]       = value => StoreTemporal.Truncate((DateTime)value),
        [typeof(DateTimeOffset)] = value => StoreTemporal.Truncate((DateTimeOffset)value),
    };

    private static readonly Lock StoreValuesLock = new();

    /// <summary>Registers the store's resolution for an answer of <typeparamref name="T"/>.</summary>
    internal static void RegisterStoreValue<T>(Func<T, T> store)
    {
        lock (StoreValuesLock) StoreValues[typeof(T)] = value => store((T)value)!;
    }

    /// <summary><paramref name="query"/> with every part read from a value of this library answered as memory answers it.</summary>
    public static Expression Rewrite(Expression query) => new StoredInfinityPartRewriter().Visit(query);

    protected override Expression VisitMember(MemberExpression node)
        => Part(node) ?? base.VisitMember(node);

    protected override Expression VisitMethodCall(MethodCallExpression node)
        => Part(node) ?? base.VisitMethodCall(node);

    /// <summary><paramref name="node"/> rewritten when it reads a part of a value taken from one of the places; otherwise <see langword="null"/>.</summary>
    private Expression? Part(Expression node)
    {
        if (node.Type == typeof(void) || Source(node) is not { } value)
            return null;

        var visited   = Visit(value)!;
        var rewritten = Chain(node, value, Expression.Call(AsProviderValueMethod.MakeGenericMethod(value.Type), visited));
        if (!node.Type.IsValueType)
            return rewritten;

        if (StoredInfinity.For(value.Type) is { } extremes)
        {
            var constant = ConstantArguments(node, value);
            foreach (var extreme in new[] { extremes.Min, extremes.Max })
            {
                Expression arm;
                if (constant)
                {
                    if (Answer(node, value, extreme.Value) is not { } answer || IsExtreme(answer)) continue;
                    arm = Expression.Constant(answer, node.Type);
                }
                else if (extreme.Text is not null)
                {
                    var finite = Expression.Call(FiniteMethod.MakeGenericMethod(value.Type), visited, Expression.Constant(extreme.Value, value.Type));
                    arm = Chain(node, value, finite);
                }
                else continue;

                rewritten = Expression.Condition(Expression.Equal(visited, Expression.Constant(extreme.Value, value.Type)), arm, rewritten);
            }
        }

        return StoredInfinity.For(node.Type) is { } results && (results.Min.Exact || results.Max.Exact)
                   ? Expression.Call(AsStoredMethod.MakeGenericMethod(node.Type), rewritten)
                   : rewritten;
    }

    /// <summary>
    /// The value <paramref name="node"/> reads its part from, walking down properties and instance calls, when that value
    /// is taken from one of the places; <see langword="null"/> when it is not, or when <paramref name="node"/> is that value.
    /// </summary>
    private static Expression? Source(Expression node)
    {
        var current = node;
        while (true)
        {
            var inner = current switch
            {
                MemberExpression { Member: PropertyInfo { CanRead: true } property, Expression: { } owner }
                    when property.GetIndexParameters().Length == 0 => owner,
                // A comparison is not a part: its other operand may be an infinity too, which a finite stand-in is not.
                MethodCallExpression { Object: { } owner, Method.Name: not (nameof(Equals) or "CompareTo") } => owner,
                _                                                  => null
            };

            if (inner is null) return null;
            if (IsPlace(inner)) return inner;
            current = inner;
        }
    }

    /// <summary><paramref name="node"/> with <paramref name="value"/> replaced, and the arguments of its calls visited.</summary>
    private Expression Chain(Expression node, Expression value, Expression replacement)
        => node == value
               ? replacement
               : node switch
               {
                   MemberExpression member   => member.Update(Chain(member.Expression!, value, replacement)),
                   MethodCallExpression call => call.Update(Chain(call.Object!, value, replacement), call.Arguments.Select(a => Visit(a)!)),
                   _                         => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"'{node}' is not a part of '{value}'."))
               };

    private static bool ConstantArguments(Expression node, Expression value)
    {
        for (var current = node; current != value;)
        {
            switch (current)
            {
                case MemberExpression member:
                    current = member.Expression!;
                    break;
                case MethodCallExpression call:
                    if (!call.Arguments.All(a => a is ConstantExpression)) return false;
                    current = call.Object!;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="answer"/> is itself a value Npgsql stores as an infinity, which the server's infinity reads as.</summary>
    private static bool IsExtreme(object answer)
        => StoredInfinity.For(answer.GetType()) is { } extremes && (Equals(extremes.Min.Value, answer) || Equals(extremes.Max.Value, answer));

    /// <summary>
    /// Memory's answer for <paramref name="node"/> with <paramref name="value"/> at <paramref name="extreme"/>, at the
    /// store's resolution; <see langword="null"/> where memory throws.
    /// </summary>
    private static object? Answer(Expression node, Expression value, object extreme)
    {
        object? answer;
        try
        {
            var body = new Replacer(value, Expression.Constant(extreme, value.Type)).Visit(node)!;
            answer = Expression.Lambda<Func<object?>>(Expression.Convert(body, typeof(object))).Compile(preferInterpretation: true)();
        }
        catch (Exception)
        {
            // Memory throws at this extreme (DateOnly.MaxValue.AddDays(1)): there is no answer to give it.
            return null;
        }

        if (answer is null) return null;
        lock (StoreValuesLock)
            return StoreValues.TryGetValue(answer.GetType(), out var store) ? store(answer) : answer;
    }

    /// <summary>Whether <paramref name="value"/> is a value taken from one of the places.</summary>
    private static bool IsPlace(Expression value)
        => value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null
        && Unwrapped(value) is MethodCallExpression { Method: var method } call
        && (method.DeclaringType == typeof(RangeExtensions)
               && method.Name is nameof(RangeExtensions.LowerBound) or nameof(RangeExtensions.UpperBound) or nameof(RangeExtensions.Clamp)
            || call.Object is not null
               && method.Name is "LowerBound" or "UpperBound"
               && RangeTypeRegistry.TryGetBySetMember(method.DeclaringType, out _)
            || method.IsGenericMethod && method.GetGenericMethodDefinition() == SetElements.ElementMethod);

    /// <summary>
    /// The nullable bound behind <c>bound.Value</c>, <c>(T)bound</c> and <c>bound.GetValueOrDefault()</c>; otherwise
    /// <paramref name="value"/> itself.
    /// </summary>
    private static Expression Unwrapped(Expression value) => value switch
    {
        MemberExpression { Member.Name: nameof(Nullable<int>.Value), Expression: { } nullable } when IsNullable(nullable.Type) => nullable,
        UnaryExpression { NodeType: ExpressionType.Convert, Operand: { } nullable } when IsNullable(nullable.Type)          => nullable,
        MethodCallExpression { Method.Name: nameof(Nullable<int>.GetValueOrDefault), Object: { } nullable, Arguments.Count: 0 }
            when IsNullable(nullable.Type)                                                                                    => nullable,
        _                                                                                                                    => value
    };

    private static bool IsNullable(Type type) => Nullable.GetUnderlyingType(type) is not null;

    private sealed class Replacer(Expression original, Expression replacement) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == original ? replacement : base.Visit(node);
    }
}
