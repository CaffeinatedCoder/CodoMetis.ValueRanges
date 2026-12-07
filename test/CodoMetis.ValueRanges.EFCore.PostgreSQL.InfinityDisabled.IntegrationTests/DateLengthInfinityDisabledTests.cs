using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>Length</c> on the date ranges in SQL with <c>Npgsql.DisableDateTimeInfinityConversions</c> set (#689). The
/// extremes are finite dates here: <see cref="DateOnly.MinValue"/> is stored as 0001-01-01 and loads as itself, and
/// an exclusive end on <see cref="DateOnly.MaxValue"/> is stored as <c>9999-12-31)</c> and loads as a closed end on
/// 9999-12-30, so memory measures both <see langword="null"/>. The SQL answers the same, because it tests the bounds
/// that load as those days, not <c>infinity</c> alone. A <see cref="LocalDate"/> 0001-01-01 is a plain date, which
/// memory measures from. <c>DateLengthParityTests</c> holds the rest with the switch off.
/// </summary>
/// <remarks>
/// An inclusive end on the last date is refused at the write in this configuration (<c>LastDateRefusalTests</c>), and
/// <see cref="LocalDate.MinIsoValue"/> is before PostgreSQL's earliest date, so neither is here. An <c>infinity</c>
/// another tool wrote loads as no value, so memory has no answer, and the row fails to load. The guard still keeps
/// the query from failing on the server: the length is NULL.
/// </remarks>
[TestClass]
public sealed class DateLengthInfinityDisabledTests
{
    private static readonly DateOnly  Day  = new(2026, 3, 15);
    private static readonly LocalDate Noda = new(2026, 3, 15);

    private static readonly LengthRow[] Rows =
    [
        new()
        {
            Id     = 1,
            Day    = DateRange.CreateFinite(DateOnly.MinValue, DateOnly.MaxValue, endInclusive: false),
            Noda   = LocalDateRange.CreateFinite(new LocalDate(1, 1, 1), LocalDate.MaxIsoValue, endInclusive: false)
        },
        new()
        {
            Id     = 2,
            Day    = DateRange.CreateFinite(new DateOnly(1, 1, 3), new DateOnly(9999, 12, 30), endInclusive: false),
            Noda   = LocalDateRange.CreateFinite(new LocalDate(-4713, 11, 24), new LocalDate(9999, 12, 30), endInclusive: false)
        },
        new()
        {
            Id     = 3,
            Day    = DateRange.CreateFinite(new DateOnly(1, 1, 2), Day),
            Noda   = LocalDateRange.CreateFinite(new LocalDate(1, 1, 1), Noda)
        },
        new() { Id = 4, Day = DateRange.Empty, Noda = LocalDateRange.Empty }
    ];

    [TestMethod]
    public async Task DateLength_AtTheFiniteExtremes_AnswersWhatMemoryAnswers()
    {
        var context = await Seeded();
        await using var _ = context;

        var loaded = await context.Rows.AsNoTracking().Where(r => r.Id <= 4).OrderBy(r => r.Id).ToListAsync();
        Assert.AreEqual(DateOnly.MinValue, loaded[0].Day.LowerBound(), "DateOnly.MinValue is stored finite and loads as itself.");
        Assert.AreEqual(new DateOnly(9999, 12, 30), loaded[0].Day.UpperBound(), "An exclusive end on DateOnly.MaxValue loads as a closed end on 9999-12-30.");
        Assert.IsNull(loaded[0].Day.Length, "so memory measures neither.");
        Assert.IsNull(loaded[0].Noda.Length, "nor the LocalDateRange to 9999-12-30.");
        Assert.IsNotNull(loaded[1].Day.Length, "The widest DateRange memory measures.");
        Assert.IsNotNull(loaded[2].Noda.Length, "A LocalDate 0001-01-01 is a plain date.");

        var server = await context.Rows.Where(r => r.Id <= 4).OrderBy(r => r.Id)
                                  .Select(r => new { r.Id, Day = r.Day.Length, Noda = r.Noda.Length }).ToListAsync();
        CollectionAssert.AreEqual(loaded.Select(r => (r.Id, r.Day.Length, r.Noda.Length)).ToList(),
                                  server.Select(r => (r.Id, r.Day, r.Noda)).ToList(), "Select");

        CollectionAssert.AreEqual(loaded.Where(r => r.Day.Length == null).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Day.Length == null).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Day.Length == null)");
        CollectionAssert.AreEqual(loaded.Where(r => r.Noda.Length > 31).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Noda.Length > 31).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Noda.Length > 31)");
    }

    [TestMethod]
    public async Task DateLength_OverAnInfinityAnotherToolWrote_IsNull_WhereTheRowFailsToLoad()
    {
        var context = await Seeded();
        await using var _ = context;

        await Assert.ThrowsExactlyAsync<InvalidCastException>(() => context.Rows.AsNoTracking().SingleAsync(r => r.Id == 5),
                                                             "infinity is no DateOnly here, so the row does not load");

        var lengths = await context.Rows.Where(r => r.Id == 5).Select(r => new { Day = r.Day.Length, Noda = r.Noda.Length }).SingleAsync();
        Assert.IsNull(lengths.Day);
        Assert.IsNull(lengths.Noda);
    }

    // The methods run in parallel, so the table is created and filled once, by whichever test gets here first.
    private static readonly Lazy<Task> Seed = new(async () =>
    {
        await using var context = new LengthContext();
        await context.Database.ExecuteSqlRawAsync(
            """CREATE TABLE date_length_extremes ("Id" integer PRIMARY KEY, "Day" daterange NOT NULL, "Noda" daterange NOT NULL)""");

        context.Rows.AddRange(Rows);
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            """INSERT INTO date_length_extremes VALUES (5, '[2026-01-01,infinity)', '(-infinity,2026-01-01)')""");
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

        public DateRange Day { get; set; } = DateRange.Empty;

        public LocalDateRange Noda { get; set; } = LocalDateRange.Empty;
    }

    private sealed class LengthContext : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LengthRow>(row =>
            {
                row.ToTable("date_length_extremes");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
