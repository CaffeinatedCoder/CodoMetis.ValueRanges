using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// A refused literal is a <see cref="LiteralFormatException"/> holding the whole input and the type it was read
/// as (#44), on every discovered range, range variant, range set and value set, through every entry point that
/// reads a literal: <c>Parse</c> of a string and of a span, JSON (as the <see cref="JsonException"/>'s inner
/// exception) and the type converter. The message stays bounded: it holds an excerpt, never the whole input.
/// </summary>
[TestClass]
public sealed class LiteralFormatExceptionContractTests
{
    // Long enough that an excerpt (64 characters) and the whole input differ.
    private static readonly string Garbage = new('x', 300);

    [TestMethod]
    public void EveryRangeAndRangeSet_RefusesWithTheWholeInput_AtEveryEntryPoint()
    {
        var types = RangeProbes.AllRangeTypes().ToList();
        Assert.IsGreaterThanOrEqualTo(13, types.Count, $"Discovered only {types.Count} range types: the discovery is broken.");

        var definition = typeof(LiteralFormatExceptionContractTests).GetMethod(nameof(CheckRange), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = types.SelectMany(type => (List<string>)RangeProbes.Close(definition, type.Range, type.Element).Invoke(null, null)!).ToList();

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void EveryValueSet_RefusesWithTheWholeInput_AtEveryEntryPoint()
    {
        var types = SetProbes.AllSetTypes().ToList();
        Assert.IsGreaterThanOrEqualTo(20, types.Count, $"Discovered only {types.Count} value set types: the discovery is broken.");

        var definition = typeof(LiteralFormatExceptionContractTests).GetMethod(nameof(CheckSet), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = types.SelectMany(type => (List<string>)definition.MakeGenericMethod(type.Set, type.Element).Invoke(null, null)!).ToList();

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    private static List<string> CheckRange<TRange, T, TSet>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    {
        var failures = new List<string>();
        var range    = $"[{Garbage},)";
        var set      = $"{{{range}}}";

        Expect(failures, "Parse(string)", range, typeof(TRange), () => StringOverloads.Parse<TRange>(range, CultureInfo.InvariantCulture));
        Expect(failures, "Parse(span)", range, typeof(TRange), () => TRange.Parse(range.AsSpan(), CultureInfo.InvariantCulture));
        Expect(failures, "TypeConverter", range, typeof(TRange),
               () => TypeDescriptor.GetConverter(typeof(TRange)).ConvertFromInvariantString(range));
        Expect(failures, "JSON", range, typeof(TRange), () => JsonSerializer.Deserialize<TRange>(JsonSerializer.Serialize(range)), json: true);

        // A literal of another shape, read as one variant: the variant is the type it was read as.
        var finite = typeof(TRange).GetNestedType("Finite")!;
        Expect(failures, "variant TypeConverter", "empty", finite,
               () => TypeDescriptor.GetConverter(finite).ConvertFromInvariantString("empty"));

        Expect(failures, "set Parse(string)", set, typeof(TSet), () => StringOverloads.Parse<TSet>(set, CultureInfo.InvariantCulture));
        Expect(failures, "set Parse(span)", set, typeof(TSet), () => TSet.Parse(set.AsSpan(), CultureInfo.InvariantCulture));
        Expect(failures, "set TypeConverter", set, typeof(TSet), () => TypeDescriptor.GetConverter(typeof(TSet)).ConvertFromInvariantString(set));
        Expect(failures, "set JSON", set, typeof(TSet), () => JsonSerializer.Deserialize<TSet>(JsonSerializer.Serialize(set)), json: true);

        return failures;
    }

    private static List<string> CheckSet<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var failures = new List<string>();
        var literal  = "{" + Garbage;   // no closing brace: refused by every family's grammar

        Expect(failures, "Parse(string)", literal, typeof(TSet), () => StringOverloads.Parse<TSet>(literal, CultureInfo.InvariantCulture));
        Expect(failures, "Parse(span)", literal, typeof(TSet), () => TSet.Parse(literal.AsSpan(), CultureInfo.InvariantCulture));
        Expect(failures, "TypeConverter", literal, typeof(TSet), () => TypeDescriptor.GetConverter(typeof(TSet)).ConvertFromInvariantString(literal));

        return failures;
    }

    private static void Expect(List<string> failures, string entry, string input, Type target, Func<object?> read, bool json = false)
    {
        var label = $"{target.Name} {entry}";
        try
        {
            read();
            failures.Add($"{label}: accepted the input");
            return;
        }
        catch (Exception ex)
        {
            var refusal = json
                              ? ex is JsonException { InnerException: var inner } ? inner : null
                              : ex;

            if (refusal is not LiteralFormatException literal)
            {
                failures.Add($"{label}: threw {ex.GetType().Name}{(json ? $" with inner {ex.InnerException?.GetType().Name ?? "none"}" : "")}");
                return;
            }

            if (literal.Input != input) failures.Add($"{label}: Input is '{literal.Input}'");
            if (literal.TargetType != target) failures.Add($"{label}: TargetType is {literal.TargetType}");
            if (input.Length > 100 && literal.Message.Contains(input, StringComparison.Ordinal))
                failures.Add($"{label}: the message holds the whole input");
        }
    }
}
