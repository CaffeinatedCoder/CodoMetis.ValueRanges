using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>
/// The overload list of the package, held against the range and range set types the two libraries
/// export (#540): one <c>Overlaps</c> per type on each of SchemaKit's three places an exclusion element is
/// written, and each one the element <c>WithUncheckedOperator(…, "&amp;&amp;")</c> builds.
/// </summary>
/// <remarks>
/// Every type is discovered by reflection, so a fourteenth range type fails here until its two overloads
/// exist on each receiver. The constraint on a live server is held in the integration project
/// (<c>SchemaKitOverlapsSweepTests</c>, <c>SchemaKitCrossTests</c>).
/// </remarks>
[TestClass]
public class ValueRangesOverlapsSurfaceTests
{
    private static readonly Type[] Receivers = [typeof(PgSchema<>), typeof(ExclusionDraft<>), typeof(ExclusionElements<>)];

    private static readonly Assembly[] Libraries = [typeof(DateRange).Assembly, typeof(LocalDateRange).Assembly];

    /// <summary>Every range union: an abstract type that is its own <c>IRangeFactory&lt;TRange, T&gt;</c>.</summary>
    internal static IReadOnlyList<Type> RangeTypes { get; } =
    [
        .. Libraries.SelectMany(assembly => assembly.GetExportedTypes())
                    .Where(type => type.IsAbstract && type.IsClass && !type.IsGenericTypeDefinition
                                && type.GetInterfaces().Any(i => i.IsGenericType
                                                              && i.GetGenericTypeDefinition() == typeof(IRangeFactory<,>)
                                                              && i.GenericTypeArguments[0] == type))
                    .OrderBy(type => type.Name, StringComparer.Ordinal)
    ];

    /// <summary>Every range set type: a concrete type that is its own <c>IRangeSetOperations&lt;TSet&gt;</c>.</summary>
    internal static IReadOnlyList<Type> RangeSetTypes { get; } =
    [
        .. Libraries.SelectMany(assembly => assembly.GetExportedTypes())
                    .Where(type => type.IsClass && !type.IsAbstract && !type.IsGenericTypeDefinition
                                && type.GetInterfaces().Any(i => i.IsGenericType
                                                              && i.GetGenericTypeDefinition() == typeof(IRangeSetOperations<>)
                                                              && i.GenericTypeArguments[0] == type))
                    .OrderBy(type => type.Name, StringComparer.Ordinal)
    ];

    private static IEnumerable<MethodInfo> OverloadsOf(Type receiver)
        => typeof(PgSchemaOverlaps).Assembly.GetExportedTypes()
                                   .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                                   .Where(method => method.Name == "Overlaps"
                                                 && method.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == receiver);

    /// <summary>The <c>X</c> of an overload's <c>Expression&lt;Func&lt;TEntity, X&gt;&gt;</c>.</summary>
    private static Type OperandOf(MethodInfo overload)
        => overload.GetParameters()[1].ParameterType.GenericTypeArguments[0].GenericTypeArguments[1];

    [TestMethod]
    public void TheDiscovery_FindsEveryRangeAndRangeSetType()
    {
        // Floors, so the sweep below cannot pass over an empty list: nine core types and four NodaTime ones as of 11.0.0.
        Assert.IsGreaterThanOrEqualTo(13, RangeTypes.Count, string.Join(", ", RangeTypes.Select(type => type.Name)));
        Assert.IsGreaterThanOrEqualTo(13, RangeSetTypes.Count, string.Join(", ", RangeSetTypes.Select(type => type.Name)));
        CollectionAssert.Contains(RangeTypes.ToList(), typeof(LocalDateRange));
        CollectionAssert.Contains(RangeSetTypes.ToList(), typeof(DateRangeSet));
    }

    [TestMethod]
    public void EachReceiver_HasOneOverload_PerRangeAndRangeSetType_AndNoOther()
    {
        var expected = RangeTypes.Concat(RangeSetTypes).Select(type => type.FullName!).Order(StringComparer.Ordinal).ToList();

        foreach (var receiver in Receivers)
        {
            var operands = OverloadsOf(receiver).Select(overload => OperandOf(overload).FullName!).Order(StringComparer.Ordinal).ToList();
            CollectionAssert.AreEqual(expected, operands,
                $"{receiver.Name}: expected one Overlaps per type.{Environment.NewLine}Missing: "
              + string.Join(", ", expected.Except(operands)) + $"{Environment.NewLine}Unexpected or doubled: "
              + string.Join(", ", operands.GroupBy(o => o).Where(g => g.Count() > 1 || !expected.Contains(g.Key)).Select(g => g.Key)));
        }
    }

    [TestMethod]
    public void EachOverload_BuildsTheElement_WithUncheckedOperatorBuildsForOverlaps()
    {
        var failures = new List<string>();

        foreach (var receiver in Receivers)
        foreach (var overload in OverloadsOf(receiver))
        {
            var operand = OperandOf(overload);
            var entity  = typeof(Holder<>).MakeGenericType(operand);
            var target  = Receiver(receiver, entity);
            var key     = PropertyLambda(entity, nameof(Holder<int>.Value));

            var typedList = Elements(overload.MakeGenericMethod(entity).Invoke(null, [target, key])!);
            var viaUnchecked = Elements(target.GetType().GetMethod("WithUncheckedOperator")!.MakeGenericMethod(operand).Invoke(target, [key, "&&"])!);

            if (!typedList.SequenceEqual(viaUnchecked))
                failures.Add($"{receiver.Name}.Overlaps({operand.Name}): [{string.Join(", ", typedList)}] where WithUncheckedOperator gives [{string.Join(", ", viaUnchecked)}]");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void ANullReceiver_IsRefused_ByName()
    {
        Expression<Func<Holder<DateRange>, DateRange?>> period = holder => holder.Value;

        Assert.AreEqual("draft", Assert.ThrowsExactly<ArgumentNullException>(() => ((ExclusionDraft<Holder<DateRange>>)null!).Overlaps(period)).ParamName);
        Assert.AreEqual("elements", Assert.ThrowsExactly<ArgumentNullException>(() => ((ExclusionElements<Holder<DateRange>>)null!).Overlaps(period)).ParamName);
    }

    /// <summary>A starting point of each kind for <paramref name="entity"/>, built through SchemaKit's own API.</summary>
    private static object Receiver(Type receiver, Type entity)
    {
        var pg = Activator.CreateInstance(typeof(PgSchema<>).MakeGenericType(entity))!;
        if (receiver == typeof(PgSchema<>)) return pg;

        var id    = PropertyLambda(entity, nameof(Holder<int>.Id));
        var draft = pg.GetType().GetMethod(nameof(PgSchema<object>.Equal))!.MakeGenericMethod(typeof(int)).Invoke(pg, [id])!;
        if (receiver == typeof(ExclusionDraft<>)) return draft;

        // Elements already: the id compared by another operator than `=`.
        return draft.GetType().GetMethod("WithUncheckedOperator")!.MakeGenericMethod(typeof(int)).Invoke(draft, [id, "<>"])!;
    }

    private static LambdaExpression PropertyLambda(Type entity, string property)
    {
        var parameter = Expression.Parameter(entity, "x");
        return Expression.Lambda(Expression.Property(parameter, property), parameter);
    }

    private static IReadOnlyList<ExclusionElement> Elements(object elements)
        => [.. (IEnumerable<ExclusionElement>)elements.GetType().GetProperty("Elements")!.GetValue(elements)!];

    public sealed class Holder<T>
    {
        public int Id { get; set; }

        public T Value { get; set; } = default!;
    }
}
