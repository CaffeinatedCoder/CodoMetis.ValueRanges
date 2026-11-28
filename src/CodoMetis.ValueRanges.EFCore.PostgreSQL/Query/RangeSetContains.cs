using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The three <c>Contains</c> overloads of a range set as static calls, which is the form a
/// query holds them in from the moment <see cref="ValueRangesQueryExpressionInterceptor"/> has seen it.
/// </summary>
/// <remarks>
/// <para>
/// A range set is an <see cref="IReadOnlyList{T}"/> of its ranges. From EF Core
/// 11 on (and an EF Core 10 patch carrying dotnet/efcore#37081), a method named <c>Contains</c> on any
/// <see cref="IReadOnlyCollection{T}"/> is rewritten by EF Core, before translation, into
/// <c>Queryable.Contains</c> over the collection's <em>element</em> type — <c>TRange</c> — so
/// <c>set.Contains(value)</c> and <c>set.Contains(otherSet)</c>, whose operand is not a range, failed
/// inside EF Core with an <see cref="ArgumentException"/> (#287). The rewrite looks at the method's
/// declaring type, so the same call on a type that is not a collection is left alone: the interceptor
/// turns the instance call into the matching method here, and
/// <see cref="ValueRangesMethodCallTranslator"/> translates both forms to <c>@&gt;</c>.
/// </para>
/// <para>
/// Each method is the instance method it stands for, so a query that is evaluated on the client — a
/// captured set and a captured value — answers as the set does.
/// </para>
/// </remarks>
internal static class RangeSetContains
{
    /// <summary><see cref="IRangeSet{TRange,T}.Contains(T)"/>.</summary>
    public static bool Value<TSet, TRange, T>(TSet set, T value)
        where TSet : IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.Contains(value);

    /// <summary><see cref="IRangeSet{TRange,T}.Contains(IRange{T})"/>.</summary>
    public static bool Range<TSet, TRange, T>(TSet set, IRange<T> range)
        where TSet : IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.Contains(range);

    /// <summary><see cref="IRangeSetOperations{TSet}.Contains(TSet)"/>.</summary>
    public static bool Set<TSet, TRange, T>(TSet set, TSet other)
        where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.Contains(other);

    private static readonly MethodInfo ValueMethod = typeof(RangeSetContains).GetMethod(nameof(Value))!;
    private static readonly MethodInfo RangeMethod = typeof(RangeSetContains).GetMethod(nameof(Range))!;
    private static readonly MethodInfo SetMethod   = typeof(RangeSetContains).GetMethod(nameof(Set))!;

    /// <summary>
    /// The static form of a range set's <c>Contains</c> instance method, closed over the set, its range
    /// and its element type, or <see langword="null"/> for any other method.
    /// </summary>
    /// <remarks>
    /// The set is found through <see cref="RangeTypeRegistry"/> by the type that declares the method: a
    /// set type, or a set interface closed over one, which is how code generic over the set calls it.
    /// Each overload is matched by its operand type: the set, <c>IRange&lt;T&gt;</c> or <c>T</c>. Any other
    /// one-argument <c>Contains</c> has no static form here and is refused with <see cref="MissingArm"/>,
    /// naming it. Handed to the value form, as it was before #320, it failed in <c>Expression.Call</c> with an
    /// <see cref="ArgumentException"/> that named neither the overload nor the missing arm.
    /// </remarks>
    public static MethodInfo? Equivalent(MethodInfo instanceMethod)
    {
        if (instanceMethod is not { Name: nameof(IRangeSet<,>.Contains), IsStatic: false }
         || !RangeTypeRegistry.TryGetBySetMember(instanceMethod.DeclaringType, out var definition)
         || instanceMethod.GetParameters() is not [{ ParameterType: var operand }])
            return null;

        var set     = definition.RangeSetClrType;
        var element = definition.ElementClrType;

        var open = operand == set                                     ? SetMethod
                 : operand == typeof(IRange<>).MakeGenericType(element) ? RangeMethod
                 : operand == element                                   ? ValueMethod
                                                                        : throw MissingArm.For(instanceMethod, operand);

        return open.MakeGenericMethod(set, definition.RangeClrType, element);
    }
}
