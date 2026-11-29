using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>Argument checks that fit inside an expression.</summary>
internal static class Argument
{
    /// <summary>
    /// <paramref name="value"/>, or <see cref="ArgumentNullException"/> naming the argument it was
    /// passed as: the guard of the members that return a range or a range set (#350).
    /// </summary>
    internal static T NotNull<T>([NotNull] T? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(value, name);
        return value;
    }
}
