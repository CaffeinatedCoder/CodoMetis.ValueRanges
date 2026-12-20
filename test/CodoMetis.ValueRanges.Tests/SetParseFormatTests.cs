using System.Globalization;

namespace CodoMetis.ValueRanges.Tests;

[TestClass]
public class SetParseFormatTests
{
    // -----------------------------------------------------------------------
    // ToString — PostgreSQL array literal syntax
    // -----------------------------------------------------------------------

    [TestMethod]
    public void ToString_Empty_ReturnsEmptyBraces()
    {
        Assert.AreEqual("{}", Int32Set.Empty.ToString());
        Assert.AreEqual("{}", StringSet.Empty.ToString());
    }

    [TestMethod]
    public void ToString_Numbers_CanonicalOrderInvariant()
        => Assert.AreEqual("{1,2,10}", Int32Set.From(10, 2, 1).ToString());

    [TestMethod]
    public void ToString_Decimals_InvariantCulture()
        // Under a comma-decimal culture (de-DE) a current-culture bug would print "1,5".
        => Assert.AreEqual("{1.5,2.25}", DecimalSet.From(2.25m, 1.5m).ToString());

    [TestMethod]
    public void TimeSet_FormatValue_WithAFormat_UsesTheProvider()
    {
        // A provider applies with an explicit format, and only then. "t" is the one standard format
        // of a TimeOnly that reads the culture: 09:30 in the invariant one, 9:30 AM in en-US.
        var english = CultureInfo.GetCultureInfo("en-US");
        var time    = new TimeOnly(9, 30);

        Assert.AreNotEqual(time.ToString("t", CultureInfo.InvariantCulture), time.ToString("t", english));
        Assert.AreEqual(time.ToString("t", english), TimeSet.FormatValue(time, "t", english));
        Assert.AreEqual("09:30", TimeSet.FormatValue(time, "t", null));
        Assert.AreEqual("09:30:00.0000000", TimeSet.FormatValue(time, null, english));
    }

    [TestMethod]
    public void ToString_SimpleStrings_Unquoted()
        => Assert.AreEqual("{a,b}", StringSet.From("b", "a").ToString());

    [TestMethod]
    public void ToString_StringWithSpace_Quoted()
        => Assert.AreEqual("{\"a b\"}", StringSet.From("a b").ToString());

    [TestMethod]
    public void ToString_StringWithComma_Quoted()
        => Assert.AreEqual("{\"a,b\"}", StringSet.From("a,b").ToString());

    [TestMethod]
    public void ToString_StringWithQuote_EscapedAndQuoted()
        => Assert.AreEqual("{\"a\\\"b\"}", StringSet.From("a\"b").ToString());

    [TestMethod]
    public void ToString_StringWithBackslash_EscapedAndQuoted()
        => Assert.AreEqual("{\"a\\\\b\"}", StringSet.From(@"a\b").ToString());

    [TestMethod]
    public void ToString_EmptyString_Quoted()
        => Assert.AreEqual("{\"\"}", StringSet.From("").ToString());

    [TestMethod]
    public void ToString_LiteralNullWord_Quoted()
        => Assert.AreEqual("{\"NULL\"}", StringSet.From("NULL").ToString());

    [TestMethod]
    public void ToString_Dates_Iso8601()
    {
        var set = DateSet.From(new DateOnly(2024, 12, 24), new DateOnly(2024, 1, 1));

        Assert.AreEqual("{2024-01-01,2024-12-24}", set.ToString());
    }

    // -----------------------------------------------------------------------
    // Parse
    // -----------------------------------------------------------------------

    [TestMethod]
    public void Parse_Empty_ReturnsEmptySingleton()
        => Assert.AreSame(Int32Set.Empty, Int32Set.Parse("{}", CultureInfo.InvariantCulture));

    [TestMethod]
    public void Parse_UnsortedWithDuplicates_Normalizes()
    {
        var set = Int32Set.Parse("{2,1,2}", CultureInfo.InvariantCulture);

        CollectionAssert.AreEqual(new[] { 1, 2 }, set.Values.ToArray());
    }

    [TestMethod]
    public void Parse_ToleratesWhitespace()
    {
        var set = Int32Set.Parse(" { 1 , 2 } ", CultureInfo.InvariantCulture);

        CollectionAssert.AreEqual(new[] { 1, 2 }, set.Values.ToArray());
    }

    [TestMethod]
    public void Parse_QuotedStrings_UnescapesAndPreserves()
    {
        var set = StringSet.Parse("{\"a b\",\"a\\\"b\",\"a\\\\b\",\"\"}", CultureInfo.InvariantCulture);

        CollectionAssert.AreEqual(new[] { "", "a b", "a\"b", @"a\b" }, set.Values.ToArray());
    }

    [TestMethod]
    public void Parse_QuotedNullWord_IsAValue()
    {
        var set = StringSet.Parse("{\"NULL\"}", CultureInfo.InvariantCulture);

        Assert.IsTrue(set.Contains("NULL"));
    }

    [TestMethod]
    public void Parse_UnquotedNull_Throws()
        => Assert.ThrowsExactly<LiteralFormatException>(
            () => StringSet.Parse("{a,NULL}", CultureInfo.InvariantCulture));

    [TestMethod]
    public void Parse_MissingBraces_Throws()
        => Assert.ThrowsExactly<LiteralFormatException>(
            () => Int32Set.Parse("1,2", CultureInfo.InvariantCulture));

    [TestMethod]
    public void Parse_EmptyUnquotedElement_Throws()
        => Assert.ThrowsExactly<LiteralFormatException>(
            () => Int32Set.Parse("{1,,2}", CultureInfo.InvariantCulture));

    [TestMethod]
    public void Parse_UnterminatedQuote_Throws()
        => Assert.ThrowsExactly<LiteralFormatException>(
            () => StringSet.Parse("{\"a}", CultureInfo.InvariantCulture));

    [TestMethod]
    public void Parse_InvalidElement_Throws()
        => Assert.ThrowsExactly<LiteralFormatException>(
            () => Int32Set.Parse("{a}", CultureInfo.InvariantCulture));

    [TestMethod]
    public void TryParse_Invalid_ReturnsFalseAndEmpty()
    {
        Assert.IsFalse(Int32Set.TryParse("nonsense", CultureInfo.InvariantCulture, out var result));
        Assert.AreSame(Int32Set.Empty, result);
    }

    [TestMethod]
    public void TryParse_Valid_ReturnsTrue()
    {
        Assert.IsTrue(Int32Set.TryParse("{1,2}", CultureInfo.InvariantCulture, out var result));
        Assert.AreEqual(Int32Set.From(1, 2), result);
    }

    // -----------------------------------------------------------------------
    // Round trips
    // -----------------------------------------------------------------------

    [TestMethod]
    public void RoundTrip_Strings_IncludingSpecialCharacters()
    {
        var original = StringSet.From("plain", "with space", "with,comma", "with\"quote", @"with\backslash", "", "NULL");

        var parsed = StringSet.Parse(original.ToString(), CultureInfo.InvariantCulture);

        Assert.AreEqual(original, parsed);
    }

    [TestMethod]
    public void RoundTrip_AllClosedTypes()
    {
        Assert.AreEqual(Int16Set.From((short)1, (short)2), Int16Set.Parse(Int16Set.From((short)1, (short)2).ToString(), null));
        Assert.AreEqual(Int32Set.From(1, 2), Int32Set.Parse(Int32Set.From(1, 2).ToString(), null));
        Assert.AreEqual(Int64Set.From(1L, 2L), Int64Set.Parse(Int64Set.From(1L, 2L).ToString(), null));
        Assert.AreEqual(DecimalSet.From(1.5m), DecimalSet.Parse(DecimalSet.From(1.5m).ToString(), null));

        var guids = GuidSet.From(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        Assert.AreEqual(guids, GuidSet.Parse(guids.ToString(), null));

        var dates = DateSet.From(new DateOnly(2024, 1, 1));
        Assert.AreEqual(dates, DateSet.Parse(dates.ToString(), null));

        var times = TimeSet.From(new TimeOnly(9, 30, 15));
        Assert.AreEqual(times, TimeSet.Parse(times.ToString(), null));

        var timestamps = DateTimeSet.From(new DateTime(2024, 1, 1, 8, 0, 0, DateTimeKind.Unspecified));
        Assert.AreEqual(timestamps, DateTimeSet.Parse(timestamps.ToString(), null));

        var instants = DateTimeOffsetSet.From(new DateTimeOffset(2024, 1, 1, 8, 0, 0, TimeSpan.FromHours(2)));
        Assert.AreEqual(instants, DateTimeOffsetSet.Parse(instants.ToString(), null));
    }

    // -----------------------------------------------------------------------
    // Guid elements — PostgreSQL's uuid_in grammar, not Guid.Parse's (#78, #129)
    // -----------------------------------------------------------------------

    private static readonly Guid Uuid = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    /// <summary>
    /// The spellings <c>uuid_in</c> reads: hyphens after any group of four or none at all, braces,
    /// either case. <c>Guid.Parse</c> refuses the hyphen-group form; PostgreSQL reads it.
    /// </summary>
    [TestMethod]
    [DataRow("6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("6F9619FF-8B86-D011-B42D-00C04FC964FF")]
    [DataRow("6f9619ff8b86d011b42d00c04fc964ff")]
    [DataRow("6f96-19ff-8b86-d011-b42d-00c0-4fc9-64ff")]
    [DataRow("6f9619ff8b86-d011b42d00c04fc964ff")]
    [DataRow("{6f9619ff-8b86-d011-b42d-00c04fc964ff}")]
    [DataRow("{6f9619ff8b86d011b42d00c04fc964ff}")]
    public void GuidElement_ReadsEverySpellingUuidInReads(string element)
    {
        var expected = GuidSet.From(Uuid);

        Assert.AreEqual(expected, GuidSet.Parse($"{{\"{element}\"}}", null));
        Assert.AreEqual(GuidSet<TestId>.From(TestId.FromGuid(Uuid)), GuidSet<TestId>.Parse($"{{\"{element}\"}}", null));
    }

    /// <summary>
    /// What <c>uuid_in</c> refuses and <c>Guid.Parse</c> would read: the <c>P</c> and <c>X</c>
    /// formats, whitespace at either end (which <c>Guid.Parse</c> trims, even a no-break space), a
    /// hyphen after two digits or after the last group, an unclosed brace, and <c>urn:uuid:</c>.
    /// </summary>
    [TestMethod]
    [DataRow("(6f9619ff-8b86-d011-b42d-00c04fc964ff)")]
    [DataRow("{0x6f9619ff,0x8b86,0xd011,{0xb4,0x2d,0x00,0xc0,0x4f,0xc9,0x64,0xff}}")]
    [DataRow(" 6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("6f9619ff-8b86-d011-b42d-00c04fc964ff ")]
    [DataRow("\u00A06f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("6f-9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("6f9619ff-8b86-d011-b42d-00c04fc964ff-")]
    [DataRow("{6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("6f9619ff-8b86-d011-b42d-00c04fc964f")]
    [DataRow("6f9619ff-8b86-d011-b42d-00c04fc964ffa")]
    [DataRow("urn:uuid:6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [DataRow("")]
    public void GuidElement_RefusesWhatUuidInRefuses(string element)
    {
        var literal = $"{{\"{element.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"}}";

        var error = Assert.ThrowsExactly<LiteralFormatException>(() => GuidSet.Parse(literal, null));
        StringAssert.Contains(error.Message, "Not a valid uuid");
        Assert.IsFalse(GuidSet.TryParse(literal, null, out _));
        Assert.ThrowsExactly<LiteralFormatException>(() => GuidSet<TestId>.Parse(literal, null));
    }

    /// <summary>The literal written is the <c>D</c> form, which is what <c>uuid_out</c> prints.</summary>
    [TestMethod]
    public void GuidElement_WritesTheDForm()
        => Assert.AreEqual("{6f9619ff-8b86-d011-b42d-00c04fc964ff}", GuidSet.From(Uuid).ToString());

    // -----------------------------------------------------------------------
    // String elements — a NUL character, which PostgreSQL text cannot hold (#133)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Every construction path refuses U+0000 naming the rule: the literal (bare, quoted, escaped),
    /// <c>TryParse</c>, <c>From</c> (both overloads), <c>Add</c>, JSON, and the wrapper arity through
    /// its element's text form. Before 10.0.0 the set parsed and failed at save time.
    /// </summary>
    [TestMethod]
    [DataRow("{a\0b}")]
    [DataRow("{\"a\0b\"}")]
    [DataRow("{a\\\0b}")]
    [DataRow("{\0}")]
    public void StringElement_WithANulCharacter_IsRefusedByTheLiteral(string literal)
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => StringSet.Parse(literal, null));
        StringAssert.Contains(error.Message, "NUL");
        Assert.IsFalse(StringSet.TryParse(literal, null, out _));
        Assert.ThrowsExactly<LiteralFormatException>(() => StringSet<TestPermission>.Parse(literal.Replace("a", "a."), null));
    }

    [TestMethod]
    public void StringElement_WithANulCharacter_IsRefusedAtConstruction()
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() => StringSet.From(["a\0b"]));
        StringAssert.Contains(error.Message, "NUL");
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a", "\0"));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a").Add("a\0b"));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a").Contains("\0"));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<StringSet>("[\"a\\u0000b\"]"));

        var element = TestPermission.Parse("a.\0b", null);
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.From([element]));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.From(element));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.Empty.Add(element));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<StringSet<TestPermission>>("[\"a.\\u0000b\"]"));
    }

    /// <summary>Only NUL and a lone surrogate: every other character, including a no-break space, a control character or a paired surrogate, is text.</summary>
    [TestMethod]
    public void StringElement_EveryOtherCharacter_IsText()
        => Assert.AreEqual(StringSet.From("a\u0001b", " ", "é", "a😀b"), StringSet.Parse("{a\u0001b,\" \",é,a😀b}", null));

    // -----------------------------------------------------------------------
    // String elements — a lone UTF-16 surrogate, which UTF-8 text cannot hold (#595)
    // -----------------------------------------------------------------------

    /// <summary>
    /// A high surrogate with no low one after it, or a low one with no high one before it, has no UTF-8
    /// form: System.Text.Json wrote it as U+FFFD, so the set read back was another set, and PostgreSQL
    /// cannot store it. Every construction path refuses it as it refuses a NUL. Before 11.0.0 the set was built.
    /// </summary>
    /// <remarks>
    /// Not <c>[DataRow]</c>: an attribute's string is stored as UTF-8, so a lone surrogate there reaches
    /// the test as U+FFFD.
    /// </remarks>
    [TestMethod]
    [DynamicData(nameof(LoneSurrogateLiterals))]
    public void StringElement_WithALoneSurrogate_IsRefusedByTheLiteral(string literal)
    {
        var error = Assert.ThrowsExactly<LiteralFormatException>(() => StringSet.Parse(literal, null));
        StringAssert.Contains(error.Message, "surrogate");
        Assert.IsFalse(StringSet.TryParse(literal, null, out _));
        Assert.ThrowsExactly<LiteralFormatException>(() => StringSet<TestPermission>.Parse(literal.Replace("{", "{a."), null));
        Assert.ThrowsExactly<LiteralFormatException>(() => System.ComponentModel.TypeDescriptor.GetConverter(typeof(StringSet)).ConvertFromInvariantString(literal));
    }

    public static IEnumerable<object[]> LoneSurrogateLiterals =>
    [
        ["{a\uD800b}"], ["{\"a\uDC00b\"}"], ["{a\\\uD800}"], ["{\uDC00\uD800}"], ["{😀\uD800}"]
    ];

    [TestMethod]
    public void StringElement_WithALoneSurrogate_IsRefusedAtConstruction()
    {
        var error = Assert.ThrowsExactly<ArgumentException>(() => StringSet.From(["a\uD800b"]));
        StringAssert.Contains(error.Message, "surrogate");
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a", "\uDC00"));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a").Add("b\uD800"));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet.From("a").Contains("\uDC00"));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<StringSet>("[\"a\\uD800b\"]"));

        var element = TestPermission.Parse("a.\uD800", null);
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.From([element]));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.From(element));
        Assert.ThrowsExactly<ArgumentException>(() => StringSet<TestPermission>.Empty.Add(element));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<StringSet<TestPermission>>("[\"a.\\uDC00\"]"));
    }

    /// <summary>Decimal elements parse with PostgreSQL's numeric grammar; a group separator is not part of it.</summary>
    [TestMethod]
    public void DecimalElement_WithAGroupSeparator_IsRejected()
        => Assert.ThrowsExactly<LiteralFormatException>(() => DecimalSet.Parse("{\"1,000\"}", null));

    // The wrapper arity reads the same grammar, whatever its element's Parse accepts. TestMoney is
    // the generated shape — decimal.Parse with NumberStyles.Number — which allows group separators
    // and no exponent: the opposite of PostgreSQL's numeric grammar on both counts.

    /// <summary>
    /// A group separator is refused by the wrapper arity too. Before 9.0.0 the raw text reached
    /// <c>TestMoney.Parse</c>, and <c>{"1,5"}</c> was fifteen, silently.
    /// </summary>
    [TestMethod]
    public void WrapperDecimalElement_WithAGroupSeparator_IsRejected()
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => DecimalSet<TestMoney>.Parse("{\"1,5\"}", null));
        Assert.ThrowsExactly<LiteralFormatException>(() => DecimalSet<TestMoney>.Parse("{\"1,000.5\"}", null));
        Assert.IsFalse(DecimalSet<TestMoney>.TryParse("{\"1,000\"}", null, out _));
    }

    /// <summary>Exponent notation is numeric grammar, and reads as it does for the primitive family.</summary>
    [TestMethod]
    public void WrapperDecimalElement_InExponentNotation_ReadsLikeThePrimitive()
    {
        Assert.AreEqual(DecimalSet<TestMoney>.From(new TestMoney(1000m)), DecimalSet<TestMoney>.Parse("{1e3}", null));
        Assert.AreEqual(DecimalSet.Parse("{1.5E-1}", null).ToString(), DecimalSet<TestMoney>.Parse("{1.5E-1}", null).ToString());
    }

    /// <summary>Parsing with the family grammar first must not cost the element its scale.</summary>
    [TestMethod]
    public void WrapperDecimalElement_KeepsItsScale()
        => Assert.AreEqual("{1.50,12.500}", DecimalSet<TestMoney>.Parse("{12.500,1.50}", null).ToString());

    // -----------------------------------------------------------------------
    // The array_in grammar — every expectation below is what PostgreSQL 17 answers for the same
    // text cast to text[] (LiteralGrammarParityTests in the integration project asks a live
    // server). Before 9.0.0 the unquoted element ran to the next comma or quote with no escapes
    // and no structural characters, so {a\,b} was two elements and {{a,b}} a one-dimensional set
    // of "{a" and "b}" — both silently.
    // -----------------------------------------------------------------------

    /// <summary>A backslash escapes the next character in an unquoted element too.</summary>
    [TestMethod]
    [DataRow(@"{a\,b}", "a,b")]
    [DataRow(@"{a\\b}", @"a\b")]
    [DataRow("{\\\"a}", "\"a")]
    [DataRow(@"{a\ }", "a ")]
    [DataRow(@"{\ a}", " a")]
    [DataRow(@"{a b\ }", "a b ")]
    [DataRow(@"{a\}b}", "a}b")]
    [DataRow(@"{\{a}", "{a")]
    public void Parse_UnquotedElement_HonoursBackslashEscapes(string literal, string expected)
        => Assert.AreEqual(StringSet.From(expected), StringSet.Parse(literal, null));

    /// <summary>
    /// An escaped <c>NULL</c> is the four-character string, as a quoted one is: only a bare,
    /// unescaped <c>NULL</c> is the null marker.
    /// </summary>
    [TestMethod]
    public void Parse_EscapedNullWord_IsAValue()
        => Assert.AreEqual(StringSet.From("NULL"), StringSet.Parse(@"{N\ULL}", null));

    /// <summary>Whitespace around an unquoted element is dropped; whitespace inside it is kept.</summary>
    [TestMethod]
    public void Parse_UnquotedElement_KeepsInnerWhitespace()
    {
        Assert.AreEqual(StringSet.From("a b"), StringSet.Parse("{ a b }", null));
        Assert.AreEqual(StringSet.From("a", "b"), StringSet.Parse("{\"a\" , \"b\"}", null));

        // Only ASCII whitespace surrounds an element; a no-break space is element text, as in PostgreSQL.
        Assert.AreEqual(StringSet.From("\u00A0a"), StringSet.Parse("{\u00A0a}", null));
    }

    /// <summary>
    /// A quoted or escaped string element keeps its surrounding whitespace, as PostgreSQL's
    /// <c>textin</c> does: <c>'{" ab "}'::text[]</c> is <c>{" ab "}</c>. Only the temporal families
    /// strip it (#70), so the trim must never move into the shared array parser.
    /// </summary>
    [TestMethod]
    public void Parse_QuotedOrEscapedStringElement_KeepsSurroundingWhitespace()
    {
        Assert.AreEqual(StringSet.From(" ab "), StringSet.Parse("{\" ab \"}", null));
        Assert.AreEqual(StringSet.From("\tab"), StringSet.Parse("{\"\tab\"}", null));
        Assert.AreEqual(StringSet.From(" ab"), StringSet.Parse("{\\ ab}", null));
        Assert.AreEqual(StringSet.From(" "), StringSet.Parse("{\" \"}", null));
        Assert.AreEqual("{\" ab \"}", StringSet.Parse("{\" ab \"}", null).ToString());
    }

    /// <summary>
    /// A quoted or escaped temporal element with whitespace at either end reads as the element
    /// without it, as PostgreSQL's <c>date_in</c>, <c>timestamp_in</c>, <c>timestamptz_in</c> and
    /// <c>time_in</c> read it.
    /// </summary>
    /// <remarks>
    /// Until 9.1.0 the whitespace reached the strict ISO grammar and the literal threw, where
    /// <c>'{" 2026-01-01"}'::date[]</c> is <c>{2026-01-01}</c> (#70).
    /// </remarks>
    [TestMethod]
    public void Parse_QuotedTemporalElementWithSurroundingWhitespace_ReadsTheTrimmedElement()
    {
        Assert.AreEqual(DateSet.From(new DateOnly(2026, 1, 1)), DateSet.Parse("{\" 2026-01-01\"}", null));
        Assert.AreEqual(DateSet.From(new DateOnly(2026, 1, 1)), DateSet.Parse("{\\\t2026-01-01}", null));
        Assert.AreEqual(TimeSet.From(new TimeOnly(9, 0)), TimeSet.Parse("{\"09:00\n\"}", null));
        Assert.AreEqual(
            DateTimeSet.From(new DateTime(2026, 1, 1, 10, 0, 0)),
            DateTimeSet.Parse("{\" 2026-01-01 10:00:00 \"}", null));
        Assert.AreEqual(
            DateTimeOffsetSet.From(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero)),
            DateTimeOffsetSet.Parse("{\"2026-01-01 10:00:00+00\\ \"}", null));
        Assert.AreEqual(
            DateSet.From(new DateOnly(2026, 1, 1)),
            System.Text.Json.JsonSerializer.Deserialize<DateSet>("[\" 2026-01-01\"]"));
    }

    /// <summary>
    /// Only ASCII whitespace is stripped from a temporal element, and an element of only whitespace
    /// is still rejected — as PostgreSQL rejects both.
    /// </summary>
    [TestMethod]
    [DataRow("{\"\u00A02026-01-01\"}")]
    [DataRow("{\"2026-01-01\u2003\"}")]
    [DataRow("{\" \"}")]
    [DataRow("{\\ }")]
    public void Parse_TemporalElement_NonAsciiOrOnlyWhitespace_IsRejected(string literal)
        => Assert.ThrowsExactly<LiteralFormatException>(() => DateSet.Parse(literal, null));

    /// <summary>
    /// Text PostgreSQL refuses, or reads as something a one-dimensional set cannot be. A nested
    /// brace is a multi-dimensional array; an unescaped brace or quote inside an unquoted element,
    /// text after a quoted one, a dangling escape and a missing element are malformed.
    /// </summary>
    [TestMethod]
    [DataRow("{{a,b}}")]
    [DataRow("{{a},{b}}")]
    [DataRow("{a}b}")]
    [DataRow("{a{b}")]
    [DataRow("{a\"b}")]
    [DataRow("{a\"}")]
    [DataRow("{a\"b\"c}")]
    [DataRow("{\"a\"b}")]
    [DataRow("{\"x\" y}")]
    [DataRow(@"{a\}")]
    [DataRow("{a,}")]
    [DataRow("{,a}")]
    [DataRow("{a,,b}")]
    [DataRow("{\"a\",}")]
    [DataRow("{\"a\"bc}")]      // text after a quoted element, with more after it than one character
    [DataRow("{ab")]            // both braces, not either one
    [DataRow("ab}")]
    public void Parse_MalformedArrayLiteral_IsRejected(string literal)
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => StringSet.Parse(literal, null));
        Assert.IsFalse(StringSet.TryParse(literal, null, out _));
    }

    /// <summary>
    /// Whatever the grammar reads, the formatter must still quote everything that needs it:
    /// <c>Parse(Format(x)) == x</c> for strings made of every character the grammar treats
    /// specially, alone and in combination.
    /// </summary>
    [TestMethod]
    public void RoundTrip_EveryStructuralCharacter()
    {
        string[] atoms = ["\\", "{", "}", "\"", ",", " ", "\t", "\n", "\u00A0", "NULL", "null", "a", ""];

        var strings = new List<string>();
        foreach (var first in atoms)
        foreach (var second in atoms)
        foreach (var third in atoms)
            strings.Add(first + second + third);

        Assert.IsGreaterThan(1000, strings.Count);

        foreach (var chunk in strings.Chunk(50))
        {
            var original = StringSet.From(chunk);
            var literal  = original.ToString();

            Assert.AreEqual(original, StringSet.Parse(literal, null), $"Round trip changed {literal}");
        }
    }

    /// <summary>
    /// With an explicit format a set renders display text: the format and the provider reach every
    /// element. Without one it is the invariant literal whatever the provider, which
    /// <c>LiteralProviderContractTests</c> sweeps; this is the half nothing held until the 10.0.0
    /// mutation run dropped it.
    /// </summary>
    [TestMethod]
    public void ExplicitFormat_ReachesEachElement_WithTheProvider()
    {
        var de = CultureInfo.GetCultureInfo("de-DE");

        Assert.AreEqual("{1.000,2.000}", ((IFormattable)Int32Set.From(1000, 2000)).ToString("N0", de));
        Assert.AreEqual("{\"1,50\"}", ((IFormattable)DecimalSet.From(1.5m)).ToString("0.00", de));
        Assert.AreEqual("{2026}", ((IFormattable)DateSet.From(new DateOnly(2026, 1, 1))).ToString("yyyy", de));
        Assert.AreEqual("{2026}", ((IFormattable)DateTimeSet.From(new DateTime(2026, 1, 1))).ToString("yyyy", de));
        Assert.AreEqual("{09}", ((IFormattable)TimeSet.From(new TimeOnly(9, 0))).ToString("HH", de));
    }
}
