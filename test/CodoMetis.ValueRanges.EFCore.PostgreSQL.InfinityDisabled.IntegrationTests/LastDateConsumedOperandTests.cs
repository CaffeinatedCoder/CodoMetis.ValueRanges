using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, <c>ExecuteUpdate</c> refuses a last-day range before
/// the statement runs only where it is written as it is (#877). A last-day operand of an intersection, what a
/// difference takes away, and one under a number such as the <c>Count</c> of a union can't reach the value written:
/// those statements ran and loaded on 10.7.0, and were refused with a message saying the row would never load again.
/// </summary>
/// <remarks>
/// Every case ends with a row that loads: written as memory has it, refused before the statement runs, or failed by
/// the test inside the statement (<c>22P02</c>) where what is computed from a consumed operand does end past the last
/// day.
/// </remarks>
[TestClass]
public sealed class LastDateConsumedOperandTests
{
    private static readonly DateOnly  Start     = new(2026, 1, 1);
    private static readonly LocalDate NodaStart = new(2026, 1, 1);

    private static readonly DateRange      Last     = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
    private static readonly RangeSet<DateRange, DateOnly>   LastSet  = RangeSet<DateRange, DateOnly>.From([Last]);
    private static readonly LocalDateRange NodaLast = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true);

    private static readonly DateRange         Week      = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
    private static readonly RangeSet<DateRange, DateOnly>      Weeks     = RangeSet<DateRange, DateOnly>.From([Week]);
    private static readonly RangeSet<LocalDateRange, LocalDate> NodaWeeks = RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true)]);

    [TestMethod]
    public async Task ALastDayOperandThatIsNotWritten_RunsAndTheRowLoadsAsMemoryHasIt()
    {
        ContainerLifecycle.RequireDatabase();
        await OperandContext.EnsureTable();
        const int id = 87_701;
        var last = Last;
        var nodaLast = NodaLast;

        foreach (var (name, update, expect) in new (string, Func<IQueryable<OperandRow>, Task<int>>, Action<OperandRow>)[]
                 {
                     ("Days = Days.Except(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Except(last))),
                      row => Assert.AreEqual(Weeks.Except(Last), row.Days)),
                     ("Days = Days.Except(the constant)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Except(EF.Constant(last)))),
                      row => Assert.AreEqual(Weeks.Except(Last), row.Days)),
                     ("Days = Days.Intersect(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Intersect(last))),
                      row => Assert.AreEqual(Weeks.Intersect(Last), row.Days)),
                     ("Day = Day.Intersect(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Day.Intersect(last))),
                      row => Assert.AreEqual(Week.Intersect(Last), row.Day)),
                     ("Flag = Days.Union(@last).Count", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Flag, r => r.Days.Union(last).Count)),
                      row => Assert.AreEqual(Weeks.Union(Last).Count, row.Flag)),
                     ("NDays = NDays.Intersect(@nodaLast)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.NDays.Intersect(nodaLast))),
                      row => Assert.AreEqual(NodaWeeks.Intersect(NodaLast), row.NDays)),
                     ("Doc.Days = Days.Except(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => r.Days.Except(last))),
                      row => Assert.AreEqual(Weeks.Except(Last), row.Doc.Days))
                 })
        {
            await Seed(id);
            await using (var c = new OperandContext())
                Assert.AreEqual(1, await update(c.Rows.Where(r => r.Id == id)), name);

            await using var read = new OperandContext();
            expect(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id));
        }
    }

    /// <summary>
    /// Where the last-day range does reach the value written it is still refused before the statement runs: an operand
    /// of a union or a merge, the left operand of a difference, and a value handed to <c>to_jsonb</c>. Where what is
    /// computed from a consumed operand ends past the last day, the test inside the statement fails it. Either way the
    /// row is unchanged and loads.
    /// </summary>
    [TestMethod]
    public async Task ALastDayOperandThatIsWritten_IsStillRefused_AndTheRowLoadsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        await OperandContext.EnsureTable();
        const int id = 87_702;
        var last = Last;
        var lastSet = LastSet;

        foreach (var (name, update) in new (string, Func<IQueryable<OperandRow>, Task<int>>)[]
                 {
                     ("Days = Days.Union(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(last)))),
                     ("Day = Day.Merge(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Day.Merge(last)))),
                     ("Days = @lastSet.Except(Day)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => lastSet.Except(r.Day)))),
                     ("Doc.Days = Days.Union(@last)", rows => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => r.Days.Union(last))))
                 })
        {
            await Seed(id);
            await using (var c = new OperandContext())
                await Assert.ThrowsAsync<InvalidOperationException>(() => update(c.Rows.Where(r => r.Id == id)), name);
            await AssertUnchanged(id, name);
        }

        // (Days ∪ last) ∩ last is last: its operands are consumed, and the value computed ends past the last day.
        await Seed(id);
        await using (var c = new OperandContext())
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(
                () => c.Rows.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(last).Intersect(last))));
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day");
        }
        await AssertUnchanged(id, "Days = Days.Union(@last).Intersect(@last)");
    }

    private static async Task Seed(int id)
    {
        await using var seed = new OperandContext();
        await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        seed.Rows.Add(new OperandRow { Id = id, Day = Week, Days = Weeks, NDays = NodaWeeks, Flag = 0, Doc = new OperandDocument { Days = Weeks } });
        await seed.SaveChangesAsync();
    }

    private static async Task AssertUnchanged(int id, string name)
    {
        await using var read = new OperandContext();
        var row = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(Week, row.Day, name);
        Assert.AreEqual(Weeks, row.Days, name);
        Assert.AreEqual(NodaWeeks, row.NDays, name);
        Assert.AreEqual(0, row.Flag, name);
        Assert.AreEqual(Weeks, row.Doc.Days, name);
    }

    public sealed class OperandRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public int Flag { get; set; }
        public OperandDocument Doc { get; set; } = new();
    }

    public sealed class OperandDocument
    {
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
    }

    private sealed class OperandContext : DbContext
    {
        public DbSet<OperandRow> Rows => Set<OperandRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the tests run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new OperandContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_operand (\"Id\" integer PRIMARY KEY, \"Day\" daterange NOT NULL, \"Days\" datemultirange NOT NULL, "
              + "\"NDays\" datemultirange NOT NULL, \"Flag\" integer NOT NULL, \"Doc\" jsonb NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<OperandRow>(row =>
            {
                row.ToTable("last_date_operand");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
    }
}
