using System.Linq.Expressions;
using System.Reflection;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;

/// <summary>
/// The calls <see cref="SetElementQueryRewriter"/> writes for a question asked of a set's elements (#95):
/// the question's lambda inlined, with its parameter replaced by <see cref="Element{TSet,T}"/>. They exist
/// only to be translated: <see cref="SetElementTranslator"/> makes each a placeholder, and
/// <see cref="SetElementSubquery"/> builds the subquery over <c>unnest</c> once EF Core's alias pass has run.
/// </summary>
/// <remarks>
/// A lambda cannot be handed to a method translator, which receives every argument as SQL. Inlined, the
/// body is an ordinary <see cref="bool"/> argument, which EF Core translates with every translator it has,
/// and the element is a column the expander names. None of them can run in memory: evaluated by EF Core
/// as part of a final projection, each throws, naming what to write instead.
/// </remarks>
internal static class SetElements
{
    /// <summary>Whether an element of <paramref name="set"/> satisfies <paramref name="predicate"/>.</summary>
    public static bool Exists<TSet>(TSet set, int depth, bool predicate) => throw Untranslated();

    /// <summary>Whether no element of <paramref name="set"/> satisfies <paramref name="predicate"/>: <c>All</c>, with its predicate negated.</summary>
    public static bool None<TSet>(TSet set, int depth, bool predicate) => throw Untranslated();

    /// <summary>How many elements of <paramref name="set"/> satisfy <paramref name="predicate"/>.</summary>
    public static int Count<TSet>(TSet set, int depth, bool predicate) => throw Untranslated();

    /// <summary>The element of the set at <paramref name="depth"/> that the enclosing question is asked of.</summary>
    public static T Element<TSet, T>(int depth) => throw Untranslated();

    internal static readonly MethodInfo ExistsMethod  = typeof(SetElements).GetMethod(nameof(Exists))!;
    internal static readonly MethodInfo NoneMethod    = typeof(SetElements).GetMethod(nameof(None))!;
    internal static readonly MethodInfo CountMethod   = typeof(SetElements).GetMethod(nameof(Count))!;
    internal static readonly MethodInfo ElementMethod = typeof(SetElements).GetMethod(nameof(Element))!;

    /// <summary>The marker for the element of a set of type <paramref name="setType"/> at <paramref name="depth"/>.</summary>
    public static MethodCallExpression ElementOf(Type setType, Type elementType, int depth)
        => Expression.Call(ElementMethod.MakeGenericMethod(setType, elementType), Expression.Constant(depth));

    private static InvalidOperationException Untranslated() => new(UntranslatedMessage);

    internal const string UntranslatedMessage =
        "A question asked of a set's elements in a query (Any, All or Count over a value set's Values) "
             + "could not be translated to SQL. To run it in memory, load the set first, or write "
             + "Values.ToArray() before the operator.";
}
