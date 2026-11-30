using System.Globalization;
using System.Text;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The span forms of the literal (#41): <see cref="ISpanFormattable.TryFormat"/> and
/// <see cref="IUtf8SpanFormattable.TryFormat"/> on every range (each shape, so each variant), every
/// range set and every value set write exactly what <see cref="IFormattable.ToString(string, IFormatProvider)"/>
/// returns, in UTF-16 and UTF-8, and a destination one unit too small gets <see langword="false"/> and
/// a count of 0, never a cut literal. <c>TryFormatValue</c> writes what <c>FormatValue</c> returns.
/// </summary>
/// <remarks>
/// String interpolation, <c>Utf8.TryWrite</c>, <c>Utf8JsonWriter</c> callers and logging write a value
/// through these, not through <c>ToString</c>, once the type is <see cref="ISpanFormattable"/>: a span form
/// that disagreed would change the text in exactly the places nobody calls <c>ToString</c> by hand. A cut
/// literal that reported success would be worse, since <c>[1,5)</c> cut to <c>[1,5</c> fails to parse but
/// <c>{1,2,3}</c> cut to <c>{1,2</c> is not even written whole.
/// </remarks>
[TestClass]
public sealed class SpanFormatContractTests
{
    /// <summary>No format (both spellings), and explicit ones some element types accept and others refuse.</summary>
    private static readonly string?[] Formats = [null, "", "G", "o", "N2"];

    private static readonly IFormatProvider?[] Providers =
        [null, CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("de-DE"), CultureInfo.GetCultureInfo("th-TH")];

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
        Assert.IsEmpty(failures, "A span form disagrees with ToString:\n" + string.Join("\n", failures));
    }

    private static IEnumerable<string> RangeFailures<TRange, T, TSet>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var shapes = RangeProbes.Shapes<TRange, T>();

        foreach (var range in shapes)
        foreach (var failure in Failures($"{typeof(TRange).Name}.{range.GetType().Name}", range))
            yield return failure;

        foreach (var failure in Failures(typeof(TSet).Name, TSet.From(shapes[2..])))
            yield return failure;
        foreach (var failure in Failures(typeof(TSet).Name, TSet.Empty))
            yield return failure;

        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        foreach (var failure in ElementFailures<T>(typeof(TRange).Name, [low, high], TRange.FormatValue, TRange.TryFormatValue))
            yield return failure;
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
        Assert.IsEmpty(failures, "A span form disagrees with ToString:\n" + string.Join("\n", failures));
    }

    private static IEnumerable<string> SetFailures<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
    {
        foreach (var failure in Failures(typeof(TSet).Name, TSet.From(SetProbes.For<T>())))
            yield return failure;
        foreach (var failure in Failures(typeof(TSet).Name, TSet.Empty))
            yield return failure;
        foreach (var failure in ElementFailures<T>(typeof(TSet).Name, SetProbes.For<T>(), TSet.FormatValue, TSet.TryFormatValue))
            yield return failure;
    }

    /// <summary>
    /// The probe strings are ASCII, where UTF-8 and UTF-16 count alike. These are not: two- and
    /// three-byte characters, a character outside the BMP (two chars, four bytes), and the quoting the
    /// array literal adds around a comma, a quote and a backslash.
    /// </summary>
    [TestMethod]
    public void NonAsciiAndQuotedElements_CountInTheirOwnUnits()
    {
        var set = StringSet.From("é", "€ 5", "𝄞", "a,b", "say \"hi\"", @"back\slash");

        Assert.IsEmpty(Failures(nameof(StringSet), set).ToList());
        Assert.AreNotEqual(set.ToString().Length, Encoding.UTF8.GetByteCount(set.ToString()),
            "The probe must make the UTF-8 length differ from the UTF-16 one, or a too-small buffer measured in the wrong unit would pass.");
    }

    private static IEnumerable<string> Failures<TValue>(string label, TValue value)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
    {
        foreach (var format in Formats)
        foreach (var provider in Providers)
        {
            var at = $"{label} {value} ({Show(format)}, {(provider as CultureInfo)?.Name ?? (provider is null ? "null" : "invariant")})";

            var outcome = Outcome(() => value.ToString(format, provider));
            if (outcome is not (string expected, null))
            {
                // A format the element refuses is refused the same way through the span.
                var exception = outcome.Refusal;
                if (Outcome(() => SpanText.Chars(value, format, provider)).Refusal != exception)
                    yield return $"  {at}: ToString threw {exception?.Name}, TryFormat(char) did not";
                if (Outcome(() => Encoding.UTF8.GetString(SpanText.Utf8(value, format, provider))).Refusal != exception)
                    yield return $"  {at}: ToString threw {exception?.Name}, TryFormat(byte) did not";
                continue;
            }

            var chars = SpanText.Chars(value, format, provider);
            if (chars != expected)
                yield return $"  {at}: TryFormat(char) wrote '{chars}', ToString '{expected}'";

            var bytes = SpanText.Utf8(value, format, provider);
            if (!bytes.SequenceEqual(Encoding.UTF8.GetBytes(expected)))
                yield return $"  {at}: TryFormat(byte) wrote '{Encoding.UTF8.GetString(bytes)}', ToString '{expected}'";

            foreach (var failure in TooSmall(at, value, format, provider, expected))
                yield return failure;
        }
    }

    private static IEnumerable<string> TooSmall<TValue>(string at, TValue value, string? format, IFormatProvider? provider, string expected)
        where TValue : ISpanFormattable, IUtf8SpanFormattable
    {
        // Every shorter length, so a writer that checks only the first or last piece fails.
        for (var length = 0; length < expected.Length; length++)
        {
            var buffer = new char[length];
            if (value.TryFormat(buffer, out var written, format, provider) || written != 0)
                yield return $"  {at}: TryFormat(char) into {length} of {expected.Length} chars returned true or counted {written}";
        }

        var byteCount = Encoding.UTF8.GetByteCount(expected);
        for (var length = 0; length < byteCount; length++)
        {
            var buffer = new byte[length];
            if (value.TryFormat(buffer, out var written, format, provider) || written != 0)
                yield return $"  {at}: TryFormat(byte) into {length} of {byteCount} bytes returned true or counted {written}";
        }

        // And exactly the length fits, with nothing written past it.
        var exact = new char[expected.Length + 1];
        exact[^1] = '#';
        if (!value.TryFormat(exact.AsSpan(0, expected.Length), out var exactWritten, format, provider)
         || exactWritten != expected.Length || exact[^1] != '#')
            yield return $"  {at}: TryFormat(char) into exactly {expected.Length} chars failed or overran";

        var exactBytes = new byte[byteCount + 1];
        exactBytes[^1] = (byte)'#';
        if (!value.TryFormat(exactBytes.AsSpan(0, byteCount), out var exactBytesWritten, format, provider)
         || exactBytesWritten != byteCount || exactBytes[^1] != (byte)'#')
            yield return $"  {at}: TryFormat(byte) into exactly {byteCount} bytes failed or overran";
    }

    private delegate bool TryFormatValue<in T>(T value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider);

    private static IEnumerable<string> ElementFailures<T>(
        string label, IEnumerable<T> values, Func<T, string?, IFormatProvider?, string> formatValue, TryFormatValue<T> tryFormatValue)
    {
        foreach (var value in values)
        foreach (var format in Formats)
        foreach (var provider in Providers)
        {
            var at = $"{label}.TryFormatValue({value}, {Show(format)})";

            // An empty span is no format, so it writes what FormatValue writes for none (null), as the
            // literal's own formatter reads "" (#41).
            if (Outcome(() => formatValue(value, string.IsNullOrEmpty(format) ? null : format, provider)) is not (string expected, null))
                continue;

            var buffer = new char[expected.Length + 16];
            if (!tryFormatValue(value, buffer, out var written, format, provider) || new string(buffer, 0, written) != expected)
                yield return $"  {at}: wrote '{new string(buffer, 0, written)}', FormatValue '{expected}'";

            if (expected.Length > 0 && (tryFormatValue(value, new char[expected.Length - 1], out var cut, format, provider) || cut != 0))
                yield return $"  {at}: one char too small returned true or counted {cut}";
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

    private static string Show(string? format) => format is null ? "null" : $"\"{format}\"";
}
