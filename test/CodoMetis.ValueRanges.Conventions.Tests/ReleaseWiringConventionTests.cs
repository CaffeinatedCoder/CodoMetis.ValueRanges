using System.Text.RegularExpressions;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// Guards the parts of the release path that fail silently rather than loudly.
/// </summary>
/// <remarks>
/// Trusted Publishing matches on three names — the workflow <em>file name</em>, the environment,
/// and the repository owner/name — none of which live in this repository's build. Rename the
/// workflow or the environment and nothing here breaks: the next tag simply fails to publish,
/// with an authentication error that says nothing about the rename. The SBOM has the opposite
/// shape: a build-only reference added later would silently widen it into a document that
/// contradicts the nuspec, handing consumers alerts for code they never receive.
/// </remarks>
[TestClass]
public sealed class ReleaseWiringConventionTests
{
    /// <summary>The workflow file name the nuget.org trusted-publishing policy names.</summary>
    private const string ReleaseWorkflowFileName = "release.yml";

    /// <summary>The GitHub environment the policy expects, and the approval gate.</summary>
    private const string PublishEnvironment = "nuget";

    private static FileInfo ReleaseWorkflow =>
        new(Path.Combine(RepoLayout.Root.FullName, ".github", "workflows", ReleaseWorkflowFileName));

    private static string ReleaseWorkflowText => File.ReadAllText(ReleaseWorkflow.FullName);

    [TestMethod]
    public void TheReleaseWorkflow_LivesAtTheFileNameTheTrustedPublishingPolicyNames()
    {
        Assert.IsTrue(
            ReleaseWorkflow.Exists,
            $"No .github/workflows/{ReleaseWorkflowFileName}. The nuget.org trusted-publishing policy "
          + "names the workflow by file name, so renaming or moving this file stops publishing "
          + "working — with an authentication error that does not mention the rename.");
    }

    [TestMethod]
    public void ThePublishJob_IsGatedOnTheEnvironmentThePolicyExpects()
    {
        StringAssert.Contains(
            ReleaseWorkflowText, $"environment: {PublishEnvironment}",
            $"The release workflow does not gate a job on the '{PublishEnvironment}' environment. "
          + "The OIDC token carries the environment as a claim; a policy that expects it will not "
          + "match a token without it, and the environment is also the approval gate.");
    }

    /// <summary>
    /// The split exists so a reviewer is asked only after the suite has passed, and so nothing
    /// that runs unattended is able to mint a publishing token.
    /// </summary>
    [TestMethod]
    public void OnlyThePublishJob_MayMintAnOidcToken()
    {
        var text = ReleaseWorkflowText;

        Assert.IsTrue(
            Regex.IsMatch(text, @"(?m)^\s*id-token\s*:\s*write"),
            "No job in the release workflow requests id-token: write, so OIDC login cannot work.");

        var verifyJob = Regex.Match(text, @"(?ms)^  verify:.*?(?=^  publish:)").Value;

        Assert.AreNotEqual(
            0, verifyJob.Length,
            "Could not find the verify job in the release workflow — this test assumes the "
          + "verify/publish split.");

        // Matched as a YAML key, not as text: the verify job's comment says the words "id-token"
        // precisely to explain why it does not request one, and a substring search reads that
        // comment as the permission it warns against.
        Assert.IsFalse(
            Regex.IsMatch(verifyJob, @"(?m)^\s*id-token\s*:"),
            "The verify job requests an id-token permission. It runs unattended, before any "
          + "approval: nothing in it may be able to mint a token that can publish.");
    }

    /// <summary>
    /// A manual run from a branch must not publish: the tag-versus-version check runs on tag refs
    /// only, and the GitHub release that gives the SBOMs a home is created for tags only.
    /// </summary>
    /// <remarks>
    /// The <c>nuget</c> environment's deployment policy (v* tags) refuses such a run today, but that
    /// is a repository setting — invisible here, and lost without a trace if the environment is
    /// ever recreated. The condition on the job is the part this repository can hold.
    /// </remarks>
    [TestMethod]
    public void ThePublishJob_RunsOnlyForAReleaseTag()
    {
        var publishJob = Regex.Match(ReleaseWorkflowText, @"(?ms)^  publish:.*?(?=^  \S)").Value;

        Assert.AreNotEqual(0, publishJob.Length, "Could not find the publish job in the release workflow.");

        // The job-level key, not a comment and not a step's own condition.
        var condition = Regex.Match(publishJob, @"(?m)^    if:\s*(?<expression>.+)$").Groups["expression"].Value;

        StringAssert.Contains(
            condition, "startsWith(github.ref, 'refs/tags/v')",
            $"The publish job's condition ({(condition.Length == 0 ? "none" : condition)}) does not require "
          + "a v* tag ref, so a manual non-dry run from a branch would publish without the tag check and "
          + "without a GitHub release for its SBOMs.");
    }

    /// <summary>
    /// The GitHub release keeps an older line and every preview off Latest.
    /// </summary>
    /// <remarks>
    /// GitHub marks each new release Latest unless told otherwise, and Latest is what the repository
    /// page and <c>gh release view</c> show. With two supported lines (#151), a 10.x patch tagged
    /// after 11.0.0 is the ordinary case; left to the default it would make the LTS line the front
    /// page's answer. A preview marked only <c>--prerelease</c> relies on the API refusing to make a
    /// prerelease Latest, so it says <c>--latest=false</c> as well. Only script lines are read here:
    /// the comment above the step explains both rules, and a test matching it would pass with the
    /// code deleted.
    /// </remarks>
    [TestMethod]
    public void TheGitHubRelease_KeepsAnOlderLineAndPreviewsOffLatest()
    {
        var step = Regex.Match(ReleaseWorkflowText, @"(?ms)^      - name: Create the release if it does not exist\n.*?(?=^      - name: )").Value;

        Assert.AreNotEqual(0, step.Length, "Could not find the 'Create the release if it does not exist' step in the release workflow.");

        var script = step.Split('\n')
                         .Select(line => line.Trim())
                         .Where(line => line.Length > 0 && !line.StartsWith('#'))
                         .ToList();

        Assert.IsTrue(
            script.Any(line => line.Contains("\"$VERSION\" == *-*", StringComparison.Ordinal)),
            "The release step no longer tells a prerelease version (x.y.z-suffix) apart, so a preview tag "
          + "would be published as a full release.");
        Assert.IsTrue(
            script.Any(line => line.Contains("flags+=(--prerelease --latest=false)", StringComparison.Ordinal)),
            "The release step does not publish a preview as a prerelease that is not Latest.");
        Assert.IsTrue(
            script.Any(line => line.Contains("sort -V", StringComparison.Ordinal))
         && script.Any(line => line.Contains("flags+=(--latest=false)", StringComparison.Ordinal)),
            "The release step no longer compares the version with the current Latest and passes "
          + "--latest=false for an older one, so a 10.x tag pushed after 11.0.0 would take Latest.");
        Assert.IsTrue(
            script.Any(line => line.StartsWith("gh release create", StringComparison.Ordinal) && line.Contains("\"${flags[@]}\"", StringComparison.Ordinal)),
            "The release step's `gh release create` does not pass the flags it computes.");
    }

    [TestMethod]
    public void TheReleaseWorkflow_ChecksTheTagAgainstTheVersionProperty()
    {
        StringAssert.Contains(
            ReleaseWorkflowText, "does not match Directory.Build.props",
            "The release workflow does not verify the pushed tag against the Version property. "
          + "Deriving the version from the tag instead would publish whatever was typed.");
    }

    /// <summary>
    /// The playbook's SBOM rule, kept honest. Nothing here is referenced with
    /// <c>PrivateAssets=all</c> today, so the workflows pass no <c>--exclude-filter</c> and the
    /// SBOM matches the nuspec. Adding a build-only reference without excluding its subtree would
    /// publish a document claiming a consumer receives code they never see.
    /// </summary>
    [TestMethod]
    public void EveryBuildOnlyReference_IsExcludedFromTheSbom()
    {
        var buildOnly = RepoLayout.PackableProjects
                                  .SelectMany(BuildOnlyReferencesOf)
                                  .Distinct(StringComparer.OrdinalIgnoreCase)
                                  .OrderBy(name => name, StringComparer.Ordinal)
                                  .ToList();

        var workflows = new[] { ReleaseWorkflowText, BuildWorkflowText() };

        var unexcluded = buildOnly
                        .Where(reference => workflows.Any(workflow =>
                             !workflow.Contains($"--exclude-filter {reference}", StringComparison.Ordinal)))
                        .ToList();

        Assert.AreEqual(
            0, unexcluded.Count,
            $"These references are PrivateAssets=all — a consumer never receives them — but the SBOM "
          + $"steps do not exclude their subtrees: {string.Join(", ", unexcluded)}. Generating "
          + "naively pulls in the whole toolchain subtree, contradicting the nuspec and handing "
          + "consumers vulnerability alerts for code they do not ship. Add "
          + "`--exclude-filter <id>` to the SBOM step in both workflows.");
    }

    private static IEnumerable<string> BuildOnlyReferencesOf(PackableProject project) =>
        project.Document
               .Descendants("PackageReference")
               .Where(reference => string.Equals(
                    reference.Element("PrivateAssets")?.Value.Trim()
                 ?? reference.Attribute("PrivateAssets")?.Value.Trim(),
                    "all",
                    StringComparison.OrdinalIgnoreCase))
               .Select(reference => reference.Attribute("Include")?.Value)
               .Where(id => !string.IsNullOrEmpty(id))!;

    /// <summary>
    /// A stacked PR targets another PR's branch, so a <c>branches</c> filter on the
    /// <c>pull_request</c> trigger left it unbuilt until it was retargeted (#146). <c>edited</c>
    /// stays out: a body edit would start a run whose skipped jobs pass the required checks.
    /// </summary>
    [TestMethod]
    public void PullRequests_AreBuiltWhateverTheirBase()
    {
        var settings = TriggerSettings(BuildWorkflowText(), "pull_request");

        Assert.IsNotNull(settings, "The .NET workflow has no pull_request trigger.");

        Assert.IsFalse(
            settings.Contains("branches", StringComparison.Ordinal),
            "The .NET workflow's pull_request trigger filters on the base branch, so a stacked PR "
          + "(one opened against another PR's branch) is never built while it is stacked (#146).");
        Assert.IsFalse(
            settings.Contains("edited", StringComparison.Ordinal),
            "The .NET workflow runs on `edited`. A body edit would start a run whose skipped jobs "
          + "pass the required checks and cancel a real run in the same concurrency group.");
    }

    /// <summary>
    /// Branch protection on <c>main</c> requires these checks by name (strict), and it is configured on
    /// GitHub, not here. A job renamed in the workflow, or split into a matrix whose checks carry the leg
    /// in their names, stops reporting the required check, and every PR then waits for it forever while
    /// its own CI looks green (#215). Each name must stay a literal job name in the .NET workflow.
    /// </summary>
    [TestMethod]
    public void TheRequiredChecks_AreStillJobNames()
    {
        string[] required = ["Test (ubuntu-latest)", "Integration (live PostgreSQL)", "Pack", "Consumer smoke test"];

        var jobNames = Regex.Matches(BuildWorkflowText(), @"^    name:\s*(?<name>.+?)\s*$", RegexOptions.Multiline)
                            .Select(match => match.Groups["name"].Value)
                            .ToHashSet(StringComparer.Ordinal);

        Assert.IsEmpty(required.Where(name => !jobNames.Contains(name)).ToList(),
                       "A status check main's branch protection requires is no longer a job name in dotnet.yml. "
                     + "Keep a job with that exact name, or change the protection on GitHub first.");
    }

    /// <summary>
    /// The nightly run (#343) runs every lane on both lines: it calls dotnet.yml on <c>main</c>, where
    /// a schedule runs, and dispatches it on <c>release/10.x</c> and waits for that run, so a failure
    /// there fails the nightly and notifies someone. Each half breaks without an error: a dotnet.yml
    /// without <c>workflow_dispatch</c> refuses the dispatch only at night, and a dispatch that is not
    /// watched passes whatever 10.x does.
    /// </summary>
    [TestMethod]
    public void TheNightly_RunsEveryLaneOnBothLines()
    {
        var path = Path.Combine(RepoLayout.Root.FullName, ".github", "workflows", "nightly.yml");
        Assert.IsTrue(File.Exists(path), "No .github/workflows/nightly.yml (#343).");
        var nightly = File.ReadAllText(path);

        Assert.IsNotNull(TriggerSettings(nightly, "schedule"), "nightly.yml has no schedule trigger.");
        StringAssert.Contains(nightly, "uses: ./.github/workflows/dotnet.yml", "nightly.yml does not call dotnet.yml on main.");
        StringAssert.Contains(nightly, "gh workflow run dotnet.yml --ref release/10.x", "nightly.yml does not dispatch dotnet.yml on release/10.x.");
        StringAssert.Contains(nightly, "--exit-status", "nightly.yml does not wait for the release/10.x run and fail with it.");
        Assert.IsNotNull(TriggerSettings(BuildWorkflowText(), "workflow_dispatch"), "dotnet.yml has no workflow_dispatch trigger, so the nightly cannot run it on release/10.x.");
    }

    /// <summary>
    /// The <c>CI</c> job is the one required build check (#341): it needs every other job of the .NET
    /// workflow, runs with <c>if: always()</c>, and its step fails unless each of them succeeded. A job
    /// left out of its <c>needs</c> could be skipped or fail and the check would still pass, and a gate
    /// without <c>if: always()</c> is itself skipped when a lane fails, which GitHub reports as Success.
    /// </summary>
    [TestMethod]
    public void TheCiGate_NeedsEveryOtherJob_AndRunsAlways()
    {
        var workflow = BuildWorkflowText();
        var jobs     = Regex.Matches(workflow[workflow.IndexOf("\njobs:", StringComparison.Ordinal)..], @"^  (?<id>[a-z][a-z0-9-]*):\s*$", RegexOptions.Multiline)
                            .Select(match => match.Groups["id"].Value)
                            .ToList();
        var gate     = Regex.Match(workflow, @"(?ms)^  ci:\n.*?(?=^  \S|\z)").Value;

        Assert.AreNotEqual(0, gate.Length, "dotnet.yml has no `ci` job, the one required build check (#341).");
        StringAssert.Contains(gate, "    name: CI\n");
        Assert.IsTrue(Regex.IsMatch(gate, @"(?m)^    if:\s*always\(\)\s*$"), "The CI gate does not run with if: always(), so a failed lane skips it, and a skipped check passes.");

        var needs = Regex.Match(gate, @"(?m)^    needs:\s*\[(?<needs>[^\]]*)\]").Groups["needs"].Value
                         .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var missing = jobs.Where(job => job != "ci" && !needs.Contains(job)).ToList();

        Assert.IsGreaterThan(3, jobs.Count, "Found too few jobs in dotnet.yml to trust the job list.");
        Assert.AreEqual(0, missing.Count, $"The CI gate does not need {string.Join(", ", missing)}, so that job can fail or be skipped and the required check still pass. Add it to `needs`.");
    }

    /// <summary>
    /// The gate's step, run with the results a skipped, a cancelled, a failed and a passing set of jobs
    /// give <c>toJSON(needs)</c>: only every job's <c>success</c> passes.
    /// </summary>
    [TestMethod]
    [DataRow("""{"test":{"result":"success"},"pack":{"result":"success"}}""", 0)]
    [DataRow("""{"test":{"result":"success"},"pack":{"result":"skipped"}}""", 1)]
    [DataRow("""{"test":{"result":"cancelled"},"pack":{"result":"success"}}""", 1)]
    [DataRow("""{"test":{"result":"failure"},"pack":{"result":"success"}}""", 1)]
    [DataRow("""{}""", 1)]
    public void TheCiGate_PassesOnlyWhenEveryJobSucceeded(string needs, int expected)
    {
        var gate   = Regex.Match(BuildWorkflowText(), @"(?ms)^  ci:\n.*?(?=^  \S|\z)").Value;
        var script = Regex.Match(gate, @"(?ms)^        run: \|\n(?<body>.*)").Groups["body"].Value;
        script = string.Join('\n', script.Split('\n').Select(line => line.Length >= 10 ? line[10..] : line.Trim()));
        Assert.IsTrue(script.Contains("NEEDS", StringComparison.Ordinal), "Could not read the CI gate's step.");

        var start = new System.Diagnostics.ProcessStartInfo("bash", ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["NEEDS"] = needs;
        start.Environment.Remove("GITHUB_STEP_SUMMARY");

        System.Diagnostics.Process process;
        try
        {
            process = System.Diagnostics.Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception exception) when (Environment.GetEnvironmentVariable("CI") != "true")
        {
            Assert.Inconclusive($"The CI gate's step needs bash: {exception.Message}");
            return;
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.AreEqual(expected, process.ExitCode, output);
        }
    }

    /// <summary>
    /// The integration legs run as a matrix (one check per PostgreSQL major), so the required
    /// "Integration (live PostgreSQL)" check is a gate job over them. It must run whatever the legs did
    /// (<c>if: always()</c>) and pass only on success: a gate that is skipped when a leg fails reports
    /// "skipped", which branch protection accepts as passed.
    /// </summary>
    [TestMethod]
    public void TheIntegrationGate_PassesOnlyWhenEveryLegPassed()
    {
        var gate = Regex.Match(BuildWorkflowText(), @"(?ms)^  integration:\n.*?(?=^  \S|\z)").Value;

        Assert.AreNotEqual(0, gate.Length, "Could not find the integration gate job in dotnet.yml.");
        StringAssert.Contains(gate, "name: Integration (live PostgreSQL)");
        StringAssert.Contains(gate, "needs: [ integration-legs ]");
        Assert.IsTrue(Regex.IsMatch(gate, @"(?m)^    if:\s*always\(\)\s*$"), "The integration gate does not run with if: always().");
        StringAssert.Contains(gate, "needs.integration-legs.result }}\" = success");
    }

    /// <summary>
    /// A tag publishes only after every lane of the .NET workflow has passed on the tagged commit
    /// (#342). The release workflow used to run the suite once, on PostgreSQL 16, and rely on the
    /// commit's pull request for PostgreSQL 18, the own-feed smoke test and the 10.x float legs.
    /// Nothing ties a tag to a commit whose pull request, or whose push run, was green.
    /// </summary>
    /// <remarks>
    /// Three parts, and each one alone leaves the release unguarded without an error: the .NET
    /// workflow must be callable, the release workflow must call it, and the job that packs must
    /// wait for the call.
    /// </remarks>
    [TestMethod]
    public void TheReleaseWorkflow_RunsEveryLaneBeforeItPacks()
    {
        Assert.IsNotNull(
            TriggerSettings(BuildWorkflowText(), "workflow_call"),
            "dotnet.yml has no workflow_call trigger, so the release workflow cannot run its lanes.");

        var caller = Regex.Match(
            ReleaseWorkflowText,
            @"(?ms)^  (?<job>[A-Za-z0-9_-]+):\n(?:(?!^  \S).)*?^    uses:\s*\./\.github/workflows/dotnet\.yml\s*$");

        Assert.IsTrue(caller.Success, "No job in release.yml uses ./.github/workflows/dotnet.yml.");

        var verifyJob = Regex.Match(ReleaseWorkflowText, @"(?ms)^  verify:.*?(?=^  \S)").Value;
        var needs     = Regex.Match(verifyJob, @"(?m)^    needs:\s*(?<jobs>.+?)\s*$").Groups["jobs"].Value;

        Assert.IsTrue(
            Regex.IsMatch(needs, $@"(^|[\[\s,]){Regex.Escape(caller.Groups["job"].Value)}($|[\]\s,])"),
            $"The verify job (needs: {(needs.Length == 0 ? "nothing" : needs)}) does not wait for "
          + $"'{caller.Groups["job"].Value}', the job that runs dotnet.yml. The packages would be packed "
          + "and offered for approval whatever the lanes did.");
    }

    /// <summary>
    /// The called .NET workflow must not share a concurrency group with the release run that calls it.
    /// </summary>
    /// <remarks>
    /// In a called workflow <c>github.workflow</c> is the caller's name, and GitHub compares group
    /// names without case. A group of <c>${{ github.workflow }}-${{ github.ref }}</c> in dotnet.yml
    /// is therefore <c>Release-&lt;ref&gt;</c> under the release workflow, the very group release.yml
    /// holds as <c>release-&lt;ref&gt;</c>: the called jobs queue behind their own caller and the run
    /// never ends. Both groups are evaluated here for the release workflow's name and one ref.
    /// </remarks>
    [TestMethod]
    public void TheCalledBuildWorkflow_NeverSharesTheReleaseWorkflowsConcurrencyGroup()
    {
        const string reference = "refs/tags/v1.2.3";

        var releaseName = Regex.Match(ReleaseWorkflowText, @"(?m)^name:\s*(?<name>.+?)\s*$").Groups["name"].Value;
        Assert.AreNotEqual(0, releaseName.Length, "release.yml has no name.");

        string GroupOf(string workflow, string file)
        {
            var group = Regex.Match(workflow, @"(?m)^concurrency:\s*\n(?:\s*#.*\n)*\s+group:\s*(?<group>.+?)\s*$").Groups["group"].Value;
            Assert.AreNotEqual(0, group.Length, $"{file} has no workflow-level concurrency group.");

            var evaluated = group.Replace("${{ github.workflow }}", releaseName, StringComparison.Ordinal)
                                 .Replace("${{ github.ref }}", reference, StringComparison.Ordinal);

            Assert.IsFalse(
                evaluated.Contains("${{", StringComparison.Ordinal),
                $"{file}'s concurrency group ({group}) uses an expression this test does not evaluate; teach it.");

            return evaluated;
        }

        var called  = GroupOf(BuildWorkflowText(), "dotnet.yml");
        var calling = GroupOf(ReleaseWorkflowText, "release.yml");

        Assert.IsFalse(
            string.Equals(called, calling, StringComparison.OrdinalIgnoreCase),
            $"Called from the release workflow, dotnet.yml's concurrency group is '{called}', and release.yml "
          + $"holds '{calling}'. GitHub compares group names without case, so the called jobs would wait for "
          + "the run that is waiting for them.");
    }

    /// <summary>
    /// The settings of one trigger under <c>on:</c>, comments removed: whatever follows its colon on
    /// the same line (a flow mapping such as <c>{ branches: [ main ] }</c>), and every following line
    /// that is blank or indented deeper than the key, up to the next key at the key's indentation or
    /// shallower. A line-anchored regex missed both the flow form and a block after a blank line
    /// (#237). <see langword="null"/> when the trigger isn't there.
    /// </summary>
    private static string? TriggerSettings(string workflow, string trigger)
    {
        var lines   = workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var keyLine = Array.FindIndex(lines, line => Regex.IsMatch(line, $@"^\s+{trigger}\s*:"));

        if (keyLine < 0) return null;

        static string Uncommented(string line) => Regex.Replace(line, @"(^|\s)#.*$", "");

        var indent   = lines[keyLine].Length - lines[keyLine].TrimStart().Length;
        var settings = new List<string> { Uncommented(lines[keyLine][(lines[keyLine].IndexOf(':') + 1)..]) };

        foreach (var line in lines.Skip(keyLine + 1))
        {
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;
            if (line.Length - line.TrimStart().Length <= indent) break;
            settings.Add(Uncommented(line));
        }

        return string.Join('\n', settings);
    }

    private static string BuildWorkflowText() =>
        File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, ".github", "workflows", "dotnet.yml"));

    /// <summary>
    /// The manual publish script was retired when the release workflow landed, deliberately
    /// leaving one publishing path. Two paths drift, and the one that drifts is the one that
    /// skips a check.
    /// </summary>
    [TestMethod]
    public void ThereIsExactlyOnePublishingPath()
    {
        var scriptsDirectory = new DirectoryInfo(Path.Combine(RepoLayout.Root.FullName, "scripts"));

        var publishScripts = scriptsDirectory.Exists
                                 ? scriptsDirectory.EnumerateFiles("*publish*", SearchOption.AllDirectories).ToList()
                                 : [];

        Assert.AreEqual(
            0, publishScripts.Count,
            $"Found a publishing script alongside the release workflow: "
          + $"{string.Join(", ", publishScripts.Select(file => file.Name))}. Publishing goes through "
          + "release.yml and Trusted Publishing; a second path holding an API key is the one that "
          + "will skip a check.");
    }

    /// <summary>
    /// The CycloneDX tool is restored with <c>dotnet tool restore</c> in both workflows, which
    /// silently does nothing without a manifest.
    /// </summary>
    [TestMethod]
    public void TheSbomTool_IsPinnedInAToolManifest()
    {
        var manifestPath = Path.Combine(RepoLayout.Root.FullName, ".config", "dotnet-tools.json");

        Assert.IsTrue(File.Exists(manifestPath), $"No tool manifest at {manifestPath}.");

        StringAssert.Contains(
            File.ReadAllText(manifestPath), "cyclonedx",
            "The tool manifest does not pin cyclonedx, but both workflows run `dotnet cyclonedx` "
          + "after `dotnet tool restore`.");
    }
}
