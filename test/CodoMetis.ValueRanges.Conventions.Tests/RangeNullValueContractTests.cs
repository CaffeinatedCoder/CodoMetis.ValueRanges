using System.Reflection;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// A member that returns a range or a range set refuses a <see langword="null"/> range or set on
/// either side with <see cref="ArgumentNullException"/>, and a member that returns a bound or a value
/// answers <see langword="null"/> for a null range (#350, rule (c)).
/// </summary>
/// <remarks>
/// <para>
/// Before 11.0.0 a null range did one of three things here, and which one could depend on the operand
/// or on the shape of the other side: <c>Intersect(x)</c> answered <c>Empty</c>, <c>Gap(Empty)</c>
/// answered <c>Empty</c> and <c>Merge((,))</c> answered <c>(,)</c>; <c>Merge</c>, <c>Gap</c> and
/// <c>Except</c> threw <see cref="NullReferenceException"/> for most operands; and
/// <c>Intersect(null)</c> answered <c>Empty</c> for a bounded range and threw for <c>(,)</c>. In a
/// query the same call over a NULL column is NULL, so each answer disagreed with the database on the
/// NULL rows. A range that is not there has no intersection, gap or union to return, so the call is
/// refused, and the exception names the parameter.
/// </para>
/// <para>
/// <c>LowerBound()</c>, <c>UpperBound()</c> and <c>Clamp(value)</c> return a nullable value, and a
/// NULL column gives NULL for each in a query, so a null range gives <see langword="null"/>.
/// </para>
/// <para>
/// Every public member of <see cref="RangeExtensions"/> that is not a Boolean predicate, and every
/// instance member and operator of a range set that takes a range or a set and returns a set, is
/// discovered, for
/// every range type of both libraries. A member added later is covered with no edit here, and one
/// whose return type is neither kind fails until this test says what it does. The predicates are
/// <see cref="RangeNullPredicateContractTests"/>'; a range set member called on a null set throws as
/// any instance member does.
/// </para>
/// </remarks>
[TestClass]
public sealed class RangeNullValueContractTests
{
    [TestMethod]
    public void EveryValueProducingMember_RefusesANullRangeOrSet_AndEveryBoundIsNull()
    {
        var failures = new List<string>();
        var calls    = 0;

        foreach (var (rangeType, elementType) in RangeProbes.AllRangeTypes())
        {
            var (typeFailures, typeCalls) = Reflect.InvokeGeneric<(List<string>, int)>(
                typeof(RangeNullValueContractTests), nameof(NullAnswers), rangeType, elementType);
            failures.AddRange(typeFailures);
            calls += typeCalls;
        }

        // Thirteen range types; five range members, seven set members and six operators each, called several times.
        Assert.IsGreaterThanOrEqualTo(1500, calls, $"Only {calls} calls were made; discovery stopped matching.");
        Assert.AreEqual(0, failures.Count,
                        $"{failures.Count} calls with a null range or set did not do what the rule says:\n"
                      + string.Join("\n", failures.Take(60))
                      + (failures.Count > 60 ? $"\n… and {failures.Count - 60} more" : ""));
    }

    private static (List<string> Failures, int Calls) NullAnswers<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var shapes   = RangeProbes.Shapes<TRange, T>();
        var finite   = shapes[2];
        TSet[] sets = [TSet.Empty, TSet.From(finite), TSet.Infinite];
        var element  = (T)RangeProbes.Bounds[typeof(T)].Low;
        var failures = new List<string>();
        var calls    = 0;
        var name     = typeof(TRange).Name;

        object[] Probes(Type parameter) =>
            parameter == typeof(T)                                                 ? [element]
          : parameter == typeof(TSet) || parameter == typeof(IRangeSet<TRange, T>) ? [.. sets]
          :                                                                          [.. shapes];

        string Answer(Func<object?> invoke)
        {
            calls++;
            try
            {
                return invoke() is { } value ? $"returns {value}" : "returns null";
            }
            catch (TargetInvocationException e)
            {
                return e.InnerException is ArgumentNullException missing
                           ? $"throws ArgumentNullException({missing.ParamName})"
                           : $"throws {e.InnerException!.GetType().Name}";
            }
        }

        void Expect(string call, string expected, Func<object?> invoke)
        {
            var answer = Answer(invoke);
            if (answer != expected) failures.Add($"  {call}: {answer}, expected: {expected}");
        }

        foreach (var method in typeof(RangeExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
                                                       .Where(method => method.ReturnType != typeof(bool)))
        {
            var closed = method.GetGenericArguments().Length switch
            {
                1 => method.MakeGenericMethod(typeof(T)),
                2 => method.MakeGenericMethod(typeof(TRange), typeof(T)),
                3 => method.MakeGenericMethod(typeof(TRange), typeof(T), typeof(TSet)),
                _ => null
            };
            if (closed is null || !closed.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(TRange)))
            {
                failures.Add($"  {method.Name} on {name}: the test cannot close it over a range type.");
                continue;
            }

            var parameters = closed.GetParameters();
            var receiver   = parameters[0].Name;

            // A bound or a value: null for a null range, as NULL is for a NULL column.
            if (Nullable.GetUnderlyingType(closed.ReturnType) is not null)
            {
                if (parameters.Length == 1)
                    Expect($"null.{method.Name}() on {name}", "returns null", () => closed.Invoke(null, [null]));
                else
                    foreach (var probe in Probes(parameters[1].ParameterType))
                        Expect($"null.{method.Name}({probe}) on {name}", "returns null", () => closed.Invoke(null, [null, probe]));
                continue;
            }

            // A range or a set: refused, naming the parameter that is null (the first one when both are).
            if (closed.ReturnType != typeof(TRange) && closed.ReturnType != typeof(TSet) || parameters.Length != 2)
            {
                failures.Add($"  {method.Name} on {name} returns {closed.ReturnType.Name}: say here what it does for a null range.");
                continue;
            }

            var operand = parameters[1];
            foreach (var probe in Probes(operand.ParameterType))
                Expect($"null.{method.Name}({probe}) on {name}", $"throws ArgumentNullException({receiver})", () => closed.Invoke(null, [null, probe]));
            foreach (var shape in shapes)
                Expect($"{shape}.{method.Name}(null) on {name}", $"throws ArgumentNullException({operand.Name})", () => closed.Invoke(null, [shape, null]));
            Expect($"null.{method.Name}(null) on {name}", $"throws ArgumentNullException({receiver})", () => closed.Invoke(null, [null, null]));
        }

        // The set's own members that take a range or a set and return a set.
        foreach (var method in typeof(TSet).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                           .Where(method => method.ReturnType == typeof(TSet)
                                                         && method.GetParameters() is [{ ParameterType.IsValueType: false }]))
        {
            var operand = method.GetParameters()[0];
            foreach (var set in sets)
                Expect($"{set}.{method.Name}(null {operand.ParameterType.Name}) on {typeof(TSet).Name}",
                       $"throws ArgumentNullException({operand.Name})", () => method.Invoke(set, [null]));
        }

        // The set's operators, which are static: either side can be null, and the first null is named.
        foreach (var method in typeof(TSet).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                                           .Where(method => method.IsSpecialName && method.Name.StartsWith("op_", StringComparison.Ordinal)
                                                         && method.ReturnType == typeof(TSet)
                                                         && method.GetParameters() is [{ ParameterType.IsValueType: false }, { ParameterType.IsValueType: false }]))
        {
            var (left, right) = (method.GetParameters()[0], method.GetParameters()[1]);
            var shown         = $"{method.Name}({left.ParameterType.Name}, {right.ParameterType.Name}) on {typeof(TSet).Name}";

            foreach (var probe in Probes(right.ParameterType))
                Expect($"{shown}: null, {probe}", $"throws ArgumentNullException({left.Name})", () => method.Invoke(null, [null, probe]));
            foreach (var set in sets)
                Expect($"{shown}: {set}, null", $"throws ArgumentNullException({right.Name})", () => method.Invoke(null, [set, null]));
            Expect($"{shown}: null, null", $"throws ArgumentNullException({left.Name})", () => method.Invoke(null, [null, null]));
        }

        return (failures, calls);
    }
}
