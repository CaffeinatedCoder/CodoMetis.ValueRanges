using System.Text.Json;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// The parsers sit in the request path — SECURITY.md lists "denial of service through parsing" as
/// in scope — so this is the suite that backs that line: megabyte-scale malformed input must be
/// accepted or rejected in bounded time, <c>TryParse</c> must never throw, and a rejection must not
/// echo the whole input back in its message. Sizes are chosen so that a quadratic parser takes
/// minutes where a linear one takes milliseconds.
/// </summary>
/// <remarks>
/// Two checks share the assertion on time. The <see cref="TimeoutAttribute"/> of
/// <see cref="HangBound"/> catches a parse that never finishes. It is a minute, not ten seconds: on
/// a loaded release runner the two-hundred-thousand-range rows took over ten seconds where they take
/// half a second here, with no change to the code (#623). What the tighter bound used to catch, a
/// parse that grows faster than its input, <see cref="RangeSetParse_TakesAboutAsLongAsParsingEachRange"/>
/// now measures on the machine it runs on, against parsing the same ranges one by one, so a slow
/// runner slows both sides.
/// </remarks>
[TestClass]
public sealed class ParserResilienceTests
{
    private const int Size = 1_000_000;

    /// <summary>A parse that has not finished in a minute is a hang, on any runner (#623).</summary>
    private const int HangBound = 60_000;

    /// <summary>The most a rejection message may carry: an excerpt of the input plus its length, not the input.</summary>
    private const int MaxMessageLength = 512;

    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions().AddRangeConverters();

    // Each entry: a name, and the hostile text. Rejection is expected for most; a few are valid and
    // must simply not be slow (whitespace flood, huge but well-formed sets).
    //
    // A row carries only the name, and the test builds its text from it. A row's arguments travel in
    // every message the test host sends about that row, so with the text as an argument one results
    // message was 20 MB, and vstest.console in SDK 11.0.100 did not get through it in ten minutes: `dotnet test`
    // ran at full CPU after the last test had passed (#535). SDK 11.0.100-rc.2 read it in seconds.
    private static readonly Dictionary<string, Func<string>> RangeLiterals = new()
    {
        ["digit run of a million characters"]       = () => $"[{new string('1', Size)},2]",
        ["a million opening brackets"]              = () => new string('[', Size),
        ["a million characters of garbage bound"]   = () => $"[{new string('x', Size)},1]",
        ["a million characters of whitespace"]      = () => $"{new string(' ', Size)}[1,2]",
        ["a million quotes inside the bound"]       = () => $"[\"{new string('"', Size)},2]",
        ["a million backslashes inside quotes"]     = () => $"[\"{new string('\\', Size)}\",2]",
        ["a million commas"]                        = () => $"[{new string(',', Size)}]",
    };

    public static IEnumerable<object[]> HostileRangeLiterals() => RangeLiterals.Keys.Select(name => new object[] { name });

    private static readonly Dictionary<string, Func<string>> SetLiterals = new()
    {
        ["two hundred thousand ranges"]             = () => DisjointRanges(RangeCount),
        ["two hundred thousand identical ranges"]   = () => IdenticalRanges(RangeCount),
        ["a million nested brackets"]               = () => "{" + new string('[', Size) + "}",
        ["a million characters, never closed"]      = () => "{" + new string('[', Size),
    };

    private const int RangeCount = 200_000;

    private static string DisjointRanges(int count) => "{" + string.Join(",", Enumerable.Range(0, count).Select(i => $"[{i * 2},{i * 2 + 1}]")) + "}";

    private static string IdenticalRanges(int count) => "{" + string.Join(",", Enumerable.Repeat("[1,10]", count)) + "}";

    /// <summary>The set literals whose size is a number of ranges, by row name, so the scaling check can build them at any size.</summary>
    private static readonly Dictionary<string, Func<int, string>> ScalableSetLiterals = new()
    {
        ["two hundred thousand ranges"]           = DisjointRanges,
        ["two hundred thousand identical ranges"] = IdenticalRanges,
    };

    public static IEnumerable<object[]> ScalableSetLiteralNames() => ScalableSetLiterals.Keys.Select(name => new object[] { name });

    public static IEnumerable<object[]> HostileSetLiterals() => SetLiterals.Keys.Select(name => new object[] { name });

    private static readonly Dictionary<string, Func<string>> ArrayLiterals = new()
    {
        ["two hundred thousand elements"]           = () => "{" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => $"e{i}")) + "}",
        ["a million escaped quotes in one element"] = () => "{\"" + string.Concat(Enumerable.Repeat("\\\"", Size / 2)) + "\"}",
        ["an unterminated quoted element"]          = () => "{\"" + new string('a', Size),
        ["an unterminated escape"]                  = () => "{\"" + new string('a', Size) + "\\",
        ["a million commas"]                        = () => "{" + new string(',', Size) + "}",
        ["one element of a million characters"]     = () => "{" + new string('a', Size) + "}",
    };

    public static IEnumerable<object[]> HostileArrayLiterals() => ArrayLiterals.Keys.Select(name => new object[] { name });

    // ---- bounded time, documented failure modes ------------------------------------------------

    [TestMethod, DynamicData(nameof(HostileRangeLiterals)), Timeout(HangBound)]
    public void RangeParse_HostileInput_IsAcceptedOrRejectedInBoundedTime(string name)
    {
        var input = RangeLiterals[name]();
        AssertRejectedOrParsed(() => Int32Range.Parse(input, null));
        AssertRejectedOrParsed(() => DecimalRange.Parse(input, null));
        AssertRejectedOrParsed(() => DateTimeRange.Parse(input, null));
        Assert.IsFalse(Throws(() => Int32Range.TryParse(input, null, out _)),    "Int32Range.TryParse threw on hostile input.");
        Assert.IsFalse(Throws(() => DateTimeRange.TryParse(input, null, out _)), "DateTimeRange.TryParse threw on hostile input.");
    }

    [TestMethod, DynamicData(nameof(HostileSetLiterals)), Timeout(HangBound)]
    public void RangeSetParse_HostileInput_IsAcceptedOrRejectedInBoundedTime(string name)
    {
        var input = SetLiterals[name]();
        AssertRejectedOrParsed(() => RangeSet<Int32Range, int>.Parse(input, null));
        Assert.IsFalse(Throws(() => RangeSet<Int32Range, int>.TryParse(input, null, out _)), "RangeSet.TryParse threw on hostile input.");
    }

    /// <summary>
    /// Parsing a set of two hundred thousand ranges takes a few times as long as parsing the same two
    /// hundred thousand range literals one by one, never fifty: measured on this machine, against work
    /// of the same size and the same allocations, so the answer depends neither on how loaded the
    /// machine is nor on how its memory behaves at that size (#623). Each side is the fastest of seven
    /// runs after a warm-up, each after a full garbage collection. Measured at 2.5 to 3.8; a set parse
    /// that is quadratic in its ranges comes out near 50, and anything above <see cref="MaxRatio"/> fails.
    /// </summary>
    /// <remarks>
    /// Two forms came before. A ten-second wall clock failed on a loaded release runner with no change
    /// to the code. Then eight times the ranges against the same parse of an eighth, with a limit of 24,
    /// failed on CI at 26.1 (9 ms against 228 ms): the large side paid for memory the small one did not,
    /// which a comparison at one size cannot.
    /// </remarks>
    [TestMethod, DynamicData(nameof(ScalableSetLiteralNames)), Timeout(HangBound)]
    public void RangeSetParse_TakesAboutAsLongAsParsingEachRange(string name)
    {
        var set      = ScalableSetLiterals[name](RangeCount);
        var literals = set[1..^1].Replace("],[", "]|[", StringComparison.Ordinal).Split('|');
        Assert.HasCount(RangeCount, literals);

        RangeSet<Int32Range, int>.Parse(set, null);
        foreach (var literal in literals) Int32Range.Parse(literal, null);

        var setTime  = Fastest(() => RangeSet<Int32Range, int>.Parse(set, null));
        var eachTime = Fastest(() => { foreach (var literal in literals) Int32Range.Parse(literal, null); });
        var ratio    = setTime.TotalMilliseconds / Math.Max(eachTime.TotalMilliseconds, 0.001);

        Assert.IsLessThan(
            MaxRatio, ratio,
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The set of {RangeCount} ranges took {ratio:F1} times as long as its ranges parsed one by one ({setTime.TotalMilliseconds:F0} ms against {eachTime.TotalMilliseconds:F0} ms); a linear parse takes a few times as long."));

        static TimeSpan Fastest(Action parse)
        {
            var fastest = TimeSpan.MaxValue;
            for (var run = 0; run < 7; run++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                parse();
                watch.Stop();
                if (watch.Elapsed < fastest) fastest = watch.Elapsed;
            }

            return fastest;
        }
    }

    /// <summary>Four times the most a linear set parse measured, and a third of a quadratic one's.</summary>
    private const double MaxRatio = 16;

    [TestMethod, DynamicData(nameof(HostileArrayLiterals)), Timeout(HangBound)]
    public void SetParse_HostileInput_IsAcceptedOrRejectedInBoundedTime(string name)
    {
        var input = ArrayLiterals[name]();
        AssertRejectedOrParsed(() => StringSet.Parse(input, null));
        AssertRejectedOrParsed(() => Int32Set.Parse(input, null));
        Assert.IsFalse(Throws(() => StringSet.TryParse(input, null, out _)), "StringSet.TryParse threw on hostile input.");
        Assert.IsFalse(Throws(() => Int32Set.TryParse(input, null, out _)),  "Int32Set.TryParse threw on hostile input.");
    }

    [TestMethod, DynamicData(nameof(HostileRangeLiterals)), Timeout(HangBound)]
    public void JsonRead_HostileRangeString_IsAcceptedOrRejectedInBoundedTime(string name)
    {
        var input = RangeLiterals[name]();
        var payload = JsonSerializer.Serialize(input);
        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<Int32Range>(payload, Json), typeof(JsonException));
        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<RangeSet<Int32Range, int>>(payload, Json), typeof(JsonException));
    }

    [TestMethod, Timeout(HangBound)]
    public void JsonRead_HostileSetPayloads_AreAcceptedOrRejectedInBoundedTime()
    {
        var hugeArray   = "[" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => $"\"e{i}\"")) + "]";
        var hugeElement = "[\"" + new string('a', Size) + "\"]";
        var garbageInt  = "[\"" + new string('x', Size) + "\"]";
        var notAnArray  = "\"" + new string('x', Size) + "\"";

        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<StringSet>(hugeArray, Json),   typeof(JsonException));
        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<StringSet>(hugeElement, Json), typeof(JsonException));
        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<Int32Set>(garbageInt, Json),   typeof(JsonException));
        AssertRejectedOrParsed(() => JsonSerializer.Deserialize<StringSet>(notAnArray, Json),  typeof(JsonException));
    }

    // ---- bounded messages -----------------------------------------------------------------------

    /// <summary>
    /// A rejection used to embed the entire input, and element failures chained the BCL's exception,
    /// whose message embeds it again — a megabyte in, a megabyte per log sink out. The excerpt in the
    /// message is what a reader needs to recognise the input; the rest is the attacker's.
    /// </summary>
    [TestMethod, Timeout(HangBound)]
    public void Rejections_DoNotEchoTheWholeInput()
    {
        var cases = new (string Name, Func<object?> Parse)[]
        {
            ("range: unbalanced",         () => Int32Range.Parse(new string('[', Size), null)),
            ("range: garbage bound",      () => Int32Range.Parse($"[{new string('x', Size)},1]", null)),
            ("range: garbage date bound", () => DateTimeRange.Parse($"[{new string('x', Size)},1]", null)),
            ("range set: never closed",   () => RangeSet<Int32Range, int>.Parse("{" + new string('[', Size), null)),
            ("range set: bad element",    () => RangeSet<Int32Range, int>.Parse($"{{[1,2],[{new string('x', Size)},3]}}", null)),
            ("array: unterminated quote", () => StringSet.Parse("{\"" + new string('a', Size), null)),
            ("array: not a literal",      () => StringSet.Parse(new string('a', Size), null)),
            ("array: garbage int",        () => Int32Set.Parse("{1," + new string('x', Size) + "}", null)),
            ("json: range string",        () => JsonSerializer.Deserialize<Int32Range>(JsonSerializer.Serialize("[" + new string('x', Size) + ",1]"), Json)),
            ("json: range set string",    () => JsonSerializer.Deserialize<RangeSet<Int32Range, int>>(JsonSerializer.Serialize("{[" + new string('x', Size) + ",1]}"), Json)),
            ("json: int element",         () => JsonSerializer.Deserialize<Int32Set>("[\"" + new string('x', Size) + "\"]", Json)),
        };

        foreach (var (name, parse) in cases)
        {
            var exception = Catch(parse);

            Assert.IsNotNull(exception, $"{name}: expected a rejection, but the input parsed.");

            for (var e = exception; e is not null; e = e.InnerException)
            {
                Assert.IsTrue(
                    e.Message.Length <= MaxMessageLength,
                    $"{name}: {e.GetType().Name} message is {e.Message.Length:N0} characters long — it echoes the input. "
                  + $"A rejection message must carry an excerpt, not the payload (max {MaxMessageLength}).");
            }
        }
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static void AssertRejectedOrParsed(Func<object?> parse, Type? alsoAllowed = null)
    {
        var exception = Catch(parse);
        if (exception is null) return;

        var allowed = exception is FormatException or OverflowException || (alsoAllowed?.IsInstanceOfType(exception) ?? false);

        Assert.IsTrue(
            allowed,
            $"Hostile input failed with {exception.GetType().Name}, not a documented rejection "
          + $"(FormatException, OverflowException{(alsoAllowed is null ? "" : $", {alsoAllowed.Name}")}): {exception.Message[..Math.Min(200, exception.Message.Length)]}");
    }

    private static Exception? Catch(Func<object?> action)
    {
        try { action(); return null; }
        catch (Exception e) { return e; }
    }

    private static bool Throws(Action action) => Catch(() => { action(); return null; }) is not null;
}
