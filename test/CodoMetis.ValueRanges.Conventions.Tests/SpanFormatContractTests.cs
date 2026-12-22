using System.Globalization;
using System.Numerics;
using System.Text;
using CodoMetis.ValueRanges.Core;
using NodaTime;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The span forms of the literal (#41): <see cref="ISpanFormattable.TryFormat"/> and
/// <see cref="IUtf8SpanFormattable.TryFormat"/> on every range (each shape and bracket, so each variant), every
/// range set and every value set write exactly what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
/// returns, in UTF-16 and UTF-8, and a destination that is too small gets <see langword="false"/>, a count of 0
/// and not one character: never a cut literal, reported or left behind. <c>TryFormatValue</c> writes what
/// <c>FormatValue</c> returns, by the same rule.
/// </summary>
/// <remarks>
/// <para>
/// String interpolation, <c>Utf8.TryWrite</c>, <c>Utf8JsonWriter</c> callers and logging write a value
/// through these, not through <c>ToString</c>, once the type is <see cref="ISpanFormattable"/>: a span form
/// that disagreed would change the text in exactly the places nobody calls <c>ToString</c> by hand. A cut
/// literal that reported success would be worse, since <c>[1,5)</c> cut to <c>[1,5</c> fails to parse but
/// <c>{1,2,3}</c> cut to <c>{1,2</c> is not even written whole.
/// </para>
/// <para>
/// Since #656 the two sides are two implementations for every type whose elements have a span form, and for
/// every range set: <c>ToString</c> joins the strings <c>FormatValue</c> returns, and the span forms write each
/// element with <c>TryFormatValue</c> into a scratch buffer that grows. So the sweep covers what only the second
/// one has: every format an element type takes, the extremes, quoting in place, and literals and single elements
/// longer than the buffer starts out.
/// </para>
/// </remarks>
[TestClass]
public sealed class SpanFormatContractTests
{
    /// <summary>
    /// No format (both spellings), and explicit ones: each element type accepts some and refuses the rest, and
    /// a refusal has to be the same one. <c>#,##0.00</c>, <c>D</c> and <c>F</c> put commas and spaces into the
    /// text, which a set quotes, the quote format one it escapes; the last writes a 300-character element,
    /// longer than any scratch buffer starts out.
    /// </summary>
    private static readonly string?[] Formats =
    [
        null, "", "G", "o", "O", "N2", "N", "D", "d", "X8", "P", "E3", "C2", "0.00", "#,##0.00", "R", "s", "u", "t", "F",
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss.fffffff zzz", "HH:mm", "uuuu'-'MM", "0'\"'", new('0', 300)
    ];

    /// <summary>None, the invariant culture, and the five cultures the literal tests run under.</summary>
    private static readonly IFormatProvider?[] Providers =
    [
        null, CultureInfo.InvariantCulture,
        .. ((string[])["de-DE", "sv-SE", "fa-IR", "th-TH", "ar-SA"]).Select(CultureInfo.GetCultureInfo)
    ];

    /// <summary>
    /// The ends of each closed element type's domain and the values at the edge of its text form: the longest
    /// texts, a negative year, a scale of 28, a negative zero.
    /// </summary>
    private static readonly Dictionary<Type, object[]> Extremes = new()
    {
        [typeof(string)]         = ["", "NULL", "null", "{", "a,b", "say \"hi\"", @"back\slash", "\"\\\"\\", " ", "a\tb", "a\u00A0b", "é", "𝄞"],
        [typeof(Guid)]           = [Guid.AllBitsSet],
        [typeof(short)]          = [short.MinValue, short.MaxValue],
        [typeof(int)]            = [int.MinValue, int.MaxValue],
        [typeof(long)]           = [long.MinValue, long.MaxValue],
        [typeof(decimal)]        = [decimal.MinValue, decimal.MaxValue, -0.0000000000000000000000000001m, 1.500m],
        [typeof(double)]         = [double.MinValue, double.MaxValue, double.Epsilon, -0d, 1e23],
        [typeof(float)]          = [float.MinValue, float.MaxValue, float.Epsilon, -0f],
        [typeof(DateOnly)]       = [DateOnly.MinValue, DateOnly.MaxValue],
        [typeof(TimeOnly)]       = [TimeOnly.MinValue, TimeOnly.MaxValue],
        [typeof(DateTime)]       = [DateTime.MinValue, DateTime.MaxValue],
        [typeof(DateTimeOffset)] = [DateTimeOffset.MinValue, DateTimeOffset.MaxValue],
        [typeof(LocalDate)]      = [LocalDate.MinIsoValue, LocalDate.MaxIsoValue],
        [typeof(LocalDateTime)]  = [LocalDateTime.MinIsoValue, LocalDateTime.MaxIsoValue],
        [typeof(LocalTime)]      = [LocalTime.MinValue, LocalTime.MaxValue],
        [typeof(Instant)]        = [Instant.MinValue, Instant.MaxValue],
        [typeof(YearMonth)]      = [new YearMonth(-9998, 1), new YearMonth(9999, 12)]
    };

    private static T[] ExtremesOf<T>() => Extremes.TryGetValue(typeof(T), out var values) ? [.. values.Cast<T>()] : [];

    [TestMethod]
    public void EveryRangeShapeAndRangeSet_WritesItsToStringText_IntoASpan()
    {
        var failures = new List<string>();
        var swept    = 0;

        foreach (var (rangeType, elementType) in RangeProbes.AllRangeTypes())
        {
            failures.AddRange(Reflect.InvokeGeneric<IEnumerable<string>>(
                typeof(SpanFormatContractTests), nameof(RangeFailures), rangeType, elementType));
            swept++;
        }

        Assert.IsGreaterThanOrEqualTo(13, swept, $"The sweep discovered only {swept} range types.");
        AssertNone(failures);
    }

    private static IEnumerable<string> RangeFailures<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var failures    = new List<string>();
        var shapes      = RangeProbes.Shapes<TRange, T>();
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var extremes    = ExtremesOf<T>();

        // Every shape with every bracket it takes: a discrete type folds them, a continuous one prints them.
        TRange[] ranges =
        [
            .. shapes,
            TRange.CreateFinite(low, high, startInclusive: true, endInclusive: true),
            TRange.CreateFinite(low, high, startInclusive: false, endInclusive: true),
            TRange.CreateFinite(low, high, startInclusive: false, endInclusive: false),
            TRange.CreateUnboundedEnd(low, startInclusive: false),
            TRange.CreateUnboundedStart(high, endInclusive: true),
            TRange.CreateFinite(extremes[0], extremes[1], startInclusive: true, endInclusive: true)
        ];

        foreach (var range in ranges)
            Check(failures, $"{typeof(TRange).Name}.{range.GetType().Name} {range}", range);

        foreach (var set in (TSet[])[TSet.Empty, TSet.From([ranges[2]]), TSet.From([TRange.CreateUnboundedStart(low, false), TRange.CreateUnboundedEnd(high, true)])])
            Check(failures, typeof(TSet).Name, set);

        T[] elements = [low, high, .. extremes, .. SetProbes.HasProbes(typeof(T)) ? SetProbes.For<T>() : []];
        CheckElements(failures, typeof(TRange).Name, elements, TRange.FormatValue, TRange.TryFormatValue);
        return failures;
    }

    [TestMethod]
    public void EverySetType_WritesItsToStringText_IntoASpan()
    {
        var failures = new List<string>();
        var swept    = 0;

        foreach (var (setType, elementType) in SetProbes.AllSetTypes())
        {
            failures.AddRange(Reflect.InvokeGeneric<IEnumerable<string>>(
                typeof(SpanFormatContractTests), nameof(SetFailures), setType, elementType));
            swept++;
        }

        Assert.IsGreaterThanOrEqualTo(30, swept, $"The sweep discovered only {swept} set types.");
        AssertNone(failures);
    }

    private static IEnumerable<string> SetFailures<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        var failures = new List<string>();
        T[] elements = [.. SetProbes.For<T>(), .. ExtremesOf<T>()];

        foreach (var set in (TSet[])[TSet.Empty, TSet.From([elements[0]]), TSet.From(elements)])
            Check(failures, typeof(TSet).Name, set);

        CheckElements(failures, typeof(TSet).Name, elements, TSet.FormatValue, TSet.TryFormatValue);
        return failures;
    }

    /// <summary>
    /// The probe strings are ASCII, where UTF-8 and UTF-16 count alike. These are not: two- and
    /// three-byte characters, a character outside the BMP (two chars, four bytes), and the quoting the
    /// array literal adds around a comma, a quote and a backslash. On the closed set and on its wrapper arity.
    /// </summary>
    [TestMethod]
    public void NonAsciiAndQuotedElements_CountInTheirOwnUnits()
    {
        string[] texts   = ["é", "€ 5", "𝄞", "a,b", "say \"hi\"", @"back\slash", "NULL", "ß\"𝄞\\€"];
        var      set     = StringSet.From(texts);
        var      wrapped = StringSet<TextKey>.From(texts.Select(text => TextKey.Parse(text, null)));

        var failures = new List<string>();
        Check(failures, nameof(StringSet), set);
        Check(failures, "StringSet<TextKey>", wrapped);
        AssertNone(failures);

        foreach (var text in (string[])[set.ToString(), wrapped.ToString()])
            Assert.AreNotEqual(text.Length, Encoding.UTF8.GetByteCount(text),
                "The probe must make the UTF-8 length differ from the UTF-16 one, or a too-small buffer measured in the wrong unit would pass.");
    }

    /// <summary>
    /// Literals longer than the scratch buffer starts out, so it grows: between elements, inside one element,
    /// and for the quotes and escapes of an element that itself still fit. The lengths of the single strings
    /// run across the buffer's first sizes one by one, because the step that forgets to grow is wrong at one
    /// length only.
    /// </summary>
    [TestMethod]
    public void LiteralsLongerThanTheScratchBuffer_AreWrittenWhole()
    {
        var failures = new List<string>();

        Check(failures, "1000 ints", Int32Set.From([.. Enumerable.Range(-500, 1000)]));
        Check(failures, "200 guids", GuidSet.From([.. Enumerable.Range(1, 200).Select(i => new Guid(i, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11))]));
        Check(failures, "200 date ranges", DateRangeSet.From(
            [.. Enumerable.Range(0, 200).Select(i => DateRange.CreateFinite(new DateOnly(2000, 1, 1).AddDays(i * 3), new DateOnly(2000, 1, 2).AddDays(i * 3)))]));
        Check(failures, "200 noda dates", LocalDateSet.From([.. Enumerable.Range(0, 200).Select(i => new LocalDate(2000, 1, 1).PlusDays(i))]));
        Check(failures, "5000 quotes", StringSet.From(new string('"', 5000), "€" + new string('\\', 3000)));

        foreach (var size in (int[])[128, 256, 512])
        for (var length = size - 6; length <= size + 2; length++)
        {
            CheckLiteral(failures, $"one plain string of {length}", StringSet.From(new string('a', length)));
            CheckLiteral(failures, $"one quoted string of {length}", StringSet.From(new string('a', length - 1) + ","));
            CheckLiteral(failures, $"one escaped string of {length}", StringSet.From(new string('a', length - 1) + "\""));
            CheckLiteral(failures, $"one three-byte string of {length}", StringSet.From(new string('€', length)));
        }

        AssertNone(failures);
    }

    /// <summary>
    /// Writing a literal allocates nothing, for every type whose element has a span form of its own (#656).
    /// The rest make each element's string and copy it: a float, whose PostgreSQL text is computed as a string,
    /// a NodaTime value, whose patterns format to strings, and a wrapper, whose text is checked to read back.
    /// A float or NodaTime type that no longer allocates fails too, so the list stays true.
    /// </summary>
    [TestMethod]
    public void ALiteralWhoseElementsHaveASpanForm_IsWrittenWithoutAllocating()
    {
        var failures = new List<string>();

        foreach (var (rangeType, elementType) in RangeProbes.AllRangeTypes())
            Reflect.InvokeGeneric<object?>(typeof(SpanFormatContractTests), nameof(RangeAllocations), [rangeType, elementType], failures);
        foreach (var (setType, elementType) in SetProbes.AllSetTypes())
            if (!setType.IsGenericType)
                Reflect.InvokeGeneric<object?>(typeof(SpanFormatContractTests), nameof(SetAllocations), [setType, elementType], failures);

        AssertNone(failures);
    }

    private static void RangeAllocations<TRange, T, TSet>(List<string> failures)
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var finite = RangeProbes.Shapes<TRange, T>()[2];
        CheckAllocation<TRange, T>(failures, finite);
        CheckAllocation<TSet, T>(failures, TSet.From([finite]));
    }

    private static void SetAllocations<TSet, T>(List<string> failures)
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
        => CheckAllocation<TSet, T>(failures, TSet.From(SetProbes.For<T>()));

    private static void CheckAllocation<TValue, T>(List<string> failures, TValue value)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
    {
        var makesStrings = typeof(T) == typeof(double) || typeof(T) == typeof(float) || typeof(T).Assembly == typeof(LocalDate).Assembly;
        var chars        = new char[1024];
        var bytes        = new byte[1024];

        // Once unmeasured: what the first call sets up is not the literal's.
        var (first, second) = (Allocated(), Allocated());
        if (second > 0 != makesStrings)
            failures.Add($"  {typeof(TValue).Name}: allocated {second} bytes (the first call {first}), expected {(makesStrings ? "each element's string" : "none")}");

        long Allocated()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var wrote  = value.TryFormat(chars, out _, default, null) & value.TryFormat(bytes, out _, default, null);
            var after  = GC.GetAllocatedBytesForCurrentThread();
            Assert.IsTrue(wrote, $"{typeof(TValue).Name}: the literal did not fit.");
            return after - before;
        }
    }

    private static void AssertNone(List<string> failures)
        => Assert.IsEmpty(failures, $"{failures.Count} times a span form disagrees with ToString; the first 40:\n" + string.Join("\n", failures.Take(40)));

    private static void Check<TValue>(List<string> failures, string label, TValue value)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
    {
        foreach (var format in Formats)
        foreach (var provider in Providers)
            CheckOne(failures, label, value, format, provider);
    }

    private static void CheckLiteral<TValue>(List<string> failures, string label, TValue value)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
        => CheckOne(failures, label, value, null, null);

    private static void CheckOne<TValue>(List<string> failures, string label, TValue value, string? format, IFormatProvider? provider)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
    {
        var at = $"{label} ({Show(format)}, {Show(provider)})";

        var outcome = Outcome(() => value.ToString(format, provider));
        if (outcome is not (string expected, null))
        {
            // A format the element refuses is refused the same way through the span.
            var exception = outcome.Refusal;
            if (Outcome(() => SpanText.Chars(value, format, provider)).Refusal != exception)
                failures.Add($"  {at}: ToString threw {exception?.Name}, TryFormat(char) did not");
            if (Outcome(() => Encoding.UTF8.GetString(SpanText.Utf8(value, format, provider))).Refusal != exception)
                failures.Add($"  {at}: ToString threw {exception?.Name}, TryFormat(byte) did not");
            return;
        }

        CheckInto(failures, $"{at} TryFormat(char)", expected.ToCharArray(), '\uFFFF',
            (Span<char> destination, out int written) => value.TryFormat(destination, out written, format, provider));
        CheckInto(failures, $"{at} TryFormat(byte)", Encoding.UTF8.GetBytes(expected), (byte)0xFF,
            (Span<byte> destination, out int written) => value.TryFormat(destination, out written, format, provider));
    }

    private delegate bool TryWrite<TUnit>(Span<TUnit> destination, out int written);

    /// <summary>
    /// Into a destination of every length: exactly <paramref name="expected"/> where it fits, with nothing after
    /// it, and otherwise false, a count of 0 and a destination that still holds what it held.
    /// <paramref name="untouched"/> occurs in no text.
    /// </summary>
    private static void CheckInto<TUnit>(List<string> failures, string at, TUnit[] expected, TUnit untouched, TryWrite<TUnit> write)
        where TUnit : struct, IEquatable<TUnit>
    {
        var room = new TUnit[expected.Length + 16];

        foreach (var length in Lengths(expected.Length).Append(expected.Length).Append(room.Length))
        {
            room.AsSpan().Fill(untouched);
            var fits = length >= expected.Length;
            if (Wrong(fits, room.AsSpan(0, length)) is not { } why) continue;

            // One length says it; the others of a broken writer would only repeat it.
            failures.Add($"  {at} into {length} of {expected.Length}: {why}");
            return;
        }

        string? Wrong(bool fits, Span<TUnit> destination)
        {
            bool wrote;
            int  written;
            try
            {
                wrote = write(destination, out written);
            }
            catch (Exception ex)
            {
                return $"threw {ex.GetType().Name}";
            }

            if (wrote != fits || written != (fits ? expected.Length : 0))
                return $"returned {wrote} and counted {written}";
            if (fits && !room.AsSpan(0, written).SequenceEqual(expected))
                return $"wrote '{Text(room[..written])}', where ToString gives '{Text(expected)}'";
            return room.AsSpan(written).ContainsAnyExcept(untouched)
                       ? fits ? "wrote past the text" : "left a part of the text behind"
                       : null;
        }
    }

    /// <summary>
    /// Every shorter length, so a writer that checks only the first or last piece fails. Past 100 units the
    /// ones around the sizes a buffer grows through, and the two ends.
    /// </summary>
    private static IEnumerable<int> Lengths(int full)
        => full <= 100
               ? Enumerable.Range(0, full)
               : Enumerable.Range(0, full).Where(length => length < 3 || length >= full - 3 || length > 60 && NearPowerOfTwo(length));

    private static bool NearPowerOfTwo(int length)
        => BitOperations.IsPow2(length - 1) || BitOperations.IsPow2(length) || BitOperations.IsPow2(length + 1);

    private static string Text<TUnit>(TUnit[] units) => units is char[] chars ? new string(chars) : Encoding.UTF8.GetString((byte[])(object)units);

    private delegate bool TryFormatValue<in T>(T value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider);

    private static void CheckElements<T>(
        List<string> failures, string label, IEnumerable<T> values, Func<T, string?, IFormatProvider?, string> formatValue, TryFormatValue<T> tryFormatValue)
    {
        foreach (var value in values)
        foreach (var format in Formats)
        foreach (var provider in Providers)
        {
            var at = $"{label}.TryFormatValue({Show(format)}, {Show(provider)})";

            // An empty span is no format, so it writes what FormatValue writes for none (null), as the
            // literal's own formatter reads "" (#41).
            var outcome = Outcome(() => formatValue(value, string.IsNullOrEmpty(format) ? null : format, provider));
            if (outcome is not (string expected, null))
            {
                var refusal = Outcome(() => tryFormatValue(value, new char[1024], out _, format, provider) ? "" : "").Refusal;
                if (refusal != outcome.Refusal)
                    failures.Add($"  {at}: FormatValue threw {outcome.Refusal?.Name}, TryFormatValue {refusal?.Name ?? "did not"}");
                continue;
            }

            CheckInto(failures, at, expected.ToCharArray(), '\uFFFF',
                (Span<char> destination, out int written) => tryFormatValue(value, destination, out written, format, provider));
        }
    }

    private static (string? Text, Type? Refusal) Outcome(Func<string> format)
    {
        try
        {
            return (format(), null);
        }
        catch (Exception ex)
        {
            return (null, ex.GetType());
        }
    }

    private static string Show(string? format)
        => format is null ? "null" : format.Length > 40 ? $"{format.Length} characters" : $"\"{format}\"";

    private static string Show(IFormatProvider? provider)
        => provider is null ? "null" : provider is CultureInfo { Name.Length: > 0 } culture ? culture.Name : "invariant";
}
