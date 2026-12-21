using System.Globalization;
using CodoMetis.ValueRanges.Core;
using NodaTime;
using NodaTime.Text;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// What a wrapper arity's <c>FormatValue</c> hands its element, for every discovered wrapper family:
/// an explicit format goes to the element with the caller's provider, and without a format the core
/// arities refuse an element whose text does not read back as it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SetWrapperParityTests"/> compares each arity with its primitive set over an identity
/// element, so it sees a dropped provider only where the primitive has a format that reads one, among
/// the formats it tries. No <see cref="Guid"/> or text format does, <c>G</c> and <c>D</c> of an integer
/// do not, and <c>O</c> of a time does not, so those arities could hand the element the invariant
/// culture for every provider, and <c>StringSet&lt;TElement&gt;</c> could drop the format too, with
/// every test passing (#1062). The element type is the consumer's, and what it does with a provider
/// is its own business: the arity's part is to pass on what it was given, which an element that
/// answers with its arguments shows for all of them alike.
/// </para>
/// <para>
/// The refusal is <c>docs/value-sets.md#the-text-form-contract</c>.
/// <see cref="DecorativeElementContractTests"/> holds it for the integer and the string arity at the
/// boundaries a set is written through; here it is every core arity at the element itself, where
/// four of them could format without the check.
/// </para>
/// </remarks>
[TestClass]
public sealed class WrapperElementFormatContractTests
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    // Twelve in the core library and five in the NodaTime one, as of 11.0.0. Floors.
    private const int KnownWrapperFamilies     = 17;
    private const int KnownCoreWrapperFamilies = 12;

    private static IEnumerable<Type> WrapperFamilies() =>
        SetProbes.AllSetTypes()
                 .Where(pair => pair.Set.IsGenericType)
                 .Select(pair => pair.Set.GetGenericTypeDefinition());

    [TestMethod]
    public void EveryWrapperArity_HandsAnExplicitFormat_AndTheProvider_ToItsElement()
    {
        var problems = new List<string>();
        var covered  = 0;

        foreach (var family in WrapperFamilies())
        {
            problems.AddRange(Reflect.InvokeGeneric<List<string>>(
                typeof(WrapperElementFormatContractTests), nameof(ExplicitFormat), family.MakeGenericType(typeof(Echo)), typeof(Echo)));
            covered++;
        }

        Assert.IsGreaterThanOrEqualTo(KnownWrapperFamilies, covered, $"Only {covered} wrapper families were covered.");
        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    private static List<string> ExplicitFormat<TSet, TElement>()
        where TSet : IValueSetFactory<TSet, TElement>, IValueSet<TElement>
        where TElement : struct, IEquatable<TElement>
    {
        var problems = new List<string>();

        void Check(IFormatProvider? provider, string expected)
        {
            var actual = TSet.FormatValue(default, "x", provider);
            if (actual != expected)
                problems.Add($"{typeof(TSet).Name.Split('`')[0]}<TElement>.FormatValue(value, \"x\", {(provider as CultureInfo)?.Name ?? "null"}) "
                           + $"handed its element '{actual}', not '{expected}'.");
        }

        Check(German, "x|de-DE");
        Check(CultureInfo.InvariantCulture, "x|");
        Check(null, "x|");   // no provider is the invariant culture, never the current one

        return problems;
    }

    [TestMethod]
    public void EveryCoreWrapperArity_RefusesToFormatAnElement_WhoseTextDoesNotReadBackAsIt()
    {
        var problems = new List<string>();
        var covered  = 0;

        foreach (var family in WrapperFamilies().Where(family => family.Assembly == typeof(StringSet).Assembly))
        {
            problems.AddRange(Reflect.InvokeGeneric<List<string>>(
                typeof(WrapperElementFormatContractTests), nameof(Refusal), family.MakeGenericType(typeof(OneMore)), typeof(OneMore)));
            covered++;
        }

        Assert.IsGreaterThanOrEqualTo(KnownCoreWrapperFamilies, covered, $"Only {covered} core wrapper families were covered.");
        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    private static List<string> Refusal<TSet, TElement>()
        where TSet : IValueSetFactory<TSet, TElement>, IValueSet<TElement>
        where TElement : struct, IEquatable<TElement>
    {
        var name     = typeof(TSet).Name.Split('`')[0] + "<TElement>";
        var problems = new List<string>();

        foreach (var format in (string?[])[null, ""])
        foreach (var provider in (IFormatProvider?[])[null, CultureInfo.InvariantCulture, German])
        {
            var call = $"{name}.FormatValue(value, {(format is null ? "null" : "\"\"")}, {(provider as CultureInfo)?.Name ?? "null"})";
            try
            {
                problems.Add($"{call} wrote '{TSet.FormatValue(default, format, provider)}' for an element that reads it back as another.");
            }
            catch (InvalidOperationException refusal) when (refusal.Message.Contains("text form", StringComparison.Ordinal))
            {
                // refused, naming the contract
            }
            catch (Exception other)
            {
                problems.Add($"{call} threw {other.GetType().Name}: {other.Message}");
            }
        }

        return problems;
    }

    /// <summary>
    /// A wrapper arity over <see cref="YearMonth"/> pins its round-trip format like the other four
    /// NodaTime arities, although the default text of a <see cref="YearMonth"/> happens to be that form.
    /// </summary>
    /// <remarks>
    /// The other arities are held by their probes: a <see cref="LocalDate"/> wrapper asked for its
    /// default text gives the culture's long date. A <see cref="YearMonth"/> one gives
    /// <c>2024-06</c> either way, so only an element whose default is something else shows whether
    /// the arity asked for the ISO pattern or for nothing (#1062).
    /// </remarks>
    [TestMethod]
    public void YearMonthArity_AsksItsElementForTheIsoPattern_WhenNoFormatIsGiven()
    {
        var expected = YearMonthPattern.Iso.PatternText + "|";

        Assert.AreEqual(expected, YearMonthSet<Echo>.FormatValue(default, null, null));
        Assert.AreEqual(expected, YearMonthSet<Echo>.FormatValue(default, "", CultureInfo.InvariantCulture));
    }

    /// <summary>Answers with the format and the provider it was handed, <c>format|culture</c>.</summary>
    public readonly record struct Echo : IFormattable, IParsable<Echo>, IComparable<Echo>
    {
        public static Echo Parse(string s, IFormatProvider? provider) => default;

        public static bool TryParse(string? s, IFormatProvider? provider, out Echo result)
        {
            result = default;
            return true;
        }

        public int CompareTo(Echo other) => 0;

        public string ToString(string? format, IFormatProvider? formatProvider)
            => $"{format}|{(formatProvider as CultureInfo)?.Name ?? "no culture"}";

        public override string ToString() => ToString(null, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats as the number after the one it holds and parses a number as itself, so its text
    /// reads back as another element where the family's grammar reads a number, and not at all
    /// where it does not (a <see cref="Guid"/>, a date).
    /// </summary>
    public readonly record struct OneMore : IFormattable, IParsable<OneMore>, IComparable<OneMore>
    {
        private readonly long _value;

        private OneMore(long value) => _value = value;

        public static OneMore Parse(string s, IFormatProvider? provider)
            => new((long)decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture));

        public static bool TryParse(string? s, IFormatProvider? provider, out OneMore result)
        {
            var ok = decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var value);
            result = ok ? new((long)value) : default;
            return ok;
        }

        public int CompareTo(OneMore other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider)
            => (_value + 1).ToString(CultureInfo.InvariantCulture);

        public override string ToString() => ToString(null, CultureInfo.InvariantCulture);
    }
}
