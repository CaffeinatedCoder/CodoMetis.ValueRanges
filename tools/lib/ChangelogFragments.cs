// The changelog fragments of changes/ and the joiner that writes them into the changelogs (#525).
//
// Compiled into tools/changelog.cs (through tools/Directory.Build.props) and linked into the
// conventions tests, so the release step and the tests that hold the changelog form read one parser
// and one joiner. No dependency but the BCL.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CodoMetis.ValueRanges.Changelog;

/// <summary>
/// One <c>changes/&lt;issue&gt;.md</c>: the changelog lines of one pull request, which the release's
/// "date the changelogs" step joins into the version's section of the root changelog and of every
/// package it names.
/// </summary>
/// <param name="Path">The file's path relative to the repository root, <c>changes/525.md</c>.</param>
/// <param name="Issue">The issue number the file is named after.</param>
/// <param name="Section">The <c>###</c> subsection the lines go under, or <see cref="ChangelogFragments.Intro"/>.</param>
/// <param name="Packages">The package keys (<see cref="ChangelogFragments.PackageKey"/>) whose changelogs get the lines.</param>
/// <param name="Order">Sorts the fragment among the others of its area in a subsection; the issue number unless the file says otherwise.</param>
/// <param name="Lines">The lines per target (<c>root</c> or a package key), each with the place it was read from.</param>
internal sealed record ChangelogFragment(
    string Path,
    int Issue,
    string Section,
    IReadOnlyList<string> Packages,
    int Order,
    IReadOnlyDictionary<string, IReadOnlyList<ChangelogLine>> Lines);

/// <summary>A changelog line and where it came from: <c>CHANGELOG.md:12</c> or <c>changes/525.md:6</c>.</summary>
internal readonly record struct ChangelogLine(string Where, string Text);

internal static class ChangelogFragments
{
    /// <summary>The target name of the root changelog, beside the package keys.</summary>
    public const string Root = "root";

    /// <summary>The <c>section</c> of a fragment that holds a version's one introductory line instead of changes.</summary>
    public const string Intro = "Intro";

    public const string ChangedAnswers = "Changed answers";

    /// <summary>The line a package's section holds when nothing in the version changed it.</summary>
    public const string NoChange = "No change in this package.";

    /// <summary>The subsections a version may have, in the order they appear (CONTRIBUTING.md#changelog).</summary>
    public static readonly string[] Sections = [ChangedAnswers, "Breaking", "Added", "Changed", "Fixed"];

    /// <summary>The areas a change line starts with, in the order a subsection lists them (CONTRIBUTING.md#changelog).</summary>
    public static readonly string[] Areas = ["Ranges", "Value sets", "Literals", "JSON", "ASP.NET Core", "EF Core", "NodaTime", "Docs", "Packaging"];

    public const string RepositoryUrl = "https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges";

    /// <summary>
    /// The branch of this line, whose own <c>docs/migration.md</c> a changed answer links (#878). On
    /// <c>release/10.x</c> a fragment links <c>blob/release/10.x/docs/…</c> and the release step pins it
    /// to the tag; here the line is <c>main</c>, whose guide describes 11.0.0, so a fragment links
    /// <c>blob/main/docs/…</c> and nothing is pinned. This is the one constant of this file that
    /// differs between the two lines, with <see cref="LinksItsOwnLine"/>.
    /// </summary>
    public const string LineBranch = "main";

    /// <summary>
    /// The first 10.x version whose links to its own line's text are pinned to its tag (#878).
    /// <c>main</c> never dates such a version: the carry copies its sections as they shipped, with the
    /// tag links in them, and <see cref="ShippedOnTheTenXLine"/> tells the checks to expect that.
    /// </summary>
    public static readonly Version FirstPinnedVersion = new(10, 8, 0);

    /// <summary>The prefix of a link to a file of this line as it is now: <c>…/blob/main/</c>.</summary>
    public const string LineBlob = RepositoryUrl + "/blob/" + LineBranch + "/";

    /// <summary>The prefix of a link to a file as <paramref name="version"/> shipped it: <c>…/blob/v10.8.0/</c>.</summary>
    public static string TagBlob(string version) => $"{RepositoryUrl}/blob/v{version}/";

    /// <summary>
    /// Whether the release step pins <paramref name="version"/>'s links to its tag. <c>main</c> pins
    /// nothing: its previews and 11.x link <c>blob/main</c>, as the previews before did, and a 10.x
    /// version arrives already pinned by the carry.
    /// </summary>
    public static bool LinksItsOwnLine(string version) => false;

    /// <summary>
    /// Whether <paramref name="version"/> is a 10.x release from <see cref="FirstPinnedVersion"/> on,
    /// carried here as it shipped: its rows link the migration guide at its tag (<see cref="TagBlob"/>).
    /// </summary>
    public static bool ShippedOnTheTenXLine(string version) =>
        Version.TryParse(version, out var parsed) && parsed.Major == FirstPinnedVersion.Major && parsed >= FirstPinnedVersion;

    private const string PackagePrefix = "CodoMetis.ValueRanges";

    private static readonly Regex FileName = new(@"^(?<issue>[1-9]\d*)(?:-[a-z0-9-]+)?\.md$");

    private static readonly Regex TargetBlock = new(@"^\[(?<target>[a-z0-9-]+)\]$");

    private static readonly Regex VersionHeading = new(@"^## \[(?<version>[^\]]+)\](?<date> — \d{4}-\d{2}-\d{2})?\s*$");

    /// <summary>
    /// A package's key in a fragment's <c>packages</c> line: its id after <c>CodoMetis.ValueRanges.</c>,
    /// lower case, without <c>.PostgreSQL</c>, dots as hyphens, and <c>core</c> for the core package. So
    /// the keys are the <c>package/*</c> label names: <c>core</c>, <c>nodatime</c>, <c>efcore</c>,
    /// <c>efcore-nodatime</c>, and <c>efcore-schemakit</c> for the SchemaKit satellite.
    /// </summary>
    public static string PackageKey(string packageId)
    {
        if (packageId == PackagePrefix) return "core";
        if (!packageId.StartsWith(PackagePrefix + ".", StringComparison.Ordinal))
            throw new ArgumentException($"'{packageId}' is not a {PackagePrefix} package.", nameof(packageId));

        return packageId[(PackagePrefix.Length + 1)..]
              .Replace(".PostgreSQL", "", StringComparison.Ordinal)
              .Replace('.', '-')
              .ToLowerInvariant();
    }

    /// <summary>The fragments in <c>changes/</c> under <paramref name="root"/>, every file but its README.</summary>
    public static IReadOnlyList<ChangelogFragment> Read(string root, IReadOnlyCollection<string> packageKeys, List<string> errors)
    {
        var directory = System.IO.Path.Combine(root, "changes");
        if (!Directory.Exists(directory)) return [];

        return [.. Directory.GetFiles(directory)
                            .Where(file => System.IO.Path.GetFileName(file) != "README.md")
                            .Order(StringComparer.Ordinal)
                            .Select(file => Parse("changes/" + System.IO.Path.GetFileName(file), File.ReadAllText(file), packageKeys, errors))
                            .OfType<ChangelogFragment>()];
    }

    /// <summary>
    /// Reads one fragment. Its form:
    /// <code>
    /// ---
    /// section: Fixed
    /// packages: core, efcore
    /// ---
    /// - EF Core: the line, for the root changelog and every package named.
    ///
    /// [efcore]
    /// - EF Core: another wording, for the EF Core package's changelog only.
    /// </code>
    /// <c>order: n</c> in the front matter sorts it among the other fragments of its area. Every
    /// problem goes into <paramref name="errors"/> with the file and line, and null comes back.
    /// </summary>
    public static ChangelogFragment? Parse(string path, string text, IReadOnlyCollection<string> packageKeys, List<string> errors)
    {
        var before = errors.Count;
        var name   = FileName.Match(System.IO.Path.GetFileName(path));
        if (!name.Success)
            errors.Add($"{path}: a fragment is named after the issue it closes, '<issue>.md' or '<issue>-<slug>.md'");

        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 3 || lines[0] != "---")
        {
            errors.Add($"{path}:1: a fragment opens with a '---' line, its front matter, and a closing '---'");
            return null;
        }

        var end = Array.IndexOf(lines, "---", 1);
        if (end < 0)
        {
            errors.Add($"{path}: the front matter has no closing '---' line");
            return null;
        }

        string? section = null;
        var packages = new List<string>();
        int? order = null;

        for (var index = 1; index < end; index++)
        {
            var where = $"{path}:{index + 1}";
            var colon = lines[index].IndexOf(':');
            if (colon < 0)
            {
                errors.Add($"{where}: '{lines[index]}' is not 'key: value'");
                continue;
            }

            var key   = lines[index][..colon].Trim();
            var value = lines[index][(colon + 1)..].Trim();

            switch (key)
            {
                case "section":
                    section = value;
                    if (value != Intro && Array.IndexOf(Sections, value) < 0)
                        errors.Add($"{where}: section '{value}' is not one of {Intro}, {string.Join(", ", Sections)}");
                    break;
                case "packages":
                    packages.AddRange(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    foreach (var unknown in packages.Where(package => !packageKeys.Contains(package)))
                        errors.Add($"{where}: '{unknown}' is not a package; the packages are {string.Join(", ", packageKeys)}");
                    if (packages.Distinct().Count() != packages.Count)
                        errors.Add($"{where}: a package is named twice");
                    break;
                case "order":
                    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) order = parsed;
                    else errors.Add($"{where}: order '{value}' is not a whole number");
                    break;
                default:
                    errors.Add($"{where}: '{key}' is not a fragment key (section, packages, order)");
                    break;
            }
        }

        if (section is null) errors.Add($"{path}: the front matter has no 'section:' line");

        var targets = new Dictionary<string, List<ChangelogLine>>(StringComparer.Ordinal) { ["*"] = [] };
        var current = "*";

        for (var index = end + 1; index < lines.Length; index++)
        {
            var line  = lines[index].TrimEnd();
            var where = $"{path}:{index + 1}";

            if (line.Length == 0) continue;

            if (TargetBlock.Match(line) is { Success: true } block)
            {
                current = block.Groups["target"].Value;
                if (current != Root && !packages.Contains(current))
                    errors.Add($"{where}: [{current}] is neither [{Root}] nor a package the fragment names");
                if (!targets.TryAdd(current, []))
                    errors.Add($"{where}: [{current}] is given twice");
                continue;
            }

            if (section == Intro)
            {
                if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith('#'))
                    errors.Add($"{where}: an introduction is one sentence of text, not a change or a heading");
            }
            else if (!line.StartsWith("- ", StringComparison.Ordinal))
            {
                errors.Add($"{where}: each change is one line that starts with '- ', and a block of lines for one changelog starts with [root] or [<package>]");
            }

            targets[current].Add(new ChangelogLine(where, line));
        }

        var resolved = new Dictionary<string, IReadOnlyList<ChangelogLine>>(StringComparer.Ordinal);
        foreach (var target in packages.Prepend(Root))
        {
            var own = targets.TryGetValue(target, out var lines1) ? lines1 : targets["*"];
            if (own.Count == 0)
                errors.Add($"{path}: nothing for the {(target == Root ? "root changelog" : $"'{target}' package")}; write the line before any [target] block, or give it a [{target}] block");
            else if (section == Intro && own.Count > 1)
                errors.Add($"{path}: an introduction is one line, and the {target} one has {own.Count}");
            resolved[target] = own;
        }

        if (targets["*"].Count > 0 && packages.Prepend(Root).All(targets.ContainsKey))
            errors.Add($"{path}: the lines before the first [target] block go to no changelog, since every one has its own block");

        if (errors.Count > before) return null;

        var issue = int.Parse(name.Groups["issue"].Value, CultureInfo.InvariantCulture);
        return new ChangelogFragment(path, issue, section!, packages, order ?? issue, resolved);
    }

    /// <summary>
    /// The changelog of one target with the fragments joined into its <paramref name="version"/>
    /// section, line by line with where each came from. With no fragment for the target and no
    /// <paramref name="date"/>, the text is returned as it is. Otherwise the section is written in
    /// the form CONTRIBUTING.md#changelog gives: its introduction, then each subsection in order.
    /// Lines already in a subsection keep their place, and a fragment's lines follow them, sorted by
    /// area, then <see cref="ChangelogFragment.Order"/>, then file. <see cref="NoChange"/> gives way
    /// to the first change, and a package left with nothing says it. A version with changed answers
    /// and no introduction gets the one that links its migration section. Dating a version from
    /// <see cref="FirstPinnedVersion"/> on pins every link to this line's text in the section to the
    /// version's tag (<see cref="PinToTag"/>), so the release notes never move after the release.
    /// </summary>
    public static IReadOnlyList<ChangelogLine> Assemble(
        string changelogPath,
        string changelogText,
        string version,
        string target,
        IEnumerable<ChangelogFragment> fragments,
        string? date,
        List<string> errors)
    {
        var lines = changelogText.Replace("\r\n", "\n").Split('\n')
                                 .Select((line, index) => new ChangelogLine($"{changelogPath}:{index + 1}", line))
                                 .ToList();
        var mine  = fragments.Where(fragment => fragment.Lines.ContainsKey(target)).ToList();

        var start = lines.FindIndex(line => VersionHeading.Match(line.Text) is { Success: true } match && match.Groups["version"].Value == version);
        if (start < 0)
        {
            if (mine.Count > 0 || date is not null)
                errors.Add($"{changelogPath} has no '## [{version}]' section to join {(mine.Count > 0 ? string.Join(", ", mine.Select(fragment => fragment.Path)) : "the date")} into");
            return lines;
        }

        if (mine.Count == 0 && date is null) return lines;

        var stop = lines.FindIndex(start + 1, line => line.Text.StartsWith("## ", StringComparison.Ordinal));
        if (stop < 0) stop = lines.Count;

        // The section as written: one introduction, then the subsections with their changes.
        var intro       = new List<ChangelogLine>();
        var subsections = Sections.ToDictionary(section => section, _ => new List<ChangelogLine>(), StringComparer.Ordinal);
        string? current = null;

        for (var index = start + 1; index < stop; index++)
        {
            var line = lines[index];
            if (line.Text.Trim().Length == 0) continue;

            if (line.Text.StartsWith("### ", StringComparison.Ordinal))
            {
                current = line.Text[4..].Trim();
                if (!subsections.ContainsKey(current))
                {
                    errors.Add($"{line.Where}: '### {current}' is not one of {string.Join(", ", Sections)}");
                    current = null;
                }
            }
            else if (current is null)
            {
                if (line.Text.Trim() != NoChange) intro.Add(line);
            }
            else
            {
                subsections[current].Add(line);
            }
        }

        foreach (var fragment in mine.Where(fragment => fragment.Section == Intro))
        {
            if (intro.Count > 0)
                errors.Add($"{fragment.Path}: {changelogPath}'s [{version}] section already has an introduction ({intro[0].Where})");
            else
                intro.AddRange(fragment.Lines[target]);
        }

        foreach (var section in Sections)
        {
            subsections[section].AddRange(
                mine.Where(fragment => fragment.Section == section)
                    .SelectMany(fragment => fragment.Lines[target].Select(line => (fragment, line)))
                    .OrderBy(entry => AreaRank(entry.line.Text))
                    .ThenBy(entry => entry.fragment.Order)
                    .ThenBy(entry => entry.fragment.Path, StringComparer.Ordinal)
                    .Select(entry => entry.line));
        }

        var generated = $"{changelogPath} (joined)";

        if (intro.Count == 0 && subsections[ChangedAnswers].Count > 0)
            intro.Add(new ChangelogLine(generated, ChangedAnswersIntro(version)));

        var heading = lines[start].Text;
        if (date is not null)
        {
            heading = $"## [{version}] — {date}";

            if (LinksItsOwnLine(version))
            {
                intro = [.. intro.Select(line => line with { Text = PinToTag(line.Text, version) })];
                foreach (var section in Sections)
                    subsections[section] = [.. subsections[section].Select(line => line with { Text = PinToTag(line.Text, version) })];
            }
        }

        var section1 = new List<ChangelogLine> { new(lines[start].Where, heading), new(generated, "") };

        if (intro.Count > 0)
        {
            section1.AddRange(intro);
            section1.Add(new ChangelogLine(generated, ""));
        }

        foreach (var section in Sections.Where(section => subsections[section].Count > 0))
        {
            section1.Add(new ChangelogLine(generated, $"### {section}"));
            section1.Add(new ChangelogLine(generated, ""));
            section1.AddRange(subsections[section]);
            section1.Add(new ChangelogLine(generated, ""));
        }

        if (section1.Count == 2 && target != Root)
        {
            section1.Add(new ChangelogLine(generated, NoChange));
            section1.Add(new ChangelogLine(generated, ""));
        }

        return [.. lines.Take(start), .. section1, .. lines.Skip(stop)];
    }

    /// <summary>
    /// The line above a minor's <c>### Changed answers</c>, linking its section of docs/migration.md:
    /// this line's guide from <see cref="FirstPinnedVersion"/> on, which dating pins to the tag, and
    /// <c>main</c>'s before it, as those versions shipped.
    /// </summary>
    public static string ChangedAnswersIntro(string version) =>
        $"Some calls answer differently: [Changed answers in {version}]({(LinksItsOwnLine(version) ? LineBlob : RepositoryUrl + "/blob/main/")}docs/migration.md#changed-answers-in-{version.Replace(".", "", StringComparison.Ordinal).ToLowerInvariant()}).";

    /// <summary>
    /// <paramref name="line"/> with every link to this line's text as it is now (<see cref="LineBlob"/>)
    /// moved to the text as <paramref name="version"/> shipped it (<see cref="TagBlob"/>). The release
    /// step does this when it dates the version, in the commit that gets tagged, so the tag holds the
    /// text the link names and the link never moves after the release.
    /// </summary>
    public static string PinToTag(string line, string version) =>
        line.Replace(LineBlob, TagBlob(version), StringComparison.Ordinal);

    /// <summary>Where a change line's area (the words before its first colon) stands in <see cref="Areas"/>; unknown areas come last.</summary>
    public static int AreaRank(string line)
    {
        var text  = line.StartsWith("- ", StringComparison.Ordinal) ? line[2..] : line;
        var colon = text.IndexOf(':');
        var rank  = colon < 0 ? -1 : Array.IndexOf(Areas, text[..colon]);
        return rank < 0 ? Areas.Length : rank;
    }

    /// <summary>The text of joined lines, as it is written back to the file.</summary>
    public static string Text(IEnumerable<ChangelogLine> lines) =>
        string.Join("\n", lines.Select(line => line.Text));

    /// <summary>
    /// The release step: joins every fragment into the <paramref name="version"/> section of the root
    /// changelog and of each package's, dates the six headings, and deletes the fragments. Nothing is
    /// written unless every changelog joined without an error. Returns the problems, empty on success.
    /// </summary>
    public static IReadOnlyList<string> Release(
        string root,
        IReadOnlyDictionary<string, string> changelogsByTarget,
        string version,
        string date,
        bool write)
    {
        var errors    = new List<string>();
        var fragments = Read(root, [.. changelogsByTarget.Keys.Where(key => key != Root)], errors);
        var results   = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (target, path) in changelogsByTarget)
        {
            var full = System.IO.Path.Combine(root, path);
            results[full] = Text(Assemble(path, File.ReadAllText(full), version, target, fragments, date, errors));
        }

        if (errors.Count > 0 || !write) return errors;

        foreach (var (path, text) in results) File.WriteAllText(path, text, new UTF8Encoding(false));
        foreach (var fragment in fragments) File.Delete(System.IO.Path.Combine(root, fragment.Path));

        return errors;
    }
}
