using System.Globalization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The boundaries of the literal parsers and formatters that the pre-tag mutation run for 11.0.0 found
/// no test on (#1062): a changed comparison or a removed statement at each of them left every test
/// passing. One row per boundary, through the public surface.
/// </summary>
/// <remarks>
/// The rows are what the grammar documented on each parser says, not a new measurement: the integer and
/// uuid rows follow PostgreSQL's hexadecimal digits (<c>0-9</c>, <c>a-f</c>, <c>A-F</c>), and the float
/// rows are the shortest text that reads back as the value with the ends of the rounding interval
/// excluded, which for these powers of two is also the shortest round-trip text.
/// </remarks>
[TestClass]
public class LiteralBoundaryTests
{
    // -----------------------------------------------------------------------
    // decimal: the exponent decimal still holds
    // -----------------------------------------------------------------------

    /// <summary>
    /// <c>1e28</c> and <c>1e-28</c> are the last powers of ten a <see cref="decimal"/> holds exactly, so
    /// they are read; the precision check must not refuse them as rounded.
    /// </summary>
    [TestMethod]
    [DataRow("1e28", "10000000000000000000000000000")]
    [DataRow("-1e28", "-10000000000000000000000000000")]
    [DataRow("7e28", "70000000000000000000000000000")]
    [DataRow("1e-28", "0.0000000000000000000000000001")]
    public void Decimal_ReadsTheLargestAndSmallestPowerOfTen(string element, string expected)
    {
        var value = decimal.Parse(expected, CultureInfo.InvariantCulture);

        Assert.AreEqual(DecimalSet.From(value), DecimalSet.Parse($"{{{element}}}", null));
        Assert.AreEqual(DecimalRange.CreateUnboundedEnd(value), DecimalRange.Parse($"[{element},)", null));
    }

    // -----------------------------------------------------------------------
    // double precision and real: input
    // -----------------------------------------------------------------------

    /// <summary>Zero with an exponent is zero: the exponent's digits are not the number's.</summary>
    [TestMethod]
    [DataRow("0e5")]
    [DataRow("0E5")]
    [DataRow("0.0e9")]
    [DataRow("-0e1")]
    public void Float_ZeroWithAnExponent_IsZero(string element)
    {
        Assert.AreEqual(Float64Set.From(0d), Float64Set.Parse($"{{{element}}}", null));
        Assert.AreEqual(Float32Set.From(0f), Float32Set.Parse($"{{{element}}}", null));
    }

    /// <summary>
    /// Non-zero digits that round to zero are out of range, as <c>float8in</c> refuses them, whichever
    /// digit they are: <c>9</c> is the last of them.
    /// </summary>
    [TestMethod]
    [DataRow("9e-400")]
    [DataRow("0.9e-400")]
    [DataRow("1e-400")]
    public void Float_NonZeroDigitsRoundingToZero_AreOutOfRange(string element)
    {
        var wide = Assert.ThrowsExactly<LiteralFormatException>(() => Float64Set.Parse($"{{{element}}}", null));
        StringAssert.Contains(wide.Message, "Out of range for double precision");

        var narrow = Assert.ThrowsExactly<LiteralFormatException>(() => Float32Set.Parse($"{{{element}}}", null));
        StringAssert.Contains(narrow.Message, "Out of range for real");
    }

    /// <summary>A text without a digit is refused by this grammar, with its rule, not by the BCL parser's.</summary>
    [TestMethod]
    [DataRow(".")]
    [DataRow("+")]
    [DataRow("-.")]
    public void Float_ATextWithoutADigit_IsRefusedNamingTheRule(string element)
    {
        var wide = Assert.ThrowsExactly<LiteralFormatException>(() => Float64Set.Parse($"{{{element}}}", null));
        StringAssert.Contains(wide.Message, "Not a finite double precision");

        var narrow = Assert.ThrowsExactly<LiteralFormatException>(() => Float32Set.Parse($"{{{element}}}", null));
        StringAssert.Contains(narrow.Message, "Not a finite real");
    }

    // -----------------------------------------------------------------------
    // double precision and real: output for a power of two
    // -----------------------------------------------------------------------

    /// <summary>
    /// Below a power of two the next double is half as far away as the one above, so the rounding
    /// interval is narrower on that side. With the interval taken as symmetric, 2^-1017 prints one unit
    /// lower in its last digit and 2^-791 and 2^-778 print fewer digits, each a text that reads back as
    /// the double below. 2^-24 is in the interval only one digit-step above the correctly rounded
    /// 16-digit candidate.
    /// </summary>
    [TestMethod]
    [DataRow(-1017, "7.120236347223045e-307")]
    [DataRow(-791, "7.678447687145631e-239")]
    [DataRow(-778, "6.290184345309701e-235")]
    [DataRow(-24, "5.960464477539063e-08")]
    [DataRow(-652, "5.351097043477547e-197")]
    [DataRow(89, "6.189700196426902e+26")]
    [DataRow(-1022, "2.2250738585072014e-308")] // the smallest normal: the subnormal below is as far away as the double above
    public void Float64_APowerOfTwo_PrintsTheShortestTextThatReadsBack(int exponent, string expected)
    {
        var value = Math.ScaleB(1.0, exponent);

        Assert.AreEqual(expected, Float64Range.FormatValue(value, null, null));
        Assert.AreEqual($"{{{expected}}}", Float64Set.From(value).ToString());
        Assert.AreEqual(value, double.Parse(expected, CultureInfo.InvariantCulture));
        Assert.AreEqual(Float64Set.From(value), Float64Set.Parse($"{{{expected}}}", null));
    }

    /// <inheritdoc cref="Float64_APowerOfTwo_PrintsTheShortestTextThatReadsBack"/>
    [TestMethod]
    [DataRow(-96, "1.2621775e-29")]
    [DataRow(87, "1.5474251e+26")]
    [DataRow(90, "1.2379401e+27")]
    [DataRow(-126, "1.1754944e-38")] // the smallest normal
    public void Float32_APowerOfTwo_PrintsTheShortestTextThatReadsBack(int exponent, string expected)
    {
        var value = MathF.ScaleB(1f, exponent);

        Assert.AreEqual(expected, Float32Range.FormatValue(value, null, null));
        Assert.AreEqual($"{{{expected}}}", Float32Set.From(value).ToString());
        Assert.AreEqual(value, float.Parse(expected, CultureInfo.InvariantCulture));
        Assert.AreEqual(Float32Set.From(value), Float32Set.Parse($"{{{expected}}}", null));
    }

    // -----------------------------------------------------------------------
    // integer: the first and last digit of each class
    // -----------------------------------------------------------------------

    /// <summary>
    /// The digits at the ends of each class, <c>0</c>/<c>9</c>, <c>a</c>/<c>f</c> and <c>A</c>/<c>F</c>,
    /// in the forms the BCL parser does not read (a base prefix, an underscore).
    /// </summary>
    [TestMethod]
    [DataRow("0x9", 9)]
    [DataRow("0x0", 0)]
    [DataRow("0xa", 10)]
    [DataRow("0xf", 15)]
    [DataRow("0xA", 10)]
    [DataRow("0xF", 15)]
    [DataRow("0x9aA", 0x9AA)]
    [DataRow("1_9", 19)]
    [DataRow("9_0", 90)]
    [DataRow("-0xa", -10)]
    public void Integer_ReadsTheDigitsAtTheEndsOfEachClass(string element, int expected)
    {
        Assert.AreEqual(Int32Set.From(expected), Int32Set.Parse($"{{{element}}}", null));
        Assert.AreEqual(Int64Set.From(expected), Int64Set.Parse($"{{{element}}}", null));
        Assert.AreEqual(Int16Set.From((short)expected), Int16Set.Parse($"{{{element}}}", null));
        Assert.AreEqual(Int32Range.CreateUnboundedEnd(expected), Int32Range.Parse($"[{element},)", null));
    }

    /// <summary>The characters next to each class are not digits.</summary>
    [TestMethod]
    [DataRow("0x:")]
    [DataRow("0x/")]
    [DataRow("0xg")]
    [DataRow("0xG")]
    [DataRow("0x`")]
    [DataRow("0x@")]
    [DataRow("0o8")]
    [DataRow("0b2")]
    public void Integer_RefusesTheCharactersNextToEachClass(string element)
        => Assert.ThrowsExactly<LiteralFormatException>(() => Int32Set.Parse($"{{{element}}}", null));

    // -----------------------------------------------------------------------
    // uuid
    // -----------------------------------------------------------------------

    /// <summary><c>A</c> and <c>a</c>, <c>F</c> and <c>f</c>, <c>0</c> and <c>9</c>: the ends of the hexadecimal digits.</summary>
    [TestMethod]
    [DataRow("A0000000-0000-0000-0000-00000000000A", "a0000000-0000-0000-0000-00000000000a")]
    [DataRow("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")]
    [DataRow("0A9F0a9f-0000-0000-0000-000000000000", "0a9f0a9f-0000-0000-0000-000000000000")]
    public void Uuid_ReadsTheDigitsAtTheEndsOfEachClass(string element, string expected)
        => Assert.AreEqual(GuidSet.From(Guid.Parse(expected)), GuidSet.Parse($"{{{element}}}", null));

    /// <summary>
    /// One character that is not a hexadecimal digit, as the first or the second of a byte's two, is
    /// refused: neither half may be read as a digit, and one good half does not carry the other.
    /// </summary>
    [TestMethod]
    [DataRow("g0000000-0000-0000-0000-000000000000")]
    [DataRow("0g000000-0000-0000-0000-000000000000")]
    [DataRow("G0000000-0000-0000-0000-000000000000")]
    [DataRow("0G000000-0000-0000-0000-000000000000")]
    [DataRow("00000000-0000-0000-0000-0000000000g0")]
    [DataRow("00000000-0000-0000-0000-00000000000g")]
    [DataRow("@0000000-0000-0000-0000-000000000000")]
    [DataRow("0`000000-0000-0000-0000-000000000000")]
    [DataRow("0:000000-0000-0000-0000-000000000000")]
    [DataRow("/0000000-0000-0000-0000-000000000000")]
    public void Uuid_RefusesOneCharacterThatIsNoDigit(string element)
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => GuidSet.Parse($"{{{element}}}", null));
        StringAssert.Contains(error.Message, "Not a valid uuid");
        Assert.IsFalse(GuidSet.TryParse($"{{{element}}}", null, out _));
    }

    // -----------------------------------------------------------------------
    // timestamptz
    // -----------------------------------------------------------------------

    /// <summary>
    /// A text that ends in <c>Z</c> and is no date and time is refused. It has no numeric offset to
    /// apply, so nothing may read it as the first instant.
    /// </summary>
    [TestMethod]
    [DataRow("2026-01-01T25:00:00Z")]
    [DataRow("2026-13-01T00:00:00Z")]
    [DataRow("2026-01-01Z")]
    [DataRow("Z")]
    public void DateTimeOffset_AnInvalidTextEndingInZ_IsRefused(string element)
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => DateTimeOffsetSet.Parse($"{{\"{element}\"}}", null));
        Assert.ThrowsExactly<LiteralFormatException>(() => DateTimeOffsetRange.Parse($"[\"{element}\",)", null));
        Assert.IsFalse(DateTimeOffsetSet.TryParse($"{{\"{element}\"}}", null, out _));
    }

    // -----------------------------------------------------------------------
    // range bounds: quotes and escapes
    // -----------------------------------------------------------------------

    /// <summary>What a quote and a backslash do in a bound whose text is still a number.</summary>
    [TestMethod]
    [DataRow("""[\1,5)""", "[1,4]")]
    [DataRow("""["1",5)""", "[1,4]")]
    [DataRow("""["1"2,"2"0)""", "[12,19]")]
    [DataRow("""[1,"5")""", "[1,4]")]
    [DataRow("""[\1\2,2\0)""", "[12,19]")]
    public void RangeBound_QuotesAndEscapes_KeepTheText(string literal, string expected)
        => Assert.AreEqual(expected, Int32Range.Parse(literal, null).ToString());

    /// <summary>
    /// An escaped backslash and a doubled quote inside quotes are bound text, so the bound is not a
    /// number; and a quote left open is refused in either bound. None of them may be dropped to leave
    /// the digits around it.
    /// </summary>
    [TestMethod]
    [DataRow("""[\\1,5)""")]
    [DataRow("""[1,\\5)""")]
    [DataRow("""["1""2",50)""")]
    [DataRow("""[1,"2""0")""")]
    [DataRow("""["1,5)""")]
    [DataRow("""[1,"5)""")]
    [DataRow("""[1,5")""")]
    public void RangeBound_EscapedAndUnterminatedText_IsRefused(string literal)
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => Int32Range.Parse(literal, null));
        Assert.IsFalse(Int32Range.TryParse(literal, null, out _));
    }

    /// <summary>
    /// A doubled quote inside quotes is one quote of the bound's text and the quoted section goes on,
    /// so the refusal is the element's, of the text with the quote in it, and not an unterminated quote.
    /// </summary>
    [TestMethod]
    public void RangeBound_ADoubledQuote_StaysInsideTheQuotedSection()
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => Int32Range.Parse("""["1""2",5)""", null));

        Assert.IsFalse(error.Message.Contains("unterminated", StringComparison.Ordinal), error.Message);
    }

    /// <summary>
    /// In a multirange literal a quoted or escaped bracket is bound text and does not end its range,
    /// so the refusal is of the bound, an integer that is none, and the next range is not cut off it.
    /// </summary>
    [TestMethod]
    [DataRow("""{["1]",5),[7,9)}""")]
    [DataRow("""{[1\],5),[7,9)}""")]
    [DataRow("""{[1,"5)"),[7,9)}""")]
    [DataRow("""{[1,5\)),[7,9)}""")]
    public void RangeSetLiteral_AQuotedOrEscapedBracket_IsBoundText(string literal)
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => Int32RangeSet.Parse(literal, null));

        StringAssert.Contains(error.Message, "Expected an integer");
    }

    // -----------------------------------------------------------------------
    // array literals: the dimension decoration and nested braces
    // -----------------------------------------------------------------------

    /// <summary>
    /// A decoration needs its <c>=</c>, and a bound is decimal digits only. Each is a refused literal,
    /// a <see cref="FormatException"/>, never an index past the text.
    /// </summary>
    [TestMethod]
    [DataRow("[1]")]
    [DataRow("[1:2]")]
    [DataRow("[1:2] ")]
    [DataRow("[1:2]x{1,2}")]
    [DataRow("[1:2]{1,2}")]
    [DataRow("[1:2\0]={1,2}")]
    [DataRow("[1\0:2]={1,2}")]
    [DataRow("[:2]={1,2}")]
    [DataRow("{{}")]
    [DataRow("{{{}}")]
    public void Array_AMalformedDecorationOrNest_IsRefused(string literal)
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => Int32Set.Parse(literal, null));
        Assert.IsFalse(Int32Set.TryParse(literal, null, out _));
    }

    /// <summary>Whitespace after the comma between nested empty arrays is skipped, as before it.</summary>
    [TestMethod]
    [DataRow("{{}, {}}")]
    [DataRow("{{},\t{}}")]
    [DataRow("{{{}, {}}, {{}, {}}}")]
    public void Array_NestedEmpties_AllowWhitespaceAfterTheComma(string literal)
        => Assert.AreEqual("{}", Int32Set.Parse(literal, null).ToString());

    /// <summary>A second dimension is named as such, in a decoration and in the braces.</summary>
    [TestMethod]
    [DataRow("[1:1][1:1]={{1}}")]
    [DataRow("{{1}}")]
    [DataRow("{1,{2}}")]
    public void Array_ASecondDimension_IsRefusedNamingIt(string literal)
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => Int32Set.Parse(literal, null));

        StringAssert.Contains(error.Message, "multi-dimensional");
    }

    /// <summary>A backslash that ends a quoted element has nothing to escape.</summary>
    [TestMethod]
    public void Array_AnEscapeAtTheEndOfAQuotedElement_IsRefusedNamingIt()
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => StringSet.Parse("""{"a\}""", null));

        StringAssert.Contains(error.Message, "unterminated escape sequence");
        Assert.IsFalse(StringSet.TryParse("""{"a\}""", null, out _));
    }

    // -----------------------------------------------------------------------
    // text elements: surrogate pairs
    // -----------------------------------------------------------------------

    /// <summary>
    /// The scan for a lone surrogate goes on after each pair from where the pair ended, so a second
    /// pair further on is still a pair.
    /// </summary>
    [TestMethod]
    [DataRow("\U0001F600a\U0001F600")]
    [DataRow("a\U0001F600bcd\U0001F600\U0001F600")]
    [DataRow("\U0001F600abcde\U0001F600")]
    public void Text_TwoSurrogatePairsApart_AreValid(string element)
    {
        Assert.AreEqual(1, StringSet.From(element).Count);
        Assert.AreEqual(StringSet.From(element), StringSet.Parse(StringSet.From(element).ToString(), null));
    }

    /// <summary>A lone surrogate after a pair is found where it is.</summary>
    [TestMethod]
    public void Text_ALoneSurrogateAfterAPair_IsNamedAtItsIndex()
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("\U0001F600a\uD800"));

        StringAssert.Contains(error.Message, "U+D800 at index 3");
    }

    // -----------------------------------------------------------------------
    // wrapper elements: no provider is the invariant text
    // -----------------------------------------------------------------------

    /// <summary>
    /// Without a format, an element's text under no provider, and under the invariant one, is its
    /// invariant text, whatever the current culture is; another provider gives the element's own text
    /// under it, which is display text.
    /// </summary>
    [TestMethod]
    public void WrapperElement_WithoutAProvider_FormatsInvariant()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var value = new ProviderForwardingAmount(1.5m);

            Assert.AreEqual("1.5", DecimalSet<ProviderForwardingAmount>.FormatValue(value, null, null));
            Assert.AreEqual("1.5", DecimalSet<ProviderForwardingAmount>.FormatValue(value, null, CultureInfo.InvariantCulture));
            Assert.AreEqual("1,5", DecimalSet<ProviderForwardingAmount>.FormatValue(value, null, CultureInfo.GetCultureInfo("de-DE")));
            Assert.AreEqual("{1.5}", DecimalSet<ProviderForwardingAmount>.From(value).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// A decimal wrapper that hands the provider on as it got it, as a generated one does: a
    /// <see langword="null"/> provider is then the current culture.
    /// </summary>
    private readonly record struct ProviderForwardingAmount(decimal Value)
        : IFormattable, IParsable<ProviderForwardingAmount>, IComparable<ProviderForwardingAmount>
    {
        public static ProviderForwardingAmount Parse(string s, IFormatProvider? provider)
            => new(decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture));

        public static bool TryParse(string? s, IFormatProvider? provider, out ProviderForwardingAmount result)
        {
            var ok = decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var value);
            result = new ProviderForwardingAmount(value);
            return ok;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);

        public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

        public int CompareTo(ProviderForwardingAmount other) => Value.CompareTo(other.Value);
    }
}
