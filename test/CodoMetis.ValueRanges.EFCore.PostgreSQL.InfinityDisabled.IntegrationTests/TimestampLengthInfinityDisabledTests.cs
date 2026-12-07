using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>Length</c> on the timestamp ranges in SQL with <c>Npgsql.DisableDateTimeInfinityConversions</c> set (#684).
/// The extremes are finite values here: <see cref="DateTime.MinValue"/> is stored as <c>0001-01-01 00:00:00</c> and
/// loads as itself, so memory measures it <see langword="null"/>, and <see cref="DateTime.MaxValue"/> is stored as
/// its last microsecond, which loads as a finite bound, so memory measures it. The SQL answers the same, because it
/// tests the bound that loads as the minimum, not <c>-infinity</c> alone. <c>TimestampLengthParityTests</c> holds
/// the rest with the switch off.
/// </summary>
/// <remarks>
/// An <c>infinity</c> another tool wrote loads as no value here, so memory has no answer, and the row fails to
/// load. The guard still keeps the query from failing on the server: the length is NULL. The NodaTime minimum is
/// before PostgreSQL's earliest timestamp, so it cannot be stored in this configuration and is not here.
/// </remarks>
[TestClass]
public sealed class TimestampLengthInfinityDisabledTests
{
    private static readonly DateTime Wall          = new(2026, 3, 15, 10, 20, 30);
    private static readonly DateTime FirstMeasured = new(1, 1, 1, 0, 0, 0, 0, 1);
    private static readonly Instant  Noda          = Instant.FromUtc(2026, 3, 15, 10, 20, 30);

    private static readonly LengthRow[] Rows =
    [
        new()
        {
            Id     = 1,
            Local  = DateTimeRange.CreateFinite(DateTime.MinValue, DateTime.MaxValue, endInclusive: true),
            Offset = DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, endInclusive: true),
            Window = InstantRange.CreateFinite(Instant.FromUtc(1, 1, 1, 0, 0), Instant.MaxValue, endInclusive: true)
        },
        new()
        {
            Id     = 2,
            Local  = DateTimeRange.CreateFinite(Wall, DateTime.MaxValue, endInclusive: true),
            Offset = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(Wall, TimeSpan.Zero), DateTimeOffset.MaxValue),
            Window = InstantRange.CreateFinite(Noda, Instant.MaxValue)
        },
        new()
        {
            Id     = 3,
            Local  = DateTimeRange.CreateFinite(FirstMeasured, Wall),
            Offset = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(FirstMeasured, TimeSpan.Zero), new DateTimeOffset(Wall, TimeSpan.Zero)),
            Window = InstantRange.CreateFinite(Instant.FromUtc(-4713, 11, 24, 0, 0), Noda)
        },
        new() { Id = 4, Local = DateTimeRange.Empty, Offset = DateTimeOffsetRange.Empty, Window = InstantRange.Empty }
    ];

    [TestMethod]
    public async Task TimestampLength_AtTheFiniteExtremes_AnswersWhatMemoryAnswers()
    {
        var context = await Seeded();
        await using var _ = context;

        var loaded = await context.Rows.AsNoTracking().Where(r => r.Id <= 4).OrderBy(r => r.Id).ToListAsync();
        Assert.AreEqual(DateTime.MinValue, loaded[0].Local.LowerBound(), "DateTime.MinValue is stored finite and loads as itself.");
        Assert.IsNull(loaded[0].Local.Length, "so memory does not measure from it.");
        Assert.AreEqual(new DateTime(9999, 12, 31, 23, 59, 59, 999, 999), loaded[1].Local.UpperBound(), "DateTime.MaxValue is stored as its last microsecond.");
        Assert.IsNotNull(loaded[1].Local.Length, "so memory measures to it.");

        var server = await context.Rows.Where(r => r.Id <= 4).OrderBy(r => r.Id)
                                  .Select(r => new { r.Id, Local = r.Local.Length, Offset = r.Offset.Length, Window = r.Window.Length }).ToListAsync();
        CollectionAssert.AreEqual(loaded.Select(r => (r.Id, r.Local.Length, r.Offset.Length, r.Window.Length)).ToList(),
                                  server.Select(r => (r.Id, r.Local, r.Offset, r.Window)).ToList(), "Select");

        CollectionAssert.AreEqual(loaded.Where(r => r.Local.Length == null).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Local.Length == null).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Local.Length == null)");
        CollectionAssert.AreEqual(loaded.Where(r => r.Offset.Length == null).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Offset.Length == null).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Offset.Length == null)");
        CollectionAssert.AreEqual(loaded.Where(r => r.Window.Length > Duration.FromDays(1)).Select(r => r.Id).ToList(),
                                  await context.Rows.Where(r => r.Id <= 4 && r.Window.Length > Duration.FromDays(1)).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(),
                                  "Where(Window.Length > 1 day)");
    }

    [TestMethod]
    public async Task TimestampLength_OverAnInfinityAnotherToolWrote_IsNull_WhereTheRowFailsToLoad()
    {
        var context = await Seeded();
        await using var _ = context;

        await Assert.ThrowsExactlyAsync<InvalidCastException>(() => context.Rows.AsNoTracking().SingleAsync(r => r.Id == 5),
                                                             "infinity is no DateTime here, so the row does not load");

        var lengths = await context.Rows.Where(r => r.Id == 5).Select(r => new { Local = r.Local.Length, Offset = r.Offset.Length, Window = r.Window.Length }).SingleAsync();
        Assert.IsNull(lengths.Local);
        Assert.IsNull(lengths.Offset);
        Assert.IsNull(lengths.Window);
    }

    // The methods run in parallel, so the table is created and filled once, by whichever test gets here first.
    private static readonly Lazy<Task> Seed = new(async () =>
    {
        await using var context = new LengthContext();
        await context.Database.ExecuteSqlRawAsync(
            """CREATE TABLE timestamp_length_extremes ("Id" integer PRIMARY KEY, "Local" tsrange NOT NULL, "Offset" tstzrange NOT NULL, "Window" tstzrange NOT NULL)""");

        context.Rows.AddRange(Rows);
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO timestamp_length_extremes VALUES
                (5, '[2026-01-01,infinity)', '[-infinity,2026-01-01+00)', '[2026-01-01+00,infinity]')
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

        public DateTimeRange Local { get; set; } = DateTimeRange.Empty;

        public DateTimeOffsetRange Offset { get; set; } = DateTimeOffsetRange.Empty;

        public InstantRange Window { get; set; } = InstantRange.Empty;
    }

    private sealed class LengthContext : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LengthRow>(row =>
            {
                row.ToTable("timestamp_length_extremes");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
