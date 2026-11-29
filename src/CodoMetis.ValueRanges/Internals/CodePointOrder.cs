namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// Compares strings by Unicode code point: the canonical order of the string-backed value sets
/// since 11.0.0 (#479).
/// </summary>
/// <remarks>
/// <para>
/// Until 11.0.0 the order was <see cref="StringComparer.Ordinal"/>, which compares UTF-16 code units.
/// The two orders agree except where one string has a character at or above U+10000, a surrogate
/// pair in UTF-16, and the other has one in U+E000 to U+FFFF at the same position: a surrogate
/// (U+D800 to U+DFFF) is a smaller code unit than U+E000, while the character it encodes is larger
/// than U+FFFF. <c>"😀"</c> sorted before <c>"｡"</c>; by code point it sorts after.
/// </para>
/// <para>
/// Code point order is the order of the strings' UTF-8 bytes, which is what PostgreSQL can sort by
/// (<c>convert_to(x, 'UTF8')</c>, or <c>COLLATE "C"</c> on a UTF8 database). No collation gives
/// UTF-16 order, so under the old order a set operation on <c>text</c> could not be put in canonical
/// form in SQL.
/// </para>
/// <para>
/// A string .NET can hold and PostgreSQL cannot, one with a lone surrogate, still has a place: each
/// code unit is compared after the usual fix-up that moves the surrogates above U+FFFF, so the order
/// is total, and it is code point order for every well-formed string.
/// </para>
/// </remarks>
internal sealed class CodePointOrder : IComparer<string>
{
    internal static readonly CodePointOrder Instance = new();

    private CodePointOrder()
    {
    }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        return Compare(x.AsSpan(), y.AsSpan());
    }

    internal static int Compare(ReadOnlySpan<char> x, ReadOnlySpan<char> y)
    {
        // Up to the first code unit that differs, the two orders are the same order.
        var common = x.CommonPrefixLength(y);
        if (common == x.Length || common == y.Length) return x.Length.CompareTo(y.Length);

        return Rank(x[common]).CompareTo(Rank(y[common]));
    }

    /// <summary>
    /// A code unit's place in code point order: U+E000 to U+FFFF move down to where the surrogates
    /// were, and the surrogates, which stand for U+10000 and above, move up past them.
    /// </summary>
    private static int Rank(char unit) => unit switch
    {
        < '\uD800' => unit,
        < '' => unit + 0x2000,
        _          => unit - 0x800
    };
}
