
namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A column's first and last value beside a bound, which PostgreSQL stores as infinities (#1139): a member of <c>test ? column : bound</c>, and a
/// clock time taken for UTC and written into a JSON document, whose text in a session of an early year has an offset with seconds that .NET reads as none.
/// </summary>
[TestClass]
public sealed class BothKindsExtremeParityTests
{

    [TestMethod]
    [DataRow("UTC")]
    [DataRow("Europe/Berlin")]
    [DataRow("America/New_York")]
    public async Task TheFirstAndTheLastValue_AnswerAsMemory_AndADocumentLoads(string session)
    {
        ContainerLifecycle.RequireServer();
        var differences      = new List<string>();
        var connectionString = await BothKinds.Seeded(ContainerLifecycle.ServerConnectionString!, "both_kinds_extremes_" + session.ToLowerInvariant().Replace('/', '_'), BothKinds.Extremes());
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "the greatest of two columns, taken for UTC, in a document", r => r.Doc.At,
            r => DateTime.SpecifyKind(new[] { r.Ts, r.At }.Max(), DateTimeKind.Utc), r => r.Wall.LowerBound() != null);
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "a document's value, taken for UTC, in another document", r => r.Doc.At,
            r => DateTime.SpecifyKind(r.Note.At, DateTimeKind.Utc), r => r.Wall.LowerBound() != null);
        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

}
