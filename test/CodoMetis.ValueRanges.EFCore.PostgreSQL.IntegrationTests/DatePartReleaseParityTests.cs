// Ported from the probe of the review of PR #1102 (2026-12-16), whose answers against the published 10.7.0 are the baseline in
// test/oracles/release-10.7.0-date-parts.tsv: the keys of a cell must stay as the probe wrote them, so the code keeps its form.
#pragma warning disable CS8600, CS8602, CS8603, CS8604, CS8625
using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Memory against the published 10.7.0, in a final <c>Select</c> and every other clause, with the process's time zone
/// differing from the session's (America/New_York against UTC and Europe/Berlin) and equal to it (UTC, America/New_York):
/// every answer 10.7.0 gave equal to memory, this line gives equal to memory too (reviews of PRs #1070 and #1102, #1081).
/// A part of a bound compared with a plain column, as <c>TemporalMemberParityTests</c> does, cannot see an answer 10.7.0
/// computed in memory and that now runs in SQL, nor an arm built in the process's zone, nor a refusal of what 10.7.0
/// translated where both zones are one.
/// </summary>
/// <remarks>
/// The grid is the probe of the review of PR #1102: six range types, nine rows from ordinary values to the first and last
/// ones, eight carriers of a bound (bounds, <c>Clamp</c>, <c>??</c>, <c>?:</c>, a subquery, a plain column beside a bound),
/// and the questions a final <c>Select</c>, one followed by an ordering, a nullable one, <c>Where</c> against a parameter and
/// an <c>EF.Constant</c>, <c>OrderBy</c>, <c>GroupBy</c>, a join, two parts in one query, <c>ExecuteUpdate</c> into a column
/// and into a JSON document, <c>ExecuteDelete</c>, derived tables (<c>Distinct</c>, <c>Concat</c>, <c>Take</c>, joins) and
/// the key of a <c>GroupBy</c> on the bound. The baseline holds the cells where 10.7.0 equalled memory and memory did not
/// throw. A plain column is Npgsql's, whose answers moved with the provider: beside a bound it must answer as alone. The
/// settings that are per process (<c>Npgsql.DisableDateTimeInfinityConversions</c>, legacy timestamps) are the review's
/// probe's alone, run by hand before a push.
/// </remarks>
// It sets the process's time zone, which every test of the process reads.
[TestClass]
[DoNotParallelize]
public sealed class DatePartReleaseParityTests
{
    /// <summary>The settings of the baseline's columns, in order.</summary>
    private static readonly (string Process, string Session)[] Settings =
        [("America/New_York", "UTC"), ("America/New_York", "Europe/Berlin"), ("America/New_York", "America/New_York"), ("UTC", "UTC")];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("America/New_York", "UTC")]
    [DataRow("America/New_York", "Europe/Berlin")]
    [DataRow("America/New_York", "America/New_York")]
    [DataRow("UTC", "UTC")]
    public void EveryAnswer107GaveAsMemory_StaysMemorys(string process, string session)
    {
        ContainerLifecycle.RequireServer();
        var setting = Array.IndexOf(Settings, (process, session));
        Assert.IsGreaterThanOrEqualTo(0, setting, "the setting has no column in the baseline");
        var before = Environment.GetEnvironmentVariable("TZ");
        var culture = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        // The baseline's text of a value is the invariant culture's, as the probe wrote it.
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("TZ", process);
        TimeZoneInfo.ClearCachedData();
        try
        {
            Assert.AreEqual(process, TimeZoneInfo.Local.Id, "the process's time zone could not be set");

            var database = "valueranges_release_" + (process + "_" + session).Replace("/", "_", StringComparison.Ordinal).ToLowerInvariant();
            using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
            {
                admin.Open();
                using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", admin);
                drop.ExecuteNonQuery();
            }

            ReleaseDb.Cs = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = database, Timezone = session }.ConnectionString;
            using (var db = new ReleaseDb())
            {
                db.Database.EnsureCreated();
                ReleaseSeed.Fill(db, off: false);
            }

            var written = new StringWriter();
            var grid    = new ReleaseGrid(written, only: null);
            grid.All();

            // Two values can be written alike (a ZonedDateTime to the second), so a cell is its key and memory's answer.
            var answers = new Dictionary<string, (string Memory, string Answer)>(StringComparer.Ordinal);
            foreach (var line in written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cells = line.TrimEnd('\r').Split('\t');
                answers[string.Join('\t', cells[..4]) + '\t' + Hash(cells[4])] = (cells[4], cells[5]);
            }

            string? Alone(string key) => answers.GetValueOrDefault(key).Answer;

            var (held, failures, drift) = (0, new List<string>(), new List<string>());
            foreach (var line in File.ReadLines(Baseline()))
            {
                if (line.StartsWith('#')) continue;
                var cells = line.Split('\t');
                if (cells[4 + setting] == "-") continue;
                var key = string.Join('\t', cells[..4]);
                foreach (var memory in cells[4 + setting].Split(','))
                {
                    held++;
                    if (!answers.TryGetValue(key + '\t' + memory, out var now)) { drift.Add($"{key}: memory [{memory}] is no longer asked"); continue; }

                    // A plain column is Npgsql's, whose answers moved with the provider (EF Core 11): it answers as memory does, or as
                    // the same column does without a bound in the query. Concat-plain-bound has a bound on one side, and is judged as one.
                    if (cells[2] is "Plain" or "Plain+b" || cells[2].EndsWith("-plain+b", StringComparison.Ordinal))
                    {
                        var alone = cells[2].StartsWith("Plain", StringComparison.Ordinal)
                            ? Alone($"{cells[0]}\t{cells[1]}\tPlain\t{cells[3]}\t{memory}")
                            : answers.Where(a => a.Key.StartsWith($"{cells[0]}\t{cells[1]}\tPlain\tS\t", StringComparison.Ordinal)).Select(a => a.Value.Answer).FirstOrDefault();
                        // A pair of a plain column and a bound has no cell of the column alone: its plain half is the column's own
                        // answer, row by row, and its other half memory's.
                        if (alone is null && cells[3] == "Two" && cells[2] == "Plain+b"
                         && answers.Where(a => a.Key.StartsWith($"{cells[0]}\t{cells[1]}\tPlain\tS\t", StringComparison.Ordinal)).Select(a => a.Value.Answer).FirstOrDefault() is { } single)
                            alone = PairOf(single, now.Memory);
                        if (now.Answer != now.Memory && now.Answer != alone)
                            failures.Add($"{key.Replace('\t', ' ')}: memory and 10.7.0 [{now.Memory}], a plain column alone [{alone}], now [{now.Answer}]");
                        continue;
                    }

                    if (now.Answer != now.Memory) failures.Add($"{key.Replace('\t', ' ')}: memory and 10.7.0 [{now.Memory}], now [{now.Answer}]");
                }
            }

            TestContext.WriteLine($"{process} > {session}: {grid.Cells} cells asked, {held} held by 10.7.0's answers");
            Assert.IsEmpty(drift, "the grid no longer asks what the baseline holds:\n" + string.Join('\n', drift.Take(50)));
            Assert.IsGreaterThan(3000, held, "too few cells are held");
            Candidates.Verdict(nameof(DatePartReleaseParityTests), failures, $"{failures.Count} answers 10.7.0 gave as memory differ now", shown: 200,
                               method: nameof(EveryAnswer107GaveAsMemory_StaysMemorys));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", before);
            TimeZoneInfo.ClearCachedData();
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = culture;
        }
    }

    /// <summary>
    /// The pair a query of a plain column and a bound answers where the column answers <paramref name="single"/> alone
    /// (<c>0=a 1=b</c>) and memory answers <paramref name="memory"/> for the pair (<c>0=a/x 1=b/y</c>): the column's half from the
    /// first, the bound's from the second. <see langword="null"/> where the two do not have the same rows.
    /// </summary>
    private static string? PairOf(string single, string memory)
    {
        static List<(string Row, string Value)> Rows(string text)
            => [.. System.Text.RegularExpressions.Regex.Matches(text, @"(?:^| )(\d+)=(.*?)(?= \d+=|$)").Select(m => (m.Groups[1].Value, m.Groups[2].Value))];

        var (alone, pairs) = (Rows(single), Rows(memory));
        if (alone.Count == 0 || !alone.Select(r => r.Row).SequenceEqual(pairs.Select(r => r.Row)) || pairs.Any(r => !r.Value.Contains('/', StringComparison.Ordinal))) return null;
        return string.Join(" ", alone.Zip(pairs, (a, p) => $"{a.Row}={a.Value}/{p.Value[(p.Value.IndexOf('/', StringComparison.Ordinal) + 1)..]}"));
    }

    /// <summary>The first 12 hex digits of the SHA-256 of <paramref name="text"/>, as the baseline holds memory's answer.</summary>
    private static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..12];

    private static string Baseline()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("CodoMetis.ValueRanges.slnx not found"), "test", "oracles", "release-10.7.0-date-parts.tsv");
    }
}

public sealed class RP<T>
{
    public int Id { get; set; }
    public T V { get; set; } = default!;
}

public sealed class RP2<T>
{
    public int Id { get; set; }
    public T A { get; set; } = default!;
    public T B { get; set; } = default!;
}

public sealed class ReleaseDoc
{
    public int JInt { get; set; }
    public long JLong { get; set; }
    public DateOnly JD { get; set; }
    public DateTime JT { get; set; }
    public DateTimeOffset JO { get; set; }
    public TimeOnly JTO { get; set; }
    public TimeSpan JTS { get; set; }
    public string JS { get; set; } = "";
}

public sealed class ReleaseRow
{
    public ReleaseDoc Doc { get; set; } = new();
    public int Id { get; set; }
    public int Kind { get; set; }
    public bool Bounded { get; set; }
    public int N { get; set; }
    public DateRange Stay { get; set; } = null!;
    public DateTimeRange Call { get; set; } = null!;
    public DateTimeOffsetRange Inst { get; set; } = null!;
    public LocalDateRange NStay { get; set; } = null!;
    public LocalDateTimeRange NCall { get; set; } = null!;
    public InstantRange NInst { get; set; } = null!;
    public DateOnly? MissD { get; set; }
    public DateTime? MissT { get; set; }
    public DateTimeOffset? MissO { get; set; }
    public LocalDate? MissLD { get; set; }
    public LocalDateTime? MissLT { get; set; }
    public Instant? MissI { get; set; }
    // write targets
    public int WInt { get; set; }
    public long WLong { get; set; }
    public DateOnly WD { get; set; }
    public DateTime WT { get; set; }
    public DateTimeOffset WO { get; set; }
    public LocalDate WLD { get; set; }
    public LocalDateTime WLT { get; set; }
    public Instant WI { get; set; }
    public TimeOnly WTO { get; set; }
    public TimeSpan WTS { get; set; }
    public string WS { get; set; } = "";
    public DateOnly? PD { get; set; }
    public DateTime? PT { get; set; }
    public DateTimeOffset? PO { get; set; }
    public LocalDate? PLD { get; set; }
    public LocalDateTime? PLT { get; set; }
    public Instant? PI { get; set; }
}

public sealed class ReleaseDb : DbContext
{
    public static string Cs = "";
    public DbSet<ReleaseRow> Rows => Set<ReleaseRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseNpgsql(Cs, n => n.UseValueRangesNodaTime());

    protected override void OnModelCreating(ModelBuilder m) => m.Entity<ReleaseRow>(e =>
    {
        e.Property(r => r.Id).ValueGeneratedNever();
        e.Property(r => r.WT).HasColumnType("timestamp without time zone");
        e.Property(r => r.MissT).HasColumnType("timestamp without time zone");
        e.Property(r => r.PT).HasColumnType("timestamp without time zone");
        e.ComplexProperty(r => r.Doc, c => c.ToJson());
    });
}

public static class ReleaseSeed
{
    public static void Fill(ReleaseDb db, bool off)
    {
        static DateTime T(int y, int mo, int d, int h = 0, int mi = 0, int s = 0) => new(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
        static DateTimeOffset O(DateTime t) => new(t, TimeSpan.Zero);
        var maxT = DateTime.MaxValue;
        var maxT6 = new DateTime(DateTime.MaxValue.Ticks / 10 * 10);
        // kind: 0 ordinary, 1 leap, 2 last value, 3 one before last, 4 first value, 5 one after first, 6 year end, 7 midsummer, 8 unbounded end
        var stays = new[]
        {
            DateRange.CreateFinite(new(2026, 1, 15), new(2026, 12, 5)),
            DateRange.CreateFinite(new(2024, 2, 29), new(2026, 3, 31)),
            off ? DateRange.CreateFinite(new(2026, 1, 1), DateOnly.MaxValue, true, false) : DateRange.CreateFinite(new(2026, 1, 1), DateOnly.MaxValue),
            DateRange.CreateFinite(new(2026, 1, 1), new(9999, 12, 30), true, false),
            DateRange.CreateFinite(DateOnly.MinValue, new(2026, 5, 5)),
            DateRange.CreateFinite(new(1, 1, 2), new(2026, 5, 5)),
            DateRange.CreateFinite(new(2026, 12, 31), new(2027, 1, 1), true, false),
            DateRange.CreateFinite(new(2026, 6, 15), new(2026, 6, 21)),
            DateRange.CreateUnboundedEnd(new(2026, 3, 3)),
        };
        var calls = new[]
        {
            DateTimeRange.CreateFinite(T(2026, 3, 15, 10, 30), T(2026, 12, 31, 23)),
            DateTimeRange.CreateFinite(T(2024, 2, 29), T(2026, 1, 31, 12)),
            DateTimeRange.CreateFinite(T(2026, 1, 1), maxT),
            DateTimeRange.CreateFinite(T(2026, 1, 1), maxT6.AddTicks(-10)),
            DateTimeRange.CreateFinite(DateTime.MinValue, T(2026, 5, 5, 5, 5)),
            DateTimeRange.CreateFinite(T(1, 1, 1, 0, 0, 1), T(2026, 5, 5)),
            DateTimeRange.CreateFinite(T(2026, 12, 31, 23, 30), T(2027, 1, 1, 1)),
            DateTimeRange.CreateFinite(T(2026, 6, 15, 12), T(2026, 6, 16)),
            DateTimeRange.CreateUnboundedEnd(T(2026, 3, 3)),
        };
        var insts = new[]
        {
            DateTimeOffsetRange.CreateFinite(O(T(2026, 3, 15, 10, 30)), O(T(2026, 12, 31, 23))),
            DateTimeOffsetRange.CreateFinite(O(T(2024, 2, 29)), O(T(2026, 1, 31, 12))),
            DateTimeOffsetRange.CreateFinite(O(T(2026, 1, 1)), DateTimeOffset.MaxValue),
            DateTimeOffsetRange.CreateFinite(O(T(2026, 1, 1)), O(maxT6.AddTicks(-10))),
            DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, O(T(2026, 5, 5, 5, 5))),
            DateTimeOffsetRange.CreateFinite(O(T(1, 1, 1, 0, 0, 1)), O(T(2026, 5, 5))),
            DateTimeOffsetRange.CreateFinite(O(T(2026, 12, 31, 23, 30)), O(T(2027, 1, 1, 1))),
            DateTimeOffsetRange.CreateFinite(O(T(2026, 6, 15, 12)), O(T(2026, 6, 16))),
            DateTimeOffsetRange.CreateUnboundedEnd(O(T(2026, 3, 3))),
        };
        LocalDate L(int y, int m, int d) => new(y, m, d);
        var nstays = new[]
        {
            LocalDateRange.CreateFinite(L(2026, 1, 15), L(2026, 12, 5)),
            LocalDateRange.CreateFinite(L(2024, 2, 29), L(2026, 3, 31)),
            off ? LocalDateRange.CreateFinite(L(2026, 1, 1), LocalDate.MaxIsoValue, true, false) : LocalDateRange.CreateFinite(L(2026, 1, 1), LocalDate.MaxIsoValue),
            LocalDateRange.CreateFinite(L(2026, 1, 1), L(9999, 12, 30), true, false),
            LocalDateRange.CreateFinite(off ? L(-4712, 1, 1) : LocalDate.MinIsoValue, L(2026, 5, 5)),
            LocalDateRange.CreateFinite(L(1, 1, 2), L(2026, 5, 5)),
            LocalDateRange.CreateFinite(L(2026, 12, 31), L(2027, 1, 1), true, false),
            LocalDateRange.CreateFinite(L(2026, 6, 15), L(2026, 6, 21)),
            LocalDateRange.CreateUnboundedEnd(L(2026, 3, 3)),
        };
        LocalDateTime LT(DateTime t) => LocalDateTime.FromDateTime(t);
        var ncalls = new[]
        {
            LocalDateTimeRange.CreateFinite(LT(T(2026, 3, 15, 10, 30)), LT(T(2026, 12, 31, 23))),
            LocalDateTimeRange.CreateFinite(LT(T(2024, 2, 29)), LT(T(2026, 1, 31, 12))),
            LocalDateTimeRange.CreateFinite(LT(T(2026, 1, 1)), LocalDateTime.MaxIsoValue),
            LocalDateTimeRange.CreateFinite(LT(T(2026, 1, 1)), LT(maxT6.AddTicks(-10))),
            LocalDateTimeRange.CreateFinite(off ? new LocalDateTime(-4712, 1, 1, 0, 0) : LocalDateTime.MinIsoValue, LT(T(2026, 5, 5, 5, 5))),
            LocalDateTimeRange.CreateFinite(LT(T(1, 1, 1, 0, 0, 1)), LT(T(2026, 5, 5))),
            LocalDateTimeRange.CreateFinite(LT(T(2026, 12, 31, 23, 30)), LT(T(2027, 1, 1, 1))),
            LocalDateTimeRange.CreateFinite(LT(T(2026, 6, 15, 12)), LT(T(2026, 6, 16))),
            LocalDateTimeRange.CreateUnboundedEnd(LT(T(2026, 3, 3))),
        };
        Instant I(DateTime t) => Instant.FromDateTimeUtc(DateTime.SpecifyKind(t, DateTimeKind.Utc));
        var ninsts = new[]
        {
            InstantRange.CreateFinite(I(T(2026, 3, 15, 10, 30)), I(T(2026, 12, 31, 23))),
            InstantRange.CreateFinite(I(T(2024, 2, 29)), I(T(2026, 1, 31, 12))),
            InstantRange.CreateFinite(I(T(2026, 1, 1)), Instant.MaxValue),
            InstantRange.CreateFinite(I(T(2026, 1, 1)), I(maxT6.AddTicks(-10))),
            InstantRange.CreateFinite(off ? new LocalDateTime(-4712, 1, 1, 0, 0).InUtc().ToInstant() : Instant.MinValue, I(T(2026, 5, 5, 5, 5))),
            InstantRange.CreateFinite(I(T(1, 1, 1, 0, 0, 1)), I(T(2026, 5, 5))),
            InstantRange.CreateFinite(I(T(2026, 12, 31, 23, 30)), I(T(2027, 1, 1, 1))),
            InstantRange.CreateFinite(I(T(2026, 6, 15, 12)), I(T(2026, 6, 16))),
            InstantRange.CreateUnboundedEnd(I(T(2026, 3, 3))),
        };
        // Ids do not follow the kind.
        int[] ids = [37, 5, 21, 13, 2, 44, 8, 30, 17];
        const bool ordinary = false;
        for (var k = 0; k < stays.Length; k++)
        {
            if (ordinary && k is 2 or 3 or 4 or 5) continue;
            db.Add(new ReleaseRow
            {
                Id = ids[k], Kind = k, Bounded = k != 8, N = k % 2,
                Stay = stays[k], Call = calls[k], Inst = insts[k], NStay = nstays[k], NCall = ncalls[k], NInst = ninsts[k],
                PD = stays[k].UpperBound(), PT = calls[k].UpperBound(), PO = insts[k].UpperBound(), PLD = nstays[k].UpperBound(), PLT = ncalls[k].UpperBound(), PI = ninsts[k].UpperBound(),
                WD = new(2000, 1, 1), WT = T(2000, 1, 1), WO = O(T(2000, 1, 1)), WLD = L(2000, 1, 1), WLT = LT(T(2000, 1, 1)), WI = I(T(2000, 1, 1)),
            });
        }
        db.SaveChanges();
        db.ChangeTracker.Clear();
    }
}

public sealed class ReleaseGrid(TextWriter output, string? only)
{
    public int Cells;
    public int Errors;
    private List<ReleaseRow> _rows = null!;

    private static readonly DateTimeZone Zone = DateTimeZoneProviders.Tzdb["Asia/Tokyo"];
    public static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public void All()
    {
        using (var db = new ReleaseDb()) _rows = db.Rows.AsNoTracking().OrderBy(r => r.Id).ToList();
        var n = 2; var t9 = new TimeOnly(9, 0); var lt9 = new LocalTime(9, 0);
        var jan1 = new LocalDate(2026, 1, 1);

        Run("D", r => r.PD, r => r.Stay.UpperBound(), r => r.Stay.LowerBound(), r => r.Stay.Clamp(DateOnly.MaxValue), r => r.MissD ?? r.Stay.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.Stay.UpperBound()).FirstOrDefault(),
        [
            Q((DateOnly x) => x.Year), Q((DateOnly x) => x.Month), Q((DateOnly x) => x.Day), Q((DateOnly x) => x.DayOfWeek), Q((DateOnly x) => x.DayOfYear), Q((DateOnly x) => x.DayNumber),
            Q((DateOnly x) => x.AddDays(1)), Q((DateOnly x) => x.AddDays(-1)), Q((DateOnly x) => x.AddDays(n)), Q((DateOnly x) => x.AddMonths(1)), Q((DateOnly x) => x.AddYears(-1)),
            Q((DateOnly x) => x.AddDays(1 - x.Day).AddMonths(1).AddDays(-1)), Q((DateOnly x) => x.AddDays(7).Month), Q((DateOnly x) => x.ToDateTime(t9)), Q((DateOnly x) => x.ToDateTime(TimeOnly.MinValue).Year),
            Q((DateOnly x) => x.ToString()),
            Q((DateOnly x) => x.AddDays(EF.Constant(n))), Q((DateOnly x) => x.AddDays(EF.Constant(n)).Month), Q((DateOnly x) => x.ToDateTime(t9, DateTimeKind.Utc)), Q((DateOnly x) => x.ToDateTime(t9, DateTimeKind.Utc).AddHours(1)),
            Q((DateOnly x) => x.ToDateTime(t9).ToUniversalTime()), Q((DateOnly x) => x.ToDateTime(t9).ToString()), Q((DateOnly x) => x.ToDateTime(t9).TimeOfDay),
            Q((DateOnly x) => x.AddDays(1 - x.AddDays(1 - x.AddMonths(-1).AddDays(1 - x.Day).Day).Day).AddDays(-1).Day), Q((DateOnly x) => x.AddDays(-x.AddDays(-x.AddDays(-x.AddDays(-x.Day).Day).Day).Day)),
        ]);

        Run("T", r => r.PT, r => r.Call.UpperBound(), r => r.Call.LowerBound(), r => r.Call.Clamp(DateTime.MaxValue), r => r.MissT ?? r.Call.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.Call.UpperBound()).FirstOrDefault(),
        [
            Q((DateTime x) => x.Year), Q((DateTime x) => x.Month), Q((DateTime x) => x.Day), Q((DateTime x) => x.Hour), Q((DateTime x) => x.Minute), Q((DateTime x) => x.DayOfWeek), Q((DateTime x) => x.DayOfYear),
            Q((DateTime x) => x.Date), Q((DateTime x) => x.TimeOfDay), Q((DateTime x) => x.AddDays(1)), Q((DateTime x) => x.AddMonths(1)), Q((DateTime x) => x.AddHours(1)), Q((DateTime x) => x.AddDays(-1).Day),
            Q((DateTime x) => x.Date.ToUniversalTime()), Q((DateTime x) => x.Date.ToLocalTime()), Q((DateTime x) => TimeZoneInfo.ConvertTimeToUtc(x.Date)), Q((DateTime x) => x.Date.ToString()),
            Q((DateTime x) => x.ToUniversalTime()), Q((DateTime x) => x.ToLocalTime()), Q((DateTime x) => TimeZoneInfo.ConvertTimeToUtc(x)), Q((DateTime x) => x.ToString()),
            Q((DateTime x) => DateOnly.FromDateTime(x)), Q((DateTime x) => DateTime.SpecifyKind(x, DateTimeKind.Utc)), Q((DateTime x) => x.Date.AddDays(n).Day),
            Q((DateTime x) => TimeOnly.FromDateTime(x)), Q((DateTime x) => DateTime.SpecifyKind(x, DateTimeKind.Local)), Q((DateTime x) => DateTime.SpecifyKind(x, DateTimeKind.Utc).AddDays(1)),
            Q((DateTime x) => DateTime.SpecifyKind(x, DateTimeKind.Utc).ToLocalTime()), Q((DateTime x) => TimeZoneInfo.ConvertTime(x.Date, TimeZoneInfo.Utc, Tz)), Q((DateTime x) => TimeZoneInfo.ConvertTimeFromUtc(x.Date, Tz)),
            Q((DateTime x) => x.AddDays(1).ToLocalTime().Hour), Q((DateTime x) => x.Date.ToString("yyyy-MM-dd")), Q((DateTime x) => x.ToString("o")), Q((DateTime x) => x.AddHours(EF.Constant(n))),
            Q((DateTime x) => x.AddDays(EF.Constant(n)).Date), Q((DateTime x) => x.Date.TimeOfDay), Q((DateTime x) => x.AddHours(1).TimeOfDay), Q((DateTime x) => DateOnly.FromDateTime(x).AddDays(1)),
            Q((DateTime x) => x.AddDays(1 - x.AddDays(1 - x.AddMonths(-1).AddDays(1 - x.Day).Day).Day).AddDays(-1).Day),
        ]);

        Run("O", r => r.PO, r => r.Inst.UpperBound(), r => r.Inst.LowerBound(), r => r.Inst.Clamp(DateTimeOffset.MaxValue), r => r.MissO ?? r.Inst.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.Inst.UpperBound()).FirstOrDefault(),
        [
            Q((DateTimeOffset x) => x.Year), Q((DateTimeOffset x) => x.Month), Q((DateTimeOffset x) => x.Day), Q((DateTimeOffset x) => x.Hour), Q((DateTimeOffset x) => x.DayOfWeek), Q((DateTimeOffset x) => x.DayOfYear),
            Q((DateTimeOffset x) => x.UtcDateTime), Q((DateTimeOffset x) => x.DateTime), Q((DateTimeOffset x) => x.Date), Q((DateTimeOffset x) => x.AddDays(1)), Q((DateTimeOffset x) => x.AddMonths(1)),
            Q((DateTimeOffset x) => x.ToUnixTimeSeconds()), Q((DateTimeOffset x) => x.DateTime.AddDays(1)), Q((DateTimeOffset x) => x.Date.ToUniversalTime()), Q((DateTimeOffset x) => x.ToString()),
            Q((DateTimeOffset x) => x.ToLocalTime()), Q((DateTimeOffset x) => x.ToUniversalTime()), Q((DateTimeOffset x) => x.AddDays(1).ToUniversalTime()), Q((DateTimeOffset x) => x.AddDays(1).ToLocalTime().Hour),
            Q((DateTimeOffset x) => x.TimeOfDay), Q((DateTimeOffset x) => x.DateTime.TimeOfDay), Q((DateTimeOffset x) => x.UtcDateTime.TimeOfDay), Q((DateTimeOffset x) => x.UtcDateTime.AddDays(1)),
            Q((DateTimeOffset x) => x.UtcDateTime.Year), Q((DateTimeOffset x) => x.LocalDateTime), Q((DateTimeOffset x) => x.ToString("o")), Q((DateTimeOffset x) => x.AddDays(EF.Constant(n))),
            Q((DateTimeOffset x) => TimeZoneInfo.ConvertTime(x, Tz)), Q((DateTimeOffset x) => x.UtcDateTime.ToLocalTime()),
        ]);

        Run("LD", r => r.PLD, r => r.NStay.UpperBound(), r => r.NStay.LowerBound(), r => r.NStay.Clamp(LocalDate.MaxIsoValue), r => r.MissLD ?? r.NStay.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.NStay.UpperBound()).FirstOrDefault(),
        [
            Q((LocalDate x) => x.Year), Q((LocalDate x) => x.Month), Q((LocalDate x) => x.Day), Q((LocalDate x) => x.DayOfWeek), Q((LocalDate x) => x.DayOfYear),
            Q((LocalDate x) => x.PlusDays(1)), Q((LocalDate x) => x.PlusDays(-1)), Q((LocalDate x) => x.PlusMonths(1)), Q((LocalDate x) => x.PlusDays(n)),
            Q((LocalDate x) => x.At(lt9)), Q((LocalDate x) => x.At(new LocalTime(9, 0))), Q((LocalDate x) => x.AtMidnight()), Q((LocalDate x) => x - jan1), Q((LocalDate x) => x.PlusDays(1 - x.Day)),
            Q((LocalDate x) => x.ToString()),
            Q((LocalDate x) => x + lt9), Q((LocalDate x) => x.Minus(jan1)), Q((LocalDate x) => x.PlusDays(1) - jan1), Q((LocalDate x) => x.At(lt9).PlusHours(1)), Q((LocalDate x) => x.At(lt9).Hour),
            Q((LocalDate x) => (x - Period.FromDays(1)).At(lt9)), Q((LocalDate x) => x.PlusDays(EF.Constant(n))), Q((LocalDate x) => x.At(EF.Constant(lt9))), Q((LocalDate x) => x.AtMidnight().TimeOfDay),
        ]);

        Run("LT", r => r.PLT, r => r.NCall.UpperBound(), r => r.NCall.LowerBound(), r => r.NCall.Clamp(LocalDateTime.MaxIsoValue), r => r.MissLT ?? r.NCall.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.NCall.UpperBound()).FirstOrDefault(),
        [
            Q((LocalDateTime x) => x.Year), Q((LocalDateTime x) => x.Month), Q((LocalDateTime x) => x.Day), Q((LocalDateTime x) => x.Hour), Q((LocalDateTime x) => x.DayOfWeek), Q((LocalDateTime x) => x.DayOfYear),
            Q((LocalDateTime x) => x.Date), Q((LocalDateTime x) => x.TimeOfDay), Q((LocalDateTime x) => x.PlusDays(1)), Q((LocalDateTime x) => x.PlusHours(1)),
            Q((LocalDateTime x) => x.InUtc()), Q((LocalDateTime x) => x.InUtc().ToInstant()), Q((LocalDateTime x) => x.Date - jan1), Q((LocalDateTime x) => x.InZoneLeniently(Zone)),
            Q((LocalDateTime x) => x.InZoneLeniently(Zone).ToInstant()), Q((LocalDateTime x) => x.Date.At(LocalTime.Noon)), Q((LocalDateTime x) => x.ToString()),
            Q((LocalDateTime x) => x.Date.Minus(jan1)), Q((LocalDateTime x) => x.Date + LocalTime.Noon), Q((LocalDateTime x) => x.InUtc().ToDateTimeUtc()), Q((LocalDateTime x) => x.PlusHours(EF.Constant(n))),
            Q((LocalDateTime x) => x.InZoneStrictly(DateTimeZone.Utc)), Q((LocalDateTime x) => x.PlusDays(1).Date.At(LocalTime.Noon)), Q((LocalDateTime x) => x.InUtc().Date),
        ]);

        Run("I", r => r.PI, r => r.NInst.UpperBound(), r => r.NInst.LowerBound(), r => r.NInst.Clamp(Instant.MaxValue), r => r.MissI ?? r.NInst.UpperBound(),
            (db, r) => db.Rows.Where(o => o.Id == r.Id).Select(o => o.NInst.UpperBound()).FirstOrDefault(),
        [
            Q((Instant x) => x.InUtc()), Q((Instant x) => x.InUtc().Year), Q((Instant x) => x.InUtc().Month), Q((Instant x) => x.InUtc().Day), Q((Instant x) => x.InUtc().Hour),
            Q((Instant x) => x.InUtc().Date), Q((Instant x) => x.InUtc().LocalDateTime), Q((Instant x) => x.InZone(Zone).LocalDateTime), Q((Instant x) => x.InZone(Zone).Year),
            Q((Instant x) => x.InZone(Zone)), Q((Instant x) => x.Plus(Duration.FromDays(1))), Q((Instant x) => x.ToUnixTimeSeconds()), Q((Instant x) => x.InUtc().Date.At(new LocalTime(9, 0))),
            Q((Instant x) => x.ToDateTimeUtc()), Q((Instant x) => x.ToString()),
            Q((Instant x) => x.InUtc().LocalDateTime.Date - jan1), Q((Instant x) => x.InZone(Zone).Date), Q((Instant x) => x.InZone(Zone).TimeOfDay), Q((Instant x) => x.InUtc().TimeOfDay),
            Q((Instant x) => x.Plus(EF.Constant(Duration.FromHours(1)))), Q((Instant x) => x.InUtc().Date.At(LocalTime.Noon).InUtc()), Q((Instant x) => x.ToDateTimeOffset()),
        ]);
    }

    private static IReleaseQuestion<TB> Q<TB, TO>(Expression<Func<TB, TO>> q) where TB : struct => new ReleaseQuestion<TB, TO>(Name(q.Body.ToString()), q);

    private static string Name(string s) => s.Replace("value(CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.ReleaseGrid+<>c__DisplayClass", "c").Replace("value(Grid+<>c__DisplayClass", "c").Replace("\t", " ");

    private void Run<TB>(string type, Expression<Func<ReleaseRow, TB?>> plain,
        Expression<Func<ReleaseRow, TB?>> upper, Expression<Func<ReleaseRow, TB?>> lower, Expression<Func<ReleaseRow, TB?>> clamp, Expression<Func<ReleaseRow, TB?>> coalesce,
        Expression<Func<ReleaseDb, ReleaseRow, TB?>> sub, IReleaseQuestion<TB>[] questions) where TB : struct
    {
        // ?: between the two bounds, on a column that is not the id
        var rr = Expression.Parameter(typeof(ReleaseRow), "r");
        var cond = Expression.Lambda<Func<ReleaseRow, TB?>>(Expression.Condition(
            Expression.GreaterThan(Expression.Property(rr, nameof(ReleaseRow.N)), Expression.Constant(0)),
            Inline(upper, rr), Inline(lower, rr)), rr);
        foreach (var q in questions)
        {
            if (only is not null && !($"{type} {q.Name}").Contains(only, StringComparison.Ordinal)) continue;
            q.Run(this, type, plain, upper, lower, clamp, coalesce, cond, sub);
        }
    }

    internal static Expression Inline(LambdaExpression lambda, params Expression[] with)
    {
        var body = lambda.Body;
        for (var i = 0; i < with.Length; i++) body = new Replace(lambda.Parameters[i], with[i]).Visit(body);
        return body;
    }

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    internal List<ReleaseRow> Rows => _rows;

    internal void Write(string key, string memory, string result)
    {
        Cells++;
        if (result.StartsWith('!')) Errors++;
        output.WriteLine($"{key}\t{memory}\t{result}");
        output.Flush();
    }

    internal static string Fmt(object? o) => o switch
    {
        null => "null",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "Z",
        Enum e => e.ToString(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => o.ToString() ?? "null"
    };

    internal static string Err(Exception e)
    {
        while (e.InnerException is not null && e is not Npgsql.PostgresException) e = e.InnerException;
        return "!" + e.GetType().Name + ((e as Npgsql.PostgresException)?.SqlState is { } s ? " " + s : "");
    }

    internal static string Try(Func<string> f)
    {
        try { return f(); }
        catch (Exception e) { return Err(e); }
    }
}

public interface IReleaseQuestion<TB> where TB : struct
{
    string Name { get; }
    void Run(ReleaseGrid grid, string type, Expression<Func<ReleaseRow, TB?>> plain, Expression<Func<ReleaseRow, TB?>> upper, Expression<Func<ReleaseRow, TB?>> lower, Expression<Func<ReleaseRow, TB?>> clamp,
        Expression<Func<ReleaseRow, TB?>> coalesce, Expression<Func<ReleaseRow, TB?>> cond, Expression<Func<ReleaseDb, ReleaseRow, TB?>> sub);
}

public sealed class ReleaseQuestion<TB, TO>(string name, Expression<Func<TB, TO>> q) : IReleaseQuestion<TB> where TB : struct
{
    public string Name => name;

    private static readonly ParameterExpression R = Expression.Parameter(typeof(ReleaseRow), "r");

    /// <summary>q(carrier(r).Value) as a lambda over ReleaseRow.</summary>
    private Expression<Func<ReleaseRow, TO>> Over(LambdaExpression carrier, Expression? db = null)
    {
        var bound = carrier.Parameters.Count == 2 ? ReleaseGrid.Inline(carrier, db!, R) : ReleaseGrid.Inline(carrier, R);
        return Expression.Lambda<Func<ReleaseRow, TO>>(ReleaseGrid.Inline(q, Expression.Property(bound, "Value")), R);
    }

    public void Run(ReleaseGrid grid, string type, Expression<Func<ReleaseRow, TB?>> plain, Expression<Func<ReleaseRow, TB?>> upper, Expression<Func<ReleaseRow, TB?>> lower, Expression<Func<ReleaseRow, TB?>> clamp,
        Expression<Func<ReleaseRow, TB?>> coalesce, Expression<Func<ReleaseRow, TB?>> cond, Expression<Func<ReleaseDb, ReleaseRow, TB?>> sub)
    {
        var rows = grid.Rows.Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
        var mem = ((Expression<Func<TB, TO>>)ReleaseStripEf.Strip(q)).Compile();
        string M(Func<ReleaseRow, TB?> carrier, ReleaseRow r) => ReleaseGrid.Try(() => ReleaseGrid.Fmt(mem(carrier(r)!.Value)));
        var upperC = upper.Compile(); var lowerC = lower.Compile();

        var carriers = new (string Name, LambdaExpression Server, Func<ReleaseRow, TB?> Memory)[]
        {
            ("U", upper, upperC), ("L", lower, lowerC), ("Clamp", clamp, clamp.Compile()), ("??", coalesce, coalesce.Compile()), ("?:", cond, cond.Compile()), ("sub", sub, upperC), ("Plain+b", plain, plain.Compile()), ("Plain", plain, plain.Compile()),
        };

        foreach (var (cname, server, memory) in carriers)
        {
            var key = $"{type}\t{name}\t{cname}";
            using var db = new ReleaseDb();
            var dbParam = Expression.Constant(db);
            var expr = Over(server, dbParam);
            var src = db.Rows.AsNoTracking().Where(r => r.Bounded);

            // S: final Select
            grid.Write(key + "\tS", string.Join(" ", rows.Select(r => $"{r.Kind}={M(memory, r)}")),
                ReleaseGrid.Try(() => string.Join(" ", src.OrderBy(r => r.Kind).Select(Pair(expr)).ToList().Select(p => $"{Kind(p.Id)}={ReleaseGrid.Fmt(p.V)}"))));

            // SO: final Select followed by OrderBy on the id
            if (cname is "U" or "Clamp" or "??")
                grid.Write(key + "\tSO", string.Join(" ", rows.Select(r => $"{r.Kind}={M(memory, r)}")),
                    ReleaseGrid.Try(() => string.Join(" ", src.Select(Pair(expr)).OrderBy(p => p.Id).ToList().Select(p => $"{Kind(p.Id)}={ReleaseGrid.Fmt(p.V)}"))));

            // W: Where equal to each distinct answer
            var values = rows.Select(r => { try { return (true, (object?)mem(memory(r)!.Value)); } catch { return (false, null); } }).ToList();
            var memFails = values.Any(v => !v.Item1);
            foreach (var v in values.Where(v => v.Item1).Select(v => v.Item2).Distinct().Take(5))
            {
                if (v is null) continue;
                var holder = new ReleaseHolder<TO> { Value = (TO)v };
                var memIds = memFails ? "!throws" : string.Join(",", rows.Where(r => Equals(mem(memory(r)!.Value), v)).Select(r => r.Kind).Order());
                var eq = EqualTo(expr, holder);
                if (eq is null) continue;
                grid.Write(key + "\tW=" + ReleaseGrid.Fmt(v), memIds, ReleaseGrid.Try(() => string.Join(",", src.Where(eq).Select(r => r.Kind).ToList().Order())));
                if (EqualToEfConstant(expr, holder) is { } eqc)
                    grid.Write(key + "\tWC=" + ReleaseGrid.Fmt(v), memIds, ReleaseGrid.Try(() => string.Join(",", src.Where(eqc).Select(r => r.Kind).ToList().Order())));
            }

            if (cname is "U" or "??" or "?:")
            {
                // SN: nullable over every row, null where the bound is
                var b = server.Parameters.Count == 2 ? ReleaseGrid.Inline(server, dbParam, R) : ReleaseGrid.Inline(server, R);
                if (typeof(TO).IsValueType)
                {
                    var nt = typeof(Nullable<>).MakeGenericType(typeof(TO));
                    var body = Expression.Condition(Expression.Equal(b, Expression.Constant(null, typeof(TB?))), Expression.Constant(null, nt),
                        Expression.Convert(ReleaseGrid.Inline(q, Expression.Property(b, "Value")), nt));
                    var lam = Expression.Lambda(body, R);
                    var memN = ((LambdaExpression)ReleaseStripEf.Strip(lam)).Compile();
                    grid.Write(key + "\tSN", string.Join(" ", grid.Rows.OrderBy(r => r.Kind).Select(r => $"{r.Kind}={ReleaseGrid.Try(() => ReleaseGrid.Fmt(memN.DynamicInvoke(r)))}")),
                        ReleaseGrid.Try(() => SelectNullable(db, lam)));
                }
            }

            if (cname is "U" or "Plain+b")
            {
                Func<ReleaseRow, string> m = r => M(memory, r);
                // O: order
                grid.Write(key + "\tO", ReleaseGrid.Try(() => string.Join(",", rows.OrderBy(r => mem(memory(r)!.Value)).ThenBy(r => r.Kind).Select(r => r.Kind))),
                    ReleaseGrid.Try(() => string.Join(",", src.OrderBy(expr).ThenBy(r => r.Kind).Select(r => r.Kind).ToList())));
                // G: group key
                grid.Write(key + "\tG", ReleaseGrid.Try(() => string.Join(" ", rows.GroupBy(r => mem(memory(r)!.Value)).Select(g => $"{ReleaseGrid.Fmt(g.Key)}:{g.Count()}").Order())),
                    ReleaseGrid.Try(() => Group(src, expr)));
                // J: self join on the part
                grid.Write(key + "\tJ", ReleaseGrid.Try(() => string.Join(" ", rows.Join(rows, a => mem(memory(a)!.Value), c => mem(memory(c)!.Value), (a, c) => $"{a.Kind}-{c.Kind}").Order())),
                    ReleaseGrid.Try(() => string.Join(" ", src.Join(db.Rows.Where(r => r.Bounded), expr, expr, (a, c) => new RP<int> { Id = a.Kind, V = c.Kind }).ToList().Select(p => $"{p.Id}-{p.V}").Order())));
                // Two: upper and lower in one query
                var exprL = Over(lower);
                grid.Write(key + "\tTwo", string.Join(" ", rows.Select(r => $"{r.Kind}={M(memory, r)}/{M(lowerC, r)}")),
                    ReleaseGrid.Try(() => string.Join(" ", src.OrderBy(r => r.Kind).Select(Pair2(expr, exprL)).ToList().Select(p => $"{Kind(p.Id)}={ReleaseGrid.Fmt(p.A)}/{ReleaseGrid.Fmt(p.B)}"))));
                // GroupBy on lower, then max of the part of upper: the part inside an aggregate
                // U: ExecuteUpdate
                if (Target() is { } target)
                {
                    var tm = target.Compile();
                    grid.Write(key + "\tUpd", string.Join(" ", rows.Select(r => $"{r.Kind}={M(memory, r)}")),
                        ReleaseGrid.Try(() =>
                        {
                            using var tx = db.Database.BeginTransaction();
                            db.Rows.Where(r => r.Bounded).ExecuteUpdate(s => s.SetProperty(target, expr));
                            var back = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
                            tx.Rollback();
                            return string.Join(" ", back.Select(r => $"{r.Kind}={ReleaseGrid.Fmt(tm(r))}"));
                        }));
                }
                // UpdJ: ExecuteUpdate into a JSON column
                if (JTarget() is { } jt)
                {
                    var jm = jt.Compile();
                    grid.Write(key + "\tUpdJ", string.Join(" ", rows.Select(r => $"{r.Kind}={M(memory, r)}")),
                        ReleaseGrid.Try(() =>
                        {
                            using var tx = db.Database.BeginTransaction();
                            db.Rows.Where(r => r.Bounded).ExecuteUpdate(s => s.SetProperty(jt, expr));
                            var back = db.Rows.AsNoTracking().Where(r => r.Bounded).OrderBy(r => r.Kind).ToList();
                            tx.Rollback();
                            return string.Join(" ", back.Select(r => $"{r.Kind}={ReleaseGrid.Fmt(jm(r))}"));
                        }));
                }
                // D: ExecuteDelete where equal to the last value's answer
                var lastRow = rows.FirstOrDefault(r => r.Kind == 2) ?? rows[0];
                var vLast = ReleaseGrid.Try(() => ReleaseGrid.Fmt(mem(memory(lastRow)!.Value)));
                if (!vLast.StartsWith('!'))
                {
                    var holder = new ReleaseHolder<TO> { Value = mem(memory(lastRow)!.Value) };
                    if (EqualTo(expr, holder) is { } eq)
                        grid.Write(key + "\tDel=" + vLast, memFails ? "!throws" : string.Join(",", rows.Where(r => !Equals(mem(memory(r)!.Value), holder.Value)).Select(r => r.Kind).Order()),
                            ReleaseGrid.Try(() =>
                            {
                                using var tx = db.Database.BeginTransaction();
                                db.Rows.Where(r => r.Bounded).Where(eq).ExecuteDelete();
                                var left = db.Rows.AsNoTracking().Where(r => r.Bounded).Select(r => r.Kind).ToList().Order();
                                tx.Rollback();
                                return string.Join(",", left);
                            }));
                }
            }
        }

        // derived tables: Distinct, Concat, Take
        {
            var key = $"{type}\t{name}";
            using var db = new ReleaseDb();
            var src = db.Rows.AsNoTracking().Where(r => r.Bounded);
            var pu = Expression.Lambda<Func<ReleaseRow, RP<TB?>>>(Expression.MemberInit(Expression.New(typeof(RP<TB?>)),
                Expression.Bind(typeof(RP<TB?>).GetProperty("Id")!, Expression.Property(R, "Kind")), Expression.Bind(typeof(RP<TB?>).GetProperty("V")!, ReleaseGrid.Inline(upper, R))), R);
            var x = Expression.Parameter(typeof(RP<TB?>), "x");
            var onX = Expression.Lambda<Func<RP<TB?>, RP<TO>>>(Expression.MemberInit(Expression.New(typeof(RP<TO>)),
                Expression.Bind(typeof(RP<TO>).GetProperty("Id")!, Expression.Property(x, "Id")),
                Expression.Bind(typeof(RP<TO>).GetProperty("V")!, ReleaseGrid.Inline(q, Expression.Property(Expression.Property(x, "V"), "Value")))), x);
            var pp = Expression.Lambda<Func<ReleaseRow, RP<TB?>>>(Expression.MemberInit(Expression.New(typeof(RP<TB?>)),
                Expression.Bind(typeof(RP<TB?>).GetProperty("Id")!, Expression.Property(R, "Kind")), Expression.Bind(typeof(RP<TB?>).GetProperty("V")!, ReleaseGrid.Inline(plain, R))), R);
            var srcB = db.Rows.AsNoTracking().Where(r => r.Bounded && r.Stay.UpperBound() != null);
            var memory = string.Join(" ", rows.OrderBy(r => r.Kind).Select(r => $"{r.Kind}={M(upperC, r)}"));
            var derived = new (string, Func<IQueryable<RP<TB?>>>)[]
            {
                ("Distinct", () => src.Select(pu).Distinct()),
                ("Concat", () => src.Where(r => r.N > 0).Select(pu).Concat(src.Where(r => r.N <= 0).Select(pu))),
                ("Take", () => src.OrderBy(r => r.Kind).Select(pu).Take(100)),
                ("Distinct-plain+b", () => srcB.Select(pp).Distinct()),
                ("Concat-plain+b", () => srcB.Where(r => r.N > 0).Select(pp).Concat(srcB.Where(r => r.N <= 0).Select(pp))),
                ("Take-plain+b", () => srcB.OrderBy(r => r.Kind).Select(pp).Take(100)),
                ("Concat-plain-bound", () => srcB.Where(r => r.N > 0).Select(pp).Concat(srcB.Where(r => r.N <= 0).Select(pu))),
                ("Join", () => src.Join(db.Rows, a => a.Id, b => b.Id, JoinSel(upper))),
                ("SelectMany", () => src.SelectMany(a => db.Rows.Where(b => b.Id == a.Id), JoinSel(upper))),
                ("OrderByAfter", () => src.Select(pu).OrderBy(p => p.Id)),
            };
            foreach (var (dn, make) in derived)
                grid.Write($"{key}\t{dn}\tS", memory, ReleaseGrid.Try(() => string.Join(" ", make().Select(onX).ToList().OrderBy(p => p.Id).Select(p => $"{p.Id}={ReleaseGrid.Fmt(p.V)}"))));
            // GroupBy on the bound, then the part of the key
            {
                var g = Expression.Parameter(typeof(IGrouping<TB?, ReleaseRow>), "g");
                var onKey = Expression.Lambda<Func<IGrouping<TB?, ReleaseRow>, TO>>(ReleaseGrid.Inline(q, Expression.Property(Expression.Property(g, "Key"), "Value")), g);
                var memG = string.Join(" ", rows.Select(r => upperC(r)).Distinct().Select(b => ReleaseGrid.Try(() => ReleaseGrid.Fmt(mem(b!.Value)))).Order());
                grid.Write($"{key}\tGroupKey\tS", memG, ReleaseGrid.Try(() => string.Join(" ", src.GroupBy(upper).Select(onKey).ToList().Select(v => ReleaseGrid.Fmt(v)).Order())));
            }
        }
    }

    private static int Kind(int id) => id;

    private static Expression<Func<ReleaseRow, ReleaseRow, RP<TB?>>> JoinSel(Expression<Func<ReleaseRow, TB?>> upper)
    {
        var a = Expression.Parameter(typeof(ReleaseRow), "a"); var b = Expression.Parameter(typeof(ReleaseRow), "b");
        return Expression.Lambda<Func<ReleaseRow, ReleaseRow, RP<TB?>>>(Expression.MemberInit(Expression.New(typeof(RP<TB?>)),
            Expression.Bind(typeof(RP<TB?>).GetProperty("Id")!, Expression.Property(a, "Kind")), Expression.Bind(typeof(RP<TB?>).GetProperty("V")!, ReleaseGrid.Inline(upper, b))), a, b);
    }

    private static Expression<Func<ReleaseRow, bool>>? EqualToEfConstant(Expression<Func<ReleaseRow, TO>> e, ReleaseHolder<TO> holder)
    {
        Expression left = e.Body, right = Expression.Call(typeof(EF).GetMethod(nameof(EF.Constant))!.MakeGenericMethod(typeof(TO)), Expression.Field(Expression.Constant(holder), "Value"));
        if (typeof(TO).IsEnum) { left = Expression.Convert(left, typeof(int)); right = Expression.Convert(right, typeof(int)); }
        try { return Expression.Lambda<Func<ReleaseRow, bool>>(Expression.Equal(left, right), e.Parameters[0]); }
        catch (InvalidOperationException) { return null; }
    }

    private static Expression<Func<ReleaseRow, TO>>? JTarget()
    {
        var name = typeof(TO) == typeof(int) ? nameof(ReleaseDoc.JInt) : typeof(TO) == typeof(long) ? nameof(ReleaseDoc.JLong) : typeof(TO) == typeof(DateOnly) ? nameof(ReleaseDoc.JD)
            : typeof(TO) == typeof(DateTime) ? nameof(ReleaseDoc.JT) : typeof(TO) == typeof(DateTimeOffset) ? nameof(ReleaseDoc.JO) : typeof(TO) == typeof(TimeOnly) ? nameof(ReleaseDoc.JTO)
            : typeof(TO) == typeof(TimeSpan) ? nameof(ReleaseDoc.JTS) : typeof(TO) == typeof(string) ? nameof(ReleaseDoc.JS) : null;
        if (name is null) return null;
        var r = Expression.Parameter(typeof(ReleaseRow), "r");
        return Expression.Lambda<Func<ReleaseRow, TO>>(Expression.Property(Expression.Property(r, nameof(ReleaseRow.Doc)), name), r);
    }

    private static Expression<Func<ReleaseRow, RP<TO>>> Pair(Expression<Func<ReleaseRow, TO>> e)
        => Expression.Lambda<Func<ReleaseRow, RP<TO>>>(Expression.MemberInit(Expression.New(typeof(RP<TO>)),
            Expression.Bind(typeof(RP<TO>).GetProperty("Id")!, Expression.Property(e.Parameters[0], "Kind")),
            Expression.Bind(typeof(RP<TO>).GetProperty("V")!, e.Body)), e.Parameters[0]);

    private static Expression<Func<ReleaseRow, RP2<TO>>> Pair2(Expression<Func<ReleaseRow, TO>> a, Expression<Func<ReleaseRow, TO>> b)
        => Expression.Lambda<Func<ReleaseRow, RP2<TO>>>(Expression.MemberInit(Expression.New(typeof(RP2<TO>)),
            Expression.Bind(typeof(RP2<TO>).GetProperty("Id")!, Expression.Property(a.Parameters[0], "Kind")),
            Expression.Bind(typeof(RP2<TO>).GetProperty("A")!, a.Body),
            Expression.Bind(typeof(RP2<TO>).GetProperty("B")!, ReleaseGrid.Inline(b, a.Parameters[0]))), a.Parameters[0]);

    private static string Group(IQueryable<ReleaseRow> src, Expression<Func<ReleaseRow, TO>> key)
        => string.Join(" ", src.GroupBy(key).Select(g => new RP<TO> { V = g.Key, Id = g.Count() }).ToList().Select(p => $"{ReleaseGrid.Fmt(p.V)}:{p.Id}").Order());

    private static string SelectNullable(ReleaseDb db, LambdaExpression lam)
    {
        var method = typeof(ReleaseQuestion<TB, TO>).GetMethod(nameof(SelectNullableT), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(lam.ReturnType);
        return (string)method.Invoke(null, [db, lam])!;
    }

    private static string SelectNullableT<TN>(ReleaseDb db, Expression<Func<ReleaseRow, TN>> lam)
    {
        var p = Expression.Lambda<Func<ReleaseRow, RP<TN>>>(Expression.MemberInit(Expression.New(typeof(RP<TN>)),
            Expression.Bind(typeof(RP<TN>).GetProperty("Id")!, Expression.Property(lam.Parameters[0], "Kind")),
            Expression.Bind(typeof(RP<TN>).GetProperty("V")!, lam.Body)), lam.Parameters[0]);
        return string.Join(" ", db.Rows.AsNoTracking().OrderBy(r => r.Kind).Select(p).ToList().Select(x => $"{x.Id}={ReleaseGrid.Fmt(x.V)}"));
    }

    private static Expression<Func<ReleaseRow, bool>>? EqualTo(Expression<Func<ReleaseRow, TO>> e, ReleaseHolder<TO> holder)
    {
        Expression left = e.Body, right = Expression.Field(Expression.Constant(holder), "Value");
        if (typeof(TO).IsEnum) { left = Expression.Convert(left, typeof(int)); right = Expression.Convert(right, typeof(int)); }
        try { return Expression.Lambda<Func<ReleaseRow, bool>>(Expression.Equal(left, right), e.Parameters[0]); }
        catch (InvalidOperationException) { return null; }
    }

    private static Expression<Func<ReleaseRow, TO>>? Target()
    {
        var name = typeof(TO) == typeof(int) ? nameof(ReleaseRow.WInt) : typeof(TO) == typeof(long) ? nameof(ReleaseRow.WLong) : typeof(TO) == typeof(DateOnly) ? nameof(ReleaseRow.WD)
            : typeof(TO) == typeof(DateTime) ? nameof(ReleaseRow.WT) : typeof(TO) == typeof(DateTimeOffset) ? nameof(ReleaseRow.WO) : typeof(TO) == typeof(LocalDate) ? nameof(ReleaseRow.WLD)
            : typeof(TO) == typeof(LocalDateTime) ? nameof(ReleaseRow.WLT) : typeof(TO) == typeof(Instant) ? nameof(ReleaseRow.WI) : typeof(TO) == typeof(TimeOnly) ? nameof(ReleaseRow.WTO)
            : typeof(TO) == typeof(TimeSpan) ? nameof(ReleaseRow.WTS) : typeof(TO) == typeof(string) ? nameof(ReleaseRow.WS) : null;
        if (name is null) return null;
        var r = Expression.Parameter(typeof(ReleaseRow), "r");
        return Expression.Lambda<Func<ReleaseRow, TO>>(Expression.Property(r, name), r);
    }
}

public sealed class ReleaseHolder<T>
{
    public T Value = default!;
}

public sealed class ReleaseStripEf : ExpressionVisitor
{
    public static Expression Strip(Expression e) => new ReleaseStripEf().Visit(e)!;
    protected override Expression VisitMethodCall(MethodCallExpression node)
        => node.Method.DeclaringType == typeof(EF) && node.Method.Name == nameof(EF.Constant) ? Visit(node.Arguments[0])! : base.VisitMethodCall(node);
}
