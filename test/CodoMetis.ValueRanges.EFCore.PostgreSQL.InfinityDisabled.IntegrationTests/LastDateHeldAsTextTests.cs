using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, a date range that a value converter stores as <c>text</c>
/// is written by <c>ExecuteUpdate</c> when it ends on the last day (#896). The column holds the converter's text, which
/// PostgreSQL never turns into <c>10000-01-01</c>, and the row loads: 10.7.0 stored it, and <c>SaveChanges</c> does
/// since #886. The check before the statement read the parameter's CLR type and refused it.
/// </summary>
/// <remarks>
/// <see cref="DateRange"/>, <see cref="RangeSet{TRange,T}"/> of <see cref="DateRange"/>, <see cref="LocalDateRange"/> and <see cref="YearMonthRange"/>,
/// each as a parameter, inlined with <c>EF.Constant</c>, and as the result of a <c>CASE</c>. The same value into a
/// <c>daterange</c> column of the same row is still refused.
/// </remarks>
[TestClass]
public sealed class LastDateHeldAsTextTests
{
    private static readonly DateOnly  Start     = new(2026, 1, 1);
    private static readonly LocalDate NodaStart = new(2026, 1, 1);

    private static readonly DateRange      Last      = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
    private static readonly RangeSet<DateRange, DateOnly>   LastSet   = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(6), true, true), DateRange.CreateFinite(new DateOnly(2026, 2, 1), DateOnly.MaxValue, true, true)]);
    private static readonly LocalDateRange NodaLast  = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true);
    private static readonly YearMonthRange MonthLast = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(9999, 12));

    private static readonly DateRange      Week     = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
    private static readonly RangeSet<DateRange, DateOnly>   Weeks    = RangeSet<DateRange, DateOnly>.From([Week]);
    private static readonly LocalDateRange NodaWeek = LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true);
    private static readonly YearMonthRange January  = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(2026, 1));

    [TestMethod]
    public async Task ALastDayRangeHeldAsText_IsWrittenByExecuteUpdate_AndTheRowLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await TextContext.EnsureTable();
        const int id = 89_601;
        var (last, lastSet, nodaLast, monthLast) = (Last, LastSet, NodaLast, MonthLast);

        foreach (var (name, update, expect) in new (string, Func<IQueryable<TextRow>, Task<int>>, Action<TextRow>)[]
                 {
                     ("Day = @last", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, last)), row => Assert.AreEqual(Last, row.Day)),
                     ("Day = the constant", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => EF.Constant(last))), row => Assert.AreEqual(Last, row.Day)),
                     ("Day = Id > 0 ? @last : Day", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Id > 0 ? last : r.Day)), row => Assert.AreEqual(Last, row.Day)),
                     ("Days = @lastSet", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, lastSet)), row => Assert.AreEqual(LastSet, row.Days)),
                     ("Days = the constant", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => EF.Constant(lastSet))), row => Assert.AreEqual(LastSet, row.Days)),
                     ("Days = Id > 0 ? @lastSet : Days", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Id > 0 ? lastSet : r.Days)), row => Assert.AreEqual(LastSet, row.Days)),
                     ("NDay = @nodaLast", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, nodaLast)), row => Assert.AreEqual(NodaLast, row.NDay)),
                     ("NDay = the constant", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => EF.Constant(nodaLast))), row => Assert.AreEqual(NodaLast, row.NDay)),
                     ("NDay = Id > 0 ? @nodaLast : NDay", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => r.Id > 0 ? nodaLast : r.NDay)), row => Assert.AreEqual(NodaLast, row.NDay)),
                     ("Month = @monthLast", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, monthLast)), row => Assert.AreEqual(MonthLast, row.Month)),
                     ("Month = the constant", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => EF.Constant(monthLast))), row => Assert.AreEqual(MonthLast, row.Month)),
                     ("Month = Id > 0 ? @monthLast : Month", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => r.Id > 0 ? monthLast : r.Month)), row => Assert.AreEqual(MonthLast, row.Month))
                 })
        {
            await Seed(id);
            await using (var c = new TextContext())
                Assert.AreEqual(1, await update(c.Rows.Where(r => r.Id == id)), name);

            await using var read = new TextContext();
            expect(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id));
        }
    }

    /// <summary>The same value into the row's <c>daterange</c> column is still refused, alone and beside a text column.</summary>
    [TestMethod]
    public async Task ALastDayRangeHeldAsADateRange_IsStillRefused_AndTheRowIsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        await TextContext.EnsureTable();
        const int id = 89_602;
        var last = Last;

        foreach (var (name, update) in new (string, Func<IQueryable<TextRow>, Task<int>>)[]
                 {
                     ("Range = @last", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Range, last))),
                     ("Range = the constant", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Range, r => EF.Constant(last)))),
                     // One parameter bound under two mappings: EF Core names the second one apart from the value it holds.
                     ("Day = @last, Range = @last", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, last).SetProperty(r => r.Range, last))),
                     ("Range = @last, Day = @last", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Range, last).SetProperty(r => r.Day, last)))
                 })
        {
            await Seed(id);
            await using (var c = new TextContext())
                await Assert.ThrowsAsync<InvalidOperationException>(() => update(c.Rows.Where(r => r.Id == id)), name);

            await using var read = new TextContext();
            var row = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
            Assert.AreEqual(Week, row.Range, name);
            Assert.AreEqual(Week, row.Day, name);
        }
    }

    private static async Task Seed(int id)
    {
        await using var seed = new TextContext();
        await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        seed.Rows.Add(new TextRow { Id = id, Day = Week, Days = Weeks, NDay = NodaWeek, Month = January, Range = Week });
        await seed.SaveChangesAsync();
    }

    public sealed class TextRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public DateRange Range { get; set; } = DateRange.Empty;
    }

    private sealed class TextContext : DbContext
    {
        public DbSet<TextRow> Rows => Set<TextRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the tests run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new TextContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_text (\"Id\" integer PRIMARY KEY, \"Day\" text NOT NULL, \"Days\" text NOT NULL, "
              + "\"NDay\" text NOT NULL, \"Month\" text NOT NULL, \"Range\" daterange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<TextRow>(row =>
            {
                row.ToTable("last_date_text");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Day).HasConversion(v => v.ToString(), t => DateRange.Parse(t, null)).HasColumnType("text");
                row.Property(r => r.Days).HasConversion(v => v.ToString(), t => RangeSet<DateRange, DateOnly>.Parse(t, null)).HasColumnType("text");
                row.Property(r => r.NDay).HasConversion(v => v.ToString(), t => LocalDateRange.Parse(t, null)).HasColumnType("text");
                row.Property(r => r.Month).HasConversion(v => v.ToString(), t => YearMonthRange.Parse(t, null)).HasColumnType("text");
            });
    }
}
