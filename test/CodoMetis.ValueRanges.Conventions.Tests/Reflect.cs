using System.Reflection;
using System.Runtime.ExceptionServices;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// Calls a generic test helper closed over a discovered type pair.
/// </summary>
/// <remarks>
/// The discovery-driven suites here close a generic method over each set type they find, which
/// means reflection, which means a failed assertion arrives wrapped in a
/// <see cref="TargetInvocationException"/> — the message survives but the reader has to dig past a
/// frame that says nothing. Rethrowing the inner exception with its stack intact puts the assertion
/// back on the surface where a non-reflective test would have it.
/// </remarks>
internal static class Reflect
{
    internal static void InvokeGeneric(Type host, string method, params Type[] typeArguments) =>
        InvokeGeneric<object?>(host, method, typeArguments);

    internal static TResult InvokeGeneric<TResult>(Type host, string method, params Type[] typeArguments) =>
        InvokeGeneric<TResult>(host, method, typeArguments, null);

    internal static TResult InvokeGeneric<TResult>(Type host, string method, Type[] typeArguments, params object?[]? arguments)
    {
        try
        {
            var definition = host.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!;

            return (TResult)definition.MakeGenericMethod(WithSetType(definition, typeArguments))
                                      .Invoke(null, arguments)!;
        }
        catch (TargetInvocationException wrapped) when (wrapped.InnerException is { } actual)
        {
            ExceptionDispatchInfo.Capture(actual).Throw();
            throw;
        }
    }

    /// <summary>
    /// The type arguments a helper over a range needs, when it also builds the range's set.
    /// </summary>
    /// <remarks>
    /// The sweeps discover (range, element) pairs. A helper that builds sets is declared
    /// <c>&lt;TRange, T, TSet&gt;</c>, since a range set type is not generic over its range (#275);
    /// its set type follows from the range (<see cref="RangeProbes.SetTypeOf"/>), so it is added here
    /// and a sweep keeps passing the pair it discovered.
    /// </remarks>
    private static Type[] WithSetType(MethodInfo definition, Type[] typeArguments) =>
        definition.GetGenericArguments() is [.., { Name: "TSet" }] parameters && parameters.Length == typeArguments.Length + 1
            ? [.. typeArguments, RangeProbes.SetTypeOf(typeArguments[0])]
            : typeArguments;
}
