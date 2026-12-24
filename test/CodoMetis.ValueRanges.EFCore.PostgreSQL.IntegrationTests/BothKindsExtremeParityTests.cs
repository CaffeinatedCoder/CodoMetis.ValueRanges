using Microsoft.EntityFrameworkCore;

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
        await BothKinds.Ask(differences, $"session {session}", connectionString, session,
        [
            // A step past the first value from a column of a derived table, which has no type of its own.
            ("year of an hour after a DateTimeOffset bound's UtcDateTime, Distinct", q => q.Select(r => new { r.Id, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().OrderBy(x => x.Id).Select(x => x.V.AddHours(1).Year)),
            ("date of three hours after a DateTimeOffset bound's clock time", q => q.OrderBy(r => r.Id).Select(r => (r.Moments.LowerBound()!.Value.DateTime + TimeSpan.FromHours(3)).Date)),
            ("Kind of the clock time of the day after a chosen timestamptz(3)", q => q.Where(r => r.Id > 4).OrderBy(r => r.Id).Select(r => (r.Id > 5 ? r.Offset3 : r.Moments.LowerBound()!.Value).AddDays(1).DateTime).AsEnumerable().Select(clock => clock.Kind)),
            // A column a converter stores as a DateTime, whose mapping reads a DateTimeOffset.
            ("year of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().Year))
        ]);
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "the greatest of two columns, taken for UTC, in a document", r => r.Doc.At,
            r => DateTime.SpecifyKind(new[] { r.Ts, r.At }.Max(), DateTimeKind.Utc), r => r.Wall.LowerBound() != null);
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "a document's value, taken for UTC, in another document", r => r.Doc.At,
            r => DateTime.SpecifyKind(r.Note.At, DateTimeKind.Utc), r => r.Wall.LowerBound() != null);

        // The local time of a moment is written into a document as a clock time. With the offset of an early year in it the row would not load.
        await using var context = new BothContext(connectionString, session);
        await context.Rows.ExecuteUpdateAsync(set => set.SetProperty(r => r.Doc.Clock, r => r.Moments.LowerBound()!.Value.LocalDateTime));
        var loaded = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 5);
        if (loaded.Doc.Clock.Kind != DateTimeKind.Unspecified) differences.Add($"[session {session}] the local time of a DateTimeOffset bound was written with an offset: {loaded.Doc.Clock:o}");

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

}
