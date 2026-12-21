using System.Reflection;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// <c>CreateBetween</c> on every discovered range type (#1120): for every pair of optional bounds and every pair
/// of flags, the range the four-arm switch over <c>Infinite</c>, <c>CreateUnboundedEnd</c>,
/// <c>CreateUnboundedStart</c> and <c>CreateFinite</c> gives, written out here with the flags handed on. Its
/// defaults are those of the type's own <c>CreateFinite</c>, so two bounds entered as a first and a last day are
/// both included for a discrete type, and a period that ends on a day contains that day.
/// </summary>
[TestClass]
public sealed class OptionalBoundsContractTests
{
    private static readonly MethodInfo CheckDefinition =
        typeof(OptionalBoundsContractTests).GetMethod(nameof(Check), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static MethodInfo? Declared(Type range, Type element, string name, params Type[] parameters)
        => range.GetMethod(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, parameters);

    [TestMethod]
    public void EveryRangeType_AnswersAsTheSwitchOverItsFourFactories()
    {
        var types = RangeProbes.AllRangeTypes().ToList();
        Assert.IsGreaterThanOrEqualTo(13, types.Count, $"Discovered only {types.Count} range types: the discovery is broken.");

        var failures = types.SelectMany(type =>
                                 (IEnumerable<string>)RangeProbes.Close(CheckDefinition, type.Range, type.Element).Invoke(null, null)!)
                            .ToList();

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void EveryRangeType_DeclaresItsOwnCreateBetween_WithTheDefaultsOfItsCreateFinite()
    {
        var problems = new List<string>();
        foreach (var type in RangeProbes.AllRangeTypes())
        {
            var optional = typeof(Nullable<>).MakeGenericType(type.Element);
            var between  = Declared(type.Range, type.Element, "CreateBetween", optional, optional, typeof(bool), typeof(bool));
            var finite   = Declared(type.Range, type.Element, "CreateFinite", type.Element, type.Element, typeof(bool), typeof(bool));
            if (between is null || finite is null)
            {
                problems.Add($"{type.Range.Name}: no public static CreateBetween(T?, T?, bool, bool), or no CreateFinite to compare it with");
                continue;
            }

            foreach (var flag in new[] { 2, 3 })
            {
                var (own, wanted) = (between.GetParameters()[flag], finite.GetParameters()[flag]);
                if (!own.HasDefaultValue || !Equals(own.DefaultValue, wanted.DefaultValue))
                    problems.Add($"{type.Range.Name}: CreateBetween's {own.Name} defaults to {(own.HasDefaultValue ? own.DefaultValue : "nothing")}, CreateFinite's to {wanted.DefaultValue}");
            }

            // The call a form makes: two bounds, no flags.
            var (low, high) = RangeProbes.Bounds[type.Element];
            var byDefault   = between.Invoke(null, [low, high, Type.Missing, Type.Missing]);
            var asFinite    = finite.Invoke(null, [low, high, Type.Missing, Type.Missing]);
            if (!Equals(byDefault, asFinite)) problems.Add($"{type.Range.Name}: CreateBetween(low, high) is {byDefault}, CreateFinite(low, high) {asFinite}");
        }

        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<string> Check<TRange, T>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name = typeof(TRange).Name;
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var failures = new List<string>();

        // The type's own public method, which a consumer calls, and the interface member generic code calls.
        var declared = Declared(typeof(TRange), typeof(T), "CreateBetween", typeof(T?), typeof(T?), typeof(bool), typeof(bool));
        if (declared is null) return [$"{name}: no public static CreateBetween(T?, T?, bool, bool)"];

        // The interface's own body, which every type here overrides: only a call on the interface itself runs it.
        var inherited = typeof(IRangeFactory<TRange, T>).GetMethod("CreateBetween", BindingFlags.Public | BindingFlags.Static)!;

        // default(T) is a value like any other (0, 0001-01-01), not a missing bound, and so are the first and last values.
        List<T?> bounds = [null, low, high, default(T)];
        bounds.AddRange(new[] { "MinValue", "MaxValue" }.Select(Extreme<T>).Where(extreme => extreme is not null));

        foreach (var start in bounds)
        foreach (var end in bounds)
        foreach (var (startInclusive, endInclusive) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            // The switch a consumer wrote by hand, with every flag handed on.
            var wanted = Outcome(() => (start, end) switch
            {
                (null, null)           => TRange.Infinite,
                ({ } s, null)          => TRange.CreateUnboundedEnd(s, startInclusive),
                (null, { } e)          => TRange.CreateUnboundedStart(e, endInclusive),
                ({ } s, { } e)         => TRange.CreateFinite(s, e, startInclusive, endInclusive)
            });

            var cell = $"{name}: CreateBetween({Text<TRange, T>(start)}, {Text<TRange, T>(end)}, {startInclusive}, {endInclusive})";
            foreach (var (how, call) in new (string, Func<TRange>)[]
                     {
                         ("", () => (TRange)declared.Invoke(null, [start, end, startInclusive, endInclusive])!),
                         (" through a type parameter", () => TRange.CreateBetween(start, end, startInclusive, endInclusive)),
                         (" in the interface's own body", () => (TRange)inherited.Invoke(null, [start, end, startInclusive, endInclusive])!)
                     })
            {
                var own = Outcome(call);
                if (!Equals(own, wanted)) failures.Add($"{cell}{how} is {own}, the switch gives {wanted}");
            }
        }

        // What the hand-written copies got wrong: a period that ends on a value contains it when the end is included.
        if (!((TRange)declared.Invoke(null, [null, high, true, true])!).Contains(high))
            failures.Add($"{name}: CreateBetween(null, high, endInclusive: true) does not contain high");
        if (!TRange.CreateBetween(high, low, true, true).Equals(TRange.Empty))
            failures.Add($"{name}: a start after the end is not the empty range");

        return failures;
    }

    /// <summary>The range a call gives, or the type of what it throws: a refused bound is refused the same way.</summary>
    private static object Outcome<TRange>(Func<TRange> call)
    {
        try { return call()!; }
        catch (TargetInvocationException ex) { return ex.InnerException!.GetType(); }
        catch (Exception ex) { return ex.GetType(); }
    }

    private static T? Extreme<T>(string name) where T : struct
        => typeof(T).GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is T field ? field
         : typeof(T).GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is T property ? property
         : null;

    private static string Text<TRange, T>(T? value)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => value is { } given ? TRange.FormatValue(given, null, System.Globalization.CultureInfo.InvariantCulture) : "null";
}
