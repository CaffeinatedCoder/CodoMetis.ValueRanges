using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>ToRangeSet()</c> at the date extremes with the switch set (#487), and the other direction, <c>ToDateSet()</c>
/// and <c>ToYearMonthSet()</c> (#650). The extremes are dates here, so the
/// bridge builds a day's range at each like any other: the maximum merges with the day before it, which it does
/// not while it is an <c>infinity</c> (<c>RangeBridgeParityTests</c>), and every predicate answers as memory does.
/// </summary>
/// <remarks>
/// What this configuration can't do, bridge or not, is read back a date range whose inclusive end is the
/// maximum: the server keeps <c>[…,10000-01-01)</c>, a date neither <see cref="DateOnly"/> nor
/// <see cref="LocalDate"/> can hold (<see cref="InfinityConversionsDisabledTests"/>). So a bridged value holding
/// the maximum, or the month 9999-12, does not load, as saving memory's result and reading it back does not.
/// </remarks>
[TestClass]
public sealed class RangeBridgeInfinityDisabledTests
{
    [TestMethod]
    public async Task ADateSetAtTheMaximum_MergesWithItsNeighbour_AndAnswersAsMemoryDoes()
    {
        var context = await Seeded();
        await using var _ = context;

        var set    = DateSet.From(new DateOnly(9999, 12, 30), DateOnly.MaxValue);
        var memory = set.ToRangeSet();
        Assert.AreEqual(1, memory.Count);

        Assert.AreEqual(1, await context.Rows.Where(r => r.Id == 1).Select(r => r.Days.ToRangeSet().Count).SingleAsync(), "Count: one range, as in memory");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Days.ToRangeSet().Contains(DateOnly.MaxValue)), "Contains(DateOnly.MaxValue)");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Days.ToRangeSet() == memory), "= the value memory computes, sent as a parameter");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Days.ToRangeSet() == r.StoredDays), "= the value memory computes, as EF Core stored it");

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => context.Rows.Where(r => r.Id == 1).Select(r => r.Days.ToRangeSet()).SingleAsync(), "the row ends at 10000-01-01, which no DateOnly holds");
    }

    /// <summary>The minimum is 0001-01-01, a day like any other here, so nothing is set aside at that end.</summary>
    [TestMethod]
    public async Task ADateSetAtTheMinimum_LoadsAsMemoryComputesIt()
    {
        var context = await Seeded();
        await using var _ = context;

        var memory = DateSet.From(DateOnly.MinValue, new DateOnly(1, 1, 2), new DateOnly(2026, 3, 15)).ToRangeSet();

        Assert.AreEqual(memory, await context.Rows.Where(r => r.Id == 2).Select(r => r.Days.ToRangeSet()).SingleAsync());
        Assert.AreEqual(2, await context.Rows.Where(r => r.Id == 2).Select(r => r.Days.ToRangeSet().Count).SingleAsync());
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 2 && r.Days.ToRangeSet() == r.StoredDays));
    }

    [TestMethod]
    public async Task ALocalDateSetAtTheMaximum_MergesWithItsNeighbour_AndAnswersAsMemoryDoes()
    {
        var context = await Seeded();
        await using var _ = context;

        var memory = LocalDateSet.From(new LocalDate(9999, 12, 30), LocalDate.MaxIsoValue).ToRangeSet();

        Assert.AreEqual(1, await context.Rows.Where(r => r.Id == 1).Select(r => r.NodaDays.ToRangeSet().Count).SingleAsync(), "Count: one range, as in memory");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.NodaDays.ToRangeSet().Contains(LocalDate.MaxIsoValue)), "Contains(LocalDate.MaxIsoValue)");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.NodaDays.ToRangeSet() == memory), "= the value memory computes");

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => context.Rows.Where(r => r.Id == 1).Select(r => r.NodaDays.ToRangeSet()).SingleAsync(), "the row ends at 10000-01-01, which no LocalDate holds");
    }

    /// <summary>
    /// 9999-12 ends on 9999-12-31, a date here, so the month steps to <c>10000-01-01</c> like any other and the
    /// arm that ends it at <c>infinity</c> is left out: that is the range saving memory's result stores.
    /// </summary>
    [TestMethod]
    public async Task TheLastMonth_StepsLikeAnyOther_WithoutTheInfinityArm()
    {
        var context = await Seeded();
        await using var _ = context;

        var last   = new YearMonth(9999, 12);
        var memory = YearMonthSet.From(new YearMonth(9999, 11), last).ToRangeSet();

        Assert.AreEqual(
            """
            SELECT COALESCE((
                SELECT range_agg(CASE
                    WHEN NOT (isfinite(vr0.x)) THEN daterange(vr0.x, vr0.x, '[]')
                    ELSE daterange(vr0.x, CAST(vr0.x + INTERVAL '1 month' AS date), '[)')
                END)
                FROM unnest(b."Months") AS vr0(x)
                WHERE vr0.x IS NOT NULL), '{}'::datemultirange)
            FROM bridge_extremes AS b
            """.ReplaceLineEndings("\n"),
            context.Rows.Select(r => r.Months.ToRangeSet()).ToQueryString().ReplaceLineEndings("\n"));

        Assert.AreEqual(1, await context.Rows.Where(r => r.Id == 1).Select(r => r.Months.ToRangeSet().Count).SingleAsync(), "Count: one range, as in memory");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Months.ToRangeSet().Contains(last)), "Contains(9999-12)");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Months.ToRangeSet() == memory), "= the value memory computes");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.Months.ToRangeSet() == r.StoredMonths), "= the value memory computes, as EF Core stored it");

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => context.Rows.Where(r => r.Id == 1).Select(r => r.Months.ToRangeSet()).SingleAsync(), "the row ends at 10000-01-01, which no LocalDate holds");
    }

    /// <summary>
    /// The other direction (#650): with the extremes as dates, a range set ending on the maximum is stored
    /// <c>[…,10000-01-01)</c>, which memory can't load, but the bridge lists its days up to 9999-12-31 and gives back
    /// the set that was saved. The first date is a day like any other.
    /// </summary>
    [TestMethod]
    public async Task TheBridgeToAValueSet_ListsTheExtremesAsDates()
    {
        var context = await Seeded();
        await using var _ = context;

        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.StoredDays.ToDateSet() == r.Days), "row 1: the maximum, as the set that was saved");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 2 && r.StoredDays.ToDateSet() == r.Days), "row 2: the minimum, as the set that was saved");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 1 && r.StoredMonths.ToYearMonthSet() == r.Months), "row 1: 9999-12, as the set that was saved");
        Assert.AreEqual(
            DateSet.From(DateOnly.MinValue, new DateOnly(1, 1, 2), new DateOnly(2026, 3, 15)),
            await context.Rows.Where(r => r.Id == 2).Select(r => r.StoredDays.ToDateSet()).SingleAsync());
    }

    /// <summary>An <c>infinity</c> another tool wrote is no date here, so memory can't load it; the bridge raises.</summary>
    [TestMethod]
    public async Task TheBridgeToAValueSet_RaisesOverAnInfinity()
    {
        var context = await Seeded();
        await using var _ = context;

        var raised = await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(
            () => context.Rows.Where(r => r.Id == 3).Select(r => r.StoredDays.ToDateSet()).SingleAsync());
        Assert.AreEqual("22007", raised.SqlState, raised.MessageText);
        StringAssert.Contains(raised.MessageText, "Cannot enumerate");
    }

    // The methods run in parallel, and PostgreSQL's CREATE TABLE IF NOT EXISTS races with itself, so the table
    // is created and filled once, by whichever test gets here first.
    private static readonly Lazy<Task> Seed = new(async () =>
    {
        await using var context = new BridgeContext();
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE bridge_extremes (
                "Id" integer PRIMARY KEY, "Days" date[] NOT NULL, "NodaDays" date[] NOT NULL, "Months" date[] NOT NULL,
                "StoredDays" datemultirange NOT NULL, "StoredMonths" datemultirange NOT NULL)
            """);

        var atMaximum = DateSet.From(new DateOnly(9999, 12, 30), DateOnly.MaxValue);
        var atMinimum = DateSet.From(DateOnly.MinValue, new DateOnly(1, 1, 2), new DateOnly(2026, 3, 15));
        var months    = YearMonthSet.From(new YearMonth(9999, 11), new YearMonth(9999, 12));
        // Row 1's range sets end inclusively on the last date, which SaveChanges refuses with the switch set
        // (#627), so it is written as SQL, as memory's results would be stored by another tool.
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO bridge_extremes VALUES (1, {0}::date[], {1}::date[], {2}::date[], {3}::datemultirange, {4}::datemultirange)",
            atMaximum.ToString(), "{9999-12-30,9999-12-31}", "{9999-11-01,9999-12-01}",
            atMaximum.ToRangeSet().ToString(), "{[9999-11-01,9999-12-31]}");
        context.Rows.Add(new BridgeRow { Id = 2, Days = atMinimum, StoredDays = atMinimum.ToRangeSet() });
        await context.SaveChangesAsync();

        // Row 3: an infinity another tool wrote, which no date reads as here. The braces are doubled for the format string.
        await context.Database.ExecuteSqlRawAsync(
            """INSERT INTO bridge_extremes VALUES (3, '{{}}', '{{}}', '{{}}', '{{[2026-01-01,infinity)}}', '{{}}')""");
    });

    private static async Task<BridgeContext> Seeded()
    {
        ContainerLifecycle.RequireDatabase();
        await Seed.Value;
        return new BridgeContext();
    }

    public sealed class BridgeRow
    {
        public int Id { get; set; }
        public DateSet Days { get; set; } = DateSet.Empty;
        public LocalDateSet NodaDays { get; set; } = LocalDateSet.Empty;
        public YearMonthSet Months { get; set; } = YearMonthSet.Empty;
        public DateRangeSet StoredDays { get; set; } = DateRangeSet.Empty;
        public YearMonthRangeSet StoredMonths { get; set; } = YearMonthRangeSet.Empty;
    }

    private sealed class BridgeContext : DbContext
    {
        public DbSet<BridgeRow> Rows => Set<BridgeRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<BridgeRow>(row =>
            {
                row.ToTable("bridge_extremes");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
