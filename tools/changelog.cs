#!/usr/bin/env dotnet
#:property PublishAot=false
// The release step for changelog fragments (#525, CONTRIBUTING.md#changelog). Never run in CI;
// ChangelogConventionTests and ChangelogFragmentTests join the fragments in memory on every run.
//
//   dotnet run tools/changelog.cs preview              print each changelog's section for the Version
//                                                      in Directory.Build.props, fragments joined in
//   dotnet run tools/changelog.cs release yyyy-mm-dd   join changes/*.md into that section of the root
//                                                      changelog and each package's, date the six
//                                                      headings, and delete the fragments
//
// The joiner is tools/lib/ChangelogFragments.cs, compiled in through tools/Directory.Build.props and
// linked into the conventions tests, so the release step writes what the tests checked.

using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.Changelog;

var root    = FindRoot();
var props   = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
var version = Regex.Match(props, @"<Version>\s*([^<\s]+)\s*</Version>").Groups[1].Value;

var changelogs = new SortedDictionary<string, string>(StringComparer.Ordinal) { [ChangelogFragments.Root] = "CHANGELOG.md" };
foreach (var project in Directory.GetDirectories(Path.Combine(root, "src")).Order(StringComparer.Ordinal))
{
    var id = Path.GetFileName(project);
    if (File.Exists(Path.Combine(project, id + ".csproj")) && File.Exists(Path.Combine(project, "CHANGELOG.md")))
        changelogs[ChangelogFragments.PackageKey(id)] = $"src/{id}/CHANGELOG.md";
}

switch (args)
{
    case ["preview"]:
    {
        var errors    = new List<string>();
        var fragments = ChangelogFragments.Read(root, [.. changelogs.Keys.Where(key => key != ChangelogFragments.Root)], errors);
        Console.WriteLine($"{fragments.Count} fragment(s) for {version}");
        foreach (var (target, path) in changelogs)
        {
            var joined  = ChangelogFragments.Assemble(path, File.ReadAllText(Path.Combine(root, path)), version, target, fragments, null, errors);
            var start   = joined.ToList().FindIndex(line => line.Text.StartsWith($"## [{version}]", StringComparison.Ordinal));
            if (start < 0) continue;
            Console.WriteLine($"==> {path}");
            foreach (var line in joined.Skip(start).TakeWhile((line, index) => index == 0 || !line.Text.StartsWith("## ", StringComparison.Ordinal)))
                Console.WriteLine(line.Text);
        }
        return Report(errors);
    }
    case ["release", var date] when Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$"):
    {
        var errors = ChangelogFragments.Release(root, changelogs, version, date, write: true);
        if (errors.Count == 0)
            Console.WriteLine($"Joined the fragments into [{version}] of {changelogs.Count} changelogs, dated {date}, and deleted them. Run the conventions tests, then commit.");
        return Report(errors);
    }
    default:
        Console.Error.WriteLine("usage: dotnet run tools/changelog.cs preview | release yyyy-mm-dd");
        return 2;
}

static int Report(IReadOnlyList<string> errors)
{
    foreach (var error in errors) Console.Error.WriteLine("error: " + error);
    return errors.Count == 0 ? 0 : 1;
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "CodoMetis.ValueRanges.slnx"))) return dir.FullName;
    throw new InvalidOperationException("Run from inside the repository: no CodoMetis.ValueRanges.slnx above the current directory.");
}
