using System.Diagnostics;
using System.Text.Json;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// <c>.github/scripts/pr-hygiene.sh</c>'s one rule that reads the checkout: a <c>silent</c> pull
/// request into a minor needs a <c>### Changed answers</c> row linking its issue. Since #525 that row
/// is a changelog fragment, <c>changes/&lt;issue&gt;.md</c> with <c>section: Changed answers</c>, and
/// the script must find it there, or every silent fix on the 10.x line fails its check.
/// </summary>
/// <remarks>
/// Runs the script itself on a scratch checkout of three files, so it needs <c>bash</c> and
/// <c>jq</c>, which the CI runners have. Without them the tests are inconclusive locally and fail
/// under <c>CI=true</c>.
/// </remarks>
[TestClass]
public sealed class PrHygieneSilentRuleTests
{
    private const string Issue = "4242";

    private const string Base = "release/10.x";

    private const string Link =
        $"[#{Issue}](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/issues/{Issue}), "
      + $"[Migration](https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/{Base}/docs/migration.md#changed-answers-in-1090)";

    [TestMethod]
    public void ASilentFixIntoAMinor_PassesWithItsChangedAnswersFragment()
    {
        var (code, output) = Run(fragment: $"---\nsection: Changed answers\npackages: core\n---\n- Ranges: x ({Link}).\n");

        Assert.AreEqual(0, code, output);
    }

    [TestMethod]
    public void ASilentFixIntoAMinor_FailsWithoutOne()
    {
        var (code, output) = Run(fragment: null);

        Assert.AreEqual(1, code, output);
        StringAssert.Contains(output, $"closes #{Issue}");
    }

    /// <summary>A fragment under another section does not count: the row has to be under Changed answers.</summary>
    [TestMethod]
    public void ASilentFixIntoAMinor_FailsWithAFragmentUnderFixed()
    {
        var (code, output) = Run(fragment: $"---\nsection: Fixed\npackages: core\n---\n- Ranges: x ({Link}).\n");

        Assert.AreEqual(1, code, output);
    }

    /// <summary>After the release step joined the fragments, the row is in CHANGELOG.md, and that counts too.</summary>
    [TestMethod]
    public void ASilentFixIntoAMinor_PassesWithItsRowInTheChangelog()
    {
        var (code, output) = Run(fragment: null, changedAnswersRow: $"- Ranges: x ({Link}).");

        Assert.AreEqual(0, code, output);
    }

    /// <summary>
    /// The row links the migration guide of the line the PR goes into, never the other line's (#878):
    /// main's guide describes 11.0.0, and holds a 10.x section only after the carry.
    /// </summary>
    [TestMethod]
    public void ASilentFixIntoAMinor_FailsWhenItsRowLinksTheOtherLinesGuide()
    {
        var (code, output) = Run(fragment: $"---\nsection: Changed answers\npackages: core\n---\n- Ranges: x ({Link.Replace($"blob/{Base}/", "blob/main/", StringComparison.Ordinal)}).\n");

        Assert.AreEqual(1, code, output);
        StringAssert.Contains(output, $"migration guide of {Base}");
    }

    /// <summary>After the release step dated the version, the row links the version's tag, and that counts too.</summary>
    [TestMethod]
    public void ASilentFixIntoAMinor_PassesWithItsRowPinnedToTheTag()
    {
        var (code, output) = Run(fragment: null, changedAnswersRow: $"- Ranges: x ({Link.Replace($"blob/{Base}/", "blob/v10.9.0/", StringComparison.Ordinal)}).");

        Assert.AreEqual(0, code, output);
    }

    private static (int Code, string Output) Run(string? fragment, string? changedAnswersRow = null)
    {
        var scratch = Directory.CreateTempSubdirectory("pr-hygiene-");

        try
        {
            File.WriteAllText(Path.Combine(scratch.FullName, "Directory.Build.props"), "<Project><PropertyGroup><Version>10.9.0</Version></PropertyGroup></Project>\n");
            File.WriteAllText(
                Path.Combine(scratch.FullName, "CHANGELOG.md"),
                "# Changelog\n\n## [10.9.0]\n\n" + (changedAnswersRow is null ? "" : $"### Changed answers\n\n{changedAnswersRow}\n\n") + "## [10.8.0] — 2026-01-01\n");

            Directory.CreateDirectory(Path.Combine(scratch.FullName, "changes"));
            File.WriteAllText(Path.Combine(scratch.FullName, "changes", "README.md"), $"Mentions /issues/{Issue}) but is not a fragment.\n");
            if (fragment is not null)
                File.WriteAllText(Path.Combine(scratch.FullName, "changes", Issue + ".md"), fragment);

            var eventPath = Path.Combine(scratch.FullName, "event.json");
            File.WriteAllText(eventPath, JsonSerializer.Serialize(new
            {
                pull_request = new
                {
                    user   = new { login = "someone" },
                    @base  = new { @ref = Base },
                    labels = new[] { new { name = "bug" }, new { name = "severity/medium" }, new { name = "silent" } },
                    body   = $"Closes #{Issue}"
                }
            }));

            var script = Path.Combine(RepoLayout.Root.FullName, ".github", "scripts", "pr-hygiene.sh");
            ProcessStartInfo start;
            try
            {
                start = new ProcessStartInfo("bash", [script, eventPath, scratch.FullName]) { RedirectStandardOutput = true, RedirectStandardError = true };
                using var probe = Process.Start(new ProcessStartInfo("bash", ["-c", "command -v jq"]) { RedirectStandardOutput = true })!;
                probe.WaitForExit();
                if (probe.ExitCode != 0) throw new InvalidOperationException("jq is not installed.");
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                if (Environment.GetEnvironmentVariable("CI") == "true") throw;
                Assert.Inconclusive($"pr-hygiene.sh needs bash and jq: {exception.Message}");
                throw;
            }

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }
}
