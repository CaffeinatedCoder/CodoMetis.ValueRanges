namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// An element type that can be rebuilt from its stored primitive without its rules: for values the
/// application itself already stored, never for input.
/// </summary>
/// <remarks>
/// <para>
/// A wrapper value set (<c>StringSet&lt;PermissionKey&gt;</c>, <c>Int32Set&lt;OrderId&gt;</c>, …) reads
/// each element of an array column through the element's <c>Parse</c>, which applies its rules. Tighten a
/// rule after rows were written, and every row holding an older element stops loading. An element type
/// that implements this interface is rebuilt through <see cref="FromStored"/> instead, wherever the
/// EF Core package rebuilds a stored value: the read of an array column, the write's check that the
/// element reads back as itself, and a bound element (<c>set.Contains(element)</c> in a query).
/// </para>
/// <para>
/// Text output uses it too (#1115): <c>ToString()</c>, the array literal and JSON check that an element's
/// text reads back as the same element, and for such an element they read it back through the family's
/// grammar and <see cref="FromStored"/>. So a set holding an element today's <c>Parse</c> refuses is still
/// written, and can be shown where it is repaired. The same set's <c>Parse</c> refuses that text.
/// </para>
/// <para>
/// Everything that is input keeps <c>Parse</c>: the array literal, <c>Parse</c> and <c>TryParse</c> on a
/// set, a JSON body, and a set inside a JSON column, which shares its reader with request bodies and
/// cannot tell them apart.
/// </para>
/// <para>
/// <typeparamref name="TPrimitive"/> is the primitive the set family wraps: <see cref="string"/> for
/// <c>StringSet&lt;T&gt;</c>, <see cref="int"/> for <c>Int32Set&lt;T&gt;</c>, <see cref="DateOnly"/> for
/// <c>DateSet&lt;T&gt;</c>, <c>YearMonth</c> for <c>YearMonthSet&lt;T&gt;</c>. An element that implements
/// it over another primitive is read through <c>Parse</c>, as one that does not implement it.
/// </para>
/// </remarks>
/// <typeparam name="TSelf">The element type.</typeparam>
/// <typeparam name="TPrimitive">The primitive the element wraps, as its set family stores it.</typeparam>
public interface IStoredValueRebuild<TSelf, TPrimitive> : IStoredValueRebuilder<TSelf, TPrimitive>
    where TSelf : IStoredValueRebuild<TSelf, TPrimitive>
{
    /// <summary>
    /// The element that holds <paramref name="stored"/>, built without the rules <c>Parse</c> applies.
    /// </summary>
    /// <param name="stored">A primitive this application stored as an element.</param>
    /// <returns>The element, as it was when it was stored.</returns>
    static abstract TSelf FromStored(TPrimitive stored);

    /// <inheritdoc />
    TSelf IStoredValueRebuilder<TSelf, TPrimitive>.InvokeFromStored(TPrimitive stored) => TSelf.FromStored(stored);
}

/// <summary>
/// How a wrapper value set reaches an element type's <see cref="IStoredValueRebuild{TSelf,TPrimitive}.FromStored"/>.
/// Implement <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/>, which implements this interface for you.
/// </summary>
/// <remarks>
/// A <c>static abstract</c> member is called through a type parameter constrained to its interface, and the
/// wrapper sets constrain their element on BCL interfaces only. So the set asks an element whether it is one
/// of these, and rebuilds through it, with no reflection and nothing to register, which holds under Native
/// AOT and trimming (#1115). Do not implement this interface or its member on your type: a method of your own
/// with this name and signature would be called in place of <c>FromStored</c>.
/// </remarks>
/// <typeparam name="TSelf">The element type.</typeparam>
/// <typeparam name="TPrimitive">The primitive the element wraps, as its set family stores it.</typeparam>
public interface IStoredValueRebuilder<TSelf, TPrimitive>
{
    /// <summary>The element that holds <paramref name="stored"/>: <see cref="IStoredValueRebuild{TSelf,TPrimitive}.FromStored"/>.</summary>
    /// <param name="stored">A primitive this application stored as an element.</param>
    /// <returns>The element, as it was when it was stored.</returns>
    TSelf InvokeFromStored(TPrimitive stored);
}
