using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// Every range type has exactly one range set type of its own, wired the way the family is: named
/// after its range, naming its own closed converters, and building a collection expression through
/// its own <c>From</c> (#275).
/// </summary>
/// <remarks>
/// <para>
/// Until 11.0.0 the sets were one generic type, <c>RangeSet&lt;TRange, T&gt;</c>, and none of this
/// could differ between two of them. Since then there are thirteen hand-written classes, and the
/// compiler holds only part of what makes them one family: a set type whose range, element or own
/// name does not fit the interfaces does not compile. What it does not hold is checked here, for
/// every range type the two libraries export, so a fourteenth is covered with no edit:
/// </para>
/// <list type="bullet">
///   <item>a range type that names no set type, or two that name the same one;</item>
///   <item>a set type not named <c>&lt;Range&gt;Set</c>, which is what the rename in
///   <c>docs/migration.md</c> and every reader rely on;</item>
///   <item>a set type that names <see cref="RangeJsonConverterFactory"/> or
///   <see cref="LiteralTypeConverter"/> instead of a converter closed over itself. Those two look the
///   converter up in a registration only a generic type makes, so the set would fail to serialize, and
///   under Native AOT a closed converter is what compiles it with the type;</item>
///   <item>a set type without a <c>[CollectionBuilder]</c> naming its own <c>From</c>, which a
///   collection expression needs and only code that writes one for that type would notice;</item>
///   <item>the two distinguished sets not being single instances, or an operation that changes
///   nothing handing back a copy.</item>
/// </list>
/// <para>
/// What a set <em>answers</em> is held elsewhere: <c>RangeSetLiftParityTests</c> and the small-model
/// oracles for the algebra, <c>CloneDivergenceTests</c> for a sibling that forwards differently.
/// </para>
/// </remarks>
[TestClass]
public sealed class RangeSetFamilyContractTests
{
    // Nine in the core library and four in the NodaTime one, as of 11.0.0. A floor: a new range type
    // raises the count and is checked like the rest.
    private const int KnownRangeSetTypes = 13;

    [TestMethod]
    public void EveryRangeType_NamesItsOwnRangeSetType()
    {
        var problems = new List<string>();
        var sets     = new Dictionary<Type, Type>();

        foreach (var (range, element) in RangeProbes.AllRangeTypes())
        {
            var producers = range.GetInterfaces()
                                 .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRangeSetProducer<,,>))
                                 .ToList();
            if (producers.Count != 1)
            {
                problems.Add($"{range.Name} implements IRangeSetProducer {producers.Count} times; a range type names exactly one set type.");
                continue;
            }

            var arguments = producers[0].GetGenericArguments();
            var set       = arguments[2];

            if (arguments[0] != range || arguments[1] != element)
                problems.Add($"{range.Name} names its set as a producer of {arguments[0].Name} over {arguments[1].Name}.");

            if (set.Name != range.Name + "Set")
                problems.Add($"{range.Name}'s set type is named {set.Name}, not {range.Name}Set.");

            if (set is not { IsSealed: true, IsGenericType: false, IsPublic: true })
                problems.Add($"{set.Name} must be a public, sealed, non-generic class.");

            if (set.Namespace != range.Namespace || set.Assembly != range.Assembly)
                problems.Add($"{set.Name} is not declared beside {range.Name}, in its namespace and assembly.");

            if (!typeof(IRangeSet<,>).MakeGenericType(range, element).IsAssignableFrom(set))
                problems.Add($"{set.Name} does not implement IRangeSet<{range.Name}, {element.Name}>.");

            if (!typeof(IRangeSetFactory<,,>).MakeGenericType(set, range, element).IsAssignableFrom(set))
                problems.Add($"{set.Name} does not implement IRangeSetFactory<{set.Name}, {range.Name}, {element.Name}>.");

            if (!sets.TryAdd(set, range))
                problems.Add($"{set.Name} is the set type of both {sets[set].Name} and {range.Name}.");
        }

        Assert.IsGreaterThanOrEqualTo(KnownRangeSetTypes, sets.Count,
                                      $"Only {sets.Count} range set types were discovered ({string.Join(", ", sets.Keys.Select(s => s.Name))}), "
                                    + "so this test covered fewer than the libraries ship.");

        // The other direction: an exported set type no range names would be unreachable from Union,
        // Except and the EF Core registrations, which all start from the range.
        foreach (var orphan in sets.Values.Select(range => range.Assembly).Distinct()
                                   .SelectMany(assembly => assembly.GetExportedTypes())
                                   .Where(type => RangeProbes.IsRangeSet(type) && !sets.ContainsKey(type)))
            problems.Add($"{orphan.Name} is a range set type no range type names through IRangeSetProducer.");

        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public void EveryRangeSetType_NamesItsOwnClosedConverters_AndItsOwnCollectionBuilder()
    {
        var problems = new List<string>();
        var covered  = 0;

        foreach (var (range, element) in RangeProbes.AllRangeTypes())
        {
            var set = RangeProbes.SetTypeOf(range);
            covered++;

            var json = set.GetCustomAttribute<JsonConverterAttribute>(inherit: false)?.ConverterType;
            if (json is null || !IsClosed(json, typeof(RangeSetJsonConverter<,,>), set, range, element))
                problems.Add($"{set.Name}: [JsonConverter] names {json?.Name ?? "nothing"}, not RangeSetJsonConverter<{set.Name}, {range.Name}, {element.Name}> or a class derived from it.");

            var text = set.GetCustomAttribute<TypeConverterAttribute>(inherit: false) is { } attribute
                           ? Type.GetType(attribute.ConverterTypeName)
                           : null;
            if (text is null || !IsClosed(text, typeof(RangeSetTypeConverter<,,>), set, range, element))
                problems.Add($"{set.Name}: [TypeConverter] names {text?.Name ?? "nothing"}, not RangeSetTypeConverter<{set.Name}, {range.Name}, {element.Name}> or a class derived from it.");

            var builder = set.GetCustomAttribute<CollectionBuilderAttribute>(inherit: false);
            var span    = typeof(ReadOnlySpan<>).MakeGenericType(range);
            if (builder is null || builder.BuilderType != set)
                problems.Add($"{set.Name}: [CollectionBuilder] names {builder?.BuilderType.Name ?? "nothing"}; a collection expression is built by the set type itself.");
            else if (set.GetMethod(builder.MethodName, BindingFlags.Public | BindingFlags.Static, [span]) is not { } method || method.ReturnType != set)
                problems.Add($"{set.Name}: [CollectionBuilder] names {builder.MethodName}, which is not a public static {set.Name} {builder.MethodName}(ReadOnlySpan<{range.Name}>).");
        }

        Assert.IsGreaterThanOrEqualTo(KnownRangeSetTypes, covered, $"Only {covered} range set types were covered.");
        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    [TestMethod]
    public void EveryRangeSetType_KeepsItsTwoDistinguishedSets_AndHandsBackAnUnchangedOperand()
    {
        var problems = new List<string>();
        var covered  = 0;

        foreach (var (range, element) in RangeProbes.AllRangeTypes())
        {
            problems.AddRange(Reflect.InvokeGeneric<List<string>>(
                typeof(RangeSetFamilyContractTests), nameof(Identities), range, element));
            covered++;
        }

        Assert.IsGreaterThanOrEqualTo(KnownRangeSetTypes, covered, $"Only {covered} range set types were covered.");
        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    private static List<string> Identities<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name     = typeof(TSet).Name;
        var problems = new List<string>();
        var finite   = RangeProbes.Shapes<TRange, T>()[2];
        var set      = TSet.From(finite);

        void Same(string what, TSet expected, TSet actual)
        {
            if (!ReferenceEquals(expected, actual)) problems.Add($"{name}: {what} is another instance.");
        }

        Same("From() of no ranges, against Empty",               TSet.Empty,    TSet.From(Array.Empty<TRange>()));
        Same("From(an empty range), against Empty",              TSet.Empty,    TSet.From(TRange.Empty));
        Same("From(the infinite range), against Infinite",       TSet.Infinite, TSet.From(TRange.Infinite));
        Same("Complement() of Empty, against Infinite",          TSet.Infinite, TSet.Empty.Complement());
        Same("Complement() of Infinite, against Empty",          TSet.Empty,    TSet.Infinite.Complement());
        Same("Parse(\"{}\"), against Empty",                     TSet.Empty,    TSet.Parse("{}".AsSpan(), null));
        Same("a set minus itself, against Empty",                TSet.Empty,    set.Except(set));
        Same("Union(Empty), against the set it was called on",   set,           set.Union(TSet.Empty));
        Same("Empty.Union(set), against the set passed",         set,           TSet.Empty.Union(set));
        Same("Except(Empty), against the set it was called on",  set,           set.Except(TSet.Empty));
        Same("Intersect(Infinite), against the set called on",   set,           set.Intersect(TSet.Infinite));
        Same("Infinite.Intersect(set), against the set passed",  set,           TSet.Infinite.Intersect(set));
        Same("Union(an empty range), against the set called on", set,           set.Union(TRange.Empty));
        Same("Except(an empty range), against the set called on", set,          set.Except(TRange.Empty));

        if (!set.Equals(TSet.From(finite)) || set.GetHashCode() != TSet.From(finite).GetHashCode())
            problems.Add($"{name}: two sets built from the same range are not equal with one hash code.");

        return problems;
    }

    /// <summary>
    /// <c>==</c>, <c>!=</c> and <c>CompareTo</c> of every range set type, with <see langword="null"/>
    /// on either side, against answers written here.
    /// </summary>
    /// <remarks>
    /// Each set type writes the three itself, the null arms included, and they were held for
    /// <c>Int32RangeSet</c> only: <c>!=</c> of the other twelve ran in no test, and a
    /// <c>CompareTo</c> answering 1 for every operand passed <c>NonGenericComparableContractTests</c>,
    /// which compares the generic form with the non-generic one that forwards to it (#1062).
    /// </remarks>
    [TestMethod]
    public void EveryRangeSetType_EquatesAndOrders_WithNullOnEitherSide()
    {
        var problems = new List<string>();
        var covered  = 0;

        foreach (var (range, element) in RangeProbes.AllRangeTypes())
        {
            problems.AddRange(Reflect.InvokeGeneric<List<string>>(
                typeof(RangeSetFamilyContractTests), nameof(EqualityAndOrder), range, element));
            covered++;
        }

        Assert.IsGreaterThanOrEqualTo(KnownRangeSetTypes, covered, $"Only {covered} range set types were covered.");
        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    private static List<string> EqualityAndOrder<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name     = typeof(TSet).Name;
        var problems = new List<string>();
        var shapes   = RangeProbes.Shapes<TRange, T>();
        var set      = TSet.From(shapes[2]);   // [low,high)
        var same     = TSet.From(shapes[2]);
        var longer   = TSet.From(shapes[3]);   // [low,): the same lower bound, and it ends later
        TSet? none   = null;
        TSet? nothing = null;   // a second variable: the compiler refuses a comparison of one with itself

        // Each answer is asked on its own: a form that reads an operand that is null throws, and
        // that is one line among the others, not the end of the list.
        void Answer(string what, bool expected, Func<bool> ask)
        {
            bool actual;
            try
            {
                actual = ask();
            }
            catch (NullReferenceException)
            {
                problems.Add($"{name}: {what} throws NullReferenceException.");
                return;
            }

            if (expected != actual) problems.Add($"{name}: {what} is {actual}.");
        }

        void Sign(string what, int expected, Func<int> compare)
        {
            int actual;
            try
            {
                actual = Math.Sign(compare());
            }
            catch (NullReferenceException)
            {
                problems.Add($"{name}: {what} throws NullReferenceException.");
                return;
            }

            if (expected != actual) problems.Add($"{name}: {what} has sign {actual}, not {expected}.");
        }

        Answer("set == an equal set",   true,  () => set == same);
        Answer("set == another set",    false, () => set == longer);
        Answer("set == null",           false, () => set == none);
        Answer("null == set",           false, () => none == set);
        Answer("null == null",          true,  () => none == nothing);
        Answer("set != an equal set",   false, () => set != same);
        Answer("set != another set",    true,  () => set != longer);
        Answer("set != null",           true,  () => set != none);
        Answer("null != set",           true,  () => none != set);
        Answer("null != null",          false, () => none != nothing);

        Sign("CompareTo(null)",                      1,  () => set.CompareTo(none));
        Sign("CompareTo(an equal set)",              0,  () => set.CompareTo(same));
        Sign("CompareTo(itself)",                    0,  () => set.CompareTo(set));
        Sign("[low,high) against [low,)",            -1, () => set.CompareTo(longer));
        Sign("[low,) against [low,high)",            1,  () => longer.CompareTo(set));
        Sign("Empty against a set with one range",   -1, () => TSet.Empty.CompareTo(set));

        return problems;
    }

    // The converter itself, or a named subclass of it (Int32RangeSetJsonConverter), closed over the set.
    private static bool IsClosed(Type converter, Type open, Type set, Type range, Type element)
    {
        var closed = open.MakeGenericType(set, range, element);
        return closed.IsAssignableFrom(converter);
    }
}
