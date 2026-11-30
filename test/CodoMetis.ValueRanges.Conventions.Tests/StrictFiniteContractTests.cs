using System.Globalization;
using System.Reflection;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// <c>CreateFiniteStrict</c> on every discovered range type (#429): <c>CreateFinite</c>'s answer wherever the
/// start is not after the end, and <see cref="ArgumentException"/> naming both bounds in their invariant
/// literal text where it is. The rule is the literal parser's: equal bounds that are not both inclusive, and
/// <c>(x, next(x))</c> over a discrete type, are a legitimate empty range.
/// </summary>
[TestClass]
public sealed class StrictFiniteContractTests
{
    private static readonly MethodInfo CheckDefinition =
        typeof(StrictFiniteContractTests).GetMethod(nameof(Check), BindingFlags.NonPublic | BindingFlags.Static)!;

    [TestMethod]
    public void EveryRangeType_RefusesAStartAfterItsEnd_AndOtherwiseAnswersAsCreateFinite()
    {
        var types = RangeProbes.AllRangeTypes().ToList();
        Assert.IsGreaterThanOrEqualTo(13, types.Count, $"Discovered only {types.Count} range types: the discovery is broken.");

        var failures = types.SelectMany(type =>
                                 (IEnumerable<string>)RangeProbes.Close(CheckDefinition, type.Range, type.Element).Invoke(null, null)!)
                            .ToList();

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void EveryRangeType_DeclaresItsOwnCreateFiniteStrict()
    {
        var missing = RangeProbes.AllRangeTypes()
                                 .Where(type => type.Range.GetMethod(
                                                    "CreateFiniteStrict", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                                                    [type.Element, type.Element, typeof(bool), typeof(bool)]) is null)
                                 .Select(type => type.Range.Name)
                                 .ToList();

        Assert.IsEmpty(missing, $"No public static CreateFiniteStrict(T, T, bool, bool) on: {string.Join(", ", missing)}");
    }

    private static IEnumerable<string> Check<TRange, T>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name = typeof(TRange).Name;
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var failures = new List<string>();

        foreach (var (startInclusive, endInclusive) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            var strict = TRange.CreateFiniteStrict(low, high, startInclusive, endInclusive);
            var plain  = TRange.CreateFinite(low, high, startInclusive, endInclusive);
            if (!strict.Equals(plain)) failures.Add($"{name}: CreateFiniteStrict gave {strict}, CreateFinite {plain}");

            var equal = TRange.CreateFiniteStrict(low, low, startInclusive, endInclusive);
            if (!equal.Equals(TRange.CreateFinite(low, low, startInclusive, endInclusive)))
                failures.Add($"{name}: equal bounds gave {equal}");
        }

        if (TRange.NextValueAfter(low) is { } next && !TRange.CreateFiniteStrict(low, next, false, false).Equals(TRange.Empty))
            failures.Add($"{name}: (x, next(x)) is not the empty range");

        // Under a culture that writes numbers and dates differently: the message holds the literal text.
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            TRange.CreateFiniteStrict(high, low, true, false);
            failures.Add($"{name}: a start after the end did not throw");
        }
        catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException))
        {
            var startText = TRange.FormatValue(high, null, CultureInfo.InvariantCulture);
            var endText   = TRange.FormatValue(low, null, CultureInfo.InvariantCulture);
            if (ex.ParamName != "start") failures.Add($"{name}: ParamName is {ex.ParamName}");
            if (!ex.Message.Contains($"start, {startText}, is after its end, {endText}.", StringComparison.Ordinal))
                failures.Add($"{name}: message '{ex.Message}' does not name {startText} and {endText}");
        }
        catch (Exception ex)
        {
            failures.Add($"{name}: threw {ex.GetType().Name} rather than ArgumentException");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        return failures;
    }
}
