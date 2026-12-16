using System.ComponentModel;
using System.Diagnostics;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// <c>tools/verdict.sh</c> is how agent sessions build and test (#994): it owns the runs, takes a
/// machine-wide lock for containers and seed runs, and prints a verdict instead of the transcript.
/// These tests run the script itself against a fake <c>dotnet</c> on <c>PATH</c>, so they decide in
/// seconds what the script does with an exit code, a result file and a lock, and never start a build
/// or a container. They need <c>bash</c>; without it they are inconclusive locally and fail under
/// <c>CI=true</c>.
/// </summary>
[TestClass]
public sealed class VerdictScriptTests
{
    private static readonly string Script = Path.Combine(RepoLayout.Root.FullName, "tools", "verdict.sh");

    private static readonly string Hook = Path.Combine(RepoLayout.Root.FullName, "tools", "hooks", "bash-guard.sh");

    private static readonly string[] Subcommands = ["build", "test", "fast", "touched", "seeds", "full"];

    [TestMethod]
    public void TheScriptAndTheHookExist_AndAreExecutable()
    {
        foreach (var file in new[] { Script, Hook })
        {
            Assert.IsTrue(File.Exists(file), $"{file} is missing");
            Assert.IsTrue(File.ReadAllText(file).StartsWith("#!/usr/bin/env bash", StringComparison.Ordinal), $"{file} has no bash shebang");
            if (!OperatingSystem.IsWindows())
                Assert.IsTrue(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute), $"{file} is not executable (git update-index --chmod=+x)");
        }
    }

    [TestMethod]
    public void EverySubcommand_PrintsItsUsage_AndExitsZero()
    {
        foreach (var subcommand in Subcommands)
        {
            var run = Verdict([subcommand, "--help"], new Setup());
            Assert.AreEqual(0, run.Code, $"{subcommand} --help: {run.Output}");
            Assert.Contains($"tools/verdict.sh {subcommand}", run.Output, $"{subcommand} --help does not show its usage line");
        }
    }

    [TestMethod]
    public void NoSubcommand_OrAnUnknownOne_IsAUsageError()
    {
        Assert.AreEqual(2, Verdict([], new Setup()).Code);
        Assert.AreEqual(2, Verdict(["destroy"], new Setup()).Code);
    }

    [TestMethod]
    public void TheSubcommandsThatNeedAnArgument_RefuseWithoutOne_BeforeTakingTheLock()
    {
        foreach (var subcommand in new[] { "test", "touched", "seeds" })
        {
            var setup = new Setup();
            var run = Verdict([subcommand], setup);
            Assert.AreEqual(2, run.Code, $"{subcommand}: {run.Output}");
            Assert.IsFalse(Directory.Exists(setup.LockDir), $"{subcommand} took the lock for a usage error");
        }
    }

    [TestMethod]
    public void Seeds_TakeNamesNotOptions_AndNeverTheWholeSet()
    {
        var setup = new Setup();
        var run = Verdict(["seeds", "--all"], setup);

        Assert.AreEqual(2, run.Code, run.Output);
        Assert.IsFalse(Directory.Exists(setup.LockDir));
        Assert.IsFalse(File.Exists(setup.DotnetCalls), "dotnet was started for a refused seed run");
    }

    [TestMethod]
    public void Full_IsRefusedWithoutTheGateFlag_AndSaysWhy()
    {
        var setup = new Setup();
        var run = Verdict(["full"], setup);

        Assert.AreEqual(2, run.Code, run.Output);
        Assert.Contains("CI runs both", run.Output);
        Assert.IsFalse(File.Exists(setup.DotnetCalls), "dotnet was started for a refused full run");
    }

    [TestMethod]
    public void TouchedWithAnUnknownClass_IsAUsageError_NotARunThatRanNothing()
    {
        var setup = new Setup();
        var run = Verdict(["touched", "NoSuchIntegrationClassAnywhere"], setup);

        Assert.AreEqual(2, run.Code, run.Output);
        Assert.Contains("NoSuchIntegrationClassAnywhere", run.Output);
        Assert.IsFalse(File.Exists(setup.DotnetCalls));
    }

    [TestMethod]
    public void ABuild_ThatFails_PrintsTheErrorsByCode_AndExitsOne()
    {
        var setup = new Setup { Mode = "compile-error" };
        var run = Verdict(["build"], setup);

        Assert.AreEqual(1, run.Code, run.Output);
        Assert.Contains("BUILD FAILED", run.Output);
        Assert.Contains("CS0103", run.Output);
        Assert.AreEqual(1, run.Output.Split("CS0103").Length - 1, "the same code twice is one block: " + run.Output);
        Assert.IsLessThanOrEqualTo(15, run.Output.Split('\n').Length, run.Output);
    }

    [TestMethod]
    public void ABuild_ThatExitsNonZeroWithoutAnErrorLine_IsStillAFailure()
    {
        var run = Verdict(["build"], new Setup { Mode = "silent-failure" });

        Assert.AreEqual(1, run.Code, run.Output);
        Assert.Contains("BUILD FAILED", run.Output);
        Assert.DoesNotContain("BUILD OK", run.Output);
    }

    [TestMethod]
    public void ARun_PinsTheEnvironmentItDependsOn()
    {
        var setup = new Setup { Mode = "ok" };
        Verdict(["build"], setup);
        var seen = File.ReadAllText(setup.DotnetEnv);

        Assert.Contains("DOTNET_CLI_UI_LANGUAGE=en", seen);
        Assert.Contains("CI=true", seen);
    }

    [TestMethod]
    public void ATestRun_ThatExitsZeroWithoutAResultFile_IsNotAPass()
    {
        var run = Verdict(["test", "unit"], new Setup { Mode = "ok-no-results" });

        Assert.AreEqual(1, run.Code, run.Output);
        Assert.DoesNotContain("TESTS OK", run.Output);
        Assert.Contains("TESTS NONE", run.Output);
    }

    [TestMethod]
    public void ATestRun_ReadsItsCountsFromTheResultFile_NotFromTheConsole()
    {
        var run = Verdict(["test", "unit"], new Setup { Mode = "ok-with-results" });

        Assert.AreEqual(0, run.Code, run.Output);
        Assert.Contains("TESTS OK", run.Output);
        Assert.Contains("7 passed", run.Output);
    }

    [TestMethod]
    public void ATestRun_WithAFailure_NamesTheTest_AndTheFirstLinesOfItsMessage()
    {
        var run = Verdict(["test", "unit"], new Setup { Mode = "failing-results" });

        Assert.AreEqual(1, run.Code, run.Output);
        Assert.Contains("TESTS FAILED", run.Output);
        Assert.Contains("1 failed, 6 passed", run.Output);
        Assert.Contains("Contains_Finite", run.Output);
        Assert.Contains("Expected: 3", run.Output);
        Assert.DoesNotContain("StackTraceLine", run.Output);
    }

    [TestMethod]
    public void AnIntegrationRun_GetsTheWorkerArgument_TheImageOfItsPostgresMajor_AndTheLock()
    {
        var setup = new Setup { Mode = "ok-with-results" };
        var run = Verdict(["test", "integration", "--pg", "18", "--filter", "FullyQualifiedName~X"], setup);

        Assert.AreEqual(0, run.Code, run.Output);
        var calls = File.ReadAllText(setup.DotnetCalls);
        Assert.Contains("-- MSTest.Parallelize.Workers=4", calls);
        Assert.Contains("--filter FullyQualifiedName~X", calls);
        Assert.Contains("VALUERANGES_POSTGRES_IMAGE=postgres:18-alpine", File.ReadAllText(setup.DotnetEnv));
        Assert.IsTrue(File.Exists(setup.LockSeenByDotnet), "dotnet ran without the machine-wide lock");
    }

    [TestMethod]
    public void AUnitRun_TakesNoLock_AndGetsNoWorkerArgument()
    {
        var setup = new Setup { Mode = "ok-with-results" };
        Verdict(["test", "unit"], setup);

        Assert.IsFalse(File.Exists(setup.LockSeenByDotnet), "a run with no containers took the lock");
        Assert.DoesNotContain("MSTest.Parallelize.Workers", File.ReadAllText(setup.DotnetCalls));
    }

    [TestMethod]
    public void TheLock_IsReleased_WhenTheRunFails()
    {
        var setup = new Setup { Mode = "compile-error" };
        var run = Verdict(["test", "integration"], setup);

        Assert.AreEqual(1, run.Code, run.Output);
        Assert.IsTrue(File.Exists(setup.LockSeenByDotnet), "the run never held the lock, so this proves nothing");
        Assert.IsFalse(Directory.Exists(setup.LockDir), "the lock outlived the failed run");
    }

    [TestMethod]
    public void AWaiter_SaysWhomItWaitsFor_ThenGivesUpAfterItsTimeout_WithoutTouchingTheHoldersLock()
    {
        var setup = new Setup { Mode = "ok-with-results" };
        var started = Run("ps", ["-o", "lstart=", "-p", Environment.ProcessId.ToString()], new Setup()).Output.Trim();
        Directory.CreateDirectory(setup.LockDir);
        File.WriteAllText(Path.Combine(setup.LockDir, "pid"), Environment.ProcessId.ToString());
        File.WriteAllText(Path.Combine(setup.LockDir, "started"), started);
        File.WriteAllText(Path.Combine(setup.LockDir, "command"), "seeds some-seed");
        File.WriteAllText(Path.Combine(setup.LockDir, "worktree"), "/elsewhere");
        File.WriteAllText(Path.Combine(setup.LockDir, "since"), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

        var run = Verdict(["test", "integration"], setup, ("VERDICT_LOCK_TIMEOUT", "1"), ("VERDICT_LOCK_POLL", "1"));

        Assert.AreEqual(2, run.Code, run.Output);
        Assert.Contains($"waiting for pid {Environment.ProcessId}, seeds some-seed", run.Output);
        Assert.IsTrue(Directory.Exists(setup.LockDir), "the waiter removed a live holder's lock");
        Assert.IsFalse(File.Exists(setup.DotnetCalls), "dotnet started while another run held the lock");
    }

    [TestMethod]
    public void ALockWhoseHolderIsGone_IsTakenOver()
    {
        var setup = new Setup { Mode = "ok-with-results" };
        Directory.CreateDirectory(setup.LockDir);
        File.WriteAllText(Path.Combine(setup.LockDir, "pid"), "2147483646");
        File.WriteAllText(Path.Combine(setup.LockDir, "started"), "Mon Jan  1 00:00:00 2001");
        File.WriteAllText(Path.Combine(setup.LockDir, "command"), "seeds ghost");

        var run = Verdict(["test", "integration"], setup);

        Assert.AreEqual(0, run.Code, run.Output);
        Assert.Contains("removed a stale lock", run.Output);
        Assert.IsFalse(Directory.Exists(setup.LockDir));
    }

    [TestMethod]
    public void TheHook_IsOff_UntilTheSwitchIsThrown()
    {
        var off = RunHook("dotnet test", new Setup(), enabled: false);

        Assert.AreEqual(0, off.Code, "the hook binds before the maintainer switched it on: " + off.Output);
    }

    [TestMethod]
    public void TheHook_WhenOn_RefusesTheRawToolchain_AndPointsAtTheScript()
    {
        foreach (var raw in new[]
                 {
                     "dotnet build", "dotnet test test/X --filter A", "cd test && dotnet test | tail -5", "CI=true dotnet build -c Release",
                     "git status; dotnet msbuild", "dotnet run tools/oracles.cs seeds a-seed", "dotnet run tools/oracles.cs seeds"
                 })
        {
            var run = RunHook(raw, new Setup(), enabled: true);
            Assert.AreEqual(2, run.Code, $"'{raw}' was not refused: {run.Output}");
            Assert.Contains("tools/verdict.sh", run.Output);
        }
    }

    [TestMethod]
    public void TheHook_WhenOn_LeavesEverythingElseAlone()
    {
        foreach (var fine in new[]
                 {
                     "dotnet pack -c Release", "dotnet run tools/changelog.cs release 2026-01-01", "dotnet run tools/oracles.cs status",
                     "dotnet run tools/oracles.cs clones", "echo dotnet test", "tools/verdict.sh fast", "git log --oneline"
                 })
        {
            var run = RunHook(fine, new Setup(), enabled: true);
            Assert.AreEqual(0, run.Code, $"'{fine}' was refused: {run.Output}");
        }
    }

    [TestMethod]
    public void TheHook_IsRegisteredInTheProjectSettings()
    {
        var settings = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, ".claude", "settings.json"));

        Assert.Contains("PreToolUse", settings);
        Assert.Contains("tools/hooks/bash-guard.sh", settings);
    }

    [TestMethod]
    public void TheGuides_NameTheScript()
    {
        foreach (var guide in new[] { "AGENTS.md", Path.Combine("docs", "testing.md") })
            Assert.Contains("tools/verdict.sh", File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, guide)), $"{guide} does not tell agents about tools/verdict.sh");
    }

    // ---- harness -----------------------------------------------------------------------------------

    private sealed class Setup
    {
        internal string Mode { get; init; } = "ok";

        internal DirectoryInfo Dir { get; } = Directory.CreateTempSubdirectory("verdict-");

        internal string LockDir => Path.Combine(Dir.FullName, "lock");

        internal string DotnetCalls => Path.Combine(Dir.FullName, "dotnet-calls.txt");

        internal string DotnetEnv => Path.Combine(Dir.FullName, "dotnet-env.txt");

        internal string LockSeenByDotnet => Path.Combine(Dir.FullName, "lock-seen.txt");

        internal string Bin => Path.Combine(Dir.FullName, "bin");
    }

    private static (int Code, string Output) RunHook(string command, Setup setup, bool enabled)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new { tool_input = new { command } });
        var env = new List<(string, string)> { ("HOME", setup.Dir.FullName) };
        if (enabled) env.Add(("VALUERANGES_VERDICT_GUARD", "1"));
        return Run("bash", [Hook], setup, payload, [.. env]);
    }

    private static (int Code, string Output) Verdict(string[] args, Setup setup, params (string, string)[] extra)
    {
        Directory.CreateDirectory(setup.Bin);
        var fake = Path.Combine(setup.Bin, "dotnet");
        File.WriteAllText(fake, FakeDotnet);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var env = new List<(string, string)>
        {
            ("PATH", setup.Bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")),
            ("VALUERANGES_VERDICT_LOCK_DIR", setup.LockDir),
            ("VERDICT_STATE_DIR", Path.Combine(setup.Dir.FullName, "state")),
            ("FAKE_DOTNET_MODE", setup.Mode),
            ("FAKE_DOTNET_DIR", setup.Dir.FullName),
            ("FAKE_DOTNET_LOCK", setup.LockDir),
            ("DOCKER_HOST", "unix:///nonexistent")
        };
        env.AddRange(extra);
        return Run("bash", [Script, .. args], setup, null, [.. env]);
    }

    private static (int Code, string Output) Run(string file, string[] args, Setup setup, string? stdin = null, params (string, string)[] env)
    {
        ProcessStartInfo start;
        try
        {
            start = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin is not null, WorkingDirectory = RepoLayout.Root.FullName };
            foreach (var (name, value) in env) start.Environment[name] = value;
            using var probe = Process.Start(new ProcessStartInfo("bash", ["-c", "command -v jq >/dev/null"]));
            probe!.WaitForExit();
            if (probe.ExitCode != 0) throw new InvalidOperationException("jq is not installed.");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            if (Environment.GetEnvironmentVariable("CI") == "true") throw;
            Assert.Inconclusive($"tools/verdict.sh needs bash and jq: {exception.Message}");
            throw;
        }

        using var process = Process.Start(start)!;
        // The hook is off by default and then exits without reading its input, so the pipe can be closed before this writes
        // (#1004). What the process did is in its exit code and output either way.
        if (stdin is not null)
        {
            try { process.StandardInput.Write(stdin); process.StandardInput.Close(); }
            catch (IOException) { }
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) { process.Kill(true); Assert.Fail($"{file} did not finish in two minutes"); }
        return (process.ExitCode, output.Result + error.Result);
    }

    // Stands in for the dotnet CLI. What it does is chosen by FAKE_DOTNET_MODE; it records its
    // arguments and the environment it was given, and whether the machine-wide lock was held when it ran.
    private const string FakeDotnet = """
        #!/usr/bin/env bash
        echo "$*" >> "$FAKE_DOTNET_DIR/dotnet-calls.txt"
        env > "$FAKE_DOTNET_DIR/dotnet-env.txt"
        [ -d "$FAKE_DOTNET_LOCK" ] && : > "$FAKE_DOTNET_DIR/lock-seen.txt"
        trx=""
        for a in "$@"; do case $a in trx\;LogFileName=*) trx=${a#trx;LogFileName=} ;; esac; done
        case $FAKE_DOTNET_MODE in
          compile-error)
            echo "/r/src/A.cs(3,4): error CS0103: The name 'x' does not exist in the current context [/r/src/A.csproj]"
            echo "/r/src/B.cs(9,1): error CS0103: The name 'x' does not exist in the current context [/r/src/B.csproj]"
            echo "/r/src/A.cs(3,4): error CS0103: The name 'x' does not exist in the current context [/r/src/A.csproj]"
            exit 1 ;;
          silent-failure) echo "something went wrong"; exit 1 ;;
          ok-no-results) echo "Build succeeded."; exit 0 ;;
          ok-with-results|failing-results)
            case "$1" in build) echo "Build succeeded."; exit 0 ;; esac
            failed=0; [ "$FAKE_DOTNET_MODE" = failing-results ] && failed=1
            {
              echo '<TestRun><Results>'
              if [ $failed = 1 ]; then
                echo '<UnitTestResult testName="Contains_Finite" outcome="Failed">'
                echo '<Output><ErrorInfo>'
                echo '<Message>Assert.AreEqual failed.'
                echo 'Expected: 3, Actual: 4</Message>'
                echo '<StackTrace>StackTraceLine at X</StackTrace></ErrorInfo></Output></UnitTestResult>'
              fi
              echo '</Results><ResultSummary outcome="Completed"><Counters total="7" executed="7" passed="'$((7 - failed))'" failed="'$failed'" notExecuted="0" /></ResultSummary></TestRun>'
            } > "$trx"
            [ $failed = 1 ] && exit 1
            exit 0 ;;
          *) echo "Build succeeded."; exit 0 ;;
        esac
        """;
}
