using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// <c>docs/walkthrough.md</c> quotes <c>samples/Bookings</c>, the booking service
/// <c>test/consumer-smoke-test.sh</c> builds against the packed packages and runs against PostgreSQL.
/// The smoke test keeps the sample's answers true; this keeps the page true to the sample and to the
/// smoke test. Every C# block on the page carries a marker naming the file it quotes, and its lines must
/// appear in that file in one contiguous run, up to the indentation they have there. Every line of an
/// output block (a JSON response, the SQL, the stored rows) must appear in the smoke test, which asserts
/// it against the running sample. A quote or an output edited on the page alone, or code changed in the
/// sample alone, fails here.
/// </summary>
/// <remarks>
/// <para>
/// The marker is an HTML comment on the line before the fence, so the page renders without it:
/// <c>&lt;!-- sample: samples/Bookings/BookingApi.cs --&gt;</c>. A block of another language may carry one
/// too, and is then checked the same way.
/// </para>
/// <para>
/// The sample serves two package lines, 10.x on .NET 10 and 11.x on .NET 11, and holds the code that
/// differs between them twice, under <c>#if NET11_0_OR_GREATER</c> and its <c>#else</c>. A block that
/// quotes one of the two says which: <c>&lt;!-- sample: … for: .NET 11 --&gt;</c>. Such a block must lie
/// in that branch, every branch the page quotes must be shown for both lines, and the two branches must
/// be the same code up to the name of the range set type (#275).
/// </para>
/// </remarks>
[TestClass]
public sealed class WalkthroughSampleConventionTests
{
    private const string Walkthrough = "docs/walkthrough.md";

    private const string SampleProject = "samples/Bookings/Bookings.csproj";

    private const string SmokeTest = "test/consumer-smoke-test.sh";

    /// <summary>The languages of the blocks that show what the running sample printed or stored.</summary>
    private static readonly string[] OutputLanguages = ["json", "sql", "text"];

    private static readonly Regex Marker = new(@"^<!--\s*sample:\s*(?<path>\S+)(?:\s+for:\s*\.NET\s*(?<major>\d+))?\s*-->\s*$");

    /// <summary>The symbol the sample branches on: defined when it is built for the 11.x packages.</summary>
    private const string LineSymbol = "NET11_0_OR_GREATER";

    /// <summary>
    /// The rename from the 10.x set type to the 11.x one, as <c>docs/migration.md</c> gives it:
    /// <c>RangeSet&lt;DateRange, DateOnly&gt;</c> becomes <c>DateRangeSet</c>.
    /// </summary>
    private static readonly Regex GenericRangeSet = new(@"RangeSet<(\w+)Range, [\w.]+>");

    /// <summary>The arm a C# 14 switch over a range's kinds ends in, and a C# 15 one leaves out (#149).</summary>
    private const string LastArm = "_ => throw new UnreachableException(),";

    [TestMethod]
    public void EveryCSharpBlock_NamesTheSampleFileItQuotes()
    {
        var unmarked = Blocks().Where(block => block.Path is null && block.Language is "csharp" or "cs" or "c#")
                               .Select(block => $"line {block.Line}")
                               .ToList();

        Assert.AreEqual(0, unmarked.Count,
            $"{Walkthrough} has C# blocks with no '<!-- sample: path -->' marker, so nothing checks them: "
          + string.Join(", ", unmarked));
    }

    [TestMethod]
    public void EveryQuotedBlock_IsInTheSampleFileItNames()
    {
        var quoted = Blocks().Where(block => block.Path is not null).ToList();

        // A page reworded past the marker would otherwise pass by checking nothing.
        Assert.IsTrue(quoted.Count >= 5, $"{Walkthrough} quotes only {quoted.Count} blocks from the sample; the markers are missing.");

        var problems = new List<string>();
        foreach (var block in quoted)
        {
            var file = Path.Combine(RepoLayout.Root.FullName, block.Path!);
            if (!block.Path!.StartsWith("samples/", StringComparison.Ordinal) || !File.Exists(file))
            {
                problems.Add($"line {block.Line}: '{block.Path}' is not a file under samples/");
                continue;
            }

            if (!Quotes(File.ReadAllLines(file), block.Lines))
                problems.Add($"line {block.Line}: the block starting '{block.Lines.FirstOrDefault()}' is not a contiguous run of {block.Path}");
        }

        Assert.AreEqual(0, problems.Count,
            string.Join(Environment.NewLine, problems.Prepend($"{Walkthrough} quotes code the sample no longer has (edit both together):")));
    }

    [TestMethod]
    public void EveryBlockForOneLine_IsInThatBranchOfTheSample_AndShownForBoth()
    {
        var problems = new List<string>();
        var shown    = new Dictionary<(string Path, int Region), HashSet<int>>();
        var forALine = 0;

        foreach (var block in Blocks().Where(block => block.Path is not null))
        {
            var file = Path.Combine(RepoLayout.Root.FullName, block.Path!);
            if (!File.Exists(file)) continue; // EveryQuotedBlock_IsInTheSampleFileItNames reports it

            var lines = File.ReadAllLines(file);
            var start = IndexOfQuote(lines, block.Lines);
            if (start < 0) continue;

            var branch = Branches(lines).FirstOrDefault(b => start > b.Start && start + block.Lines.Count - 1 < b.End);

            if (branch is null)
            {
                if (block.Major is not null)
                    problems.Add($"line {block.Line}: marked for .NET {block.Major}, but the code it quotes is outside every #if {LineSymbol} branch of {block.Path}, so it is the same on both lines");
                continue;
            }

            forALine++;
            if (block.Major is null)
                problems.Add($"line {block.Line}: quotes the .NET {branch.Major} branch of {block.Path} without saying so; mark it 'for: .NET {branch.Major}' and show the other line's code too");
            else if (block.Major != branch.Major)
                problems.Add($"line {block.Line}: marked for .NET {block.Major}, but quotes the .NET {branch.Major} branch of {block.Path}");

            if (!shown.TryGetValue((block.Path!, branch.Region), out var majors))
                shown[(block.Path!, branch.Region)] = majors = [];
            majors.Add(branch.Major);
        }

        foreach (var (region, majors) in shown.Where(pair => pair.Value.Count < 2))
            problems.Add($"{region.Path}: the page shows the .NET {majors.Single()} code of a part that differs between the lines, and not the other line's");

        // The page shows the lines' difference today. Without this floor, a page that lost its markers would
        // check nothing; when the sample no longer branches (#550), the floor goes with the branches.
        if (SampleSources().Any(source => Branches(File.ReadAllLines(source)).Count > 0))
            Assert.IsTrue(forALine >= 2, $"{Walkthrough} shows {forALine} blocks for one package line, though the sample branches on {LineSymbol}.");

        Assert.AreEqual(0, problems.Count,
            string.Join(Environment.NewLine, problems.Prepend($"{Walkthrough} and the sample disagree on what differs between .NET 10 and .NET 11:")));
    }

    [TestMethod]
    public void TheTwoLinesOfTheSample_DifferInTheRangeSetTypeAndTheLastArmOfASwitch()
    {
        var problems = new List<string>();
        var regions  = 0;

        foreach (var source in SampleSources())
        {
            var lines    = File.ReadAllLines(source);
            var relative = Path.GetRelativePath(RepoLayout.Root.FullName, source);

            // A directive this test does not understand would let a branch go unread.
            foreach (var (text, index) in lines.Select((line, index) => (line.Trim(), index)))
                if (text.StartsWith("#if", StringComparison.Ordinal) && text != $"#if {LineSymbol}" || text.StartsWith("#elif", StringComparison.Ordinal))
                    problems.Add($"{relative}:{index + 1}: '{text}' — the sample branches on '#if {LineSymbol}' with an '#else' only");

            foreach (var pair in Branches(lines).GroupBy(branch => branch.Region))
            {
                regions++;
                var net11 = pair.SingleOrDefault(branch => branch.Major == 11);
                var net10 = pair.SingleOrDefault(branch => branch.Major == 10);
                if (net11 is null || net10 is null)
                {
                    problems.Add($"{relative}:{pair.First().Start + 1}: an #if {LineSymbol} without an #else, so one line has no code here");
                    continue;
                }

                // What the 11 line changes for a consumer: the set type's name (#275), and the last arm
                // of a switch over a range's kinds, which the compiler no longer needs and, beside a
                // null arm, no longer accepts (#149).
                var newer = Code(lines, net11);
                var older = Code(lines, net10).Where(line => line.Trim() != LastArm)
                                              .Select(line => GenericRangeSet.Replace(line, "$1RangeSet")).ToList();

                if (Code(lines, net10).SequenceEqual(newer))
                    problems.Add($"{relative}:{net11.Start + 1}: the two branches are the same code, so the #if is not needed");
                else if (!newer.SequenceEqual(older))
                    problems.Add($"{relative}:{net11.Start + 1}: the .NET 10 branch is not the .NET 11 branch with RangeSet<XRange, T> for XRangeSet"
                               + $" and '{LastArm}' closing a switch:"
                               + Environment.NewLine + "    .NET 11: " + string.Join(" ", newer.Except(older))
                               + Environment.NewLine + "    .NET 10: " + string.Join(" ", older.Except(newer)));
            }
        }

        Assert.AreEqual(0, problems.Count,
            string.Join(Environment.NewLine, problems.Prepend(
                "The sample's .NET 10 code must be its .NET 11 code with the other range set type name and a last switch arm that throws (docs/migration.md gives both):")));

        // The sample pins a release of the 10.x line while main is the 11 line, which is why it branches.
        // When it moves to an 11 release the branches go (#550), and so does this floor.
        var sampleMajor = XDocument.Load(Path.Combine(RepoLayout.Root.FullName, SampleProject)).Descendants("TargetFramework").Single().Value.Trim();
        if (sampleMajor == "net10.0")
            Assert.IsTrue(regions >= 2, $"Found {regions} #if {LineSymbol} regions in the sample; it should show the set type both ways while it pins a 10.x release.");
    }

    [TestMethod]
    public void EveryOutputBlock_IsAssertedByTheSmokeTest()
    {
        var outputs = Blocks().Where(block => OutputLanguages.Contains(block.Language)).ToList();
        Assert.IsTrue(outputs.Count >= 10, $"{Walkthrough} shows only {outputs.Count} output blocks; the languages changed?");

        var smoke   = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, SmokeTest));
        var missing = outputs.SelectMany(block => block.Lines.Select(line => (block.Line, Text: line.Trim())))
                             .Where(line => line.Text.Length > 0 && !smoke.Contains(line.Text, StringComparison.Ordinal))
                             .Select(line => $"line {line.Line}: {line.Text}")
                             .ToList();

        Assert.AreEqual(0, missing.Count,
            string.Join(Environment.NewLine, missing.Prepend(
                $"{Walkthrough} shows output that {SmokeTest} does not assert, so nothing checks it against the running sample:")));
    }

    [TestMethod]
    public void TheSample_NamesTheNewestReleaseOnNuGet()
    {
        // A reader copies the project as it is, and GitHub's dependency submission restores every
        // project in the repository from nuget.org. Both need a version that is published, so the
        // sample names the newest release (PackageValidationBaselineVersion, which PackagingConventionTests
        // keeps equal to it) and the framework that release targets: one per line, net<major>.0. The
        // smoke test moves both to what this branch ships before it builds the sample. Naming the
        // unreleased version here failed every restore outside the smoke test (#418).
        var sample  = XDocument.Load(Path.Combine(RepoLayout.Root.FullName, SampleProject));
        var release = RepoLayout.LatestRelease;
        var major   = release.Split('.')[0];

        Assert.AreEqual($"net{major}.0", Single(sample, "TargetFramework"),
            $"{SampleProject} must target the framework of {release}, the newest release on nuget.org.");

        var references = sample.Descendants("PackageReference")
                               .Where(reference => ((string?)reference.Attribute("Include"))?.StartsWith("CodoMetis.", StringComparison.Ordinal) == true)
                               .ToList();
        Assert.AreNotEqual(0, references.Count, $"{SampleProject} references no CodoMetis package.");
        foreach (var reference in references)
            Assert.AreEqual(release, (string?)reference.Attribute("Version"),
                $"{SampleProject} references {(string?)reference.Attribute("Include")} at a version other than {release}, the newest release on nuget.org.");
    }

    /// <summary>The sample's C# sources, without what the build writes.</summary>
    private static IEnumerable<string> SampleSources()
    {
        var root = Path.Combine(RepoLayout.Root.FullName, Path.GetDirectoryName(SampleProject)!);
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                        .Where(file => !Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                        .Order(StringComparer.Ordinal);
    }

    /// <summary>One side of an <c>#if NET11_0_OR_GREATER</c> region: the lines strictly between its directives.</summary>
    private sealed record Branch(int Region, int Major, int Start, int End);

    /// <summary>The branches of every <c>#if NET11_0_OR_GREATER … #else … #endif</c> in a file, the #if side as .NET 11.</summary>
    private static List<Branch> Branches(string[] lines)
    {
        var branches = new List<Branch>();
        int region = 0, open = -1, otherwise = -1;

        for (var index = 0; index < lines.Length; index++)
        {
            var text = lines[index].Trim();
            if (text == $"#if {LineSymbol}")
            {
                (open, otherwise) = (index, -1);
            }
            else if (text == "#else" && open >= 0)
            {
                otherwise = index;
            }
            else if (text == "#endif" && open >= 0)
            {
                branches.Add(new Branch(region, 11, open, otherwise >= 0 ? otherwise : index));
                if (otherwise >= 0) branches.Add(new Branch(region, 10, otherwise, index));
                (region, open, otherwise) = (region + 1, -1, -1);
            }
        }

        return branches;
    }

    /// <summary>A branch's code: its lines without blank lines and comments, trimmed.</summary>
    private static List<string> Code(string[] lines, Branch branch) =>
        [.. lines[(branch.Start + 1)..branch.End].Select(line => line.Trim())
                                                 .Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))];

    /// <summary>The lines of <paramref name="block"/>, in order and adjacent, somewhere in <paramref name="file"/>, each indented alike.</summary>
    private static bool Quotes(string[] file, IReadOnlyList<string> block) => IndexOfQuote(file, block) >= 0;

    /// <summary>The index of the first line of that run, or -1.</summary>
    private static int IndexOfQuote(string[] file, IReadOnlyList<string> block)
    {
        if (block.Count == 0) return -1;

        var lines = file.Select(line => line.TrimEnd()).ToArray();
        for (var start = 0; start + block.Count <= lines.Length; start++)
        {
            if (!lines[start].EndsWith(block[0], StringComparison.Ordinal)) continue;

            var indent = lines[start][..^block[0].Length];
            if (indent.Trim().Length != 0) continue;

            var all = true;
            for (var offset = 0; offset < block.Count && all; offset++)
            {
                var expected = block[offset];
                var actual   = lines[start + offset];
                all = expected.Length == 0 ? actual.Length == 0 : actual == indent + expected;
            }

            if (all) return start;
        }

        return -1;
    }

    private static string Single(XDocument project, string property) =>
        project.Descendants(property).Select(element => element.Value.Trim()).Single();

    private static List<Block> Blocks()
    {
        var lines  = File.ReadAllLines(Path.Combine(RepoLayout.Root.FullName, Walkthrough));
        var blocks = new List<Block>();
        for (var index = 0; index < lines.Length; index++)
        {
            // A fence may be indented, inside a list item; its content is then indented alike.
            var fence = lines[index].TrimStart();
            if (!fence.StartsWith("```", StringComparison.Ordinal)) continue;

            var indent   = lines[index].Length - fence.Length;
            var language = fence[3..].Trim().ToLowerInvariant();
            var marker   = index > 0 ? Marker.Match(lines[index - 1].Trim()) : Match.Empty;
            var start    = index;
            var body     = new List<string>();
            for (index++; index < lines.Length && !lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal); index++)
                body.Add(lines[index].Length >= indent ? lines[index][indent..].TrimEnd() : lines[index].TrimEnd());

            blocks.Add(new Block(start + 1, language, marker.Success ? marker.Groups["path"].Value : null, body,
                                 marker.Success && marker.Groups["major"].Success ? int.Parse(marker.Groups["major"].Value) : null));
        }

        Assert.AreNotEqual(0, blocks.Count, $"{Walkthrough} has no code blocks.");
        return blocks;
    }

    private sealed record Block(int Line, string Language, string? Path, IReadOnlyList<string> Lines, int? Major);
}
