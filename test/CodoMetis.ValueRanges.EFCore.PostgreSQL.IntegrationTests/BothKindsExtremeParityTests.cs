using System.Collections;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A column's first and last value beside a bound, which PostgreSQL stores as infinities (#1055): a member of <c>test ? column : bound</c>, and a
/// clock time taken for UTC and written into a JSON document, whose text in a session of an early year has an offset with seconds that .NET reads as none.
/// </summary>
[TestClass]
public sealed class BothKindsExtremeParityTests
{
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> Questions() =>
    [
        // A step past the first value from a column of a derived table, which has no type of its own.
        ("year of an hour after a DateTimeOffset bound's UtcDateTime, Distinct", q => q.Select(r => new { r.Id, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().OrderBy(x => x.Id).Select(x => x.V.AddHours(1).Year)),
        ("date of three hours after a DateTimeOffset bound's clock time", q => q.OrderBy(r => r.Id).Select(r => (r.Moments.LowerBound()!.Value.DateTime + TimeSpan.FromHours(3)).Date)),
        // Npgsql reads an infinity as the first or the last value of no kind.
        ("offset of a DateTimeOffset bound's UtcDateTime", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)r.Moments.LowerBound()!.Value.UtcDateTime).Offset)),
        ("Kind of a DateTimeOffset bound's UtcDateTime", q => q.OrderBy(r => r.Id).Select(r => r.Moments.LowerBound()!.Value.UtcDateTime.AddDays(0).Kind)),
        ("year of value or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 2 ? r.At : r.Wall.LowerBound()!.Value).Year)),
        ("month of bound or value", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 3 ? r.Wall.LowerBound()!.Value : r.At).Month)),
        ("a day before timestamptz(3) or bound == a day before the bound", q => q.Where(r => r.Id > 4 && (r.Id > 5 ? r.At3 : r.Wall.LowerBound()!.Value).AddDays(-1) == r.Wall.LowerBound()!.Value.AddDays(-1)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("year of value or bound, asked", q => q.Where(r => (r.Id > 2 ? r.At : r.Wall.LowerBound()!.Value).Year == 9999).OrderBy(r => r.Id).Select(r => r.Id))
    ];

    [TestMethod]
    [DataRow("UTC")]
    [DataRow("Europe/Berlin")]
    [DataRow("America/New_York")]
    public async Task TheFirstAndTheLastValue_AnswerAsMemory_AndADocumentLoads(string session)
    {
        ContainerLifecycle.RequireServer();
        var differences      = new List<string>();
        var connectionString = await BothKinds.Seeded(ContainerLifecycle.ServerConnectionString!, "both_kinds_extremes_" + session.ToLowerInvariant().Replace('/', '_'), BothKinds.Extremes());
        await BothKinds.Ask(differences, $"session {session}", connectionString, session, Questions());
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "the greatest of two columns, taken for UTC, in a document", r => r.Doc.At,
            r => DateTime.SpecifyKind(new[] { r.Ts, r.At }.Max(), DateTimeKind.Utc), r => r.Wall.LowerBound() != null);
        await BothKinds.Set(differences, $"session {session}", connectionString, session, "a document's value, taken for UTC, in another document", r => r.Doc.At,
            r => DateTime.SpecifyKind(r.Note.At, DateTimeKind.Utc), r => r.Wall.LowerBound() != null);
        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>The bound's mapping reads a <see cref="DateTime"/>, where the value is a <see cref="DateTimeOffset"/>: its first and last values are written as the bound's.</summary>
    [TestMethod]
    public async Task TheOffsetOfABoundOrUtcDateTime_HasAYearAndAClockTime()
    {
        ContainerLifecycle.RequireServer();
        var differences      = new List<string>();
        var connectionString = await BothKinds.Seeded(ContainerLifecycle.ServerConnectionString!, "both_kinds_offset", BothKinds.Rows());
        await BothKinds.Ask(differences, "session UTC", connectionString, "UTC",
        [
            ("year", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Offset.UtcDateTime)).Year)),
            ("clock time", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Offset.UtcDateTime)).DateTime)),
            ("year of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().Year))
        ]);
        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }
}
