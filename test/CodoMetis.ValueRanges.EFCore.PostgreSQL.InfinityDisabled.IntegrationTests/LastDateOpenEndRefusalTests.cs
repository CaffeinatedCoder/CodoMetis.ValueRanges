using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, a range <c>ExecuteUpdate</c> builds in SQL that starts
/// after the last day fails when the statement runs (#852). The test of #828 read <c>upper(v) &gt; '9999-12-31'</c>,
/// and a range that starts after the last day has no upper bound: <c>upper</c> is NULL, the test passed, and
/// <c>[10000-01-01,)</c> was stored, which no .NET date type holds, so the row never loaded again.
/// </summary>
/// <remarks>
/// The three ways the issue names, and a range that holds the last day and ends after it (refused by #828's
/// <c>upper</c> test, kept here because the same <c>CASE</c> decides it), each for <see cref="DateRange"/> and <see cref="LocalDateRange"/>: an open end
/// after a column holding the last day, an <c>Except</c> on a range set that leaves only what lies past it, and an
/// <c>Except</c> that leaves a range before it as well, <c>{[a,b),[10000-01-01,)}</c>, whose lower bound is
/// <c>a</c>. Each into a column and into a property of a JSON document. Refused or not, the row loads afterwards.
/// </remarks>
[TestClass]
public sealed class LastDateOpenEndRefusalTests
{
    private static readonly DateOnly  Start     = new(2026, 1, 1);
    private static readonly LocalDate NodaStart = new(2026, 1, 1);

    [TestMethod]
    public async Task ARangeBuiltInSql_ThatStartsAfterTheLastDate_FailsWhenTheStatementRuns_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await OpenEndContext.EnsureTable();
        const int id = 85_201;
        var before = await Seed(id);
        var start = Start;
        var nodaStart = NodaStart;
        var week = Start.AddDays(7);
        var nodaWeek = NodaStart.PlusDays(7);

        await using var c = new OpenEndContext();
        var rows = c.Rows.Where(r => r.Id == id);

        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Day = CreateUnboundedEnd(Last, exclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedEnd(r.Last, false)))),
                     ("NDay = CreateUnboundedEnd(NLast, exclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => LocalDateRange.CreateUnboundedEnd(r.NLast, false)))),
                     ("Days = Days.Except([@start, Last])",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Except(DateRange.CreateFinite(start, r.Last, true, true))))),
                     ("NDays = NDays.Except([@start, NLast])",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.NDays.Except(LocalDateRange.CreateFinite(nodaStart, r.NLast, true, true))))),
                     ("Days = Days.Except([@week, Last]), which keeps [start, week)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Except(DateRange.CreateFinite(week, r.Last, true, true))))),
                     ("NDays = NDays.Except([@week, NLast]), which keeps [start, week)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.NDays.Except(LocalDateRange.CreateFinite(nodaWeek, r.NLast, true, true))))),
                     ("Day = [Last, Last + 5 days), which holds the last day and ends after it",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Last, r.Last.AddDays(5), true, false)))),
                     ("Day = Id > 0 ? CreateUnboundedEnd(Last, exclusive) : Day",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Id > 0 ? DateRange.CreateUnboundedEnd(r.Last, false) : r.Day))),
                     ("Doc.Day = CreateUnboundedEnd(Last, exclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, r => DateRange.CreateUnboundedEnd(r.Last, false)))),
                     ("Doc.NDay = CreateUnboundedEnd(NLast, exclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDay, r => LocalDateRange.CreateUnboundedEnd(r.NLast, false)))),
                     ("Doc.Days = Days.Except([@week, Last])",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => r.Days.Except(DateRange.CreateFinite(week, r.Last, true, true))))),
                     ("Doc.NDays = NDays.Except([@start, NLast])",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDays, r => r.NDays.Except(LocalDateRange.CreateFinite(nodaStart, r.NLast, true, true)))))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(update, name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
            await AssertUnchanged(id, before, name);
        }
    }

    /// <summary>
    /// What holds the last day, ends before it or has no end at all is written and loads: an open end on the last
    /// day, and an <c>Except</c> that leaves the last day in the set.
    /// </summary>
    [TestMethod]
    public async Task ARangeBuiltInSql_ThatHoldsTheLastDate_IsWritten_AndLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await OpenEndContext.EnsureTable();
        const int id = 85_202;
        await Seed(id);
        var start = Start;
        var nodaStart = NodaStart;
        var week = Start.AddDays(7);

        await using (var c = new OpenEndContext())
        {
            var rows = c.Rows.Where(r => r.Id == id);
            Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedEnd(r.Last, true))
                                                                   .SetProperty(r => r.NDay, r => LocalDateRange.CreateUnboundedEnd(r.NLast, true))
                                                                   .SetProperty(r => r.Days, r => r.Days.Except(DateRange.CreateFinite(week, r.Last, true, false)))
                                                                   .SetProperty(r => r.NDays, r => r.NDays.Except(LocalDateRange.CreateFinite(nodaStart, r.NLast, true, false)))
                                                                   .SetProperty(r => r.Doc.Day, r => DateRange.CreateUnboundedEnd(r.Last, true))
                                                                   .SetProperty(r => r.Doc.Days, r => r.Days.Except(DateRange.CreateFinite(start, r.Last, true, false)))
                                                                   .SetProperty(r => r.Doc.NDay, r => LocalDateRange.CreateUnboundedEnd(r.NLast, true))
                                                                   .SetProperty(r => r.Doc.NDays, r => r.NDays.Except(LocalDateRange.CreateFinite(nodaStart, r.NLast, true, false)))));
        }

        await using var read = new OpenEndContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        var lastDay = DateRange.CreateUnboundedEnd(DateOnly.MaxValue);
        Assert.AreEqual(lastDay, loaded.Day);
        Assert.AreEqual(LocalDateRange.CreateUnboundedEnd(LocalDate.MaxIsoValue), loaded.NDay);
        Assert.AreEqual(RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, week, true, false), lastDay]), loaded.Days);
        Assert.AreEqual(RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateUnboundedEnd(LocalDate.MaxIsoValue)]), loaded.NDays);
        Assert.AreEqual(lastDay, loaded.Doc.Day);
        Assert.AreEqual(RangeSet<DateRange, DateOnly>.From([lastDay]), loaded.Doc.Days);
        Assert.AreEqual(LocalDateRange.CreateUnboundedEnd(LocalDate.MaxIsoValue), loaded.Doc.NDay);
        Assert.AreEqual(RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateUnboundedEnd(LocalDate.MaxIsoValue)]), loaded.Doc.NDays);
    }

    private static async Task<OpenEndRow> Seed(int id)
    {
        var row = new OpenEndRow
        {
            Id    = id,
            Last  = DateOnly.MaxValue,
            NLast = LocalDate.MaxIsoValue,
            Day   = DateRange.CreateFinite(Start, Start.AddDays(6), true, true),
            NDay  = LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true),
            Days  = RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start)]),
            NDays = RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateUnboundedEnd(NodaStart)])
        };
        row.Doc = new OpenEndDocument { Day = row.Day, NDay = row.NDay, Days = row.Days, NDays = row.NDays };

        await using var seed = new OpenEndContext();
        await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        seed.Rows.Add(row);
        await seed.SaveChangesAsync();
        return row;
    }

    private static async Task AssertUnchanged(int id, OpenEndRow before, string name)
    {
        await using var read = new OpenEndContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(before.Day, loaded.Day, name);
        Assert.AreEqual(before.NDay, loaded.NDay, name);
        Assert.AreEqual(before.Days, loaded.Days, name);
        Assert.AreEqual(before.NDays, loaded.NDays, name);
        Assert.AreEqual(before.Doc.Day, loaded.Doc.Day, name);
        Assert.AreEqual(before.Doc.NDay, loaded.Doc.NDay, name);
        Assert.AreEqual(before.Doc.Days, loaded.Doc.Days, name);
        Assert.AreEqual(before.Doc.NDays, loaded.Doc.NDays, name);
    }

    public sealed class OpenEndRow
    {
        public int Id { get; set; }
        public DateOnly Last { get; set; }
        public LocalDate NLast { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public OpenEndDocument Doc { get; set; } = new();
    }

    public sealed class OpenEndDocument
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
    }

    private sealed class OpenEndContext : DbContext
    {
        public DbSet<OpenEndRow> Rows => Set<OpenEndRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new OpenEndContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_open_end (\"Id\" integer PRIMARY KEY, \"Last\" date NOT NULL, \"NLast\" date NOT NULL, "
              + "\"Day\" daterange NOT NULL, \"NDay\" daterange NOT NULL, \"Days\" datemultirange NOT NULL, \"NDays\" datemultirange NOT NULL, "
              + "\"Doc\" jsonb NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<OpenEndRow>(row =>
            {
                row.ToTable("last_date_open_end");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
    }
}
