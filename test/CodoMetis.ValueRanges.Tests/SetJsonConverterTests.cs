using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Tests;

[TestClass]
public class SetJsonConverterTests
{
    // -----------------------------------------------------------------------
    // ElementJsonConverter — the fallback for element types System.Text.Json cannot
    // serialize as a scalar. The primitive-backed families are natively serializable and
    // define none; the wrapper arities carry arbitrary element types and always do.
    // -----------------------------------------------------------------------

    private static JsonConverter<T>? HookFor<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
        => TSet.ElementJsonConverter;

    [TestMethod]
    public void ElementJsonConverter_IsNull_ForPrimitiveBackedFamilies()
    {
        Assert.IsNull(HookFor<StringSet, string>());
        Assert.IsNull(HookFor<GuidSet, Guid>());
        Assert.IsNull(HookFor<Int16Set, short>());
        Assert.IsNull(HookFor<Int32Set, int>());
        Assert.IsNull(HookFor<Int64Set, long>());
        Assert.IsNull(HookFor<DecimalSet, decimal>());
        Assert.IsNull(HookFor<DateSet, DateOnly>());
        Assert.IsNull(HookFor<TimeSet, TimeOnly>());
        Assert.IsNull(HookFor<DateTimeSet, DateTime>());
        Assert.IsNull(HookFor<DateTimeOffsetSet, DateTimeOffset>());
    }

    [TestMethod]
    public void ElementJsonConverter_IsDefined_ForEveryWrapperArity()
    {
        Assert.IsNotNull(HookFor<StringSet<TestPermission>, TestPermission>());
        Assert.IsNotNull(HookFor<GuidSet<TestId>, TestId>());
        Assert.IsNotNull(HookFor<Int16Set<TestSmallId>, TestSmallId>());
        Assert.IsNotNull(HookFor<Int32Set<TestIntId>, TestIntId>());
        Assert.IsNotNull(HookFor<Int64Set<TestLongId>, TestLongId>());
        Assert.IsNotNull(HookFor<DecimalSet<TestMoney>, TestMoney>());
        Assert.IsNotNull(HookFor<DateSet<TestDay>, TestDay>());
        Assert.IsNotNull(HookFor<TimeSet<TestSlot>, TestSlot>());
        Assert.IsNotNull(HookFor<DateTimeSet<TestStamp>, TestStamp>());
        Assert.IsNotNull(HookFor<DateTimeOffsetSet<TestOffsetStamp>, TestOffsetStamp>());
    }

    // -----------------------------------------------------------------------
    // Wrapper arities whose element carries no converter of its own. TestPermission has
    // one; TestId/TestIntId/TestLongId deliberately do not — they are the Vogen shape,
    // a record struct over a private field, which System.Text.Json renders as {}.
    // -----------------------------------------------------------------------

    [TestMethod]
    public void WrapperSet_GuidBacked_UsesTheBackingTextForm()
    {
        var set = GuidSet<TestId>.From(
            TestId.FromGuid(Guid.Parse("22222222-2222-2222-2222-222222222222")),
            TestId.FromGuid(Guid.Parse("11111111-1111-1111-1111-111111111111")));

        var json = JsonSerializer.Serialize(set, Options);

        Assert.AreEqual(
            "[\"11111111-1111-1111-1111-111111111111\",\"22222222-2222-2222-2222-222222222222\"]", json);
        Assert.AreEqual(set, JsonSerializer.Deserialize<GuidSet<TestId>>(json, Options));
    }

    [TestMethod]
    public void WrapperSet_IntegerBacked_SerializesAsNumbers()
    {
        var ints  = Int32Set<TestIntId>.From(new TestIntId(3), new TestIntId(1));
        var longs = Int64Set<TestLongId>.From(new TestLongId(9_000_000_000L));

        Assert.AreEqual("[1,3]", JsonSerializer.Serialize(ints, Options));
        Assert.AreEqual("[9000000000]", JsonSerializer.Serialize(longs, Options));

        Assert.AreEqual(ints,  JsonSerializer.Deserialize<Int32Set<TestIntId>>("[1,3]", Options));
        Assert.AreEqual(longs, JsonSerializer.Deserialize<Int64Set<TestLongId>>("[9000000000]", Options));
    }

    /// <summary>
    /// The wrapper must be indistinguishable from the primitive it wraps on the wire — that is
    /// what makes swapping <c>Int32Set</c> for <c>Int32Set&lt;TElement&gt;</c> a non-event for
    /// API consumers.
    /// </summary>
    [TestMethod]
    public void WrapperSet_ProducesTheSameJsonAsItsPrimitiveSibling()
    {
        Assert.AreEqual(
            JsonSerializer.Serialize(Int32Set.From(1, 3), Options),
            JsonSerializer.Serialize(Int32Set<TestIntId>.From(new TestIntId(1), new TestIntId(3)), Options));

        var guid = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Assert.AreEqual(
            JsonSerializer.Serialize(GuidSet.From(guid), Options),
            JsonSerializer.Serialize(GuidSet<TestId>.From(TestId.FromGuid(guid)), Options));

        Assert.AreEqual(
            JsonSerializer.Serialize(Int16Set.From((short)3, (short)1), Options),
            JsonSerializer.Serialize(Int16Set<TestSmallId>.From(new TestSmallId(3), new TestSmallId(1)), Options));

        var day = new DateOnly(2024, 6, 15);
        Assert.AreEqual(
            JsonSerializer.Serialize(DateSet.From(day), Options),
            JsonSerializer.Serialize(DateSet<TestDay>.From(new TestDay(day)), Options));
    }

    /// <summary>
    /// A JSON number with a fractional part, which the integer converter cannot express: routed
    /// through <see cref="long"/> on either leg, <c>12.50</c> becomes <c>12</c> or throws. The
    /// scale is preserved, so the payload matches what System.Text.Json writes for the
    /// <see cref="decimal"/> the element wraps.
    /// </summary>
    [TestMethod]
    public void WrapperSet_DecimalBacked_SerializesAsNumbersKeepingScale()
    {
        var money = DecimalSet<TestMoney>.From(new TestMoney(12.50m), new TestMoney(1.5m));

        Assert.AreEqual("[1.5,12.50]", JsonSerializer.Serialize(money, Options));
        Assert.AreEqual(money, JsonSerializer.Deserialize<DecimalSet<TestMoney>>("[1.5,12.50]", Options));
    }

    /// <summary>
    /// The element converter reads with the family grammar: a JSON number in exponent notation is
    /// read as System.Text.Json reads it for <see cref="decimal"/>, and a JSON string holding a
    /// group separator is refused — it was fifteen through the element's own <c>Parse</c>.
    /// </summary>
    [TestMethod]
    public void WrapperSet_DecimalBacked_ReadsTheFamilyGrammar()
    {
        Assert.AreEqual(
            JsonSerializer.Deserialize<DecimalSet>("[1.5e1]", Options)!.ToString(),
            JsonSerializer.Deserialize<DecimalSet<TestMoney>>("[1.5e1]", Options)!.ToString());
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<DecimalSet<TestMoney>>("[\"1,5\"]", Options));
    }

    /// <summary>
    /// The write leg checks the element's text with the family grammar too. An element formatting
    /// in the current culture writes <c>1,5</c> under <c>de-DE</c>; read with
    /// <c>NumberStyles.Number</c> that was the number 15 in the payload.
    /// </summary>
    [TestMethod]
    public void WrapperSet_DecimalBacked_ElementLeakingTheCulture_IsRefusedOnWrite()
    {
        var set      = DecimalSet<TestCultureLeakingMoney>.From(new TestCultureLeakingMoney(1.5m));
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(set, Options));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>
    /// The temporal arities write the family's round-trip text form as a JSON string — the same
    /// token type System.Text.Json uses for the primitives they wrap, and the same text the
    /// array literal carries. The sub-second digits are the assertion: the element's default
    /// form would have dropped them.
    /// </summary>
    [TestMethod]
    public void WrapperSet_TemporalBacked_SerializesAsRoundTripStrings()
    {
        var precise = new DateTime(2024, 6, 15, 10, 30, 0, DateTimeKind.Unspecified).AddTicks(1_234_567);
        var stamps  = DateTimeSet<TestStamp>.From(new TestStamp(precise));

        Assert.AreEqual("[\"2024-06-15T10:30:00.1234567\"]", JsonSerializer.Serialize(stamps, Options));
        Assert.AreEqual(stamps, JsonSerializer.Deserialize<DateTimeSet<TestStamp>>(
            "[\"2024-06-15T10:30:00.1234567\"]", Options));

        var slots = TimeSet<TestSlot>.From(new TestSlot(new TimeOnly(9, 30, 15, 250)));

        Assert.AreEqual("[\"09:30:15.2500000\"]", JsonSerializer.Serialize(slots, Options));
        Assert.AreEqual(slots, JsonSerializer.Deserialize<TimeSet<TestSlot>>("[\"09:30:15.2500000\"]", Options));

        var days = DateSet<TestDay>.From(new TestDay(new DateOnly(2024, 6, 15)));

        Assert.AreEqual("[\"2024-06-15\"]", JsonSerializer.Serialize(days, Options));
    }

    /// <summary>
    /// Where the wrapper's payload is <em>not</em> byte-identical to its primitive sibling's.
    /// The token type and the value agree, and each parses to the other's value, but the text
    /// differs in two ways: the round-trip format always writes seven fraction digits where
    /// System.Text.Json trims them, and the default encoder escapes <c>+</c> in a string it
    /// writes itself, which the native <see cref="DateTimeOffset"/> writer does not.
    /// </summary>
    /// <remarks>
    /// Asserted rather than fixed. Matching the native writer byte for byte would mean the
    /// element converter reproducing System.Text.Json's temporal formatting for an element type
    /// it only knows through <see cref="IFormattable"/>, and the round-trip form is the one the
    /// array literal and the EF bridge already share. Swapping a closed temporal set for its
    /// arity therefore changes the bytes of an API response, though not its meaning — the
    /// non-temporal arities are byte-identical, which
    /// <see cref="WrapperSet_ProducesTheSameJsonAsItsPrimitiveSibling"/> pins.
    /// </remarks>
    [TestMethod]
    public void WrapperSet_TemporalBacked_DiffersFromItsPrimitiveSiblingInTextOnly()
    {
        var stamp = new DateTimeOffset(2024, 6, 15, 10, 30, 0, TimeSpan.FromHours(2));

        var primitive = JsonSerializer.Serialize(DateTimeOffsetSet.From(stamp), Options);
        var wrapper   = JsonSerializer.Serialize(
            DateTimeOffsetSet<TestOffsetStamp>.From(new TestOffsetStamp(stamp)), Options);

        Assert.AreEqual("[\"2024-06-15T10:30:00+02:00\"]", primitive);
        Assert.AreEqual("[\"2024-06-15T10:30:00.0000000\\u002B02:00\"]", wrapper);

        // Different bytes, same value: each payload deserializes into the other's type.
        Assert.AreEqual(
            DateTimeOffsetSet.From(stamp),
            JsonSerializer.Deserialize<DateTimeOffsetSet>(wrapper, Options));
        Assert.AreEqual(
            DateTimeOffsetSet<TestOffsetStamp>.From(new TestOffsetStamp(stamp)),
            JsonSerializer.Deserialize<DateTimeOffsetSet<TestOffsetStamp>>(primitive, Options));
    }

    /// <summary>
    /// The parity above holds under the default options; this is the same contract under the one
    /// option that changes how a number is written. The numeric element converters emit the token
    /// themselves, so they have to consult <see cref="JsonSerializerOptions.NumberHandling"/> —
    /// System.Text.Json is not in the loop to apply it for them.
    /// </summary>
    /// <remarks>
    /// The <see cref="Int64Set{TElement}"/> case is why this matters rather than being cosmetic.
    /// <c>WriteAsString</c> is switched on almost exclusively because the consumer is JavaScript,
    /// where a bare number above 2^53 is rounded on arrival: 9007199254740993 is read back as
    /// 9007199254740992. A wrapper that ignored the setting would reintroduce, silently and only
    /// at the client, exactly the corruption the setting was turned on to prevent.
    /// </remarks>
    [TestMethod]
    public void WrapperSet_NumericBacked_HonoursWriteAsString()
    {
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString }
                     .AddRangeConverters();

        const long beyondDoublePrecision = 9_007_199_254_740_993L;

        Assert.AreEqual(
            "[\"9007199254740993\"]",
            JsonSerializer.Serialize(Int64Set<TestLongId>.From(new TestLongId(beyondDoublePrecision)), options));

        Assert.AreEqual("[\"1\",\"3\"]", JsonSerializer.Serialize(
            Int32Set<TestIntId>.From(new TestIntId(1), new TestIntId(3)), options));

        Assert.AreEqual("[\"3\"]", JsonSerializer.Serialize(
            Int16Set<TestSmallId>.From(new TestSmallId(3)), options));

        // Scale survives the string form, as it does the number form.
        Assert.AreEqual("[\"12.50\"]", JsonSerializer.Serialize(
            DecimalSet<TestMoney>.From(new TestMoney(12.50m)), options));
    }

    /// <summary>
    /// The parity assertion itself, restated against the same non-default options — the arities
    /// must agree with their primitive siblings token for token, not merely both be plausible.
    /// </summary>
    [TestMethod]
    public void WrapperSet_MatchesItsPrimitiveSibling_UnderWriteAsString()
    {
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString }
                     .AddRangeConverters();

        Assert.AreEqual(
            JsonSerializer.Serialize(Int64Set.From(9_007_199_254_740_993L), options),
            JsonSerializer.Serialize(
                Int64Set<TestLongId>.From(new TestLongId(9_007_199_254_740_993L)), options));

        Assert.AreEqual(
            JsonSerializer.Serialize(Int32Set.From(1, 3), options),
            JsonSerializer.Serialize(Int32Set<TestIntId>.From(new TestIntId(1), new TestIntId(3)), options));

        Assert.AreEqual(
            JsonSerializer.Serialize(Int16Set.From((short)3), options),
            JsonSerializer.Serialize(Int16Set<TestSmallId>.From(new TestSmallId(3)), options));

        Assert.AreEqual(
            JsonSerializer.Serialize(DecimalSet.From(12.50m), options),
            JsonSerializer.Serialize(DecimalSet<TestMoney>.From(new TestMoney(12.50m)), options));
    }

    /// <summary>
    /// The string payload the writer produces reads back under
    /// <see cref="JsonNumberHandling.AllowReadingFromString"/>, as the primitive sibling's does — and
    /// under <see cref="JsonNumberHandling.WriteAsString"/> alone it is refused by both, as
    /// System.Text.Json refuses a quoted <see cref="long"/> there. Until 10.0.0 the wrapper read it
    /// through an unconditional string branch, so swapping the arity changed what the endpoint accepted (#141).
    /// </summary>
    [TestMethod]
    public void WrapperSet_NumericBacked_RoundTripsUnderWriteAsString_ExactlyAsItsPrimitiveDoes()
    {
        var writeOnly = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString }.AddRangeConverters();
        var both      = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString }.AddRangeConverters();

        var longs = Int64Set<TestLongId>.From(new TestLongId(9_007_199_254_740_993L));
        var money = DecimalSet<TestMoney>.From(new TestMoney(12.50m));
        var longsJson = JsonSerializer.Serialize(longs, writeOnly);
        var moneyJson = JsonSerializer.Serialize(money, writeOnly);

        Assert.AreEqual(longs, JsonSerializer.Deserialize<Int64Set<TestLongId>>(longsJson, both));
        Assert.AreEqual(money, JsonSerializer.Deserialize<DecimalSet<TestMoney>>(moneyJson, both));
        Assert.AreEqual(Int64Set.From(9_007_199_254_740_993L), JsonSerializer.Deserialize<Int64Set>(longsJson, both));

        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int64Set>(longsJson, writeOnly));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int64Set<TestLongId>>(longsJson, writeOnly));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<DecimalSet>(moneyJson, writeOnly));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<DecimalSet<TestMoney>>(moneyJson, writeOnly));
    }

    /// <summary>
    /// The setting must not leak into the families that write strings anyway — a temporal or
    /// string-backed arity has no number to reconsider.
    /// </summary>
    [TestMethod]
    public void WrapperSet_TextBacked_IsUnaffectedByWriteAsString()
    {
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString }
                     .AddRangeConverters();

        var guid = Guid.Parse("11111111-1111-1111-1111-111111111111");

        Assert.AreEqual(
            "[\"11111111-1111-1111-1111-111111111111\"]",
            JsonSerializer.Serialize(GuidSet<TestId>.From(TestId.FromGuid(guid)), options));

        Assert.AreEqual(
            "[\"2024-06-15\"]",
            JsonSerializer.Serialize(DateSet<TestDay>.From(new TestDay(new DateOnly(2024, 6, 15))), options));
    }

    private static readonly JsonSerializerOptions ReadingFromString =
        new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowReadingFromString }.AddRangeConverters();

    /// <summary>A quoted number is read under <c>AllowReadingFromString</c>, and refused without it, as for the primitive.</summary>
    [TestMethod]
    public void WrapperSet_IntegerBacked_ReadsNumbersWrittenAsStrings_OnlyWhenTheOptionsAllowIt()
    {
        Assert.AreEqual(
            Int32Set<TestIntId>.From(new TestIntId(1), new TestIntId(3)),
            JsonSerializer.Deserialize<Int32Set<TestIntId>>("[\"1\",\"3\"]", ReadingFromString));

        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int32Set>("[\"1\",\"3\"]", Options));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int32Set<TestIntId>>("[\"1\",\"3\"]", Options));
    }

    /// <summary>
    /// Inside the quotes the grammar is System.Text.Json's for the primitive, not the array literal's:
    /// a sign and digits for an integer; sign, digits, point and exponent for a decimal; never
    /// whitespace. Each token reads, or throws, for the wrapper exactly as for its primitive (#141).
    /// </summary>
    [TestMethod]
    [DataRow("\"7\"")]
    [DataRow("\"+7\"")]
    [DataRow("\"-7\"")]
    [DataRow("\"007\"")]
    [DataRow("\" 7 \"")]
    [DataRow("\"7.0\"")]
    [DataRow("\"1e2\"")]
    [DataRow("\"\"")]
    [DataRow("\"NaN\"")]
    [DataRow("7.0")]
    [DataRow("1e2")]
    [DataRow("true")]
    public void WrapperSet_IntegerBacked_ReadsEachTokenAsItsPrimitiveDoes(string token)
    {
        foreach (var options in new[] { Options, ReadingFromString })
        {
            Assert.AreEqual(
                Outcome(() => JsonSerializer.Deserialize<Int32Set>($"[{token}]", options)!.ToString()),
                Outcome(() => JsonSerializer.Deserialize<Int32Set<TestIntId>>($"[{token}]", options)!.ToString()),
                $"{token} under NumberHandling={options.NumberHandling}");
            Assert.AreEqual(
                Outcome(() => JsonSerializer.Deserialize<Int16Set>($"[{token}]", options)!.ToString()),
                Outcome(() => JsonSerializer.Deserialize<Int16Set<TestSmallId>>($"[{token}]", options)!.ToString()),
                $"{token} under NumberHandling={options.NumberHandling}");
        }
    }

    [TestMethod]
    [DataRow("\"1.5\"")]
    [DataRow("\"1.50\"")]
    [DataRow("\"+1.5\"")]
    [DataRow("\"1e2\"")]
    [DataRow("\"1.5E+1\"")]
    [DataRow("\".5\"")]
    [DataRow("\" 1.5 \"")]
    [DataRow("\"1,5\"")]
    [DataRow("\"\"")]
    [DataRow("1.50")]
    [DataRow("true")]
    public void WrapperSet_DecimalBacked_ReadsEachTokenAsItsPrimitiveDoes(string token)
    {
        foreach (var options in new[] { Options, ReadingFromString })
        {
            Assert.AreEqual(
                Outcome(() => JsonSerializer.Deserialize<DecimalSet>($"[{token}]", options)!.ToString()),
                Outcome(() => JsonSerializer.Deserialize<DecimalSet<TestMoney>>($"[{token}]", options)!.ToString()),
                $"{token} under NumberHandling={options.NumberHandling}");
        }
    }

    /// <summary>
    /// A wrapper Guid reads what System.Text.Json reads for a <see cref="Guid"/>: the hyphenated form,
    /// in either case, and nothing else — not the braces, the undashed form or the padding that the
    /// array literal's <c>uuid_in</c> grammar or <c>Guid.Parse</c> would take.
    /// </summary>
    [TestMethod]
    [DataRow("\"6f9619ff-8b86-d011-b42d-00c04fc964ff\"")]
    [DataRow("\"6F9619FF-8B86-D011-B42D-00C04FC964FF\"")]
    [DataRow("\"{6f9619ff-8b86-d011-b42d-00c04fc964ff}\"")]
    [DataRow("\"6f9619ff8b86d011b42d00c04fc964ff\"")]
    [DataRow("\"6f96-19ff-8b86-d011-b42d-00c0-4fc9-64ff\"")]
    [DataRow("\" 6f9619ff-8b86-d011-b42d-00c04fc964ff \"")]
    [DataRow("\"(6f9619ff-8b86-d011-b42d-00c04fc964ff)\"")]
    [DataRow("\"\"")]
    [DataRow("7")]
    public void WrapperSet_GuidBacked_ReadsEachTokenAsItsPrimitiveDoes(string token)
        => Assert.AreEqual(
            Outcome(() => JsonSerializer.Deserialize<GuidSet>($"[{token}]", Options)!.ToString()),
            Outcome(() => JsonSerializer.Deserialize<GuidSet<TestId>>($"[{token}]", Options)!.ToString()),
            token);

    /// <summary>
    /// A Guid wrapper formatting as <c>N</c> passes the literal (<c>uuid_in</c> reads it) but would
    /// write JSON that neither <c>GuidSet</c> nor the wrapper reads back, so the write refuses it
    /// naming the contract, as the integer converter refuses non-numeric text.
    /// </summary>
    [TestMethod]
    public void WrapperSet_GuidBacked_ElementNotFormattingAsTheHyphenatedForm_IsRefusedOnWrite()
    {
        var set   = GuidSet<TestUndashedId>.From(new TestUndashedId(Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff")));
        var error = Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(set, Options));

        StringAssert.Contains(error.Message, nameof(TestUndashedId));
        StringAssert.Contains(error.Message, "text form");
    }

    private readonly record struct TestUndashedId(Guid Value) : IFormattable, IParsable<TestUndashedId>, IComparable<TestUndashedId>
    {
        public static TestUndashedId Parse(string s, IFormatProvider? provider) => new(Guid.Parse(s));
        public static bool TryParse(string? s, IFormatProvider? provider, out TestUndashedId result)
        {
            var ok = Guid.TryParse(s, out var value);
            result = new(value);
            return ok;
        }
        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString("N");
        public int CompareTo(TestUndashedId other) => Value.CompareTo(other.Value);
    }

    private static string Outcome(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            return $"throws {ex.GetType().Name}";
        }
    }

    [TestMethod]
    public void WrapperSet_IntegerBacked_NonNumericToken_Throws()
        => Assert.ThrowsExactly<JsonException>(
            () => JsonSerializer.Deserialize<Int32Set<TestIntId>>("[{\"Value\":1}]", Options));

    [TestMethod]
    public void WrapperSet_ElementValidation_RunsOnTheJsonPath()
        => Assert.ThrowsExactly<JsonException>(
            () => JsonSerializer.Deserialize<GuidSet<TestId>>("[\"not-a-guid\"]", Options));

    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions().AddRangeConverters();

    [TestMethod]
    public void Serialize_Int32Set_AsCanonicalJsonArray()
        => Assert.AreEqual("[1,2]", JsonSerializer.Serialize(Int32Set.From(2, 1), Options));

    [TestMethod]
    public void Serialize_StringSet_AsJsonArray()
        => Assert.AreEqual("[\"a\",\"b\"]", JsonSerializer.Serialize(StringSet.From("b", "a"), Options));

    [TestMethod]
    public void Serialize_Empty_AsEmptyArray()
        => Assert.AreEqual("[]", JsonSerializer.Serialize(StringSet.Empty, Options));

    [TestMethod]
    public void Deserialize_UnsortedWithDuplicates_Normalizes()
    {
        var set = JsonSerializer.Deserialize<Int32Set>("[3,1,3]", Options);

        CollectionAssert.AreEqual(new[] { 1, 3 }, set!.Values.ToArray());
    }

    [TestMethod]
    public void Deserialize_EmptyArray_ReturnsEmptySet()
        => Assert.AreSame(Int32Set.Empty, JsonSerializer.Deserialize<Int32Set>("[]", Options));

    [TestMethod]
    public void Deserialize_NullElement_Throws()
        => Assert.ThrowsExactly<JsonException>(
            () => JsonSerializer.Deserialize<StringSet>("[\"a\",null]", Options));

    [TestMethod]
    public void Deserialize_NonArray_Throws()
        => Assert.ThrowsExactly<JsonException>(
            () => JsonSerializer.Deserialize<Int32Set>("\"not an array\"", Options));

    [TestMethod]
    public void RoundTrip_GuidSet()
    {
        var original = GuidSet.From(Guid.NewGuid(), Guid.NewGuid());

        var roundTripped = JsonSerializer.Deserialize<GuidSet>(JsonSerializer.Serialize(original, Options), Options);

        Assert.AreEqual(original, roundTripped);
    }

    [TestMethod]
    public void RoundTrip_DateSet()
    {
        var original = DateSet.From(new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 24));

        var roundTripped = JsonSerializer.Deserialize<DateSet>(JsonSerializer.Serialize(original, Options), Options);

        Assert.AreEqual(original, roundTripped);
    }

    [TestMethod]
    public void WrapperSet_DelegatesElementSerialization()
    {
        // TestPermission carries its own JsonConverter (string form) — the set serializes as a
        // plain array of those strings, matching a legacy jsonb text-array shape.
        var set = StringSet<TestPermission>.From(
            TestPermission.Parse("users.write", CultureInfo.InvariantCulture),
            TestPermission.Parse("users.read", CultureInfo.InvariantCulture));

        var json = JsonSerializer.Serialize(set, Options);

        Assert.AreEqual("[\"users.read\",\"users.write\"]", json);
        Assert.AreEqual(set, JsonSerializer.Deserialize<StringSet<TestPermission>>(json, Options));
    }

    [TestMethod]
    public void Deserialize_WrapperSet_InvalidElement_Throws()
        => Assert.ThrowsExactly<FormatException>(
            () => JsonSerializer.Deserialize<StringSet<TestPermission>>("[\"no-dot\"]", Options));

    // -----------------------------------------------------------------------
    // Null and empty stay apart
    // -----------------------------------------------------------------------

    private sealed class NullableSets
    {
        public StringSet? Tags { get; set; }
        public Int32RangeSet? Blocks { get; set; }
    }

    /// <summary>
    /// <see langword="null"/> is absent and the empty set is a value: <c>null</c> on one side, <c>[]</c>
    /// for a set and <c>"{}"</c> for a multirange on the other, each reading back as what was written.
    /// The range types pin the same (<c>RangeJsonConverterTests.NullAndEmpty_StayDistinctAcrossARoundTrip</c>).
    /// </summary>
    [TestMethod]
    public void NullAndEmpty_StayDistinct_ForSetsAndMultiranges()
    {
        var absent = JsonSerializer.Serialize(new NullableSets());
        var empty  = JsonSerializer.Serialize(new NullableSets { Tags = StringSet.Empty, Blocks = Int32RangeSet.Empty });

        Assert.AreEqual("""{"Tags":null,"Blocks":null}""", absent);
        Assert.AreEqual("""{"Tags":[],"Blocks":"{}"}""", empty);

        var readAbsent = JsonSerializer.Deserialize<NullableSets>(absent)!;
        var readEmpty  = JsonSerializer.Deserialize<NullableSets>(empty)!;

        Assert.IsNull(readAbsent.Tags);
        Assert.IsNull(readAbsent.Blocks);
        Assert.AreEqual(StringSet.Empty, readEmpty.Tags);
        Assert.AreEqual(Int32RangeSet.Empty, readEmpty.Blocks);
    }

    /// <summary>
    /// A reader over a multi-segment buffer (a stream or a pipe) hands a number that straddles two
    /// segments over as a value sequence with an empty value span. A decimal-backed wrapper reads the
    /// raw token text to keep its scale, so it has to read the sequence.
    /// </summary>
    [TestMethod]
    public void DecimalWrapperSet_NumberSplitAcrossBufferSegments_KeepsItsValueAndScale()
    {
        var bytes  = System.Text.Encoding.UTF8.GetBytes("[1.50,2.250]");
        var reader = new Utf8JsonReader(OneByteSegments(bytes));

        var set = JsonSerializer.Deserialize<DecimalSet<TestMoney>>(ref reader);

        Assert.AreEqual("{1.50,2.250}", set!.ToString());
    }

    private static ReadOnlySequence<byte> OneByteSegments(byte[] bytes)
    {
        var first = new Segment(bytes.AsMemory(0, 1), 0);
        var last  = first;
        for (int i = 1; i < bytes.Length; i++)
            last = last.Append(bytes.AsMemory(i, 1));
        return new ReadOnlySequence<byte>(first, 0, last, 1);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory       = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }

    /// <summary>
    /// A converter for the element type that the caller registers may answer <see langword="null"/> for
    /// a token that is not <c>null</c>. The set refuses that element as it refuses a <c>null</c> token,
    /// with a <see cref="JsonException"/>, rather than handing <see langword="null"/> to <c>From</c> (#112:
    /// the check after the element read is reachable this way, so it stays).
    /// </summary>
    [TestMethod]
    public void AnElementConverterAnsweringNull_IsRefusedAsANullElement()
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new NullForBlank() } };

        var refusal = Assert.ThrowsExactly<System.Text.Json.JsonException>(
            () => System.Text.Json.JsonSerializer.Deserialize<StringSet>("""["a",""]""", options));

        StringAssert.Contains(refusal.Message, "cannot contain null elements");
    }

    private sealed class NullForBlank : System.Text.Json.Serialization.JsonConverter<string>
    {
        public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
            => reader.GetString() is { Length: > 0 } text ? text : null;

        public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}
