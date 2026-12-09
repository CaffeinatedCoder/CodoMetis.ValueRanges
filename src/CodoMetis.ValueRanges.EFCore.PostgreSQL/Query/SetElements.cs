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

    /// <summary><see cref="Count{TSet}"/> as a <see cref="long"/>: <c>LongCount</c>, which reads <c>count(*)</c> as the <c>bigint</c> it is (#739).</summary>
    public static long LongCount<TSet>(TSet set, int depth, bool predicate) => throw Untranslated();

    /// <summary>The element of the set at <paramref name="depth"/> that the enclosing question is asked of.</summary>
    public static T Element<TSet, T>(int depth) => throw Untranslated();

    /// <summary>The values of <paramref name="range"/>, <c>range.Values()</c>, as a set a question can be asked of (#651).</summary>
    public static SeriesOf<TRange, T> Series<TRange, T>(TRange range) => throw Untranslated();

    /// <summary>The values of <paramref name="range"/>, <paramref name="step"/> apart: <c>range.Values(step)</c> (#651).</summary>
    public static SeriesOf<TRange, T> SteppedSeries<TRange, T, TStep>(TRange range, TStep step) => throw Untranslated();

    /// <summary>The pieces of <paramref name="range"/>, <paramref name="step"/> apart: <c>range.Split(step)</c> (#652).</summary>
    public static PiecesOf<TRange> Pieces<TRange, TStep>(TRange range, TStep step) => throw Untranslated();

    internal static readonly MethodInfo PiecesMethod        = typeof(SetElements).GetMethod(nameof(Pieces))!;
    internal static readonly MethodInfo SeriesMethod        = typeof(SetElements).GetMethod(nameof(Series))!;
    internal static readonly MethodInfo SteppedSeriesMethod = typeof(SetElements).GetMethod(nameof(SteppedSeries))!;

    internal static readonly MethodInfo ExistsMethod  = typeof(SetElements).GetMethod(nameof(Exists))!;
    internal static readonly MethodInfo NoneMethod    = typeof(SetElements).GetMethod(nameof(None))!;
    internal static readonly MethodInfo CountMethod   = typeof(SetElements).GetMethod(nameof(Count))!;
    internal static readonly MethodInfo LongCountMethod = typeof(SetElements).GetMethod(nameof(LongCount))!;
    internal static readonly MethodInfo ElementMethod = typeof(SetElements).GetMethod(nameof(Element))!;

    /// <summary>The marker for the element of a set of type <paramref name="setType"/> at <paramref name="depth"/>.</summary>
    public static MethodCallExpression ElementOf(Type setType, Type elementType, int depth)
        => Expression.Call(ElementMethod.MakeGenericMethod(setType, elementType), Expression.Constant(depth));

    internal static InvalidOperationException Untranslated() => new(UntranslatedMessage);

    internal const string UntranslatedMessage =
        "A question asked of a set's elements in a query (Any, All or Count over a value set's Values, a range set, "
             + "a range's Values() or its Split(step)) could not be translated to SQL. To ask it in memory, select the set itself and ask "
             + "the question once the rows are loaded, after AsEnumerable() or ToList(): EF Core cannot run a lambda in memory "
             + "inside a query.";
}

/// <summary>
/// The type of a range's values as a question's set (#651): it names the range type, from which the element's
/// mapping and the series are found, and is never instantiated.
/// </summary>
internal sealed class SeriesOf<TRange, T>
{
    private SeriesOf() { }

    /// <summary>
    /// What EF Core calls when it runs an untranslated question in memory: it reads the range column and converts it
    /// to the set's type. Without it EF Core failed to compile the query with "No coercion operator" (#729).
    /// </summary>
    public static explicit operator SeriesOf<TRange, T>(TRange range) => throw SetElements.Untranslated();
}

/// <summary>
/// The type of a range's pieces as a question's set (#652): it names the range type, which is also the element's,
/// and is never instantiated.
/// </summary>
internal sealed class PiecesOf<TRange>
{
    private PiecesOf() { }

    /// <inheritdoc cref="SeriesOf{TRange, T}.op_Explicit"/>
    public static explicit operator PiecesOf<TRange>(TRange range) => throw SetElements.Untranslated();
}
