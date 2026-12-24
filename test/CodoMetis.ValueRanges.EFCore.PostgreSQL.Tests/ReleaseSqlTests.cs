namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The conversions between <c>timestamp</c> and <c>timestamptz</c> (#1055) leave every other statement alone: its SQL is the last release's, byte for byte.
/// </summary>
/// <remarks>
/// <c>ReleaseSql.10.8.0.txt</c> is what the published package 10.8.0 writes for <see cref="ReleaseSqlQueries"/>, taken from <see cref="ReleaseSqlQueries.Written"/> in a project that
/// references it. A statement whose SQL is meant to change is not one of these: take it out, and say in the changelog what changed.
/// </remarks>
[TestClass]
public sealed class ReleaseSqlTests
{
    [TestMethod]
    public void AStatementThatBringsNoTwoKindsTogether_HasTheLastReleasesSql()
    {
        using var stream   = typeof(ReleaseSqlTests).Assembly.GetManifestResourceStream("ReleaseSql.10.8.0.txt")!;
        using var expected = new StreamReader(stream);
        Assert.AreEqual(expected.ReadToEnd().ReplaceLineEndings("\n"), ReleaseSqlQueries.Written().ReplaceLineEndings("\n"));
    }
}
