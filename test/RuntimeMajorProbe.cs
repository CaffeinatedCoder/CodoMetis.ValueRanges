using System.Reflection;

namespace CodoMetis.ValueRanges.RuntimeProbe;

/// <summary>
/// Compiled into a test project only when the build sets <c>ExpectRuntimeMajor</c>
/// (<c>test/Directory.Build.targets</c>), which also rolls the test host forward to the newest
/// installed runtime. It fails unless the tests really ran on that major, so a roll-forward that did
/// not reach the host tests .NET 10 a second time and fails here instead of passing (#324).
/// </summary>
[TestClass]
public sealed class RuntimeMajorProbe
{
    [TestMethod]
    public void TheTestHost_RunsOnTheExpectedRuntimeMajor()
    {
        var expected = typeof(RuntimeMajorProbe).Assembly
                                                .GetCustomAttributes<AssemblyMetadataAttribute>()
                                                .Single(a => a.Key == "ExpectRuntimeMajor").Value;

        Assert.AreEqual(expected, Environment.Version.Major.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"The tests ran on .NET {Environment.Version}, not on the major this build expects.");
    }
}
