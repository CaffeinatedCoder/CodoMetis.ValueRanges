using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.LegacyTimestamp.IntegrationTests;

/// <summary>
/// Under <c>Npgsql.EnableLegacyTimestampBehavior</c> a <c>timestamptz</c> column meets a <see cref="DateTimeRange"/> or
/// <see cref="DateTimeSet"/> as PostgreSQL converts the pair, in the session's time zone, and nothing of #1026's UTC
/// conversion is made (#1086). Npgsql reads such a column as the process's local clock time there, so memory compares
/// local times, which the session's conversion matches where the two zones are one. Converted in UTC, a value an hour
/// apart from its bound in Berlin's winter matched it, and a day added to it across the change to summer time landed an
/// hour off, without an error. What 10.7.0 refuses in this mode is held refused the same way (<see cref="Refused"/>).
/// </summary>
[TestClass]
public sealed class LegacyTimestampParityTests
{
    private static IEnumerable<(string Name, Expression<Func<LegacyRow, bool>> Where)> Questions() =>
    [
        ("set Contains", r => r.Walls.Contains(r.Created)),
        ("set Contains, computed", r => r.Walls.Contains(r.Created.AddMinutes(30))),
        ("set Add, compared", r => r.Walls.Add(r.Created) == r.Walls),
        ("set Remove", r => r.Walls.Remove(r.Created).Count == r.Walls.Count),
        ("element ==", r => r.Walls.Values.Any(v => v == r.Created)),
        ("lower ==", r => r.Wall.LowerBound() == r.Created),
        ("lower ==, the other way round", r => r.Created == r.Wall.LowerBound()),
        ("upper >", r => r.Wall.UpperBound() > r.Created),
        ("list of value and bound", r => new[] { r.Created, r.Wall.LowerBound()!.Value }.Distinct().Count() == 1),
        ("greatest of value and bound == value", r => new[] { r.Created, r.Wall.LowerBound()!.Value }.Max() == r.Created),
        ("bound ?? value", r => (r.Open.LowerBound() ?? r.Created) == r.Wall.LowerBound()),
        ("condition of bound and value", r => (r.Id > 3 ? r.Wall.LowerBound()!.Value : r.Created) == r.Created),
        ("a day after the bound == a day after the value", r => r.Wall.LowerBound()!.Value.AddDays(1) == r.Created.AddDays(1)),
        // A DateTimeOffset is an instant in either mode: its step is made in UTC, as memory steps it (#1092).
        ("offset bound a day on == the instant a day later", r => r.Span.LowerBound()!.Value.AddDays(1) == r.Later),
        ("control: timestamp column", r => r.Walls.Contains(r.Clock) && r.Wall.LowerBound() == r.Clock)
    ];

    /// <summary>
    /// What 10.7.0 refuses here too, and how: a <c>tsrange</c> has no operator or constructor for a <c>timestamptz</c>
    /// (<c>42883</c>), and <c>Shift</c> by a <see cref="TimeSpan"/> is not translated. Nothing is converted to make them
    /// run, as nothing was; they are held so that none starts to answer otherwise unnoticed.
    /// </summary>
    private static IEnumerable<(string Name, Expression<Func<LegacyRow, bool>> Where, string Refusal)> Refused() =>
    [
        ("range Contains", r => r.Wall.Contains(r.Created), "42883"),
        ("factory", r => DateTimeRange.CreateFinite(r.Created, r.Created.AddHours(1), true, false) == r.Wall, "42883"),
        ("the range a day on Contains the value a day on", r => r.Wall.Shift(TimeSpan.FromDays(1)).Contains(r.Created.AddDays(1)), "not translated")
    ];

    [TestMethod]
    public void TheSwitchAndTheZone_AreInEffect()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsTrue(AppContext.TryGetSwitch("Npgsql.EnableLegacyTimestampBehavior", out var legacy) && legacy,
                      "The switch is not set in this process; see the csproj.");
        Assert.AreEqual(ContainerLifecycle.Zone, TimeZoneInfo.Local.Id, "The process does not run in the zone the tests need.");
    }

    [TestMethod]
    public async Task ATimestamptzValue_IsComparedAsPostgreSqlConvertsIt_InTheProcessZone()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = await Seeded("legacy_questions");
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(rows.All(r => r.Created.Kind == DateTimeKind.Local), "Npgsql does not read the column as local time: the switch is not in effect.");

        var differences = new List<string>();
        foreach (var (name, where) in Questions())
        {
            var compiled = where.Compile();
            var expected = string.Join(",", rows.Where(r => Memory(compiled, r)).Select(r => r.Id));
            string answered;
            try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
            catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
            if (answered != expected) differences.Add($"{name}: memory [{expected}], the query [{answered}]");
        }

        foreach (var (name, where, refusal) in Refused())
        {
            string answered;
            try { answered = "answered [" + string.Join(",", await context.Rows.Where(where).Select(r => r.Id).ToListAsync()) + "]"; }
            catch (PostgresException error) { answered = error.SqlState; }
            catch (InvalidOperationException error) when (error.Message.Contains("could not be translated", StringComparison.Ordinal)) { answered = "not translated"; }
            if (answered != refusal) differences.Add($"{name}: 10.7.0 refuses it ({refusal}), the query {answered}");
        }

        // A value looked up among the bounds of other rows.
        var inBounds = string.Join(",", rows.Where(r => rows.Select(x => x.Wall.LowerBound()!.Value).Contains(r.Created)).Select(r => r.Id));
        var queried  = string.Join(",", await context.Rows.Where(r => context.Rows.Select(x => x.Wall.LowerBound()!.Value).Contains(r.Created)).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync());
        if (queried != inBounds) differences.Add($"value in bounds: memory [{inBounds}], the query [{queried}]");

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    [TestMethod]
    public async Task ExecuteUpdateAndExecuteDelete_AnswerAsMemory_InTheProcessZone()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = await Seeded("legacy_statements");
        var before = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var differences = new List<string>();

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.Rows.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Walls, r => r.Walls.Add(r.Created))
                .SetProperty(r => r.Moved, r => r.Wall.LowerBound()!.Value));
            var after = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            await transaction.RollbackAsync();

            foreach (var (old, row) in before.Zip(after))
            {
                if (row.Walls != old.Walls.Add(old.Created)) differences.Add($"row {row.Id}: Walls holds {row.Walls}, memory {old.Walls.Add(old.Created)}");
                if (row.Moved != old.Wall.LowerBound()) differences.Add($"row {row.Id}: Moved holds {row.Moved:O}, the bound is {old.Wall.LowerBound():O}");
            }
        }

        // A range built from the column: tsrange has no constructor for a timestamptz, in 10.7.0 as here.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            try
            {
                await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Open, r => DateTimeRange.CreateUnboundedEnd(r.Created, true)));
                differences.Add("Open = CreateUnboundedEnd(Created) ran, where 10.7.0 refuses it (42883)");
            }
            catch (PostgresException error) when (error.SqlState == "42883") { }
            await transaction.RollbackAsync();
        }

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.Rows.Where(r => r.Walls.Contains(r.Created)).ExecuteDeleteAsync();
            var left = string.Join(",", await context.Rows.OrderBy(r => r.Id).Select(r => r.Id).ToListAsync());
            var kept = string.Join(",", before.Where(r => !r.Walls.Contains(r.Created)).Select(r => r.Id));
            if (left != kept) differences.Add($"ExecuteDelete left [{left}], memory [{kept}]");
            await transaction.RollbackAsync();
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    [TestMethod]
    public async Task NoValueIsConvertedInUtc()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new LegacyContext(Database("legacy_sql"));
        var sql = context.Rows.Where(r => r.Walls.Contains(r.Created) && r.Wall.LowerBound() == r.Created && r.Wall.LowerBound()!.Value.AddDays(1) == r.Created.AddDays(1))
                         .Select(r => r.Id).ToQueryString();
        Assert.DoesNotContain("AT TIME ZONE", sql, sql);
    }

    private static bool Memory(Func<LegacyRow, bool> where, LegacyRow row)
    {
        try { return where(row); }
        catch (InvalidOperationException) { return false; }
    }

    private static string Database(string name)
        => new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { Database = name, Options = $"-c TimeZone={ContainerLifecycle.Zone}" }.ConnectionString;

    private static async Task<LegacyContext> Seeded(string name)
    {
        var context = new LegacyContext(Database(name));
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        context.Rows.AddRange(Rows());
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return context;
    }

    private static LegacyRow[] Rows()
    {
        LegacyRow Row(int id, DateTime created, DateTime bound) => new()
        {
            Id = id, Created = DateTime.SpecifyKind(created, DateTimeKind.Local), Moved = DateTime.SpecifyKind(created, DateTimeKind.Local), Clock = bound,
            Wall = DateTimeRange.CreateFinite(bound, bound.AddHours(1), true, false), Walls = DateTimeSet.From([bound, bound.AddMinutes(30)]),
            Span = DateTimeOffsetRange.CreateFinite(Instant(created), Instant(created).AddHours(1), true, false), Later = Instant(created).AddHours(24)
        };
        DateTimeOffset Instant(DateTime clock) => new(DateTime.SpecifyKind(clock, DateTimeKind.Unspecified), TimeSpan.Zero);

        var winter = new DateTime(2026, 1, 15, 12, 0, 0);
        var summer = new DateTime(2026, 7, 15, 12, 0, 0);
        return
        [
            Row(1, winter, winter),
            // The bound is the value's UTC clock time: equal in UTC, not in the process's zone.
            Row(2, winter, winter.AddHours(-1)),
            // A day on crosses the change to summer time, then the one back.
            Row(3, new DateTime(2026, 3, 28, 12, 0, 0), new DateTime(2026, 3, 28, 12, 0, 0)),
            Row(4, summer, summer),
            Row(5, summer, summer.AddHours(-2)),
            Row(6, new DateTime(2026, 10, 24, 12, 0, 0), new DateTime(2026, 10, 24, 12, 0, 0))
        ];
    }

    public sealed class LegacyRow
    {
        public int Id { get; set; }

        /// <summary><c>timestamp with time zone</c>, read as the process's local clock time.</summary>
        public DateTime Created { get; set; }

        public DateTime Moved { get; set; }

        /// <summary><c>timestamp without time zone</c>, legacy mode's default for a <see cref="DateTime"/>.</summary>
        public DateTime Clock { get; set; }

        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
        public DateTimeRange Open { get; set; } = DateTimeRange.Infinite;
        public DateTimeSet Walls { get; set; } = DateTimeSet.Empty;
        public DateTimeOffsetRange Span { get; set; } = DateTimeOffsetRange.Empty;

        /// <summary>The instant 24 hours after <see cref="Span"/>'s lower bound.</summary>
        public DateTimeOffset Later { get; set; }
    }

    private sealed class LegacyContext(string connectionString) : DbContext
    {
        public DbSet<LegacyRow> Rows => Set<LegacyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var rows = modelBuilder.Entity<LegacyRow>();
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.Property(r => r.Created).HasColumnType("timestamp with time zone");
            rows.Property(r => r.Moved).HasColumnType("timestamp with time zone");
        }
    }
}
