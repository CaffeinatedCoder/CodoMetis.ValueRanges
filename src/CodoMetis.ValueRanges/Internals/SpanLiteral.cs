using System.Globalization;
using System.Text;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// The span side of every literal: <see cref="ISpanFormattable.TryFormat"/> and
/// <see cref="IUtf8SpanFormattable.TryFormat"/> on each range, range set and value set write the
/// text their <see cref="IFormattable.ToString(string, IFormatProvider)"/> returns, so the two can
/// never disagree (#41).
/// </summary>
/// <remarks>
/// Two ways, chosen by measurement (#656). Where the element has a span form of its own (numbers,
/// <see cref="Guid"/>, text and .NET's dates and times), <see cref="RangeFormat"/> and <see cref="SetFormat"/>
/// write the literal into a <see cref="LiteralWriter"/>, each element through <c>TryFormatValue</c>, with no
/// string at all. Where it has none, <see cref="TryWrite"/> copies the finished <c>ToString</c> text, as every type did
/// in 11.0.0: a float, whose PostgreSQL text is computed as a string, a NodaTime value, and a validated wrapper,
/// whose text is checked to read back, make a string per element either way. A range set always takes the first
/// way, since its engine is one for every range type. <c>SpanFormatContractTests</c> holds both to the text of
/// <c>ToString</c>.
/// </remarks>
internal static class SpanLiteral
{
    /// <summary>
    /// The stack buffer a literal starts in, in chars: the longest range literal without a format
    /// (<c>numrange</c> with two 31-character bounds, <c>tstzrange</c> with two of 33) fits twice.
    /// </summary>
    internal const int StackChars = 128;

    /// <summary>
    /// The format a span-based caller passes, as the string <c>FormatValue</c> takes: an empty span is
    /// no format, as an empty string is.
    /// </summary>
    internal static string? Format(ReadOnlySpan<char> format) => format.IsEmpty ? null : format.ToString();

    /// <summary>Copies <paramref name="text"/> whole, or writes nothing and returns <see langword="false"/>.</summary>
    internal static bool TryWrite(ReadOnlySpan<char> text, Span<char> destination, out int charsWritten)
    {
        if (text.TryCopyTo(destination))
        {
            charsWritten = text.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as UTF-8 whole, or writes nothing and returns <see langword="false"/>.
    /// The bytes are counted first unless any text of this length fits (a char is at most three bytes):
    /// a transcoder that stops at the end of the destination has written the part that fit, which until
    /// #656 was left there. No literal holds an unpaired surrogate (a string set refuses one,
    /// <c>TextElement</c>), so the UTF-8 text is always the UTF-16 text's exact encoding.
    /// </summary>
    internal static bool TryWriteUtf8(ReadOnlySpan<char> text, Span<byte> utf8Destination, out int bytesWritten)
    {
        if (3L * text.Length > utf8Destination.Length && Encoding.UTF8.GetByteCount(text) > utf8Destination.Length)
        {
            bytesWritten = 0;
            return false;
        }

        bytesWritten = Encoding.UTF8.GetBytes(text, utf8Destination);
        return true;
    }

    /// <summary>
    /// An element's text under an explicit pattern, whole or not at all. .NET writes a date or time piece by
    /// piece under a pattern and leaves the pieces that fit in a destination that is too small, so the text goes
    /// through a scratch buffer. Numbers, a <see cref="Guid"/> and the round-trip <c>O</c> are written whole or
    /// not at all by .NET itself; <c>SpanFormatContractTests</c> holds every type to that.
    /// </summary>
    internal static bool TryWritePattern<T>(
        T value, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        where T : ISpanFormattable
    {
        charsWritten = 0;
        var text = new LiteralWriter(stackalloc char[StackChars], destination.Length);
        try
        {
            int written;
            while (!value.TryFormat(text.Free, out written, format, provider ?? CultureInfo.InvariantCulture))
                if (!text.TryGrow()) return false;

            text.Advance(written);
            return text.TryCopyTo(destination, out charsWritten);
        }
        finally
        {
            text.Return();
        }
    }
}
