using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.Changelog;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The changelog fragments under <c>changes/</c> (#525): each pull request writes its lines into
/// <c>changes/&lt;issue&gt;.md</c>, and the release step (<c>dotnet run tools/changelog.cs release</c>)
/// joins them into the version's section of the root changelog and of every package the fragment
/// names. The joiner is <c>tools/lib/ChangelogFragments.cs</c>, linked here, so what these tests
/// check is what the release step writes.
/// </summary>
/// <remarks>
/// Before, every pull request added the same line to the root changelog and to one or more package
/// changelogs, under the version's heading. Two open pull requests then conflicted in five files,
/// and a cherry-pick into <c>release/10.x</c> conflicted because the heading differs between the
/// lines. A fragment has no version in its path or its text, so neither happens.
/// <see cref="ChangelogConventionTests"/> reads the changelogs with the fragments joined, so a
/// fragment's line is held to the same form as a line already in a changelog.
/// </remarks>
[TestClass]
public sealed class ChangelogFragmentTests
{
    /// <summary>The package keys a fragment's <c>packages</c> line may name, one per packable project.</summary>
    internal static IReadOnlyList<string> PackageKeys { get; } =
        [.. RepoLayout.PackableProjects.Select(project => ChangelogFragments.PackageKey(project.PackageId))];

    /// <summary>Every changelog by its fragment target: <c>root</c>, then each package's key.</summary>
    internal static IReadOnlyDictionary<string, string> ChangelogsByTarget { get; } = DiscoverChangelogs();

    private static Dictionary<string, string> DiscoverChangelogs()
    {
        var changelogs = new Dictionary<string, string>(StringComparer.Ordinal) { [ChangelogFragments.Root] = "CHANGELOG.md" };

        foreach (var project in RepoLayout.PackableProjects)
            changelogs[ChangelogFragments.PackageKey(project.PackageId)] =
                Path.GetRelativePath(RepoLayout.Root.FullName, Path.Combine(project.Directory.FullName, "CHANGELOG.md")).Replace('\\', '/');

        return changelogs;
    }

    private static readonly List<string> s_readErrors = [];

    private static readonly IReadOnlyList<ChangelogFragment> s_fragments = ChangelogFragments.Read(RepoLayout.Root.FullName, [.. PackageKeys], s_readErrors);

    /// <summary>
    /// Every changelog that exists, with the fragments joined into the shipped version's section as
    /// the release step will join them, each line with the file and line it came from.
    /// </summary>
    internal static IEnumerable<(FileInfo Changelog, IReadOnlyList<ChangelogLine> Lines)> JoinedChangelogs()
    {
        foreach (var (target, path) in ChangelogsByTarget)
        {
            var file = new FileInfo(Path.Combine(RepoLayout.Root.FullName, path));
            if (!file.Exists) continue;

            yield return (file, ChangelogFragments.Assemble(path, File.ReadAllText(file.FullName), RepoLayout.ShippedVersion, target, s_fragments, null, []));
        }
    }

    [TestMethod]
    public void EveryFragment_IsInTheFragmentForm()
    {
        Assert.AreEqual(
            0, s_readErrors.Count,
            "These changelog fragments are not in the form changes/README.md gives:"
          + Environment.NewLine + string.Join(Environment.NewLine, s_readErrors));
    }

    /// <summary>The fragments join into every changelog with no error: an introduction given once, a section that exists.</summary>
    [TestMethod]
    public void TheFragments_JoinIntoTheShippedVersion()
    {
        var errors = new List<string>();

        foreach (var (target, path) in ChangelogsByTarget)
        {
            var full = Path.Combine(RepoLayout.Root.FullName, path);
            if (File.Exists(full))
                ChangelogFragments.Assemble(path, File.ReadAllText(full), RepoLayout.ShippedVersion, target, s_fragments, null, errors);
        }

        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));
    }

    /// <summary>The package keys are the <c>package/*</c> label names, one per package, none twice.</summary>
    [TestMethod]
    public void EveryPackage_HasItsOwnKey()
    {
        CollectionAssert.AllItemsAreUnique(PackageKeys.ToList(), "Two packages share a fragment key.");
        CollectionAssert.IsSubsetOf(
            new[] { "core", "nodatime", "efcore", "efcore-nodatime" }, PackageKeys.ToList(),
            "A package/* label names no package's fragment key: " + string.Join(", ", PackageKeys));
    }

    /// <summary>
    /// A dated version's fragments are in its changelogs. The release step joins and deletes them in
    /// the commit that dates the headings; a fragment left behind would be released without its line.
    /// </summary>
    [TestMethod]
    public void ADatedVersion_HasNoFragmentLeft()
    {
        var heading = File.ReadLines(RepoLayout.RootChangelog.FullName)
                          .FirstOrDefault(line => line.StartsWith($"## [{RepoLayout.ShippedVersion}]", StringComparison.Ordinal));

        if (heading is null || !Regex.IsMatch(heading, @" — \d{4}-\d{2}-\d{2}\s*$")) return;

        var left = Directory.Exists(Path.Combine(RepoLayout.Root.FullName, "changes"))
            ? Directory.GetFiles(Path.Combine(RepoLayout.Root.FullName, "changes")).Select(Path.GetFileName).Where(name => name != "README.md").ToList()
            : [];

        Assert.AreEqual(
            0, left.Count,
            $"CHANGELOG.md dates {RepoLayout.ShippedVersion}, but changes/ still holds {string.Join(", ", left)}. "
          + "Run `dotnet run tools/changelog.cs release <date>`, which joins them and deletes them (CONTRIBUTING.md#releases-on-two-lines).");
    }

    /// <summary>
    /// The release step rebuilds 10.4.0 from fragments: the six changelogs with the 10.4.0 sections
    /// as they were when the version opened, and the nine changes of 10.4.0 as fragments
    /// (<c>ChangelogFixtures/10.4.0/changes/</c>), give the 10.4.0 sections that shipped, so the
    /// release notes pack writes from them are the same.
    /// </summary>
    /// <remarks>
    /// The hand-written 10.4.0 sections list some changes in one order in the root changelog and in
    /// another in a package's, which one sort order cannot give. So each run of change lines is
    /// compared as a set, and everything else, from the dated heading and the generated introduction
    /// to the blank lines and the package with no change, character for character.
    /// </remarks>
    [TestMethod]
    public void TheReleaseStep_RebuildsTenFourZero()
    {
        const string version = "10.4.0";
        var scratch = Directory.CreateTempSubdirectory("changelog-fragments-");

        try
        {
            var fixture = Path.Combine(RepoLayout.Root.FullName, "test", "CodoMetis.ValueRanges.Conventions.Tests", "ChangelogFixtures", version, "changes");
            Directory.CreateDirectory(Path.Combine(scratch.FullName, "changes"));
            foreach (var file in Directory.GetFiles(fixture))
                File.Copy(file, Path.Combine(scratch.FullName, "changes", Path.GetFileName(file)));

            var targets = new Dictionary<string, string>(StringComparer.Ordinal);
            var shipped = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var (target, path) in ChangelogsByTarget)
            {
                var text = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, path)).Replace("\r\n", "\n");
                var section = Regex.Match(text, $@"^## \[{Regex.Escape(version)}\][^\n]*\n(?:(?!## ).*\n)*", RegexOptions.Multiline);
                if (!section.Success) continue;

                var opened = $"## [{version}]\n\n" + (target == ChangelogFragments.Root ? "" : ChangelogFragments.NoChange + "\n\n");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(scratch.FullName, path))!);
                File.WriteAllText(Path.Combine(scratch.FullName, path), text.Remove(section.Index, section.Length).Insert(section.Index, opened));

                targets[target] = path;
                shipped[path]   = text;
            }

            Assert.IsGreaterThanOrEqualTo(5, targets.Count, "The changelogs have no 10.4.0 sections to rebuild.");

            var errors = ChangelogFragments.Release(scratch.FullName, targets, version, "2026-10-26", write: true);
            Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));

            foreach (var (path, text) in shipped)
                Assert.AreEqual(ChangeRunsSorted(text), ChangeRunsSorted(File.ReadAllText(Path.Combine(scratch.FullName, path))), $"{path} differs from 10.4.0 as it shipped.");

            Assert.AreEqual(0, Directory.GetFiles(Path.Combine(scratch.FullName, "changes")).Length, "The release step left fragments behind.");
        }
        finally
        {
            scratch.Delete(recursive: true);
        }

        static string ChangeRunsSorted(string text)
        {
            var lines  = text.Replace("\r\n", "\n").Split('\n').ToList();
            var result = new List<string>();

            for (var index = 0; index < lines.Count;)
            {
                var run = lines.Skip(index).TakeWhile(line => line.StartsWith("- ", StringComparison.Ordinal)).ToList();
                if (run.Count == 0) result.Add(lines[index++]);
                else
                {
                    result.AddRange(run.Order(StringComparer.Ordinal));
                    index += run.Count;
                }
            }

            return string.Join("\n", result);
        }
    }

    private static readonly string[] Keys = ["core", "nodatime", "efcore", "efcore-nodatime"];

    private static ChangelogFragment Fragment(string name, string text)
    {
        var errors   = new List<string>();
        var fragment = ChangelogFragments.Parse("changes/" + name, text, Keys, errors);
        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));
        return fragment!;
    }

    private const string Opened = "# Changelog\n\n## [9.9.0]\n\nNo change in this package.\n\n## [9.8.0] — 2026-01-01\n\n### Fixed\n\n- Ranges: old.\n";

    /// <summary>
    /// Lines go under their subsection in the form's order, after the lines already there, by area
    /// first, then by the fragment's order (its issue unless it says <c>order:</c>); a package the
    /// fragments do not name keeps saying it has no change, and an older section is not touched.
    /// </summary>
    [TestMethod]
    public void Join_OrdersBySubsectionThenAreaThenOrder()
    {
        ChangelogFragment[] fragments =
        [
            Fragment("30.md", "---\nsection: Fixed\npackages: core\n---\n- EF Core: thirty.\n"),
            Fragment("20.md", "---\nsection: Fixed\npackages: core\n---\n- Ranges: twenty.\n"),
            Fragment("10.md", "---\nsection: Added\npackages: core\n---\n- **Ten**: ten.\n"),
            Fragment("40.md", "---\nsection: Fixed\npackages: core\norder: 1\n---\n- EF Core: forty, ordered first.\n")
        ];

        var errors = new List<string>();
        var core   = ChangelogFragments.Text(ChangelogFragments.Assemble("CHANGELOG.md", Opened, "9.9.0", "core", fragments, null, errors));
        var other  = ChangelogFragments.Text(ChangelogFragments.Assemble("CHANGELOG.md", Opened, "9.9.0", "nodatime", fragments, null, errors));

        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine, errors));
        Assert.AreEqual(
            "# Changelog\n\n## [9.9.0]\n\n### Added\n\n- **Ten**: ten.\n\n### Fixed\n\n- Ranges: twenty.\n- EF Core: forty, ordered first.\n- EF Core: thirty.\n\n## [9.8.0] — 2026-01-01\n\n### Fixed\n\n- Ranges: old.\n",
            core);
        Assert.AreEqual(Opened, other);
    }

    /// <summary>A line already in the section keeps its place, and the fragment's follows it.</summary>
    [TestMethod]
    public void Join_KeepsTheLinesAlreadyWritten()
    {
        const string written = "## [9.9.0]\n\n### Fixed\n\n- NodaTime: written by hand.\n\n## [9.8.0] — 2026-01-01\n";
        var joined = ChangelogFragments.Text(ChangelogFragments.Assemble(
            "CHANGELOG.md", written, "9.9.0", "root", [Fragment("5.md", "---\nsection: Fixed\npackages: core\n---\n- Ranges: from a fragment.\n")], "2026-02-02", []));

        Assert.AreEqual("## [9.9.0] — 2026-02-02\n\n### Fixed\n\n- NodaTime: written by hand.\n- Ranges: from a fragment.\n\n## [9.8.0] — 2026-01-01\n", joined);
    }

    /// <summary>
    /// A block for one changelog replaces the shared line there, an introduction comes from a fragment
    /// once, and changed answers with no introduction get the one that links their migration section.
    /// </summary>
    [TestMethod]
    public void Join_UsesTargetBlocksAndIntroductions()
    {
        ChangelogFragment[] fragments =
        [
            Fragment("7.md", "---\nsection: Changed answers\npackages: efcore, efcore-nodatime\n---\n- EF Core: shared.\n\n[efcore-nodatime]\n- EF Core: NodaTime's own.\n"),
            Fragment("8.md", "---\nsection: Intro\npackages: efcore\n---\n[root]\nOne thing changed.\n\n[efcore]\nOne thing changed for EF Core.\n")
        ];
        const string opened = "## [9.9.0]\n\nNo change in this package.\n";

        string Join(string target) =>
            ChangelogFragments.Text(ChangelogFragments.Assemble("CHANGELOG.md", opened, "9.9.0", target, fragments, null, []));

        Assert.AreEqual("## [9.9.0]\n\nOne thing changed for EF Core.\n\n### Changed answers\n\n- EF Core: shared.\n", Join("efcore"));
        Assert.AreEqual(
            "## [9.9.0]\n\nSome calls answer differently: [Changed answers in 9.9.0](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#changed-answers-in-990).\n\n### Changed answers\n\n- EF Core: NodaTime's own.\n",
            Join("efcore-nodatime"));
        Assert.AreEqual("## [9.9.0]\n\nOne thing changed.\n\n### Changed answers\n\n- EF Core: shared.\n", Join("root"));
    }

    /// <summary>
    /// From <see cref="ChangelogFragments.FirstPinnedVersion"/> on, a changed answer links this line's
    /// guide, and dating the version pins every link to this line's text, the generated introduction
    /// included, to the version's tag (#878). A link to <c>main</c>'s text is left as it is.
    /// </summary>
    [TestMethod]
    public void Release_PinsThisLinesLinksToTheVersionsTag()
    {
        var line   = ChangelogFragments.LineBlob;
        var tag    = ChangelogFragments.TagBlob("10.9.0");
        var main   = ChangelogFragments.RepositoryUrl + "/blob/main/";
        ChangelogFragment[] fragments =
            [Fragment("7.md", $"---\nsection: Changed answers\npackages: core\n---\n- Ranges: x ([Migration]({line}docs/migration.md#a), [Guide]({main}docs/ranges.md#b)).\n")];
        const string opened = "## [10.9.0]\n\n## [10.8.0] — 2026-01-01\n";

        string Join(string? date) =>
            ChangelogFragments.Text(ChangelogFragments.Assemble("CHANGELOG.md", opened, "10.9.0", "root", fragments, date, []));

        Assert.AreEqual(
            $"## [10.9.0]\n\nSome calls answer differently: [Changed answers in 10.9.0]({line}docs/migration.md#changed-answers-in-1090).\n\n"
          + $"### Changed answers\n\n- Ranges: x ([Migration]({line}docs/migration.md#a), [Guide]({main}docs/ranges.md#b)).\n\n## [10.8.0] — 2026-01-01\n",
            Join(null));
        Assert.AreEqual(
            $"## [10.9.0] — 2026-02-02\n\nSome calls answer differently: [Changed answers in 10.9.0]({tag}docs/migration.md#changed-answers-in-1090).\n\n"
          + $"### Changed answers\n\n- Ranges: x ([Migration]({tag}docs/migration.md#a), [Guide]({main}docs/ranges.md#b)).\n\n## [10.8.0] — 2026-01-01\n",
            Join("2026-02-02"));
    }

    [TestMethod]
    [DataRow("12.md", "section: Fixed\npackages: core\n---\n- Ranges: x.\n", "opens with a '---' line")]
    [DataRow("fix.md", "---\nsection: Fixed\npackages: core\n---\n- Ranges: x.\n", "named after the issue")]
    [DataRow("12.md", "---\nsection: Bugs\npackages: core\n---\n- Ranges: x.\n", "section 'Bugs' is not one of")]
    [DataRow("12.md", "---\nsection: Fixed\npackages: ef\n---\n- Ranges: x.\n", "'ef' is not a package")]
    [DataRow("12.md", "---\nsection: Fixed\npackages: core\n---\nRanges: x.\n", "starts with '- '")]
    [DataRow("12.md", "---\nsection: Fixed\npackages: core\n---\n- Ranges: x.\n\n[nodatime]\n- NodaTime: y.\n", "nor a package the fragment names")]
    [DataRow("12.md", "---\nsection: Fixed\npackages: core\n---\n[core]\n- Ranges: x.\n", "nothing for the root changelog")]
    [DataRow("12.md", "---\nsection: Intro\npackages: core\n---\nOne.\nTwo.\n", "an introduction is one line")]
    [DataRow("12.md", "---\nsection: Fixed\npackages: core\nlabels: bug\n---\n- Ranges: x.\n", "not a fragment key")]
    public void Parse_RefusesAMalformedFragment(string name, string text, string expected)
    {
        var errors = new List<string>();

        Assert.IsNull(ChangelogFragments.Parse("changes/" + name, text, Keys, errors));
        Assert.IsTrue(errors.Any(error => error.Contains(expected, StringComparison.Ordinal)), $"Expected '{expected}' among: {string.Join(" | ", errors)}");
    }

    /// <summary>A second introduction for a section that has one is an error, not a second paragraph.</summary>
    [TestMethod]
    public void Join_RefusesASecondIntroduction()
    {
        var errors = new List<string>();
        ChangelogFragments.Assemble(
            "CHANGELOG.md", "## [9.9.0]\n\nWritten by hand.\n", "9.9.0", "root",
            [Fragment("8.md", "---\nsection: Intro\npackages: core\n---\nAnother.\n")], null, errors);

        Assert.IsTrue(errors.Any(error => error.Contains("already has an introduction", StringComparison.Ordinal)), string.Join(" | ", errors));
    }
}
