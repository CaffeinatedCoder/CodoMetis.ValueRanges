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
        ("lower ==", r => r.Wall.LowerBound() == r.Created),
        ("lower ==, the other way round", r => r.Created == r.Wall.LowerBound()),
        ("upper >", r => r.Wall.UpperBound() > r.Created),
        ("list of value and bound", r => new[] { r.Created, r.Wall.LowerBound()!.Value }.Distinct().Count() == 1),
        ("greatest of value and bound == value", r => new[] { r.Created, r.Wall.LowerBound()!.Value }.Max() == r.Created),
        ("bound ?? value", r => (r.Open.LowerBound() ?? r.Created) == r.Wall.LowerBound()),
        ("condition of bound and value", r => (r.Id > 3 ? r.Wall.LowerBound()!.Value : r.Created) == r.Created),
        ("a day after the bound == a day after the value", r => r.Wall.LowerBound()!.Value.AddDays(1) == r.Created.AddDays(1)),
        // A DateTimeOffset is an instant in either mode: its step is made in UTC, as memory steps it (#1092).
        // One brought together with a clock time is the session's, as 10.8.0 has it.
        ("set Add of UtcDateTime or the bound", r => r.Walls.Add(r.Id < 0 ? r.Later.UtcDateTime : r.Wall.LowerBound()!.Value) == r.Walls),
        // UtcDateTime is a UTC clock time in either mode: the range was asked with the timestamptz it is in SQL (42883).
        ("range Contains the offset of its bound, in UTC", r => r.Id > 0 && !r.Wall.Contains(((DateTimeOffset)r.Wall.LowerBound()!.Value).UtcDateTime.AddDays(1))),
        // The clock time of a timestamp(3) with time zone is declared as a moment. It was converted in UTC once more (42883).
        ("range Contains the clock time of the least of a timestamptz(3) and a bound", r => Year.Contains(new[] { r.Later3, r.Span.LowerBound()!.Value }.Min().DateTime)),
        ("offset bound a day on == the instant a day later", r => r.Span.LowerBound()!.Value.AddDays(1) == r.Later),
        // Stored as a DateTime, it is read on the process's clock as any DateTime is, and steps there.
        ("a day after an offset stored as a DateTime == the offset a day later", r => r.Span.LowerBound()!.Value.AddDays(1) == r.Later && r.Stamped.AddDays(1) == r.StampedNext),
        ("set Contains the UtcDateTime of an offset stored as a DateTime", r => r.Walls.Contains(r.Stamped.UtcDateTime)),
        ("set Contains the UtcDateTime of the least of an offset stored as a DateTime and a bound", r => r.Walls.Contains(new[] { r.Stamped, r.Span.LowerBound()!.Value }.Min().UtcDateTime)),
        ("control: timestamp column", r => r.Walls.Contains(r.Clock) && r.Wall.LowerBound() == r.Clock)
    ];

    private static readonly DateTimeRange Year = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), true, false);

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

    /// <summary>A step by a parameter, which can have days in it as far as the statement says.</summary>
    private static int Months => 3;

    /// <summary>
    /// What 10.8.0 selected and computed in memory, or in SQL, and answers so again (#1055): a part of a value that may be the bound or
    /// the column, <c>(test ? r.Created : bound).Hour</c>, which SQL reads in UTC; the time of day of a <see cref="DateTimeOffset"/>
    /// in a JSON document, which keeps its offset there and has the local one once SQL's value is read; a step of <c>bound ?? x.UtcDateTime</c>, a <see cref="DateTime"/>'s whatever its SQL's type.
    /// </summary>
    private static IEnumerable<(string Name, Func<IQueryable<LegacyRow>, System.Collections.IEnumerable> Ask)> Projections() =>
    [
        ("hour", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour)),
        ("day of the week", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).DayOfWeek)),
        ("date", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Date)),
        ("time of day", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).TimeOfDay)),
        ("hour of ??", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Created).Hour)),
        ("hour of the greatest", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Wall.LowerBound()!.Value, r.Created }.Max().Hour)),
        // Of a conversion 10.8.0 read a part in SQL, on the clock it names.
        ("hour of the universal time", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Created).ToUniversalTime().Hour)),
        ("hour compared with the bound's", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour == r.Wall.LowerBound()!.Value.Hour)),
        ("hour in an object", q => q.OrderBy(r => r.Id).Select(r => new { r.Id, Hour = (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour })),
        ("hour in an object in an object", q => q.OrderBy(r => r.Id).Select(r => new { r.Id, Of = new { Hour = (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour } })),
        ("hour of a projected value", q => q.OrderBy(r => r.Id).Select(r => new { r.Id, At = r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value }).Select(x => x.At.Hour)),
        ("hour behind Distinct", q => q.Distinct().OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour)),
        ("hour behind Take", q => q.OrderBy(r => r.Id).Take(4).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour)),
        ("hour in an object, Distinct on top", q => q.Select(r => new { r.Id, Hour = (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour }).Distinct().AsEnumerable().OrderBy(x => x.Id)),
        ("hour, DefaultIfEmpty on top", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour).DefaultIfEmpty()),
        ("hour before Skip and Take", q => q.OrderBy(r => r.Id).Select(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour).Skip(1).Take(4)),
        ("hour of a document's value ?? the bound", q => q.OrderBy(r => r.Id).Select(r => (r.Note.At ?? r.Wall.LowerBound()!.Value).Hour)),
        ("hour of bound ?? UtcDateTime", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Later.UtcDateTime).Hour)),
        ("time of day of an offset's bound in a column", q => q.OrderBy(r => r.Id).Select(r => r.Span.LowerBound()!.Value.TimeOfDay)),
        ("time of day of an offset's bound in a document", q => q.OrderBy(r => r.Id).Select(r => r.Note.Span.LowerBound()!.Value.TimeOfDay)),
        ("three months after bound ?? UtcDateTime", q => q.OrderBy(r => r.Id).Select(r => (r.Wall.LowerBound() ?? r.Later.UtcDateTime).AddMonths(Months)))
    ];

    [TestMethod]
    public async Task APartOfAColumnOrABound_IsSelectedAsIn10_8_0()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = await Seeded("legacy_projections");
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        var differences = new List<string>();
        foreach (var (name, ask) in Projections())
        {
            var expected = string.Join("|", ask(rows.AsQueryable()).Cast<object>());
            string answered;
            try { answered = string.Join("|", ask(context.Rows).Cast<object>()); }
            catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
            if (answered != expected) differences.Add($"{name}: memory [{expected}], the query [{answered}]");
        }

        // 10.8.0 refuses such a part in a filter and an ordering. It runs there, in SQL, and is not moved into memory.
        foreach (var (name, query) in new (string, IQueryable<int>)[]
                 {
                     ("filter", context.Rows.Where(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour >= 0).OrderBy(r => r.Id).Select(r => r.Id)),
                     ("ordering", context.Rows.OrderBy(r => (r.Id % 2 == 0 ? r.Created : r.Wall.LowerBound()!.Value).Hour).ThenBy(r => r.Id).Select(r => r.Id))
                 })
        {
            Assert.Contains("date_part('hour'", query.ToQueryString(), name);
            Assert.HasCount(rows.Count, await query.ToListAsync(), name);
        }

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
            Span = DateTimeOffsetRange.CreateFinite(Instant(created), Instant(created).AddHours(1), true, false), Later = Instant(created).AddHours(24), Later3 = Instant(created).AddHours(24),
            Stamped = new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Local)), StampedNext = new DateTimeOffset(DateTime.SpecifyKind(created.AddDays(1), DateTimeKind.Local)),
            Note = new LegacyNote { At = DateTime.SpecifyKind(created, DateTimeKind.Utc), Span = DateTimeOffsetRange.CreateFinite(Instant(created), Instant(created).AddHours(1), true, false) }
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

        /// <summary>An owned type stored as JSON.</summary>
        public LegacyNote Note { get; set; } = new();

        /// <summary>The instant 24 hours after <see cref="Span"/>'s lower bound.</summary>
        public DateTimeOffset Later { get; set; }

        /// <summary><see cref="Later"/> as a <c>timestamp(3) with time zone</c>.</summary>
        public DateTimeOffset Later3 { get; set; }

        /// <summary>Stored as a <see cref="DateTime"/> by a converter that takes what it reads for UTC.</summary>
        public DateTimeOffset Stamped { get; set; }

        /// <summary>The same clock time as <see cref="Stamped"/>'s, a day later.</summary>
        public DateTimeOffset StampedNext { get; set; }
    }

    public sealed class LegacyNote
    {
        public DateTimeOffsetRange Span { get; set; } = DateTimeOffsetRange.Empty;
        public DateTime? At { get; set; }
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
            rows.Property(r => r.Later3).HasColumnType("timestamp(3) with time zone");
            foreach (var stamp in new[] { rows.Property(r => r.Stamped), rows.Property(r => r.StampedNext) })
                stamp.HasColumnType("timestamp with time zone").HasConversion(v => v.UtcDateTime, v => new DateTimeOffset(v.Ticks, TimeSpan.Zero));
            rows.OwnsOne(r => r.Note, note =>
            {
                note.ToJson();
                note.Property(n => n.At).HasColumnType("timestamp with time zone");
            });
        }
    }
}
