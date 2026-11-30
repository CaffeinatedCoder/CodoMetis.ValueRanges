using System.Buffers;
using System.Text.Unicode;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// The span side of every literal: <see cref="ISpanFormattable.TryFormat"/> and
/// <see cref="IUtf8SpanFormattable.TryFormat"/> on each range, range set and value set write the
/// text their <see cref="IFormattable.ToString(string, IFormatProvider)"/> returns, so the two can
/// never disagree (#41).
/// </summary>
/// <remarks>
/// This is the first cut: the literal is built as a string and copied. Writing it straight into the
/// span, through <c>TryFormatValue</c> for each element, is a later optimization that has to keep the
/// same text, which <c>SpanFormatContractTests</c> holds.
/// </remarks>
internal static class SpanLiteral
{
    /// <summary>
    /// The format a span-based caller passes, as the string the literal's formatter takes: an empty span is
    /// no format, as an empty string is.
    /// </summary>
    internal static string? Format(ReadOnlySpan<char> format) => format.IsEmpty ? null : format.ToString();

    /// <summary>Copies <paramref name="text"/> whole, or writes nothing and returns <see langword="false"/>.</summary>
    internal static bool TryWrite(string text, Span<char> destination, out int charsWritten)
    {
        if (text.AsSpan().TryCopyTo(destination))
        {
            charsWritten = text.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as UTF-8 whole, or returns <see langword="false"/> with nothing counted.
    /// No literal holds an unpaired surrogate (a string set refuses one, <c>TextElement</c>), so the UTF-8
    /// text is always the UTF-16 text's exact encoding.
    /// </summary>
    internal static bool TryWriteUtf8(string text, Span<byte> utf8Destination, out int bytesWritten)
    {
        if (Utf8.FromUtf16(text, utf8Destination, out _, out bytesWritten) == OperationStatus.Done)
            return true;

        bytesWritten = 0;
        return false;
    }
}
