using System.Globalization;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// The rules a <c>text</c> element has: PostgreSQL's <c>text</c> cannot hold a NUL character
/// (U+0000) — <c>chr(0)</c> is "null character not permitted", and a parameter holding one is
/// "invalid byte sequence for encoding UTF8: 0x00" — nor a lone UTF-16 surrogate, which has no UTF-8
/// form. Everything else <c>textin</c> keeps as it is.
/// </summary>
/// <remarks>
/// Until 10.0.0 <c>StringSet.Parse("{a\0b}")</c> and <c>StringSet.From(["a\0b"])</c> accepted the
/// element, and the set failed at save time, away from where the text came in (#133). Until 11.0.0 a
/// lone surrogate was accepted too: System.Text.Json wrote it as U+FFFD, so the set read back was
/// another set, and the set failed at save time (#595). A surrogate pair is one character and stays
/// valid. The check is here once and applied on every construction path: <c>From</c>, <c>Add</c>
/// (through <c>NormalizeElement</c>), <c>Parse</c>, <c>TryParse</c>, JSON and the
/// <c>TypeConverter</c> (through <c>ParseValue</c>), for <c>StringSet</c> and <c>StringSet&lt;T&gt;</c>.
/// </remarks>
internal static class TextElement
{
    private const string NulRule = "PostgreSQL text cannot hold a NUL character (U+0000)";

    internal static bool HoldsNul(ReadOnlySpan<char> s) => s.IndexOf('\0') >= 0;

    /// <summary>The index of the first surrogate that is not half of a high-low pair, or -1.</summary>
    internal static int LoneSurrogateAt(ReadOnlySpan<char> s)
    {
        for (var i = s.IndexOfAnyInRange('\uD800', '\uDFFF'); i >= 0;)
        {
            if (!char.IsHighSurrogate(s[i]) || i + 1 == s.Length || !char.IsLowSurrogate(s[i + 1]))
                return i;

            var next = s[(i + 2)..].IndexOfAnyInRange('\uD800', '\uDFFF');
            i = next < 0 ? -1 : i + 2 + next;
        }

        return -1;
    }

    /// <summary>The rule the text breaks, or <c>null</c>.</summary>
    private static string? Broken(ReadOnlySpan<char> s)
    {
        if (HoldsNul(s)) return NulRule;

        var at = LoneSurrogateAt(s);
        return at < 0
                   ? null
                   : string.Create(CultureInfo.InvariantCulture,
                                   $"PostgreSQL text cannot hold a lone UTF-16 surrogate (U+{(int)s[at]:X4} at index {at}), which has no UTF-8 form");
    }

    /// <summary>A value being stored: <see cref="ArgumentException"/>, as a null element is.</summary>
    internal static string Require(string value)
        => value is not null && Broken(value) is { } rule
               ? throw new ArgumentException($"{rule}: '{LiteralExcerpt.Of(value)}'.", nameof(value))
               : value!; // a null reaches ValueSetCore.Canonicalize, which refuses it as a null element

    /// <summary>Text being parsed: <see cref="FormatException"/>, as any other refused element text.</summary>
    internal static ReadOnlySpan<char> RequireParsable(ReadOnlySpan<char> s)
        => Broken(s) is { } rule
               ? throw new FormatException($"{rule}: '{LiteralExcerpt.Of(s)}'.")
               : s;
}
