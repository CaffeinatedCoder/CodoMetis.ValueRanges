using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Second</c> of a date or time read out of a range or a set answers as memory does on rows whose seconds hold a fraction
/// of a half or more, in every clause (#1156, #989). Npgsql writes <c>date_part('second', x)::int</c>, and the cast rounds:
/// 30.75 seconds were 31, and 59.5 were 60. The part translator floors the seconds first.
/// </summary>
/// <remarks>
/// Each question is one LINQ expression, run by EF Core and over the loaded rows. The extremes are
/// <see cref="DatePartExtremeParityTests"/>'s; the SQL, and that a plain column's stays Npgsql's, are
/// <c>SecondOfABoundTranslationTests</c>'s.
/// </remarks>
[TestClass]
public sealed class SecondOfABoundParityTests
{
    [TestMethod]
    [DataRow(false, "UTC", DisplayName = "the core plugin, a UTC session")]
    [DataRow(false, "Europe/Berlin", DisplayName = "the core plugin, a session in Berlin")]
    [DataRow(true, "UTC", DisplayName = "with the NodaTime plugin, a UTC session")]
    [DataRow(true, "Europe/Berlin", DisplayName = "with the NodaTime plugin, a session in Berlin")]
    public void SecondOfAValueOfThisLibrary_AnswersAsMemory_InEveryClause(bool noda, string zone)
    {
        ContainerLifecycle.RequireServer();
        var connection = Create(noda, zone);
        List<SecondRow> rows;
        using (var db = new SecondDb(connection, noda)) rows = [.. db.Rows.AsNoTracking().OrderBy(r => r.Id)];
        var failures = new List<string>();

        void Asked<T>(string name, Expression<Func<IQueryable<SecondRow>, IQueryable<T>>> question)
        {
            var memory = string.Join(" | ", question.Compile()(rows.AsQueryable()).ToList().Select(v => Text(v)));
            string answer;
            try
            {
                using var db = new SecondDb(connection, noda);
                answer = string.Join(" | ", question.Compile()(db.Rows).ToList().Select(v => Text(v)));
            }
            catch (Exception e) when (e is not AssertFailedException)
            {
                answer = e.GetType().Name + " " + e.Message.Split('\n')[0];
            }

            if (answer != memory) failures.Add($"{name}: memory [{memory}], the query [{answer}]");
        }

        var thirty = 30;
        var quarter = TimeSpan.FromMilliseconds(250);

        // The final Select.
        Asked("a bound", q => q.OrderBy(r => r.Id).Select(r => r.Slot.LowerBound()!.Value.Second));
        Asked("a bound, as a nullable", q => q.OrderBy(r => r.Id).Select(r => (int?)r.Slot.LowerBound()!.Value.Second));
        Asked("a bound, as a long", q => q.OrderBy(r => r.Id).Select(r => (long)r.Slot.LowerBound()!.Value.Second));
        Asked("a bound in a ?:", q => q.OrderBy(r => r.Id).Select(r => r.N > 0 ? r.Slot.LowerBound()!.Value.Second : -1));
        Asked("two parts of a bound in one object", q => q.OrderBy(r => r.Id).Select(r => new { r.Slot.LowerBound()!.Value.Second, r.Slot.LowerBound()!.Value.Minute }));
        Asked("a bound in a sum", q => q.OrderBy(r => r.Id).Select(r => r.Slot.LowerBound()!.Value.Second + r.N));
        Asked("an upper bound that may be missing", q => q.OrderBy(r => r.Id).Select(r => r.Slot.UpperBound() == null ? (int?)null : r.Slot.UpperBound()!.Value.Second));
        Asked("an upper bound that may be missing, as a long", q => q.OrderBy(r => r.Id).Select(r => r.Slot.UpperBound() == null ? null : (long?)r.Slot.UpperBound()!.Value.Second));
        Asked("an upper bound that may be missing, or -1", q => q.OrderBy(r => r.Id).Select(r => (r.Slot.UpperBound() == null ? (int?)null : r.Slot.UpperBound()!.Value.Second) ?? -1));

        // A filter, with a constant, a parameter and a column.
        Asked("filtered by, a constant", q => q.Where(r => r.Slot.LowerBound()!.Value.Second == 30).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("filtered by, a parameter", q => q.Where(r => r.Slot.LowerBound()!.Value.Second == thirty).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("filtered by, a column", q => q.Where(r => r.Slot.LowerBound()!.Value.Second == r.Seconds).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("filtered by 60, which no clock shows", q => q.Where(r => r.Slot.LowerBound()!.Value.Second >= 60).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("filtered by, and selected", q => q.Where(r => r.Slot.LowerBound()!.Value.Second > 29).OrderBy(r => r.Id).Select(r => new { r.Id, S = r.Slot.LowerBound()!.Value.Second }));

        // An ordering, a grouping and a join.
        Asked("ordered by", q => q.OrderBy(r => r.Slot.LowerBound()!.Value.Second).ThenBy(r => r.Id).Select(r => r.Id));
        Asked("grouped by", q => q.GroupBy(r => r.Slot.LowerBound()!.Value.Second).OrderBy(g => g.Key).Select(g => new { g.Key, Rows = g.Count() }));
        Asked("joined on", q => q.Join(q, r => r.Slot.LowerBound()!.Value.Second, r => r.Seconds, (a, b) => new { A = a.Id, B = b.Id }).OrderBy(x => x.A).ThenBy(x => x.B));
        Asked("the largest", q => q.GroupBy(r => r.N).OrderBy(g => g.Key).Select(g => g.Max(r => r.Slot.LowerBound()!.Value.Second)));
        Asked("through Distinct()", q => q.Select(r => new { r.Id, At = r.Slot.LowerBound() }).Distinct().OrderBy(x => x.Id).Select(x => x.At!.Value.Second));

        // A step of a bound.
        Asked("a bound a day on", q => q.OrderBy(r => r.Id).Select(r => r.Slot.LowerBound()!.Value.AddDays(1).Second));
        Asked("a bound half a second on", q => q.OrderBy(r => r.Id).Select(r => r.Slot.LowerBound()!.Value.AddSeconds(0.5).Second));
        Asked("a bound a quarter of a second on", q => q.OrderBy(r => r.Id).Select(r => (r.Slot.LowerBound()!.Value + quarter).Second));
        Asked("a bound's date and a fraction on", q => q.OrderBy(r => r.Id).Select(r => r.Slot.LowerBound()!.Value.Date.AddSeconds(0.75).Second));
        Asked("a bound half a second on, filtered by", q => q.Where(r => r.Slot.LowerBound()!.Value.AddSeconds(0.5).Second == 31).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("the time of a bound", q => q.OrderBy(r => r.Id).Select(r => TimeOnly.FromDateTime(r.Slot.LowerBound()!.Value).Second));
        Asked("Clamp", q => q.OrderBy(r => r.Id).Select(r => r.Slot.Clamp(r.Created)!.Value.Second));

        // An offset bound.
        Asked("an offset bound", q => q.OrderBy(r => r.Id).Select(r => r.Moment.LowerBound()!.Value.Second));
        Asked("an offset bound, filtered by", q => q.Where(r => r.Moment.LowerBound()!.Value.Second == 59).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("an offset bound as a UTC DateTime", q => q.OrderBy(r => r.Id).Select(r => r.Moment.LowerBound()!.Value.UtcDateTime.Second));
        Asked("an offset bound as a DateTime", q => q.OrderBy(r => r.Id).Select(r => r.Moment.LowerBound()!.Value.DateTime.Second));
        Asked("an offset bound an hour on", q => q.OrderBy(r => r.Id).Select(r => r.Moment.LowerBound()!.Value.AddHours(1).Second));
        Asked("an offset bound, ordered by", q => q.OrderBy(r => r.Moment.LowerBound()!.Value.Second).ThenBy(r => r.Id).Select(r => r.Id));

        // A bound of a time range.
        Asked("a time bound", q => q.OrderBy(r => r.Id).Select(r => r.Hours.LowerBound()!.Value.Second));
        Asked("a time bound, filtered by", q => q.Where(r => r.Hours.LowerBound()!.Value.Second == 30).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("a time bound, grouped by", q => q.GroupBy(r => r.Hours.LowerBound()!.Value.Second).OrderBy(g => g.Key).Select(g => new { g.Key, Rows = g.Count() }));
        Asked("a time bound an hour on", q => q.OrderBy(r => r.Id).Select(r => r.Hours.LowerBound()!.Value.AddHours(1).Second));
        Asked("a time bound a quarter of a second on", q => q.OrderBy(r => r.Id).Select(r => r.Hours.LowerBound()!.Value.Add(quarter).Second));

        // Range sets and value sets.
        Asked("a bound of a range set", q => q.OrderBy(r => r.Id).Select(r => r.Slots.LowerBound()!.Value.Second));
        Asked("a range of a range set", q => q.Where(r => r.Slots.Any(x => x.LowerBound()!.Value.Second == 30)).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("an element of a set", q => q.Where(r => r.Times.Values.Any(t => t.Second == 30)).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("the elements of a set, counted", q => q.OrderBy(r => r.Id).Select(r => r.Times.Values.Count(t => t.Second == 59)));
        Asked("an element of an offset set", q => q.Where(r => r.Moments.Values.Any(t => t.Second == 59)).OrderBy(r => r.Id).Select(r => r.Id));
        Asked("an element of a time set", q => q.Where(r => r.Clocks.Values.Any(t => t.Second == 30)).OrderBy(r => r.Id).Select(r => r.Id));

        if (noda)
        {
            // NodaTime's own parts floor already: they answer as before.
            Asked("a LocalDateTime bound", q => q.OrderBy(r => r.Id).Select(r => r.Call.LowerBound()!.Value.Second));
            Asked("an Instant bound in UTC, filtered by", q => q.Where(r => r.Instants.LowerBound()!.Value.InUtc().Second == 30).OrderBy(r => r.Id).Select(r => r.Id));
        }

        // ExecuteUpdate and ExecuteDelete, taken back.
        using (var db = new SecondDb(connection, noda))
        {
            using var transaction = db.Database.BeginTransaction();
            db.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Written, r => r.Slot.LowerBound()!.Value.Second));
            var written = string.Join(" | ", db.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Written));
            var memory  = string.Join(" | ", rows.Select(r => r.Slot.LowerBound()!.Value.Second));
            if (written != memory) failures.Add($"written by ExecuteUpdate: memory [{memory}], the rows [{written}]");

            db.Rows.Where(r => r.Slot.LowerBound()!.Value.Second == 59).ExecuteDelete();
            var left   = string.Join(" | ", db.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Id));
            var stayed = string.Join(" | ", rows.Where(r => r.Slot.LowerBound()!.Value.Second != 59).Select(r => r.Id));
            if (left != stayed) failures.Add($"left by ExecuteDelete: memory [{stayed}], the rows [{left}]");
            transaction.Rollback();
        }

        Assert.IsEmpty(failures, $"{failures.Count} questions about Second do not answer as memory does:\n" + string.Join('\n', failures));
    }

    private static string Text(object? value) => value switch
    {
        null                   => "null",
        IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture),
        _                      => value.ToString() ?? ""
    };

    private static readonly Lock Creating = new();

    private static readonly HashSet<bool> Created = [];

    /// <summary>A database of its own per plugin, filled once, and a connection to it in <paramref name="zone"/>.</summary>
    private static string Create(bool noda, string zone)
    {
        var database = "valueranges_second_" + (noda ? "noda" : "core");
        // Not pooled: a rerun drops this database by force, and a pooled connection to it would be handed out dead.
        var connection = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = database, Timezone = zone, Pooling = false }.ConnectionString;

        lock (Creating)
        {
            if (!Created.Add(noda)) return connection;

            using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
            {
                admin.Open();
                using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", admin);
                drop.ExecuteNonQuery();
            }

            using var db = new SecondDb(connection, noda);
            db.Database.EnsureCreated();

            // The seconds of row 1, 3, 4 and 7 hold a fraction of a half or more; row 6 has no upper bound.
            Add(db, noda, 1, new DateTime(2026, 3, 31, 12, 0, 30).AddMilliseconds(750), n: 1, seconds: 30);
            Add(db, noda, 2, new DateTime(2026, 12, 5, 9, 0, 15), n: 0, seconds: 15);
            Add(db, noda, 3, new DateTime(2024, 2, 29, 23, 59, 59).AddMilliseconds(500), n: 1, seconds: 59);
            Add(db, noda, 4, new DateTime(2030, 12, 31, 23, 59, 59).AddTicks(9_999_990), n: 1, seconds: 0);
            Add(db, noda, 5, new DateTime(2027, 6, 1, 0, 0, 29).AddMilliseconds(250), n: 0, seconds: 29);
            Add(db, noda, 6, new DateTime(2027, 6, 1, 6, 30, 30), n: 1, seconds: 31, unbounded: true);
            Add(db, noda, 7, new DateTime(2025, 1, 1, 0, 0, 0).AddMilliseconds(999), n: 0, seconds: 1);
            db.SaveChanges();
        }

        return connection;
    }

    private static void Add(SecondDb db, bool noda, int id, DateTime lower, int n, int seconds, bool unbounded = false)
    {
        var (upper, utc) = (lower.AddDays(1), new DateTimeOffset(lower, TimeSpan.Zero));
        var time = TimeOnly.FromDateTime(lower);
        var row = new SecondRow
        {
            Id = id, N = n, Seconds = seconds, Created = lower.AddHours(1),
            Slot    = unbounded ? DateTimeRange.CreateUnboundedEnd(lower) : DateTimeRange.CreateFinite(lower, upper),
            Moment  = DateTimeOffsetRange.CreateFinite(utc, utc.AddDays(1)),
            Hours   = TimeRange.CreateFinite(time.Hour < 12 ? time : new TimeOnly(1, 0).Add(time - new TimeOnly(time.Hour, 0)), new TimeOnly(23, 59, 59)),
            Slots   = DateTimeRangeSet.From([DateTimeRange.CreateFinite(lower, upper), DateTimeRange.CreateFinite(upper.AddDays(1).AddMilliseconds(600), upper.AddDays(2))]),
            Times   = DateTimeSet.From([lower, upper.AddMinutes(1)]),
            Moments = DateTimeOffsetSet.From([utc, utc.AddMinutes(1)]),
            Clocks  = TimeSet.From([time, new TimeOnly(4, 5, 6)])
        };
        if (noda)
        {
            row.Call     = LocalDateTimeRange.CreateFinite(LocalDateTime.FromDateTime(lower), LocalDateTime.FromDateTime(upper));
            row.Instants = InstantRange.CreateFinite(Instant.FromDateTimeOffset(utc), Instant.FromDateTimeOffset(utc.AddDays(1)));
        }

        db.Add(row);
    }
}

public sealed class SecondRow
{
    public int Id { get; set; }
    public int N { get; set; }
    public int Seconds { get; set; }
    public int Written { get; set; }
    public DateTime Created { get; set; }
    public DateTimeRange Slot { get; set; } = null!;
    public DateTimeOffsetRange Moment { get; set; } = null!;
    public TimeRange Hours { get; set; } = null!;
    public DateTimeRangeSet Slots { get; set; } = null!;
    public DateTimeSet Times { get; set; } = null!;
    public DateTimeOffsetSet Moments { get; set; } = null!;
    public TimeSet Clocks { get; set; } = null!;
    public LocalDateTimeRange Call { get; set; } = null!;
    public InstantRange Instants { get; set; } = null!;
}

public sealed class SecondDb(string connection, bool noda) : DbContext
{
    public DbSet<SecondRow> Rows => Set<SecondRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseNpgsql(connection, npgsql =>
                   {
                       if (noda) npgsql.UseValueRangesNodaTime(); else npgsql.UseValueRanges();
                       npgsql.ConfigureDataSource(source => source.EnableUnmappedTypes());
                   })
                  // One model per plugin: the NodaTime columns exist only with it.
                  .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, SecondModelKey>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasPostgresRange("timerange", "time");
        model.Entity<SecondRow>(e =>
        {
            e.Property(r => r.Id).ValueGeneratedNever();
            e.Property(r => r.Created).HasColumnType("timestamp without time zone");
            if (!noda)
            {
                e.Ignore(r => r.Call);
                e.Ignore(r => r.Instants);
            }
        });
    }

    internal bool Noda => noda;
}

public sealed class SecondModelKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => (context.GetType(), ((SecondDb)context).Noda, designTime);
}
