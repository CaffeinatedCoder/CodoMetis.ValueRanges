using System.Globalization;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// Finds an element type's <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> (#488), when it has one,
/// for the bridged set definitions: they are constrained to <see cref="IParsable{TSelf}"/> only, so the
/// <c>static abstract</c> call is made through <see cref="StoredRebuild{TElement,TValue}"/>, closed over
/// the element type when its definition is built.
/// </summary>
internal static class StoredRebuild
{
    /// <summary>
    /// The element's rebuild from a store primitive, through <paramref name="storedValue"/> to the primitive
    /// the family wraps, or <see langword="null"/> when <paramref name="elementType"/> does not implement
    /// <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> over <typeparamref name="TValue"/>.
    /// </summary>
    /// <returns>A <c>Func&lt;TPrimitive, TElement&gt;</c>, or <see langword="null"/>.</returns>
    internal static Delegate? For<TPrimitive, TValue>(Type elementType, Func<TPrimitive, TValue> storedValue)
    {
        // Looked up rather than closed: closing the interface over an element that does not implement it
        // violates its TSelf constraint and throws.
        var implements = elementType.GetInterfaces().Any(contract =>
            contract.IsGenericType
         && contract.GetGenericTypeDefinition() == typeof(IStoredValueRebuild<,>)
         && contract.GenericTypeArguments[0] == elementType
         && contract.GenericTypeArguments[1] == typeof(TValue));
        if (!implements) return null;

        return (Delegate)typeof(StoredRebuild<,>)
                        .MakeGenericType(elementType, typeof(TValue))
                        .GetMethod(nameof(StoredRebuild<,>.Composed))!
                        .MakeGenericMethod(typeof(TPrimitive))
                        .Invoke(null, [storedValue])!;
    }

    /// <summary>
    /// An element rebuilt from a store primitive, checked as the family's <c>ParseValue</c> checks one it
    /// parsed (#53): its text form, read back through the store primitive, must rebuild the same element.
    /// It refuses an element whose <c>ToString</c> writes something else than what it holds, which the
    /// column could not hold either.
    /// </summary>
    /// <exception cref="FormatException">The element does not round-trip, as a refused element text does.</exception>
    internal static TElement Checked<TElement, TPrimitive>(
        TPrimitive                 stored,
        Func<TPrimitive, TElement> fromStored,
        string?                    elementFormat,
        Func<string, TPrimitive>   parsePrimitive)
        where TElement : IEquatable<TElement>, IFormattable
    {
        var element = fromStored(stored);
        var text    = element.ToString(elementFormat, CultureInfo.InvariantCulture);

        string why;
        try
        {
            if (fromStored(parsePrimitive(text)).Equals(element)) return element;
            why = "reads back as a different element";
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidOperationException)
        {
            why = "cannot be read back";
        }

        throw new FormatException(
            $"The text form does not round-trip: '{typeof(TElement)}' rebuilt from the stored value formats as "
          + $"'{Excerpt(text)}', which {why}. Value set elements must format to exactly the backing "
          + "primitive's text form, and read it back as the same element.");
    }

    // Bounded, as the core's literal messages are (#623): the column may hold any text.
    private static string Excerpt(string text) => text.Length <= 64 ? text : string.Concat(text.AsSpan(0, 64), "…");
}

/// <summary>The <c>static abstract</c> call, closed over one element type.</summary>
internal static class StoredRebuild<TElement, TValue>
    where TElement : IStoredValueRebuild<TElement, TValue>
{
    /// <summary>A store primitive to the element, through the primitive the family wraps.</summary>
    public static Func<TPrimitive, TElement> Composed<TPrimitive>(Func<TPrimitive, TValue> storedValue)
        => primitive => TElement.FromStored(storedValue(primitive));
}
