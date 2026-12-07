using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="YearMonthRange"/> in SQL with <c>Npgsql.DisableDateTimeInfinityConversions</c> set
/// (#691). No row that loads holds an infinity here: an end in 9999-12 is refused at the write
/// (<c>LastDateRefusalTests</c>), -9998-01 is before PostgreSQL's earliest date, and an exclusive end before 9999-12 is
/// stored as <c>9999-12-01)</c>, which loads and measures. So memory measures every finite range, and the SQL does too,
/// to its last month. <c>MonthLengthParityTests</c> holds the rest with the switch off.
/// </summary>
/// <remarks>
/// An <c>infinity</c> another tool wrote loads as no value, and a finite <c>10000-01-01)</c> as no <see cref="LocalDate"/>,
/// so memory has no answer and the row fails to load. The guard still keeps the query from failing on the server: the
/// length is NULL.
/// </remarks>
[TestClass]
public sealed class MonthLengthInfinityDisabledTests
{
    private static readonly LengthRow[] Rows =
    [
        new() { Id = 1, Month = YearMonthRange.CreateFinite(new YearMonth(1, 1), new YearMonth(9999, 12), endInclusive: false) },
        new() { Id = 2, Month = YearMonthRange.CreateFinite(new YearMonth(-4713, 12), new YearMonth(9999, 11)) },
        new() { Id = 3, Month = YearMonthRange.CreateFinite(new YearMonth(2025, 11), new YearMonth(2026, 2)) },
        new() { Id = 4, Month = YearMonthRange.Empty }
    ];

    [TestMethod]
    public async Task MonthLength_AtTheFiniteExtremes_AnswersWhatMemoryAnswers()
    {
        var context = await Seeded();
        await using var _ = context;

        var loaded = await context.Rows.AsNoTracking().Where(r => r.Id <= 4).OrderBy(r => r.Id).ToListAsync();
        Assert.AreEqual(new YearMonth(9999, 11), loaded[0].Month.UpperBound(), "An exclusive end in 9999-12 loads as a closed end in 9999-11");
        Assert.AreEqual(119_987, loaded[0].Month.Length, "and memory measures it.");
        Assert.IsNotNull(loaded[1].Month.Length, "The widest range memory measures.");

        var server = await context.Rows.Where(r => r.Id <= 4).OrderBy(r => r.Id).Select(r => new { r.Id, r.Month.Length }).ToListAsync();
        CollectionAssert.AreEqual(loaded.Select(r => (r.Id, r.Month.Length)).ToList(),
                                  server.Select(r => (r.Id, r.Length)).ToList(), "Select");

        CollectionAssert.AreEqual(loaded.Where(r => r.Month.Length > 3).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Month.Length > 3).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Month.Length > 3)");
    }

    [TestMethod]
    [DataRow(5, DisplayName = "[2026-01-01,infinity]")]
    [DataRow(6, DisplayName = "[-infinity,2026-02-01)")]
    [DataRow(7, DisplayName = "[2026-01-01,10000-01-01)")]
    public async Task MonthLength_OverABoundNoDateLoadsAs_IsNull_WhereTheRowFailsToLoad(int id)
    {
        var context = await Seeded();
        await using var _ = context;

        await Assert.ThrowsAsync<Exception>(() => context.Rows.AsNoTracking().SingleAsync(r => r.Id == id),
                                            "the bound is no LocalDate here, so the row does not load");

        Assert.IsNull(await context.Rows.Where(r => r.Id == id).Select(r => r.Month.Length).SingleAsync());
    }

    // The methods run in parallel, so the table is created and filled once, by whichever test gets here first.
    private static readonly Lazy<Task> Seed = new(async () =>
    {
        await using var context = new LengthContext();
        await context.Database.ExecuteSqlRawAsync(
            """CREATE TABLE month_length_extremes ("Id" integer PRIMARY KEY, "Month" daterange NOT NULL)""");

        context.Rows.AddRange(Rows);
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO month_length_extremes VALUES
                (5, '[2026-01-01,infinity]'), (6, '[-infinity,2026-02-01)'), (7, '[2026-01-01,10000-01-01)')
            """);
    });

    private static async Task<LengthContext> Seeded()
    {
        ContainerLifecycle.RequireDatabase();
        await Seed.Value;
        return new LengthContext();
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
    }

    private sealed class LengthContext : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LengthRow>(row =>
            {
                row.ToTable("month_length_extremes");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
