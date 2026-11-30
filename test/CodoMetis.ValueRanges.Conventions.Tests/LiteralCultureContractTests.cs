using System.Globalization;
using System.Text;
using System.Text.Unicode;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The literal must not depend on the current culture. <c>ToString(null, null)</c> — what string
/// interpolation, <c>string.Format</c> and logging renderers call — must produce exactly the
/// invariant literal for every shape of every range type, every multirange and every value set.
/// </summary>
/// <remarks>
/// Before 9.0.0 the three range types without a <c>FormatValue</c> override (<c>Int32Range</c>,
/// <c>Int64Range</c>, <c>DecimalRange</c>) formatted a null provider in the current culture.
/// Under <c>de-DE</c>, <c>$"{DecimalRange [1.5,2)}"</c> was <c>[1,5,2)</c>, which the parser reads
/// back as <c>[1,52)</c> — a different range, silently. Under <c>sv-SE</c> a negative bound took
/// U+2212 as its minus sign and no longer parsed. An empty format string is swept alongside
/// <see langword="null"/>: .NET treats the two identically, so the literal must as well.
/// </remarks>
[TestClass]
public sealed class LiteralCultureContractTests
{
    /// <summary>
    /// Comma decimal separator; U+2212 minus; Arabic decimal separator and bidi marks; a non-Gregorian
    /// calendar; a calendar that covers 1900 to 2077 only and throws for a date outside it (#552).
    /// </summary>
    private static readonly string[] Cultures = ["de-DE", "sv-SE", "fa-IR", "th-TH", "ar-SA"];

    [TestMethod]
    public void EveryRangeShape_FormatsTheInvariantLiteral_InAnyCurrentCulture()
    {
        foreach (var (rangeType, elementType) in RangeProbes.AllRangeTypes())
            Reflect.InvokeGeneric(typeof(LiteralCultureContractTests), nameof(AssertRangeShapes), rangeType, elementType);
    }

    private static void AssertRangeShapes<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        foreach (var range in RangeProbes.Shapes<TRange, T>())
        {
            AssertCultureFree($"{typeof(TRange).Name}.{range.GetType().Name}", (IFormattable)range);
            AssertCultureFree($"RangeSet<{typeof(TRange).Name}>", TSet.From([range]));
        }
    }

    [TestMethod]
    public void EverySetType_FormatsTheInvariantLiteral_InAnyCurrentCulture()
    {
        foreach (var (setType, elementType) in SetProbes.AllSetTypes())
            Reflect.InvokeGeneric(typeof(LiteralCultureContractTests), nameof(AssertSet), setType, elementType);
    }

    private static void AssertSet<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
        => AssertCultureFree(typeof(TSet).Name, TSet.From(SetProbes.For<T>()));

    private static void AssertCultureFree(string label, IFormattable value)
    {
        var literal  = value.ToString(null, CultureInfo.InvariantCulture);
        var original = CultureInfo.CurrentCulture;

        foreach (var culture in Cultures)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                Assert.AreEqual(literal, value.ToString(null, null),
                    $"{label} under {culture}: ToString(null, null) — what $\"{{value}}\" calls — is not the "
                  + "invariant literal. A FormatValue is formatting a null provider in the current culture.");
                Assert.AreEqual(literal, value.ToString(),
                    $"{label} under {culture}: ToString() is not the invariant literal.");
                Assert.AreEqual(literal, value.ToString("", null),
                    $"{label} under {culture}: ToString(\"\", null) is not the invariant literal. An empty "
                  + "format is the general format, exactly like null, and must not count as an explicit one.");

                // Interpolation and UTF-8 writers reach the value through its span forms, not ToString (#41).
                Assert.AreEqual(literal, $"{value}",
                    $"{label} under {culture}: $\"{{value}}\" is not the invariant literal.");
                Assert.AreEqual(literal, SpanText.Chars((ISpanFormattable)value, null, null),
                    $"{label} under {culture}: TryFormat(char, \"\", null) is not the invariant literal.");
                Assert.AreEqual(literal, Encoding.UTF8.GetString(SpanText.Utf8((IUtf8SpanFormattable)value, null, null)),
                    $"{label} under {culture}: TryFormat(byte, \"\", null) is not the invariant literal.");
                var utf8 = new byte[4096];
                Assert.IsTrue(Utf8.TryWrite(utf8, $"{value}", out var utf8Written), $"{label}: Utf8.TryWrite did not fit.");
                Assert.AreEqual(literal, Encoding.UTF8.GetString(utf8, 0, utf8Written),
                    $"{label} under {culture}: Utf8.TryWrite($\"{{value}}\") is not the invariant literal.");
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }
        }
    }
}
