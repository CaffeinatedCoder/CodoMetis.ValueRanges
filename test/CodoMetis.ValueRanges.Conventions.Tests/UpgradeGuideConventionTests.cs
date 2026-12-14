using System.Text.RegularExpressions;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The upgrade guide for this major, <c>## Migration from vN.x</c> in <c>docs/migration.md</c>, opens
/// with a list of what changed, and says which of those changes are new to someone on the previous
/// line's latest release (#855). Both are derived here from the page itself.
/// </summary>
/// <remarks>
/// <para>
/// Every <c>###</c> under the guide is linked from its opening, the text before its first <c>###</c>,
/// so a reader who reads only the list misses nothing. In 11.0.0 the list had no entry for three
/// sections, and the sentence naming what is new left out <c>Length</c> on a range that reaches an
/// infinity, which drops rows without an error.
/// </para>
/// <para>
/// A change that also shipped in a minor of the previous line is linked from that release's
/// <c>## Changed answers in N.m.p</c> or <c>## Changes in N.m.p</c> section. Every other section is
/// new to a reader on that line, so the opening names it after "If you upgrade from N.m.p, these are
/// new", and that version is the newest release with such a section. A minor that ships one of these
/// changes moves its link into its own section, and the version in the sentence moves with it.
/// </para>
/// <para>
/// The reverse holds too. A bullet after that sentence that links a section a release at or below the
/// named version already links starts with "Partly new", as the nullable column in <c>ExecuteUpdate</c>
/// did after 10.7.0, and names that version, to say what it already did. A paragraph after the sentence
/// links no such section at all. Otherwise, when a minor's section is carried to this page and the
/// version in the sentence moves, the bullets for what that minor shipped would still call it new.
/// </para>
/// </remarks>
[TestClass]
public sealed class UpgradeGuideConventionTests
{
    private const string Page = "docs/migration.md";

    private static readonly Regex AnchorLink = new(@"\]\(#(?<anchor>[^)\s]+)\)", RegexOptions.Compiled);

    private static readonly Regex NewFrom = new(
        @"If\s+you\s+upgrade\s+from\s+(?<version>\d+\.\d+\.\d+),\s+these\s+are\s+new", RegexOptions.Compiled);

    [TestMethod]
    public void EverySection_IsLinkedFromTheOpeningOfTheGuide()
    {
        var guide    = Guide();
        var linked   = Anchors(guide.Opening);
        var unlinked = guide.Sections.Where(section => !linked.Contains(section)).ToList();

        Assert.AreEqual(
            0, unlinked.Count,
            $"These sections under '## {guide.Heading}' in {Page} are not linked from the text before its first '###':"
          + Environment.NewLine + string.Join(Environment.NewLine, unlinked.Select(section => "  #" + section)));
    }

    [TestMethod]
    public void EverySectionNoMinorShipped_IsNamedAsNew()
    {
        var guide = Guide();
        var (held, newest) = HeldByMinors(guide.PreviousMajor);

        Assert.AreNotEqual(0, held.Count, $"{Page} has no '## Changed answers in {guide.PreviousMajor}.m.p' or '## Changes in {guide.PreviousMajor}.m.p' section.");

        var opening = string.Join("\n", guide.Opening);
        var marker  = NewFrom.Match(opening);
        Assert.IsTrue(marker.Success, $"The opening of '## {guide.Heading}' has no sentence 'If you upgrade from N.m.p, these are new'.");

        Assert.AreEqual(
            newest, Version.Parse(marker.Groups["version"].Value),
            $"The opening of '## {guide.Heading}' names what is new to a reader on {marker.Groups["version"].Value}, "
          + $"but the newest release with a 'Changed answers' or 'Changes' section is {newest}.");

        var namedNew = Anchors(opening[marker.Index..].Split('\n'));
        var missing  = guide.Sections.Where(section => !held.ContainsKey(section) && !namedNew.Contains(section)).ToList();

        Assert.AreEqual(
            0, missing.Count,
            $"No '{guide.PreviousMajor}.x' release section links these, so they are new to a reader on {newest}, "
          + $"but the opening of '## {guide.Heading}' does not link them after 'If you upgrade from {newest}, these are new':"
          + Environment.NewLine + string.Join(Environment.NewLine, missing.Select(section => "  #" + section)));
    }

    [TestMethod]
    public void EveryBulletNamedAsNew_IsNewOrSaysPartlyNew()
    {
        var guide = Guide();
        var (held, newest) = HeldByMinors(guide.PreviousMajor);

        var opening = string.Join("\n", guide.Opening);
        var marker  = NewFrom.Match(opening);
        Assert.IsTrue(marker.Success, $"The opening of '## {guide.Heading}' has no sentence 'If you upgrade from N.m.p, these are new'.");
        var from = Version.Parse(marker.Groups["version"].Value);

        var stale = new List<string>();
        foreach (var (block, isBullet) in Blocks(opening[marker.Index..]))
        {
            if (isBullet && Regex.IsMatch(block, @"^- \*\*Partly new\b"))
            {
                var bullet = block;
                // What is partly new is said against the release named, so a bullet written against an
                // older one is reworded or removed when the version moves.
                if (!bullet.Contains(from.ToString(), StringComparison.Ordinal))
                    stale.Add($"  a 'Partly new' bullet that doesn't say what {from} did: {bullet.Split('\n')[0].Trim()}");
                continue;
            }

            stale.AddRange(
                Anchors([block]).Where(anchor => held.TryGetValue(anchor, out var shipped) && shipped <= from)
                                 .Select(anchor => $"  #{anchor} (linked from the {held[anchor]} section)"));
        }

        Assert.AreEqual(
            0, stale.Count,
            $"These are named as new to a reader on {from}, but a release at or below {from} already linked them. "
          + "Remove the link, or, in a bullet, say what is still new and start the bullet with 'Partly new':"
          + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    /// <summary>
    /// The blocks of a Markdown text: each list item with its continuation lines, and each paragraph,
    /// which only a blank line or a list item ends.
    /// </summary>
    private static List<(string Text, bool IsBullet)> Blocks(string text)
    {
        var blocks = new List<(string Text, bool IsBullet)>();
        var open   = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0)
                open = false;
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                blocks.Add((line, true));
                open = true;
            }
            else if (open && (!blocks[^1].IsBullet || line.StartsWith("  ", StringComparison.Ordinal)))
                blocks[^1] = (blocks[^1].Text + "\n" + line, blocks[^1].IsBullet);
            else
            {
                blocks.Add((line, false));
                open = true;
            }
        }

        return blocks;
    }

    private sealed record UpgradeGuide(string Heading, int PreviousMajor, IReadOnlyList<string> Opening, IReadOnlyList<string> Sections);

    private static UpgradeGuide Guide()
    {
        var previous = int.Parse(RepoLayout.ShippedVersion.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture) - 1;
        var heading  = $"Migration from v{previous}.x";
        var body     = SectionBody(heading);
        Assert.IsNotNull(body, $"{Page} has no '## {heading}'.");

        var opening  = body.TakeWhile(line => !line.StartsWith("### ", StringComparison.Ordinal)).ToList();
        var sections = body.Where(line => line.StartsWith("### ", StringComparison.Ordinal))
                           .Select(line => OracleCatalogue.Slug(line[4..]))
                           .ToList();

        Assert.AreNotEqual(0, sections.Count, $"'## {heading}' in {Page} has no '###' section.");
        return new UpgradeGuide(heading, previous, opening, sections);
    }

    /// <summary>Every section a release of the previous line links, with the oldest release that links it.</summary>
    private static (Dictionary<string, Version> Held, Version? Newest) HeldByMinors(int previousMajor)
    {
        var release = new Regex($@"^## (?:Changed answers|Changes) in (?<version>{previousMajor}\.\d+\.\d+)\s*$");
        var held    = new Dictionary<string, Version>(StringComparer.Ordinal);
        Version? newest = null;

        foreach (var (heading, body) in TopSections())
        {
            var match = release.Match("## " + heading);
            if (!match.Success) continue;

            var version = Version.Parse(match.Groups["version"].Value);
            if (newest is null || version > newest) newest = version;
            foreach (var anchor in Anchors(body))
                held[anchor] = held.TryGetValue(anchor, out var earlier) && earlier < version ? earlier : version;
        }

        return (held, newest);
    }

    private static HashSet<string> Anchors(IEnumerable<string> lines) =>
        AnchorLink.Matches(string.Join("\n", lines)).Select(match => match.Groups["anchor"].Value).ToHashSet(StringComparer.Ordinal);

    private static List<string>? SectionBody(string heading) =>
        TopSections().FirstOrDefault(section => section.Heading == heading).Body;

    /// <summary>The page's <c>##</c> sections, each with its lines up to the next <c>##</c>, outside code fences.</summary>
    private static List<(string Heading, List<string> Body)> TopSections()
    {
        var sections = new List<(string Heading, List<string> Body)>();
        var inCode   = false;

        foreach (var line in File.ReadLines(Path.Combine(RepoLayout.Root.FullName, Page)))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;

            if (!inCode && line.StartsWith("## ", StringComparison.Ordinal))
                sections.Add((line[3..].Trim(), []));
            else if (sections.Count > 0)
                sections[^1].Body.Add(inCode ? "" : line);
        }

        return sections;
    }
}
