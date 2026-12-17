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
