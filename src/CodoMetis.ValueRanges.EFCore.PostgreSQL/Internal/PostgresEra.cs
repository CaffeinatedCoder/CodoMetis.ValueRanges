using System.Globalization;
using System.Text.RegularExpressions;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// A date or timestamp of year 0 or earlier in a SQL literal, in the era form PostgreSQL reads (#626).
/// </summary>
/// <remarks>
/// <para>
/// The NodaTime types reach years before 1, and their ISO text counts them astronomically: year 0 is
/// <c>0000</c> and the year before it <c>-0001</c>. PostgreSQL reads neither. It counts 1 BC as the
/// year before 1 AD and wants the era written after the value: <c>0000-12-01</c> is
/// <c>0001-12-01 BC</c>, <c>-0001-01-01</c> is <c>0002-01-01 BC</c>. A constant with the ISO text
/// failed with <c>22008</c> or <c>22007</c>, where the same value bound as a parameter, which Npgsql
/// converts itself, found its row.
/// </para>
/// <para>
/// SQL literals and the text inside a JSON document are both written this way, because a query
/// casts the document's text to the column type (#712). <see cref="Iso"/> turns the era form back into
/// ISO text before this library parses a document. The BCL date types start at year 1, so their text
/// never matches.
/// </para>
/// </remarks>
internal static class PostgresEra
{
    /// <summary>
    /// Whether text bound for <paramref name="storeType"/> can hold a date: the date and timestamp
    /// types, their arrays, ranges and multiranges. Text of any other type, a string set's above all,
    /// is never rewritten, however much an element looks like a date.
    /// </summary>
    internal static bool HoldsDates(string storeType)
        => storeType.StartsWith("date", StringComparison.Ordinal)
        || storeType.StartsWith("timestamp", StringComparison.Ordinal)
        || storeType.StartsWith("tsrange", StringComparison.Ordinal)
        || storeType.StartsWith("tstzrange", StringComparison.Ordinal)
        || storeType.StartsWith("tsmultirange", StringComparison.Ordinal)
        || storeType.StartsWith("tstzmultirange", StringComparison.Ordinal);

    /// <summary>
    /// <paramref name="text"/> with every ISO date or timestamp of year 0 or earlier in PostgreSQL's
    /// era form, when <paramref name="storeType"/> holds dates; otherwise <paramref name="text"/>.
    /// </summary>
    internal static string Literal(string text, string storeType)
        => HoldsDates(storeType) ? IsoDate.Replace(text, static match => Era(match)) : text;

    /// <summary>
    /// <paramref name="text"/> with every date or timestamp in PostgreSQL's era form back in ISO text,
    /// when <paramref name="storeType"/> holds dates; otherwise <paramref name="text"/>. The inverse of
    /// <see cref="Literal"/>; ISO text passes unchanged.
    /// </summary>
    internal static string Iso(string text, string storeType)
        => HoldsDates(storeType) && text.Contains(" BC", StringComparison.Ordinal)
               ? EraDate.Replace(text, static match => string.Create(
                     CultureInfo.InvariantCulture,
                     $"{FormatYear(1 - long.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture))}-{match.Groups["rest"].Value}"))
               : text;

    private static string FormatYear(long year)
        => year < 0 ? "-" + (-year).ToString("D4", CultureInfo.InvariantCulture) : year.ToString("D4", CultureInfo.InvariantCulture);

    private static string Era(Match match)
    {
        var year = long.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
        if (match.Groups["sign"].Value == "-") year = -year;
        if (year > 0) return match.Value;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(1 - year).ToString("D4", CultureInfo.InvariantCulture)}-{match.Groups["rest"].Value} BC");
    }

    // A year of four digits or more with its sign, then month, day, and the time and offset when
    // there are any; not part of a longer number or of a time (the lookbehind), and whole.
    // A date or timestamp as Era writes it: an unsigned year, the rest as IsoDate matched it, then " BC".
    private static readonly Regex EraDate = new(@"(?<![\d:.-])(?<year>\d{4,})-(?<rest>\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?)?(?:Z|[+-]\d{2}(?::?\d{2}){0,2})?) BC", RegexOptions.CultureInvariant);

    private static readonly Regex IsoDate = new(@"(?<![\d:.])(?<sign>-?)(?<year>\d{4,})-(?<rest>\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?)?(?:Z|[+-]\d{2}(?::?\d{2}){0,2})?)(?![\d:])", RegexOptions.CultureInvariant);
}
