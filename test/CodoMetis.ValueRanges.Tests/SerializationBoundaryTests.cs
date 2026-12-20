using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The decisions in the JSON converters and the <see cref="TypeConverter"/>s that the pre-tag mutation
/// run for 11.0.0 found no test on (#1062): which message a refusal carries, what a converter answers
/// for a type or a destination that is not its own, and the paths only a direct call or an unusual
/// reader reaches.
/// </summary>
[TestClass]
public class SerializationBoundaryTests
{
    // -----------------------------------------------------------------------
    // InterfaceDeclaredJsonConverter
    // -----------------------------------------------------------------------

    /// <summary>The converter is for this package's generic interfaces and nothing else.</summary>
    [TestMethod]
    [DataRow(typeof(IRange<int>), true)]
    [DataRow(typeof(IValueSet<string>), true)]
    [DataRow(typeof(IRangeSet<Int32Range, int>), true)]
    [DataRow(typeof(IEnumerable<int>), false)]
    [DataRow(typeof(IComparable<int>), false)]
    [DataRow(typeof(IDisposable), false)]
    [DataRow(typeof(List<int>), false)]
    [DataRow(typeof(Int32Range), false)]
    [DataRow(typeof(string), false)]
    [DataRow(typeof(int), false)]
    public void InterfaceConverter_ConvertsThisPackagesInterfacesOnly(Type type, bool expected)
        => Assert.AreEqual(expected, new InterfaceDeclaredJsonConverter().CanConvert(type));

    /// <summary>
    /// A refused read names the kind of concrete type to declare instead: a range, a range set or a
    /// value set, by the interface that was declared.
    /// </summary>
    [TestMethod]
    [DataRow(typeof(IRange<int>), "the range type")]
    [DataRow(typeof(IFiniteRange<int>), "the range type")]
    [DataRow(typeof(IUnboundedStartRange<int>), "the range type")]
    [DataRow(typeof(IUnboundedEndRange<int>), "the range type")]
    [DataRow(typeof(IEmptyRange<int>), "the range type")]
    [DataRow(typeof(IInfinityRange<int>), "the range type")]
    [DataRow(typeof(IRangeFactory<Int32Range, int>), "the range type")]
    [DataRow(typeof(IRangeSetProducer<Int32Range, int, Int32RangeSet>), "the range type")]
    [DataRow(typeof(IRangeSet<Int32Range, int>), "the range set type")]
    [DataRow(typeof(IRangeSetOperations<Int32RangeSet>), "the range set type")]
    [DataRow(typeof(IRangeSetFactory<Int32RangeSet, Int32Range, int>), "the range set type")]
    [DataRow(typeof(IValueSet<string>), "the value set type")]
    [DataRow(typeof(IValueSetFactory<StringSet, string>), "the value set type")]
    [DataRow(typeof(string), "the range type")]
    public void InterfaceConverter_RefusedRead_NamesTheConcreteKind(Type declared, string kind)
    {
        var error = Assert.ThrowsExactly<NotSupportedException>(() =>
        {
            var reader = new Utf8JsonReader("\"[1,2]\""u8);
            reader.Read();
            new InterfaceDeclaredJsonConverter().Read(ref reader, declared, JsonSerializerOptions.Default);
        });

        StringAssert.Contains(error.Message, $"Declare the property as the concrete type — {kind} (");
    }

    /// <summary>The same through the serializer, for the interfaces a property can be declared as.</summary>
    [TestMethod]
    public void InterfaceConverter_RefusedRead_NamesTheConcreteKind_ThroughTheSerializer()
    {
        var range = Assert.ThrowsExactly<NotSupportedException>(() => JsonSerializer.Deserialize<IRange<int>>("\"[1,2]\""));
        var set   = Assert.ThrowsExactly<NotSupportedException>(() => JsonSerializer.Deserialize<IValueSet<string>>("""["a"]"""));
        var multi = Assert.ThrowsExactly<NotSupportedException>(() => JsonSerializer.Deserialize<IRangeSet<Int32Range, int>>("\"{[1,2]}\""));

        StringAssert.Contains(range.Message, "the range type (Int32Range, DateRange, …) or one of its variants");
        StringAssert.Contains(set.Message, "the value set type (StringSet, Int32Set<OrderId>, …)");
        StringAssert.Contains(multi.Message, "the range set type (Int32RangeSet, DateRangeSet, …)");
    }

    // -----------------------------------------------------------------------
    // TypeConverter
    // -----------------------------------------------------------------------

    /// <summary>The literal converters convert to a string, and to nothing else.</summary>
    [TestMethod]
    [DataRow(typeof(Int32Range))]
    [DataRow(typeof(Int32Range.Finite))]
    [DataRow(typeof(Int32RangeSet))]
    [DataRow(typeof(StringSet))]
    [DataRow(typeof(Int32Set<TestIntId>))]
    public void TypeConverter_ConvertsToStringOnly(Type type)
    {
        var converter = TypeDescriptor.GetConverter(type);
        object value = type == typeof(Int32RangeSet) ? Int32RangeSet.Parse("{[1,5)}", null)
                     : type == typeof(StringSet) ? StringSet.From("a")
                     : type == typeof(Int32Set<TestIntId>) ? Int32Set<TestIntId>.From(new TestIntId(1))
                     : Int32Range.Parse("[1,5)", null);

        Assert.IsTrue(converter.CanConvertTo(typeof(string)));
        Assert.IsFalse(converter.CanConvertTo(typeof(int)));
        Assert.IsFalse(converter.CanConvertTo(typeof(Guid)));
        Assert.AreEqual(value.ToString(), converter.ConvertTo(null, CultureInfo.GetCultureInfo("de-DE"), value, typeof(string)));
        Assert.ThrowsExactly<NotSupportedException>(() => converter.ConvertTo(null, CultureInfo.InvariantCulture, value, typeof(int)));
    }

    [TestMethod]
    public void LiteralTypeConverter_WithoutAType_IsAnArgumentNullException()
    {
        var error = Assert.ThrowsExactly<ArgumentNullException>(() => new LiteralTypeConverter(null!));

        Assert.AreEqual("type", error.ParamName);
    }

    // -----------------------------------------------------------------------
    // Range converters, called directly
    // -----------------------------------------------------------------------

    /// <summary>
    /// System.Text.Json writes <see langword="null"/> itself, so only a direct call hands a converter
    /// one; the guard that is kept for it writes the null token and stops.
    /// </summary>
    [TestMethod]
    public void RangeConverter_CalledWithNull_WritesNull()
        => Assert.AreEqual("null", Written(w => new Int32RangeJsonConverter().Write(w, null!, JsonSerializerOptions.Default)));

    /// <inheritdoc cref="RangeConverter_CalledWithNull_WritesNull"/>
    [TestMethod]
    public void VariantConverter_CalledWithNull_WritesNull()
        => Assert.AreEqual("null", Written(w => new RangeVariantJsonConverter<Int32Range.Finite, Int32Range, int>()
                                                    .Write(w, null!, JsonSerializerOptions.Default)));

    /// <summary>
    /// A variant defers to a union converter registered on the options. Options still being
    /// configured are looked at on every call, since what they resolve to can still change.
    /// </summary>
    [TestMethod]
    public void VariantConverter_SeesAUnionConverterAddedToOptionsStillBeingConfigured()
    {
        var converter = new RangeVariantJsonConverter<Int32Range.Finite, Int32Range, int>();
        var value     = (Int32Range.Finite)Int32Range.CreateFinite(1, 5);
        var options   = new JsonSerializerOptions();

        Assert.AreEqual("\"[1,5]\"", Written(w => converter.Write(w, value, options)));

        options.Converters.Add(new MarkerConverter());

        Assert.AreEqual("\"marker\"", Written(w => converter.Write(w, value, options)));
    }

    /// <summary>
    /// The factory takes a type by the converter its own declaration names, as System.Text.Json does:
    /// an attribute a base type carries is not the derived type's.
    /// </summary>
    [TestMethod]
    public void Factory_DoesNotReadAnInheritedAttribute()
    {
        var factory = new RangeJsonConverterFactory();

        Assert.IsTrue(factory.CanConvert(typeof(NamesAPackageConverter)));
        Assert.IsFalse(factory.CanConvert(typeof(InheritsTheAttribute)));
    }

    // -----------------------------------------------------------------------
    // Value set converters
    // -----------------------------------------------------------------------

    /// <summary>
    /// A number that lies across two segments of the input, as a pipe or a hand-built sequence
    /// delivers it, is read whole.
    /// </summary>
    [TestMethod]
    public void FloatSet_ReadsANumberSplitAcrossSegments()
    {
        var first = new Segment("[1."u8.ToArray());
        var last  = first.Append("5,2"u8.ToArray()).Append("5e-1]"u8.ToArray());

        var wide = new Utf8JsonReader(new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length));
        Assert.AreEqual(Float64Set.From(1.5, 2.5), JsonSerializer.Deserialize<Float64Set>(ref wide));

        var narrow = new Utf8JsonReader(new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length));
        Assert.AreEqual(Float32Set.From(1.5f, 2.5f), JsonSerializer.Deserialize<Float32Set>(ref narrow));
    }

    /// <summary>A null element is refused as that, for every family, whatever reads its elements.</summary>
    [TestMethod]
    [DataRow(typeof(StringSet))]
    [DataRow(typeof(Int32Set))]
    [DataRow(typeof(DecimalSet))]
    [DataRow(typeof(Float64Set))]
    [DataRow(typeof(DateSet))]
    [DataRow(typeof(DateTimeOffsetSet))]
    [DataRow(typeof(GuidSet))]
    [DataRow(typeof(Int32Set<TestIntId>))]
    [DataRow(typeof(GuidSet<TestId>))]
    [DataRow(typeof(DecimalSet<TestMoney>))]
    public void Set_ANullElement_IsRefusedAsANullElement(Type set)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize("[null]", set));

        StringAssert.Contains(error.Message, "cannot contain null elements");
    }

    /// <summary>A temporal element is a JSON string; a number in its place is refused saying so.</summary>
    [TestMethod]
    [DataRow(typeof(DateSet), "[1]", "Expected a JSON string for a DateOnly element of DateSet")]
    [DataRow(typeof(TimeSet), "[true]", "Expected a JSON string for a TimeOnly element of TimeSet")]
    [DataRow(typeof(DateTimeSet), "[{}]", "Expected a JSON string for a DateTime element of DateTimeSet")]
    [DataRow(typeof(DateTimeOffsetSet), "[1.5]", "Expected a JSON string for a DateTimeOffset element of DateTimeOffsetSet")]
    [DataRow(typeof(GuidSet<TestId>), "[1]", "Expected a JSON string for a TestId value")]
    public void Set_AnElementOfAnotherTokenType_IsRefusedNamingTheExpectedOne(Type set, string json, string expected)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize(json, set));

        StringAssert.Contains(error.Message, expected);
    }

    /// <summary>
    /// A wrapper over an integer whose text is another spelling of the number, one the integer grammar
    /// reads, passes the round-trip check and is refused when written as JSON, naming the text: a JSON
    /// number is decimal digits.
    /// </summary>
    [TestMethod]
    public void IntegerWrapper_FormattingAsAnotherSpelling_IsRefusedOnWrite()
    {
        var set = Int32Set<HexId>.From(new HexId(16));

        var error = Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(set));

        StringAssert.Contains(error.Message, "HexId formats as '0x10', which is not an integer");
    }

    /// <summary>
    /// A source-generated context that leaves the element type out is refused naming it for a temporal
    /// set too, whose elements are otherwise read through the literal grammar (#112).
    /// </summary>
    [TestMethod]
    public void OmittedElementType_IsRefusedNamingIt_ForATemporalSet()
    {
        var read = Assert.ThrowsExactly<NotSupportedException>(
            () => JsonSerializer.Deserialize("""["2026-01-01"]""", TemporalSetOnlyJsonContext.Default.DateSet));
        var write = Assert.ThrowsExactly<NotSupportedException>(
            () => JsonSerializer.Serialize(DateSet.From(new DateOnly(2026, 1, 1)), TemporalSetOnlyJsonContext.Default.DateSet));

        StringAssert.Contains(read.Message, "System.DateOnly");
        StringAssert.Contains(write.Message, "System.DateOnly");
    }

    private static string Written(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class MarkerConverter : JsonConverter<Int32Range>
    {
        public override Int32Range Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Int32Range value, JsonSerializerOptions options)
            => writer.WriteStringValue("marker");
    }

    [JsonConverter(typeof(Int32RangeJsonConverter))]
    private class NamesAPackageConverter;

    private sealed class InheritsTheAttribute : NamesAPackageConverter;

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    /// <summary>An int-backed id that writes itself in hexadecimal, which the integer grammar reads.</summary>
    private readonly record struct HexId(int Value) : IFormattable, IParsable<HexId>, IComparable<HexId>
    {
        public static HexId Parse(string s, IFormatProvider? provider)
            => new(int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture));

        public static bool TryParse(string? s, IFormatProvider? provider, out HexId result)
        {
            var ok = int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value);
            result = new HexId(value);
            return ok;
        }

        public string ToString(string? format, IFormatProvider? formatProvider)
            => "0x" + Value.ToString("X", CultureInfo.InvariantCulture);

        public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

        public int CompareTo(HexId other) => Value.CompareTo(other.Value);
    }
}

/// <summary>A context that knows the set and not its element type.</summary>
[JsonSerializable(typeof(DateSet))]
internal sealed partial class TemporalSetOnlyJsonContext : JsonSerializerContext;
