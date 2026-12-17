using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The shapes of query that the parts kept in memory (#1081) must follow, or leave alone, found by the review of PR #1102:
/// each answers as memory does, in a process whose time zone (America/New_York) is not the session's (UTC).
/// </summary>
/// <remarks>
/// <see cref="DatePartReleaseParityTests"/> holds the same against 10.7.0 cell by cell; these name the shapes, so that a
/// failure says which one broke.
/// </remarks>
// It sets the process's time zone, which every test of the process reads.
[TestClass]
[DoNotParallelize]
public sealed class DatePartInMemoryShapeTests
{
    private const string ProcessZone = "America/New_York";

    private static readonly DateTime Cut = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A set operation over a plain column with an operator on its value: no bound in the query, so it is left as it is.</summary>
    [TestMethod]
    public void ASetOperation_OverAPlainColumn_WithAnOperator_AnswersAsMemory() => InProcessZone(db =>
    {
        // Ordinary rows: Npgsql's own answers at the extremes are not this library's to judge.
        var rows = db.Rows.AsNoTracking().Where(r => r.Kind == 0 || r.Kind == 1).OrderBy(r => r.Kind).ToList();

        var concat = db.Rows.Where(r => r.Kind == 0).Concat(db.Rows.Where(r => r.Kind == 1)).Select(r => (r.PT!.Value - TimeSpan.FromHours(1)).TimeOfDay).ToList();
        CollectionAssert.AreEquivalent(rows.Select(r => (r.PT!.Value - TimeSpan.FromHours(1)).TimeOfDay).ToList(), concat);

        var union = db.Rows.Where(r => r.Kind == 0).Union(db.Rows.Where(r => r.Kind == 1)).OrderBy(r => (r.PT!.Value + TimeSpan.FromHours(1)).ToLocalTime()).Select(r => r.Kind).ToList();
        CollectionAssert.AreEqual(rows.OrderBy(r => (r.PT!.Value + TimeSpan.FromHours(1)).ToLocalTime()).Select(r => r.Kind).ToList(), union);

        var filtered = db.Rows.Where(r => r.Kind == 0).Union(db.Rows.Where(r => r.Kind == 1)).Where(r => (r.PT!.Value + TimeSpan.FromHours(1)).ToUniversalTime() > Cut).Select(r => r.Kind).ToList();
        Assert.HasCount(2, filtered);

        var nine = new LocalTime(9, 0);
        var dates = db.Rows.Where(r => r.Kind == 0).Select(r => new RP<LocalDate?> { Id = r.Kind, V = r.PLD })
                      .Concat(db.Rows.Where(r => r.Kind == 1).Select(r => new RP<LocalDate?> { Id = r.Kind, V = r.PLD }))
                      .Select(x => (x.V!.Value - Period.FromDays(1)).At(nine)).ToList();
        CollectionAssert.AreEquivalent(rows.Select(r => (r.PLD!.Value - Period.FromDays(1)).At(nine)).ToList(), dates);
    });

    /// <summary>A query that reads no bound is left as it is: a plain column's text is Npgsql's SQL, as without this package.</summary>
    [TestMethod]
    public void AQueryThatReadsNoBound_KeepsNpgsqlsSql() => InProcessZone(db =>
    {
        var sql = db.Rows.Where(r => r.Kind == 0).Concat(db.Rows.Where(r => r.Kind == 1)).Select(r => r.PT!.Value.ToString()).ToQueryString();
        StringAssert.Contains(sql, "::text", "the text of a plain column is no longer Npgsql's SQL:\n" + sql);
        var zone = db.Rows.Select(r => r.PT!.Value.Date.ToUniversalTime()).ToQueryString();
        StringAssert.Contains(zone, "::timestamptz", "the change of zone of a plain column is no longer Npgsql's SQL:\n" + zone);
    });

    /// <summary>The key of a GroupBy on a bound is the bound: its parts kept in memory are kept in memory there too.</summary>
    [TestMethod]
    public void AGroupByKey_OnABound_AnswersAsMemory() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).ToList();
        var jan1 = new LocalDate(2026, 1, 1);

        CollectionAssert.AreEquivalent(
            rows.Select(r => r.Call.UpperBound()).Distinct().Select(b => b!.Value.ToString()).ToList(),
            db.Rows.Where(r => r.Bounded).GroupBy(r => r.Call.UpperBound()).Select(g => g.Key!.Value.ToString()).ToList(), "ToString() of the key");
        CollectionAssert.AreEquivalent(
            rows.Select(r => r.Call.UpperBound()).Distinct().Select(b => b!.Value.Date.ToLocalTime()).ToList(),
            db.Rows.Where(r => r.Bounded).GroupBy(r => r.Call.UpperBound()).Select(g => g.Key!.Value.Date.ToLocalTime()).ToList(), "Date.ToLocalTime() of the key");
        CollectionAssert.AreEquivalent(
            rows.Select(r => r.NCall.UpperBound()).Distinct().Select(b => b!.Value.Date - jan1).ToList(),
            db.Rows.Where(r => r.Bounded).GroupBy(r => r.NCall.UpperBound()).Select(g => g.Key!.Value.Date - jan1).ToList(), "Date - LocalDate of the key");
        CollectionAssert.AreEquivalent(
            rows.Select(r => r.NCall.UpperBound()).Distinct().Select(b => b!.Value.Date + LocalTime.Noon).ToList(),
            db.Rows.Where(r => r.Bounded).GroupBy(r => r.NCall.UpperBound()).Select(g => g.Key!.Value.Date + LocalTime.Noon).ToList(), "Date + LocalTime of the key");
    });

    /// <summary>DateTimeOffset.LocalDateTime of a bound is a change of zone: no arm built in the process's zone misorders its last value.</summary>
    [TestMethod]
    public void LocalDateTime_OfADateTimeOffsetBound_OrdersAsMemory() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).ToList();
        CollectionAssert.AreEqual(
            rows.OrderBy(r => r.Inst.UpperBound()!.Value.LocalDateTime).ThenBy(r => r.Kind).Select(r => r.Kind).ToList(),
            db.Rows.Where(r => r.Bounded).OrderBy(r => r.Inst.UpperBound()!.Value.LocalDateTime).ThenBy(r => r.Kind).Select(r => r.Kind).ToList());
    });

    /// <summary>A nullable final Select of a part kept in memory reads the row whose bound is NULL as NULL.</summary>
    [TestMethod]
    public void ANullableTimeOfDay_OfABound_ReadsNullWhereTheBoundIs() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().OrderBy(r => r.Kind).ToList();
        CollectionAssert.AreEqual(
            rows.Select(r => r.Call.UpperBound() == null ? null : (TimeSpan?)r.Call.UpperBound()!.Value.Date.TimeOfDay).ToList(),
            db.Rows.OrderBy(r => r.Kind).Select(r => r.Call.UpperBound() == null ? null : (TimeSpan?)r.Call.UpperBound()!.Value.Date.TimeOfDay).ToList(), "Date.TimeOfDay");
        CollectionAssert.AreEqual(
            rows.Select(r => r.Call.UpperBound() == null ? null : (TimeSpan?)r.Call.UpperBound()!.Value.TimeOfDay).ToList(),
            db.Rows.OrderBy(r => r.Kind).Select(r => r.Call.UpperBound() == null ? null : (TimeSpan?)r.Call.UpperBound()!.Value.TimeOfDay).ToList(), "TimeOfDay");
        Assert.IsTrue(rows.Any(r => r.Call.UpperBound() is null), "no row has an unbounded end");
    });

    /// <summary>
    /// A part inside a subquery or a group's aggregate of the final Select is written in SQL, where EF Core cannot call it in
    /// memory: it answers as memory does, as in 10.7.0, and is not refused (third review of PR #1102).
    /// </summary>
    [TestMethod]
    public void APart_InASubqueryOrAnAggregate_OfTheFinalSelect_AnswersAsMemory() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
        var nine = new LocalTime(9, 0);
        var noon = TimeSpan.FromHours(12);
        var v    = rows[0].NStay.UpperBound()!.Value.At(nine);
        var vI   = rows[0].NInst.UpperBound()!.Value.InUtc().Date.At(nine);

        CollectionAssert.AreEqual(
            rows.Select(e => rows.Count(x => x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(),
            db.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind).Select(e => db.Rows.Where(r => r.Bounded).Count(x => x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(), "Count of At(time) in a subquery");
        CollectionAssert.AreEqual(
            rows.Select(e => rows.Count(x => x.NInst.UpperBound()!.Value.InUtc().Date.At(nine) == vI)).ToList(),
            db.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind).Select(e => db.Rows.Where(r => r.Bounded).Count(x => x.NInst.UpperBound()!.Value.InUtc().Date.At(nine) == vI)).ToList(), "Count of InUtc().Date.At(time) in a subquery");
        CollectionAssert.AreEqual(
            rows.Select(e => rows.Any(x => x.Kind == e.Kind && x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(),
            db.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind).Select(e => db.Rows.Any(x => x.Bounded && x.Kind == e.Kind && x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(), "Any of At(time) in a subquery");
        CollectionAssert.AreEqual(
            rows.GroupBy(e => e.Kind % 2).OrderBy(g => g.Key).Select(g => g.Count(x => x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(),
            db.Rows.Where(r => r.Bounded).GroupBy(e => e.Kind % 2).OrderBy(g => g.Key).Select(g => g.Count(x => x.NStay.UpperBound()!.Value.At(nine) == v)).ToList(), "Count of At(time) over a group");

        // Ordinary rows: at its first and last values the SQL of these parts is not memory's answer, which is why a final Select keeps them in memory.
        var plain = rows.Where(r => r.Kind == 0 || r.Kind == 1).ToList();
        CollectionAssert.AreEqual(
            plain.GroupBy(e => e.Kind % 2).OrderBy(g => g.Key).Select(g => g.Max(x => x.NStay.UpperBound()!.Value.At(nine))).ToList(),
            db.Rows.Where(r => r.Kind == 0 || r.Kind == 1).GroupBy(e => e.Kind % 2).OrderBy(g => g.Key).Select(g => g.Max(x => x.NStay.UpperBound()!.Value.At(nine))).ToList(), "Max of At(time) over a group");
        CollectionAssert.AreEqual(
            plain.Select(e => plain.Count(x => x.Call.UpperBound()!.Value.TimeOfDay == noon)).ToList(),
            db.Rows.Where(r => r.Kind == 0 || r.Kind == 1).OrderBy(r => r.Kind).Select(e => db.Rows.Where(r => r.Kind == 0 || r.Kind == 1).Count(x => x.Call.UpperBound()!.Value.TimeOfDay == noon)).ToList(), "Count of TimeOfDay in a subquery");
    });

    /// <summary>The selector of a collection the final Select projects is computed on the client, as the final one is: its parts stay in memory.</summary>
    [TestMethod]
    public void APart_InACollectionTheFinalSelectProjects_AnswersAsMemory() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
        var asked = db.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind)
                      .Select(e => new { e.Kind, Local = db.Rows.Where(x => x.Bounded && x.Kind == e.Kind).Select(x => x.Call.UpperBound()!.Value.Date.ToLocalTime()).ToList() }).ToList();
        CollectionAssert.AreEqual(
            rows.Select(e => e.Call.UpperBound()!.Value.Date.ToLocalTime()).ToList(),
            asked.SelectMany(a => a.Local).ToList(), "Date.ToLocalTime() in a projected collection");
    });

    /// <summary>
    /// The selector of a single row or a set the final Select projects is computed on the client, as a list's is: its parts stay
    /// in memory, as in 10.7.0 (fourth review of PR #1102).
    /// </summary>
    [TestMethod]
    public void APart_InASingleRowTheFinalSelectProjects_AnswersAsMemory() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
        var source = db.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind);

        CollectionAssert.AreEqual(
            rows.Select(e => e.Call.UpperBound()!.Value.ToString()).ToList(),
            source.Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.Call.UpperBound()!.Value.ToString()).FirstOrDefault()).ToList(), "ToString() through FirstOrDefault()");
        CollectionAssert.AreEqual(
            rows.Select(e => e.Call.Clamp(DateTime.MaxValue)!.Value.TimeOfDay).ToList(),
            source.Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.Call.Clamp(DateTime.MaxValue)!.Value.TimeOfDay).First()).ToList(), "TimeOfDay through First()");
        CollectionAssert.AreEqual(
            rows.Select(e => e.Call.UpperBound()!.Value.Date.ToUniversalTime()).ToList(),
            source.Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.Call.UpperBound()!.Value.Date.ToUniversalTime()).Single()).ToList(), "Date.ToUniversalTime() through Single()");
        CollectionAssert.AreEqual(
            rows.Select(e => e.Call.UpperBound()!.Value.ToString()).ToList(),
            source.Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.Call.UpperBound()!.Value.ToString()).ToHashSet()).ToList().Select(set => set.Single()).ToList(), "ToString() through ToHashSet()");
    });

    /// <summary>
    /// An operand of an operator inside the final Select that is no lambda, the second side of a set operation or the item of a
    /// Contains, is written in SQL with its operator: it answers as memory does, as in 10.7.0, and is not refused (fourth review
    /// of PR #1102).
    /// </summary>
    [TestMethod]
    public void APart_InAnOperand_OfAnOperatorInTheFinalSelect_AnswersAsMemory() => InProcessZone(db =>
    {
        // Ordinary rows: the SQL of At(time) is memory's answer there.
        var rows = db.Rows.AsNoTracking().Where(r => r.Kind == 0 || r.Kind == 1).OrderBy(r => r.Kind).ToList();
        var nine = new LocalTime(9, 0);
        var source = db.Rows.Where(r => r.Kind == 0 || r.Kind == 1);

        CollectionAssert.AreEqual(
            rows.Select(e => rows.Where(x => x.Id == e.Id).Select(x => x.NStay.UpperBound()!.Value.At(nine)).Union(rows.Where(x => x.Id == e.Id).Select(x => x.NStay.LowerBound()!.Value.At(nine))).Count()).ToList(),
            source.OrderBy(r => r.Kind).Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.NStay.UpperBound()!.Value.At(nine)).Union(db.Rows.Where(x => x.Id == e.Id).Select(x => x.NStay.LowerBound()!.Value.At(nine))).Count()).ToList(),
            "At(time) on the second side of a Union");
        CollectionAssert.AreEqual(
            rows.Select(e => rows.Where(x => x.Id == e.Id).Select(x => x.NStay.UpperBound()!.Value.At(nine)).Intersect(rows.Select(x => x.NStay.UpperBound()!.Value.At(nine))).Count()).ToList(),
            source.OrderBy(r => r.Kind).Select(e => db.Rows.Where(x => x.Id == e.Id).Select(x => x.NStay.UpperBound()!.Value.At(nine)).Intersect(source.Select(x => x.NStay.UpperBound()!.Value.At(nine))).Count()).ToList(),
            "At(time) on the second side of an Intersect");
        CollectionAssert.AreEqual(
            rows.Select(e => rows.Select(x => x.NStay.UpperBound()!.Value.At(nine)).Contains(e.NStay.UpperBound()!.Value.At(nine))).ToList(),
            source.OrderBy(r => r.Kind).Select(e => source.Select(x => x.NStay.UpperBound()!.Value.At(nine)).Contains(e.NStay.UpperBound()!.Value.At(nine))).ToList(),
            "At(time) as the item of a Contains");
    });

    /// <summary>
    /// A part read through an outer join answers NULL for the row the join does not match, as in 10.7.0: EF Core removes the null
    /// test the query writes around it, so the part itself is asked of a NULL (fifth review of PR #1102).
    /// </summary>
    [TestMethod]
    public void APart_ReadThroughAnOuterJoin_IsNullWhereTheJoinHasNoRow() => InProcessZone(db =>
    {
        var rows = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();

        var memory = (from a in rows
                      join b in rows.Select(b => new RP<string> { Id = b.Kind, V = b.Call.UpperBound()!.Value.ToString() }) on a.Kind equals b.Id + 1 into matched
                      from b in matched.DefaultIfEmpty()
                      orderby a.Kind
                      select b == null ? null : b.V).ToList();
        var asked = (from a in db.Rows.Where(r => r.Bounded)
                     join b in db.Rows.Where(r => r.Bounded).Select(b => new RP<string> { Id = b.Kind, V = b.Call.UpperBound()!.Value.ToString() }) on a.Kind equals b.Id + 1 into matched
                     from b in matched.DefaultIfEmpty()
                     orderby a.Kind
                     select b == null ? null : b.V).ToList();

        CollectionAssert.AreEqual(memory, asked);
        Assert.IsTrue(memory.Any(text => text is null), "no row is left without a match");
    });

    /// <summary>
    /// The shapes docs/migration.md names as running in SQL, where 10.x computed the part in memory: the result selector of a
    /// GroupBy and a Select followed by DefaultIfEmpty(). The text is PostgreSQL's and the change of zone the session's (#1104).
    /// When one of these starts to answer as memory does, the guide's section goes with it.
    /// </summary>
    [TestMethod]
    public void APart_InANestedProjection_RunsAsSql_AsTheMigrationGuideSays() => InProcessZone(db =>
    {
        // Ordinary rows, whose bound has no fraction of a second.
        var rows = db.Rows.AsNoTracking().Where(r => r.Kind == 0 || r.Kind == 1).OrderBy(r => r.Kind).ToList();
        var source = db.Rows.Where(r => r.Kind == 0 || r.Kind == 1);

        // The last Select itself computes both in memory.
        CollectionAssert.AreEquivalent(rows.Select(r => r.Call.UpperBound()!.Value.ToString()).ToList(), source.Select(r => r.Call.UpperBound()!.Value.ToString()).ToList(), "ToString() in the last Select");
        CollectionAssert.AreEquivalent(
            rows.Select(r => r.Call.UpperBound()!.Value.Date.ToUniversalTime()).ToList(), source.Select(r => r.Call.UpperBound()!.Value.Date.ToUniversalTime()).ToList(),
            "Date.ToUniversalTime() in the last Select");

        CollectionAssert.AreEquivalent(
            rows.Select(r => r.Call.UpperBound()!.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).ToList(),
            source.GroupBy(r => r.Kind, (kind, group) => group.Select(r => r.Call.UpperBound()!.Value.ToString()).FirstOrDefault()).ToList(),
            "ToString() in the result selector of a GroupBy is PostgreSQL's text");

        // The session is in UTC and the process in New York: SQL reads the date's midnight as UTC, memory as New York's.
        CollectionAssert.AreEquivalent(
            rows.Select(r => DateTime.SpecifyKind(r.Call.UpperBound()!.Value.Date, DateTimeKind.Utc)).ToList(),
            source.OrderBy(r => r.Kind).Select(r => db.Rows.Where(x => x.Id == r.Id).Select(x => x.Call.UpperBound()!.Value.Date.ToUniversalTime()).DefaultIfEmpty().ToList()).ToList()
                  .SelectMany(list => list).ToList(),
            "Date.ToUniversalTime() before DefaultIfEmpty() is converted in the session's time zone");
        Assert.AreNotEqual(rows[0].Call.UpperBound()!.Value.Date.ToUniversalTime(), DateTime.SpecifyKind(rows[0].Call.UpperBound()!.Value.Date, DateTimeKind.Utc), "memory converts in the process's zone");
    });

    private static void InProcessZone(Action<ReleaseDb> test)
    {
        ContainerLifecycle.RequireServer();
        var before  = Environment.GetEnvironmentVariable("TZ");
        var culture = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("TZ", ProcessZone);
        TimeZoneInfo.ClearCachedData();
        try
        {
            Assert.AreEqual(ProcessZone, TimeZoneInfo.Local.Id, "the process's time zone could not be set");
            const string database = "valueranges_in_memory_shapes";
            using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
            {
                admin.Open();
                using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", admin);
                drop.ExecuteNonQuery();
            }

            // Not pooled: the next test drops this database by force, and a pooled connection to it would be handed out dead.
            ReleaseDb.Cs = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = database, Timezone = "UTC", Pooling = false }.ConnectionString;
            using (var db = new ReleaseDb())
            {
                db.Database.EnsureCreated();
                ReleaseSeed.Fill(db, off: false);
            }

            using var context = new ReleaseDb();
            test(context);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", before);
            TimeZoneInfo.ClearCachedData();
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = culture;
        }
    }
}
