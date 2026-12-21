using System.Globalization;
using System.Text.Json;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A wrapper element that implements <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> is rebuilt
/// from an array column without its rules (#488), in all three places the EF Core package rebuilds a
/// stored value: the read, the write's round-trip check (#53) and a bound element. Everything that is
/// input still runs <c>Parse</c>: the array literal, JSON, and a set inside a JSON document.
/// </summary>
/// <remarks>
/// The probe elements model a rule tightened after rows were written: <c>Parse</c> refuses the
/// <c>old</c> elements, <c>FromStored</c> holds them. An element built through <c>FromStored</c> is
/// what a row written under the older rule loads as, so no switchable rule (and no shared state) is
/// needed. The live counterpart is <c>StoredRebuildIntegrationTests</c>.
/// </remarks>
[TestClass]
public sealed class StoredRebuildBridgeTests
{
    private static readonly LegacyKey OldKey = LegacyKey.FromStored("old:key");
    private static readonly LegacyKey NewKey = LegacyKey.Parse("new:key", null);
    private static readonly LegacyCode OldCode = LegacyCode.FromStored(-7);

    private static ISetTypeDefinition Definition<TSet>()
        => SetTypeRegistry.TryGetByClrType(typeof(TSet), out var definition)
               ? definition
               : throw new InvalidOperationException($"{typeof(TSet)} has no definition.");

    private static TSet Read<TSet, TPrimitive>(params TPrimitive[] column)
        => (TSet)Definition<TSet>().SetTypeMapping.Converter!.ConvertFromProvider(column)!;

    private static TPrimitive[] Write<TSet, TPrimitive>(TSet set)
        => (TPrimitive[])Definition<TSet>().SetTypeMapping.Converter!.ConvertToProvider(set)!;

    private static object Bind<TSet>(object element)
        => Definition<TSet>().ElementTypeMapping!.Converter!.ConvertToProvider(element)!;

    // -----------------------------------------------------------------------
    // The read
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Read_StringFamily_LoadsAnElementItsParseNowRefuses()
        => Assert.AreEqual(StringSet<LegacyKey>.From([OldKey, NewKey]), Read<StringSet<LegacyKey>, string>("old:key", "new:key"));

    [TestMethod]
    public void Read_PrimitiveFamily_LoadsAnElementItsParseNowRefuses()
        => Assert.AreEqual(Int32Set<LegacyCode>.From([OldCode]), Read<Int32Set<LegacyCode>, int>(-7));

    [TestMethod]
    public void Read_TemporalFamily_LoadsAnElementItsParseNowRefuses()
    {
        var old = LegacyDay.FromStored(new DateOnly(1999, 12, 31));
        Assert.AreEqual(DateSet<LegacyDay>.From([old]), Read<DateSet<LegacyDay>, DateOnly>(new DateOnly(1999, 12, 31)));
    }

    [TestMethod]
    public void Read_ElementWithoutTheRebuild_StillRunsItsParse()
    {
        var ex = Assert.ThrowsExactly<FormatException>(() => Read<StringSet<StrictKey>, string>("old:key"));
        StringAssert.Contains(ex.Message, "old");
    }

    [TestMethod]
    public void Read_RebuildOverAnotherPrimitive_StillRunsItsParse()
        => Assert.ThrowsExactly<FormatException>(() => Read<StringSet<MismatchedKey>, string>("old:key"));

    [TestMethod]
    public void Read_ElementWhoseTextIsNotWhatItHolds_IsRefused()
    {
        // The read leg of #53, kept for a rebuilt element: it formats as another text than the stored one.
        var ex = Assert.ThrowsExactly<FormatException>(() => Read<StringSet<DecoratedKey>, string>("a"));
        StringAssert.Contains(ex.Message, "does not round-trip");
    }

    // -----------------------------------------------------------------------
    // The write's round-trip check
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Write_StringFamily_SavesAnElementItsParseNowRefuses()
        => CollectionAssert.AreEqual(
            new[] { "new:key", "old:key" }, Write<StringSet<LegacyKey>, string>(StringSet<LegacyKey>.From([OldKey, NewKey])));

    [TestMethod]
    public void Write_PrimitiveFamily_SavesAnElementItsParseNowRefuses()
        => CollectionAssert.AreEqual(new[] { -7 }, Write<Int32Set<LegacyCode>, int>(Int32Set<LegacyCode>.From([OldCode])));

    [TestMethod]
    public void Write_ElementWithoutTheRebuild_StillChecksThroughItsParse()
        => Assert.ThrowsExactly<InvalidOperationException>(
            () => Write<StringSet<StrictKey>, string>(StringSet<StrictKey>.From([StrictKey.Unchecked("old:key")])));

    [TestMethod]
    public void Write_ElementWhoseTextIsNotWhatItHolds_IsRefused()
        => Assert.ThrowsExactly<InvalidOperationException>(
            () => Write<StringSet<DecoratedKey>, string>(StringSet<DecoratedKey>.From([DecoratedKey.FromStored("a")])));

    // -----------------------------------------------------------------------
    // A bound element: set.Contains(element) in a query
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Bind_StringFamily_BindsAnElementItsParseNowRefuses()
        => Assert.AreEqual("old:key", Bind<StringSet<LegacyKey>>(OldKey));

    [TestMethod]
    public void Bind_PrimitiveFamily_BindsAnElementItsParseNowRefuses()
        => Assert.AreEqual(-7, Bind<Int32Set<LegacyCode>>(OldCode));

    // -----------------------------------------------------------------------
    // Input keeps Parse
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Input_TheArrayLiteral_StillRefusesTheElement()
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => StringSet<LegacyKey>.Parse("{old:key}", CultureInfo.InvariantCulture));
        Assert.IsFalse(Int32Set<LegacyCode>.TryParse("{-7}", CultureInfo.InvariantCulture, out _));
    }

    [TestMethod]
    public void Input_Json_StillRefusesTheElement()
    {
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<StringSet<LegacyKey>>("[\"old:key\"]"));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int32Set<LegacyCode>>("[-7]"));
    }

    [TestMethod]
    public void Input_ASetInsideAJsonDocument_StillRefusesTheElement()
    {
        var mapping = (IStoreTextMapping<StringSet<LegacyKey>>)Definition<StringSet<LegacyKey>>().SetTypeMapping;
        Assert.Throws<FormatException>(() => mapping.ParseStoreText("{old:key}"));

        var temporal = (IStoreTextMapping<DateSet<LegacyDay>>)Definition<DateSet<LegacyDay>>().SetTypeMapping;
        Assert.Throws<FormatException>(() => temporal.ParseStoreText("{1999-12-31}"));
    }

    // -----------------------------------------------------------------------
    // A JSON document is read through Parse, so it is written through it
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Write_ASetInsideAJsonDocument_RefusesAnElementItsReaderWouldRefuse()
    {
        // The set's own text is written for such an element since #1115, and the document's reader runs Parse: saved
        // into a document it was a row that no longer loaded. 11.0.0-preview.6 refused the save, and so does this.
        var text = (IStoreTextMapping<StringSet<LegacyKey>>)Definition<StringSet<LegacyKey>>().SetTypeMapping;
        var ex   = Assert.ThrowsExactly<InvalidOperationException>(() => text.FormatStoreText(StringSet<LegacyKey>.From([OldKey, NewKey])));
        StringAssert.Contains(ex.Message, "JSON document");

        var number = (IStoreTextMapping<Int32Set<LegacyCode>>)Definition<Int32Set<LegacyCode>>().SetTypeMapping;
        Assert.ThrowsExactly<InvalidOperationException>(() => number.FormatStoreText(Int32Set<LegacyCode>.From([OldCode])));

        var temporal = (IStoreTextMapping<DateSet<LegacyDay>>)Definition<DateSet<LegacyDay>>().SetTypeMapping;
        Assert.ThrowsExactly<InvalidOperationException>(
            () => temporal.FormatStoreText(DateSet<LegacyDay>.From([LegacyDay.FromStored(new DateOnly(1999, 12, 31))])));
    }

    [TestMethod]
    public void Write_ASetInsideAJsonDocument_WritesWhatItsReaderReads()
    {
        var text = (IStoreTextMapping<StringSet<LegacyKey>>)Definition<StringSet<LegacyKey>>().SetTypeMapping;
        var set  = StringSet<LegacyKey>.From([NewKey]);

        Assert.AreEqual("{new:key}", text.FormatStoreText(set));
        Assert.AreEqual(set, text.ParseStoreText(text.FormatStoreText(set)));
    }

    // -----------------------------------------------------------------------
    // The probe elements
    // -----------------------------------------------------------------------

    /// <summary>String-backed; the rule tightened: <c>old:</c> keys are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyKey : IFormattable, IParsable<LegacyKey>, IStoredValueRebuild<LegacyKey, string>
    {
        private readonly string _value;

        private LegacyKey(string value) => _value = value;

        public static LegacyKey Parse(string s, IFormatProvider? provider)
            => s.StartsWith("old:", StringComparison.Ordinal)
                   ? throw new FormatException($"'{s}' is no longer a valid key.")
                   : new LegacyKey(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyKey result)
        {
            var valid = s is not null && !s.StartsWith("old:", StringComparison.Ordinal);
            result = valid ? new LegacyKey(s!) : default;
            return valid;
        }

        public static LegacyKey FromStored(string stored) => new(stored);

        public string ToString(string? format, IFormatProvider? formatProvider) => _value;

        public override string ToString() => _value;
    }

    /// <summary>The same rule, without the rebuild.</summary>
    public readonly record struct StrictKey : IFormattable, IParsable<StrictKey>
    {
        private readonly string _value;

        private StrictKey(string value) => _value = value;

        internal static StrictKey Unchecked(string value) => new(value);

        public static StrictKey Parse(string s, IFormatProvider? provider)
            => s.StartsWith("old:", StringComparison.Ordinal)
                   ? throw new FormatException($"'{s}' is no longer a valid key.")
                   : new StrictKey(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out StrictKey result)
        {
            var valid = s is not null && !s.StartsWith("old:", StringComparison.Ordinal);
            result = valid ? new StrictKey(s!) : default;
            return valid;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => _value;

        public override string ToString() => _value;
    }

    /// <summary>A rebuild over another primitive than the family's: <c>StringSet&lt;T&gt;</c> wraps a string.</summary>
    public readonly record struct MismatchedKey : IFormattable, IParsable<MismatchedKey>, IStoredValueRebuild<MismatchedKey, int>
    {
        private readonly string _value;

        private MismatchedKey(string value) => _value = value;

        public static MismatchedKey Parse(string s, IFormatProvider? provider)
            => s.StartsWith("old:", StringComparison.Ordinal)
                   ? throw new FormatException($"'{s}' is no longer a valid key.")
                   : new MismatchedKey(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out MismatchedKey result)
        {
            result = s is null ? default : new MismatchedKey(s);
            return s is not null;
        }

        public static MismatchedKey FromStored(int stored) => new(stored.ToString(CultureInfo.InvariantCulture));

        public string ToString(string? format, IFormatProvider? formatProvider) => _value;
    }

    /// <summary>Formats as something else than it holds: refused on both legs, as #53 refuses it.</summary>
    public readonly record struct DecoratedKey : IFormattable, IParsable<DecoratedKey>, IStoredValueRebuild<DecoratedKey, string>
    {
        private readonly string _value;

        private DecoratedKey(string value) => _value = value;

        public static DecoratedKey Parse(string s, IFormatProvider? provider) => new(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out DecoratedKey result)
        {
            result = s is null ? default : new DecoratedKey(s);
            return s is not null;
        }

        public static DecoratedKey FromStored(string stored) => new(stored);

        public string ToString(string? format, IFormatProvider? formatProvider) => "K-" + _value;
    }

    /// <summary>Integer-backed; negative codes are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyCode
        : IFormattable, IParsable<LegacyCode>, IComparable<LegacyCode>, IStoredValueRebuild<LegacyCode, int>
    {
        private readonly int _value;

        private LegacyCode(int value) => _value = value;

        public static LegacyCode Parse(string s, IFormatProvider? provider)
            => int.Parse(s, CultureInfo.InvariantCulture) is var value and >= 0
                   ? new LegacyCode(value)
                   : throw new FormatException($"'{s}' is no longer a valid code.");

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyCode result)
        {
            var valid = int.TryParse(s, CultureInfo.InvariantCulture, out var value) && value >= 0;
            result = valid ? new LegacyCode(value) : default;
            return valid;
        }

        public static LegacyCode FromStored(int stored) => new(stored);

        public int CompareTo(LegacyCode other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider) => _value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Date-backed; days before 2000 are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyDay
        : IFormattable, IParsable<LegacyDay>, IComparable<LegacyDay>, IStoredValueRebuild<LegacyDay, DateOnly>
    {
        private readonly DateOnly _value;

        private LegacyDay(DateOnly value) => _value = value;

        public static LegacyDay Parse(string s, IFormatProvider? provider)
            => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture) is var value && value.Year >= 2000
                   ? new LegacyDay(value)
                   : throw new FormatException($"'{s}' is no longer a valid day.");

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyDay result)
        {
            try
            {
                result = Parse(s!, provider);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentNullException)
            {
                result = default;
                return false;
            }
        }

        public static LegacyDay FromStored(DateOnly stored) => new(stored);

        public int CompareTo(LegacyDay other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider)
            => _value.ToString(format ?? "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
