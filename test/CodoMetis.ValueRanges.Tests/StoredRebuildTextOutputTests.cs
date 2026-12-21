using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// A set holding an element today's <c>Parse</c> refuses is still written as text, when the element type
/// implements <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> over the family's primitive (#1115):
/// <c>ToString()</c>, the array literal, the <see cref="TypeConverter"/> and JSON read the element's text back
/// through the family's grammar and <c>FromStored</c>, as an array column does (#488). Input still runs
/// <c>Parse</c>, and an element that formats as another value than it holds is still refused (#53).
/// </summary>
/// <remarks>
/// The probe elements model a rule tightened after the element was stored: <c>Parse</c> refuses one value per
/// primitive, <c>FromStored</c> holds it. An element built through <c>FromStored</c> is what a row written under
/// the older rule loads as, so no switchable rule and no shared state is needed
/// (<c>StoredRebuildBridgeTests</c> in the EF Core tests does the same for the column).
/// </remarks>
[TestClass]
public sealed class StoredRebuildTextOutputTests
{
    private static void WritesAndStillRefusesAsInput<TSet, T>(T old, T fine, string oldText)
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var set = TSet.From([old, fine]);

        var text = set.ToString()!;
        StringAssert.Contains(text, oldText, typeof(TSet).Name);
        Assert.AreEqual(text, string.Create(CultureInfo.InvariantCulture, $"{set}"));
        Assert.AreEqual(text, TypeDescriptor.GetConverter(typeof(TSet)).ConvertToInvariantString(set));
        Assert.AreEqual(oldText, TSet.FormatValue(old, null, CultureInfo.InvariantCulture));

        var json = JsonSerializer.Serialize(set);
        StringAssert.Contains(json, oldText.Replace("+", "\\u002B", StringComparison.Ordinal), typeof(TSet).Name);
        Assert.AreEqual(json, JsonSerializer.Serialize<object>(set));

        // Input: the same text is refused, by every way in.
        Assert.Throws<FormatException>(() => TSet.Parse(text.AsSpan(), CultureInfo.InvariantCulture));
        Assert.IsFalse(TSet.TryParse(text.AsSpan(), CultureInfo.InvariantCulture, out _));
        Assert.Throws<FormatException>(() => TSet.ParseValue(oldText, CultureInfo.InvariantCulture));
        Assert.Throws<Exception>(() => TypeDescriptor.GetConverter(typeof(TSet)).ConvertFromInvariantString(text));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TSet>(json));
    }

    [TestMethod]
    public void StringSet_WritesAnElementItsParseNowRefuses()
        => WritesAndStillRefusesAsInput<StringSet<TightKey>, TightKey>(TightKey.FromStored("old:key"), TightKey.Parse("new:key", null), "old:key");

    [TestMethod]
    public void GuidSet_WritesAnElementItsParseNowRefuses()
        => Primitive<GuidSet<Tight<Guid>>, Guid>(Guid.Empty, Guid.Parse("7f9c2ba4-e88f-4b9c-9d5e-1c0b6f3a2d11"), "00000000-0000-0000-0000-000000000000");

    [TestMethod]
    public void Int16Set_WritesAnElementItsParseNowRefuses() => Primitive<Int16Set<Tight<short>>, short>(-7, 5, "-7");

    [TestMethod]
    public void Int32Set_WritesAnElementItsParseNowRefuses() => Primitive<Int32Set<Tight<int>>, int>(-7, 5, "-7");

    [TestMethod]
    public void Int64Set_WritesAnElementItsParseNowRefuses() => Primitive<Int64Set<Tight<long>>, long>(-7, 5, "-7");

    [TestMethod]
    public void DecimalSet_WritesAnElementItsParseNowRefuses() => Primitive<DecimalSet<Tight<decimal>>, decimal>(-7.50m, 5m, "-7.50");

    [TestMethod]
    public void Float32Set_WritesAnElementItsParseNowRefuses() => Primitive<Float32Set<Tight<float>>, float>(-7.5f, 5f, "-7.5");

    [TestMethod]
    public void Float64Set_WritesAnElementItsParseNowRefuses() => Primitive<Float64Set<Tight<double>>, double>(-7.5, 5, "-7.5");

    [TestMethod]
    public void DateSet_WritesAnElementItsParseNowRefuses()
        => Primitive<DateSet<Tight<DateOnly>>, DateOnly>(new DateOnly(1999, 12, 31), new DateOnly(2026, 1, 15), "1999-12-31");

    [TestMethod]
    public void TimeSet_WritesAnElementItsParseNowRefuses()
        => Primitive<TimeSet<Tight<TimeOnly>>, TimeOnly>(new TimeOnly(23, 59, 59, 999), new TimeOnly(9, 30), "23:59:59.9990000");

    [TestMethod]
    public void DateTimeSet_WritesAnElementItsParseNowRefuses()
        => Primitive<DateTimeSet<Tight<DateTime>>, DateTime>(new DateTime(1999, 12, 31, 23, 59, 59), new DateTime(2026, 1, 15, 12, 30, 0), "1999-12-31T23:59:59.0000000");

    [TestMethod]
    public void DateTimeOffsetSet_WritesAnElementItsParseNowRefuses()
        => Primitive<DateTimeOffsetSet<Tight<DateTimeOffset>>, DateTimeOffset>(
            new DateTimeOffset(1999, 12, 31, 23, 59, 59, TimeSpan.Zero), new DateTimeOffset(2026, 1, 15, 12, 30, 0, TimeSpan.Zero), "1999-12-31T23:59:59.0000000+00:00");

    private static void Primitive<TSet, T>(T old, T fine, string oldText)
        where TSet : IValueSetFactory<TSet, Tight<T>>, IValueSet<Tight<T>>
        where T : struct, IEquatable<T>, IComparable<T>, IFormattable, IParsable<T>
    {
        Tight<T>.Refused = old;
        WritesAndStillRefusesAsInput<TSet, Tight<T>>(Tight<T>.FromStored(old), Tight<T>.Parse(fine.ToString(null, CultureInfo.InvariantCulture), null), oldText);
    }

    // -----------------------------------------------------------------------
    // What stays refused on output
    // -----------------------------------------------------------------------

    [TestMethod]
    public void ElementWithoutTheRebuild_StillThrowsOnOutput()
    {
        var set = StringSet<StrictKey>.From([new StrictKey("old:key")]);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => set.ToString());
        StringAssert.Contains(ex.Message, "cannot be read back");
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(set));
    }

    [TestMethod]
    public void RebuildOverAnotherPrimitive_StillThrowsOnOutput()
    {
        var set = StringSet<OtherPrimitiveKey>.From([new OtherPrimitiveKey("old:key")]);

        Assert.ThrowsExactly<InvalidOperationException>(() => set.ToString());
    }

    [TestMethod]
    public void ElementThatFormatsAsAnotherValue_IsRefusedOnOutput_WithTheRebuild()
    {
        // #53, through the rebuild a stored value takes: FromStored(8) is not the element that holds 7.
        var set = Int32Set<ShiftedStored>.From([ShiftedStored.FromStored(7)]);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => set.ToString());
        StringAssert.Contains(ex.Message, "reads back as a different element");
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(set));
    }

    [TestMethod]
    public void ElementThatFormatsAsAnotherValue_IsRefusedOnOutput_WithoutTheRebuild()
    {
        var set = Int32Set<Shifted>.From([new Shifted(7)]);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => set.ToString());
        StringAssert.Contains(ex.Message, "reads back as a different element");
    }

    /// <summary>
    /// Each family reads the text back with its own grammar, not with the primitive's lenient <c>Parse</c>: an
    /// element that writes a form only the BCL reads (a date as RFC 1123, a number with a group separator) is
    /// refused, although <c>FromStored</c> of what the BCL reads would be the same element.
    /// </summary>
    [TestMethod]
    public void EveryFamily_ReadsTheTextBackWithItsOwnGrammar()
    {
        var written = new List<string>();
        void Refused<TSet, T>(T value, string format, bool theBclReadsIt = true)
            where TSet : IValueSetFactory<TSet, Styled<T>>, IValueSet<Styled<T>>
            where T : struct, IEquatable<T>, IComparable<T>, IFormattable, IParsable<T>
        {
            Styled<T>.Format = format;
            var set = TSet.From([Styled<T>.FromStored(value)]);
            // The premise: the BCL reads this text as the same value, so only the grammar can refuse it.
            if (theBclReadsIt)
                Assert.AreEqual(value, T.Parse(value.ToString(format, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), typeof(TSet).Name);
            try { written.Add($"{typeof(TSet).Name} wrote {set}"); }
            catch (InvalidOperationException ex) { StringAssert.Contains(ex.Message, "cannot be read back", typeof(TSet).Name); }
        }

        // A group separator, which PostgreSQL reads in no number; .NET's integers refuse it too.
        Refused<Int16Set<Styled<short>>, short>(1000, "#,##0", theBclReadsIt: false);
        Refused<Int32Set<Styled<int>>, int>(1000, "#,##0", theBclReadsIt: false);
        Refused<Int64Set<Styled<long>>, long>(1000, "#,##0", theBclReadsIt: false);
        Refused<DecimalSet<Styled<decimal>>, decimal>(1000.5m, "#,##0.0");
        Refused<Float32Set<Styled<float>>, float>(1000.5f, "#,##0.0");
        Refused<Float64Set<Styled<double>>, double>(1000.5, "#,##0.0");
        Refused<GuidSet<Styled<Guid>>, Guid>(Guid.Parse("7f9c2ba4-e88f-4b9c-9d5e-1c0b6f3a2d11"), "X");
        Refused<DateSet<Styled<DateOnly>>, DateOnly>(new DateOnly(1999, 12, 31), "MM/dd/yyyy");
        Refused<TimeSet<Styled<TimeOnly>>, TimeOnly>(new TimeOnly(21, 30), "h:mm tt");
        Refused<DateTimeSet<Styled<DateTime>>, DateTime>(new DateTime(1999, 12, 31, 21, 30, 0), "MM/dd/yyyy HH:mm:ss");
        Refused<DateTimeOffsetSet<Styled<DateTimeOffset>>, DateTimeOffset>(new DateTimeOffset(1999, 1, 2, 1, 4, 5, TimeSpan.Zero), "R");

        Assert.IsEmpty(written, string.Join(Environment.NewLine, written));
    }

    [TestMethod]
    public void AMethodOfTheElementNamedRebuildStored_DoesNotTakeOverOutput()
    {
        // A natural name for a type that implements the interface; the bridge's member is not called that.
        var set = Int32Set<OwnRebuild>.From([OwnRebuild.FromStored(-7)]);

        Assert.AreEqual("{-7}", set.ToString());
    }

    [TestMethod]
    public void ElementWhoseTextTheGrammarRefuses_IsRefusedOnOutput_WithTheRebuild()
    {
        // The family's grammar still reads the text: an element that writes no number is not written.
        var set = Int32Set<WordStored>.From([WordStored.FromStored(7)]);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => set.ToString());
        StringAssert.Contains(ex.Message, "cannot be read back");
    }
}

/// <summary>A key whose rule was tightened: <c>Parse</c> refuses <c>old:</c> keys, <c>FromStored</c> holds them.</summary>
public readonly record struct TightKey(string Value) : IFormattable, IParsable<TightKey>, IStoredValueRebuild<TightKey, string>
{
    public static TightKey FromStored(string stored) => new(stored);

    public static TightKey Parse(string s, IFormatProvider? provider)
        => s.StartsWith("old:", StringComparison.Ordinal) ? throw new FormatException($"'{s}' is an old key.") : new TightKey(s);

    public static bool TryParse(string? s, IFormatProvider? provider, out TightKey result)
    {
        result = default;
        if (s is null || s.StartsWith("old:", StringComparison.Ordinal)) return false;
        result = new TightKey(s);
        return true;
    }

    public string ToString(string? format, IFormatProvider? formatProvider) => Value;
    public override string ToString() => Value;
}

/// <summary>The same rule with no rebuild.</summary>
public readonly record struct StrictKey(string Value) : IFormattable, IParsable<StrictKey>
{
    public static StrictKey Parse(string s, IFormatProvider? provider)
        => s.StartsWith("old:", StringComparison.Ordinal) ? throw new FormatException($"'{s}' is an old key.") : new StrictKey(s);

    public static bool TryParse(string? s, IFormatProvider? provider, out StrictKey result) => throw new NotSupportedException();
    public string ToString(string? format, IFormatProvider? formatProvider) => Value;
    public override string ToString() => Value;
}

/// <summary>The same rule, with a rebuild over a primitive its family does not wrap.</summary>
public readonly record struct OtherPrimitiveKey(string Value) : IFormattable, IParsable<OtherPrimitiveKey>, IStoredValueRebuild<OtherPrimitiveKey, int>
{
    public static OtherPrimitiveKey FromStored(int stored) => new(stored.ToString(CultureInfo.InvariantCulture));

    public static OtherPrimitiveKey Parse(string s, IFormatProvider? provider)
        => s.StartsWith("old:", StringComparison.Ordinal) ? throw new FormatException($"'{s}' is an old key.") : new OtherPrimitiveKey(s);

    public static bool TryParse(string? s, IFormatProvider? provider, out OtherPrimitiveKey result) => throw new NotSupportedException();
    public string ToString(string? format, IFormatProvider? formatProvider) => Value;
    public override string ToString() => Value;
}

/// <summary>A wrapper over any primitive whose <c>Parse</c> refuses one value, <see cref="Refused"/>, that <c>FromStored</c> holds.</summary>
public readonly record struct Tight<T>(T Value) : IComparable<Tight<T>>, IFormattable, IParsable<Tight<T>>, IStoredValueRebuild<Tight<T>, T>
    where T : struct, IEquatable<T>, IComparable<T>, IFormattable, IParsable<T>
{
    /// <summary>One per closed type, and each closed type is used by one test only.</summary>
    public static T Refused { get; set; }

    public static Tight<T> FromStored(T stored) => new(stored);

    public static Tight<T> Parse(string s, IFormatProvider? provider)
        => T.Parse(s, CultureInfo.InvariantCulture) is var value && value.Equals(Refused) ? throw new FormatException($"'{s}' is refused today.") : new Tight<T>(value);

    public static bool TryParse(string? s, IFormatProvider? provider, out Tight<T> result) => throw new NotSupportedException();
    public int CompareTo(Tight<T> other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
    public override string ToString() => Value.ToString(null, CultureInfo.InvariantCulture);
}

/// <summary>Formats as the next number, with no rebuild.</summary>
public readonly record struct Shifted(int Value) : IComparable<Shifted>, IFormattable, IParsable<Shifted>
{
    public static Shifted Parse(string s, IFormatProvider? provider) => new(int.Parse(s, CultureInfo.InvariantCulture));
    public static bool TryParse(string? s, IFormatProvider? provider, out Shifted result) => throw new NotSupportedException();
    public int CompareTo(Shifted other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => (Value + 1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Formats as the next number, and its <c>Parse</c> refuses everything: only the rebuild can show the mismatch.</summary>
public readonly record struct ShiftedStored(int Value) : IComparable<ShiftedStored>, IFormattable, IParsable<ShiftedStored>, IStoredValueRebuild<ShiftedStored, int>
{
    public static ShiftedStored FromStored(int stored) => new(stored);
    public static ShiftedStored Parse(string s, IFormatProvider? provider) => throw new FormatException("Refused today.");
    public static bool TryParse(string? s, IFormatProvider? provider, out ShiftedStored result) => throw new NotSupportedException();
    public int CompareTo(ShiftedStored other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => (Value + 1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Formats as a word, which the integer grammar does not read.</summary>
public readonly record struct WordStored(int Value) : IComparable<WordStored>, IFormattable, IParsable<WordStored>, IStoredValueRebuild<WordStored, int>
{
    public static WordStored FromStored(int stored) => new(stored);
    public static WordStored Parse(string s, IFormatProvider? provider) => throw new FormatException("Refused today.");
    public static bool TryParse(string? s, IFormatProvider? provider, out WordStored result) => throw new NotSupportedException();
    public int CompareTo(WordStored other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => "seven";
}

/// <summary>A wrapper that writes its value in <see cref="Format"/>, whatever format it is asked for, and whose <c>Parse</c> refuses everything.</summary>
public readonly record struct Styled<T>(T Value) : IComparable<Styled<T>>, IFormattable, IParsable<Styled<T>>, IStoredValueRebuild<Styled<T>, T>
    where T : struct, IEquatable<T>, IComparable<T>, IFormattable, IParsable<T>
{
    /// <summary>One per closed type, and each closed type is used by one test only.</summary>
    public static string Format { get; set; } = "";

    public static Styled<T> FromStored(T stored) => new(stored);
    public static Styled<T> Parse(string s, IFormatProvider? provider) => throw new FormatException("Refused today.");
    public static bool TryParse(string? s, IFormatProvider? provider, out Styled<T> result) => throw new NotSupportedException();
    public int CompareTo(Styled<T> other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(Format, CultureInfo.InvariantCulture);
    public override string ToString() => Value.ToString(Format, CultureInfo.InvariantCulture);
}

/// <summary>Holds old codes through <c>FromStored</c>, and has a method of its own named as the bridge's member once was.</summary>
public readonly record struct OwnRebuild(int Value) : IComparable<OwnRebuild>, IFormattable, IParsable<OwnRebuild>, IStoredValueRebuild<OwnRebuild, int>
{
    public static OwnRebuild FromStored(int stored) => new(stored);
    public OwnRebuild RebuildStored(int stored) => throw new InvalidOperationException("The element's own RebuildStored ran.");
    public static OwnRebuild Parse(string s, IFormatProvider? provider)
        => int.Parse(s, CultureInfo.InvariantCulture) is var v && v < 0 ? throw new FormatException("Negative codes are refused today.") : new(v);
    public static bool TryParse(string? s, IFormatProvider? provider, out OwnRebuild result) => throw new NotSupportedException();
    public int CompareTo(OwnRebuild other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(CultureInfo.InvariantCulture);
}
