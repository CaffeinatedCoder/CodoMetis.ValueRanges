namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// What a value's span forms write, read back with a buffer that grows until it fits — how
/// <c>DefaultInterpolatedStringHandler</c> calls <see cref="ISpanFormattable.TryFormat"/> (#41).
/// </summary>
internal static class SpanText
{
    internal static string Chars(ISpanFormattable value, string? format, IFormatProvider? provider)
    {
        for (var size = 16; ; size *= 2)
        {
            var buffer = new char[size];
            if (value.TryFormat(buffer, out var written, format, provider))
                return new string(buffer, 0, written);
            Assert.IsLessThan(1 << 20, size, $"{value.GetType().Name}.TryFormat never fit.");
        }
    }

    internal static byte[] Utf8(IUtf8SpanFormattable value, string? format, IFormatProvider? provider)
    {
        for (var size = 16; ; size *= 2)
        {
            var buffer = new byte[size];
            if (value.TryFormat(buffer, out var written, format, provider))
                return buffer[..written];
            Assert.IsLessThan(1 << 20, size, $"{value.GetType().Name}.TryFormat never fit.");
        }
    }
}
