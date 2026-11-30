using System.Globalization;
using System.Text.RegularExpressions;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The oldest PostgreSQL this line supports is stated in four places, and they agree (#152): this
/// line's row of SECURITY.md (what a consumer is promised), the integration tests' default image and
/// their floor check (what a local run tests), and the lowest leg of dotnet.yml's integration matrix
/// (what CI tests).
/// </summary>
/// <remarks>
/// A floor raised in SECURITY.md alone would promise a server nothing runs against; one lowered in the
/// matrix alone would test a server below the floor check, and every test there would fail on
/// <c>BelowFloor</c> rather than say why. Since the two lines can have different floors, the row read
/// is the one of the major in <c>Directory.Build.props</c>.
/// </remarks>
[TestClass]
public sealed class PostgresFloorConventionTests
{
    [TestMethod]
    public void TheFloor_IsTheSameInTheDocsTheTestsAndCi()
    {
        var major = RepoLayout.ShippedVersion.Split('.')[0];

        var security = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, "SECURITY.md"));
        var promised = Regex.Match(security, $@"^- \*\*{major}\.x\*\*[^\n]*?PostgreSQL (?<floor>\d+)\+", RegexOptions.Multiline);
        Assert.IsTrue(promised.Success, $"SECURITY.md has no '- **{major}.x**' line naming 'PostgreSQL N+'.");

        var server  = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, "test", "CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests", "PostgresServer.cs"));
        var image   = Regex.Match(server, @"DefaultImage\s*=\s*""postgres:(?<floor>\d+)-");
        var check   = Regex.Match(server, @"FloorVersionNum\s*=\s*(?<num>\d+)0000;");
        Assert.IsTrue(image.Success && check.Success, "PostgresServer.cs no longer declares DefaultImage = \"postgres:N-…\" and FloorVersionNum = N0000.");

        var workflow = File.ReadAllText(Path.Combine(RepoLayout.Root.FullName, ".github", "workflows", "dotnet.yml"));
        var matrix   = Regex.Match(workflow, @"^\s*postgres:\s*\[(?<legs>[^\]]+)\]", RegexOptions.Multiline);
        Assert.IsTrue(matrix.Success, "dotnet.yml has no 'postgres: [ … ]' matrix.");
        var lowest = matrix.Groups["legs"].Value.Split(',', StringSplitOptions.TrimEntries).Select(leg => int.Parse(leg, CultureInfo.InvariantCulture)).Min();

        var stated = new Dictionary<string, int>
        {
            [$"SECURITY.md ({major}.x)"]             = int.Parse(promised.Groups["floor"].Value, CultureInfo.InvariantCulture),
            ["PostgresServer.DefaultImage"]        = int.Parse(image.Groups["floor"].Value, CultureInfo.InvariantCulture),
            ["PostgresServer.FloorVersionNum"]     = int.Parse(check.Groups["num"].Value, CultureInfo.InvariantCulture),
            ["dotnet.yml's lowest integration leg"] = lowest,
        };

        Assert.AreEqual(
            1, stated.Values.Distinct().Count(),
            "The PostgreSQL floor disagrees: " + string.Join(", ", stated.Select(entry => $"{entry.Key} says {entry.Value}")));
    }
}
