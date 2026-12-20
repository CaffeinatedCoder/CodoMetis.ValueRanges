using System.Text;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The string-backed value sets sort by Unicode code point, which is the order of the strings' UTF-8
/// bytes and so the order PostgreSQL can sort by (#479).
/// </summary>
/// <remarks>
/// <para>
/// Until 11.0.0 the order was <see cref="StringComparer.Ordinal"/>, UTF-16 code unit order. The two
/// agree except between a character at or above U+10000 (a surrogate pair, whose first unit is in
/// U+D800 to U+DBFF) and one in U+E000 to U+FFFF: by code unit the pair is smaller, by code point it
/// is larger. No PostgreSQL collation gives code unit order, so a text set operation could not be
/// put in canonical form in SQL.
/// </para>
/// <para>
/// The probes hold every class the two orders can meet in: ASCII, the BMP below U+D800, U+E000 to
/// U+FFFF, and supplementary characters, alone, after a common prefix and before a common suffix, and
/// a string that is a prefix of another. Every ordered pair is compared against the strings' UTF-8
/// bytes, so the reference is PostgreSQL's order and not another reading of this comparer.
/// </para>
/// </remarks>
[TestClass]
public sealed class StringSetCodePointOrderTests
{
    private static readonly string[] Characters =
    [
        "a", "z", "\u007F",                 // ASCII
        "é", "€", "퟿",       // the BMP below the surrogates: é, €, the last one
        "", "｡", "�", "￿", // U+E000 to U+FFFF
        "\U00010000", "\U0001F600", "\U0010FFFF" // supplementary: the first, 😀, the last
    ];

    private static readonly string[] Probes =
    [
        "",
        .. Characters,
        .. Characters.Select(c => "k." + c),
        .. Characters.Select(c => c + "x"),
        .. Characters.SelectMany(c => Characters.Select(d => "k." + c + d))
    ];

    [TestMethod]
    public void EveryPair_ComparesAsItsUtf8BytesDo()
    {
        var failures = new List<string>();
        var differs  = 0;

        foreach (var x in Probes)
        foreach (var y in Probes)
        {
            var expected = Math.Sign(Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y)));
            var actual   = Math.Sign(StringSet.CanonicalComparer.Compare(x, y));
            if (actual != expected) failures.Add($"  {Show(x)} vs {Show(y)}: {actual}, UTF-8 bytes say {expected}");
            if (expected != Math.Sign(string.CompareOrdinal(x, y))) differs++;
        }

        // The probes must reach the pairs the two orders disagree on, or this proves nothing new.
        Assert.IsGreaterThanOrEqualTo(100, differs, $"Only {differs} probe pairs sort differently by code unit and by code point.");
        Assert.AreEqual(0, failures.Count, $"{failures.Count} pairs are not in code point order:\n" + string.Join("\n", failures.Take(30)));
    }

    [TestMethod]
    public void TheComparer_SortsNullFirst_AsTheBclComparersDo()
    {
        // A set holds no null, so its own sort never asks. CanonicalComparer is public, and a list
        // sorted with it may hold one: null first, as StringComparer.Ordinal puts it.
        var comparer = StringSet.CanonicalComparer;

        Assert.IsLessThan(0, comparer.Compare(null, "a"));
        Assert.IsLessThan(0, comparer.Compare(null, ""));
        Assert.IsGreaterThan(0, comparer.Compare("a", null));
        Assert.IsGreaterThan(0, comparer.Compare("", null));
        Assert.AreEqual(0, comparer.Compare(null, null));

        string[] values = ["b", null!, "a"];
        Array.Sort(values, comparer);
        CollectionAssert.AreEqual(new[] { null, "a", "b" }, values);
    }

    [TestMethod]
    public void ASet_HoldsItsElementsInCodePointOrder()
    {
        // The four strings of #479: ORDER BY x COLLATE "C" on a UTF8 database gives a, b, ｡, 😀.
        var set = StringSet.From(["\U0001F600", "｡", "b", "a"]);

        CollectionAssert.AreEqual(new[] { "a", "b", "｡", "\U0001F600" }, set.Values.ToArray());
        Assert.AreEqual("{a,b,｡,\U0001F600}", set.ToString());
        Assert.IsTrue(set.Contains("\U0001F600") && set.Contains("｡"), "Contains searches the order the set is sorted by.");
    }

    [TestMethod]
    public void AWrapperSet_SortsItsElementsTextTheSameWay()
    {
        var keys = Probes.Where(probe => probe.StartsWith("k.", StringComparison.Ordinal) && probe.Length > 2)
                         .Select(probe => TestPermission.Parse(probe, null)).ToArray();

        var set      = StringSet<TestPermission>.From(keys);
        var expected = keys.Select(key => key.ToString(null, null)).Distinct()
                           .OrderBy(text => Encoding.UTF8.GetBytes(text), Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b)))
                           .ToArray();

        CollectionAssert.AreEqual(expected, set.Values.Select(key => key.ToString(null, null)).ToArray());
        foreach (var key in keys) Assert.IsTrue(set.Contains(key), $"{Show(key.ToString(null, null))} is in the set and Contains misses it.");
    }

    [TestMethod]
    public void TheSetOperations_KeepCodePointOrder()
    {
        var left  = StringSet.From(["\U0001F600", "a"]);
        var right = StringSet.From(["｡", "b"]);

        CollectionAssert.AreEqual(new[] { "a", "b", "｡", "\U0001F600" }, left.Union(right).Values.ToArray());
        CollectionAssert.AreEqual(new[] { "a", "｡", "\U0001F600" }, left.Add("｡").Values.ToArray());
        CollectionAssert.AreEqual(new[] { "｡", "\U0001F600" }, left.Union(right).Except(StringSet.From(["a", "b"])).Values.ToArray());
        CollectionAssert.AreEqual(new[] { "｡", "\U0001F600" }, left.Union(right).Intersect(StringSet.From(["\U0001F600", "｡"])).Values.ToArray());
    }

    private static string Show(string text) => "\"" + string.Concat(text.Select(c => c < 0x7F && c > 0x1F ? c.ToString() : $"\\u{(int)c:X4}")) + "\"";
}
