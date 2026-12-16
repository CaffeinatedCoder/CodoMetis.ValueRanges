using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;
using DateRangeSet = CodoMetis.ValueRanges.RangeSet<CodoMetis.ValueRanges.DateRange, System.DateOnly>;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// No write leaves a date range its type cannot load, and none that loads is refused, with Npgsql's infinity conversions
/// on: <see cref="UnloadableDateRangeGrid"/> asked over both ends and every carrier (#976, #1015, #1019).
/// </summary>
[TestClass]
public sealed class UnloadableDateRangeTests
{
    [TestMethod]
    public async Task EveryDateRange_IsRefusedExactlyWhereItsRowWouldNotLoad()
    {
        ContainerLifecycle.RequireDatabase();

        var (cells, refused, disagreements) = await UnloadableDateRangeGrid.Run(ContainerLifecycle.ConnectionString!);

        Console.WriteLine($"Unloadable date ranges: {cells} cells, {refused} refused, {disagreements.Count} disagreements");
        Assert.IsGreaterThan(0, refused);
        Assert.IsEmpty(disagreements, $"{disagreements.Count} of {cells} cells:\n{string.Join("\n", disagreements)}");
    }

    /// <summary>
    /// The row of #1019 as the guide shows it, a start computed two days before 0001-01-02: the statement fails, in a
    /// column, a range set and a property inside a JSON column, and the row stays as it was. <c>LocalDateRange</c> has no
    /// such example: <c>LocalDate.PlusDays</c> does not translate.
    /// </summary>
    [TestMethod]
    public async Task AStartComputedBeforeTheFirstDay_FailsWhenTheStatementRuns_AndTheRowIsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        var held = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7));
        await FirstDayContext.Seed(new FirstDayRow { Id = 1, Day = new DateOnly(1, 1, 2), Period = held, Blocked = DateRangeSet.From([held]), Doc = new() { Period = held } });

        await using var context = new FirstDayContext();
        var rows = context.Rows.Where(b => b.Id == 1);
        foreach (var (name, setters) in new (string, Action<UpdateSettersBuilder<FirstDayRow>>)[]
                 {
                     ("Period", s => s.SetProperty(b => b.Period, b => DateRange.CreateUnboundedEnd(b.Day.AddDays(-2), true))),
                     ("Blocked", s => s.SetProperty(b => b.Blocked, b => b.Blocked.Union(DateRange.CreateFinite(b.Day.AddDays(-2), b.Day, true, true)))),
                     ("Doc.Period", s => s.SetProperty(b => b.Doc.Period, b => DateRange.CreateFinite(b.Day.AddDays(-2), b.Day, true, true))),
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(() => rows.ExecuteUpdateAsync(setters), name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day or before the first", name);
            StringAssert.Contains(raised.MessageText, "0001-12-31 BC", name);
        }

        // One day later it is the first day, sent by the statement as that date.
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(b => b.Doc.Period, b => DateRange.CreateUnboundedEnd(b.Day.AddDays(-1), true))));
        var row = await context.Rows.AsNoTracking().SingleAsync(b => b.Id == 1);
        Assert.AreEqual(held, row.Period);
        Assert.AreEqual(DateRangeSet.From([held]), row.Blocked);
        Assert.AreEqual(DateRange.CreateUnboundedEnd(DateOnly.MinValue, true), row.Doc.Period);
    }

    /// <summary>
    /// A <c>DateRange[]</c> or <c>List&lt;DateRange&gt;</c> with no column type is mapped to <c>daterange[]</c>, but Npgsql binds
    /// it as a multirange, so a <c>datemultirange</c> column is the one it saves into. A statement that copies it runs, and one
    /// that would leave the row unreadable fails as for any other array.
    /// </summary>
    [TestMethod]
    public async Task AnArrayWithoutAColumnType_OnADatemultirangeColumn_IsCopied_AndTestedPerRange()
    {
        ContainerLifecycle.RequireDatabase();
        var week = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7));
        var open = DateRange.CreateFinite(new DateOnly(2027, 1, 1), DateOnly.MaxValue, true, true);
        await using var context = new MultirangeArrayContext();
        await context.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS multirange_array; CREATE TABLE multirange_array (\"Id\" integer PRIMARY KEY, \"Array\" datemultirange NOT NULL, \"List\" datemultirange NOT NULL)");
        context.AddRange(new MultirangeArrayRow { Id = 1 }, new MultirangeArrayRow { Id = 2, Array = [week, open], List = [week, open] });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var pairs = context.Rows.Where(r => r.Id == 1).Join(context.Rows.Where(o => o.Id == 2), r => 1, o => 1, (r, o) => new { R = r, O = o });
        Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Array, x => x.O.Array).SetProperty(x => x.R.List, x => x.O.List)));
        var copied = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 1);
        CollectionAssert.AreEqual(new[] { week, open }, copied.Array);
        CollectionAssert.AreEqual(new[] { week, open }, copied.List);

        await context.Database.ExecuteSqlRawAsync(
            "UPDATE multirange_array SET \"Array\" = '{{[2020-01-01,2020-02-01),[2026-01-01,10000-01-01)}}', \"List\" = '{{[0001-12-31 BC,2026-01-01)}}' WHERE \"Id\" = 2");
        foreach (var (name, stored, statement) in new (string, string, Func<Task<int>>)[]
                 {
                     ("DateRange[]", "10000-01-01", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Array, x => x.O.Array))),
                     ("List<DateRange>", "0001-12-31 BC", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.List, x => x.O.List)))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(statement, name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, $"{name} cannot reach past the last day or before the first", name);
            StringAssert.Contains(raised.MessageText, stored, name);
        }

        CollectionAssert.AreEqual(new[] { week, open }, (await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 1)).Array);
    }

    /// <summary>The refusal names an array of range sets as C# writes it.</summary>
    [TestMethod]
    public async Task AnArrayOfRangeSets_IsNamedAsCSharpWritesIt()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new SetArrayContext();
        await context.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS set_array; CREATE TABLE set_array (\"Id\" integer PRIMARY KEY, \"Sets\" datemultirange[] NOT NULL, \"Others\" datemultirange[] NOT NULL); "
          + "INSERT INTO set_array VALUES (1, '{{}}', ARRAY['{{[2026-01-01,10000-01-01)}}'::datemultirange])");
        var raised = await Assert.ThrowsAsync<PostgresException>(() => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Sets, r => r.Others)));
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, "RangeSet<DateRange, DateOnly>[] cannot reach past the last day");
    }

    /// <summary>
    /// With the infinity conversions on, <c>SaveChanges</c> looks at entities only in a model that maps an
    /// <c>NpgsqlRange&lt;DateTime&gt;</c> to a date range column, and the only one may be in a complex property, nested too.
    /// </summary>
    [TestMethod]
    public async Task TheOnlyDateRangeOfAModel_InAComplexProperty_IsRefusedBySaveChanges()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new OnlyComplexContext();
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS only_complex; CREATE TABLE only_complex (\"Id\" integer PRIMARY KEY, \"Moment\" daterange NOT NULL)");
        context.Add(new OnlyComplexRow { Id = 1, Outer = new() { Inner = new() { Moment = Until(new DateTime(9999, 12, 30)) } } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        Assert.IsFalse((await context.Rows.AsNoTracking().SingleAsync()).Outer.Inner.Moment.IsEmpty);

        context.Add(new OnlyComplexRow { Id = 2, Outer = new() { Inner = new() { Moment = Until(new DateTime(9999, 12, 31)) } } });
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        StringAssert.Contains(refused.Message, "on the last date its type holds");
        Assert.AreEqual(1, await context.Rows.CountAsync());

        static NpgsqlTypes.NpgsqlRange<DateTime> Until(DateTime last) => new(new DateTime(2026, 1, 1), true, last, true);
    }

    /// <summary>The guide's statement for rows 10.x stored: read from the page, it touches those that don't load only.</summary>
    [TestMethod]
    public async Task TheGuidesRepairStatement_CutsARangeAtTheFirstDay_AndLeavesOneThatLoads()
    {
        ContainerLifecycle.RequireDatabase();
        (string Stored, string Repaired)[] rows =
        [
            ("[0001-12-31 BC,)", "[0001-01-01,)"), ("[0044-03-15 BC,2026-01-01)", "[0001-01-01,2026-01-01)"), ("(,0001-12-31 BC)", "empty"),
            ("[-infinity,2026-01-01)", "[-infinity,2026-01-01)"), ("(,2026-01-01)", "(,2026-01-01)"), ("(,0001-01-01)", "(,0001-01-01)"),
            ("[0001-01-01,2026-01-01)", "[0001-01-01,2026-01-01)"), ("[2026-01-01,infinity]", "[2026-01-01,infinity]"), ("empty", "empty")
        ];
        var page      = await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "docs", "migration.md"));
        var section   = page[page.IndexOf("### Start date ranges a statement computes on 0001-01-01 or later", StringComparison.Ordinal)..];
        var statement = section[(section.IndexOf("```sql", StringComparison.Ordinal) + 6)..];
        statement = statement[..statement.IndexOf("```", StringComparison.Ordinal)].Replace("UPDATE bookings", "UPDATE first_day_repair", StringComparison.Ordinal);

        await using var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString!);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE TEMP TABLE first_day_repair (id int, period daterange)", connection))
            await create.ExecuteNonQueryAsync();
        foreach (var (stored, index) in rows.Select((r, i) => (r.Stored, i)))
        {
            await using var insert = new NpgsqlCommand("INSERT INTO first_day_repair VALUES ($1, $2::text::daterange)", connection)
                { Parameters = { new() { Value = index }, new() { Value = stored } } };
            await insert.ExecuteNonQueryAsync();
        }

        await using (var repair = new NpgsqlCommand(statement, connection))
            Assert.AreEqual(3, await repair.ExecuteNonQueryAsync());

        var repaired = new List<string>();
        await using (var read = new NpgsqlCommand("SELECT period::text FROM first_day_repair ORDER BY id", connection))
        await using (var reader = await read.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                repaired.Add(reader.GetString(0));
        CollectionAssert.AreEqual(rows.Select(r => r.Repaired).ToList(), repaired);
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CodoMetis.ValueRanges.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test's folder.");
    }

    public sealed class MultirangeArrayRow
    {
        public int Id { get; set; }
        public DateRange[] Array { get; set; } = [];
        public List<DateRange> List { get; set; } = [];
    }

    private sealed class MultirangeArrayContext : DbContext
    {
        public DbSet<MultirangeArrayRow> Rows => Set<MultirangeArrayRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<MultirangeArrayRow>(row =>
            {
                row.ToTable("multirange_array");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }

    public sealed class SetArrayRow
    {
        public int Id { get; set; }
        public DateRangeSet[] Sets { get; set; } = [];
        public DateRangeSet[] Others { get; set; } = [];
    }

    private sealed class SetArrayContext : DbContext
    {
        public DbSet<SetArrayRow> Rows => Set<SetArrayRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<SetArrayRow>().ToTable("set_array");
    }

    public sealed class OnlyComplexRow
    {
        public int Id { get; set; }
        public OnlyComplexOuter Outer { get; set; } = new();
    }

    public sealed class OnlyComplexOuter
    {
        public OnlyComplexInner Inner { get; set; } = new();
    }

    public sealed class OnlyComplexInner
    {
        public NpgsqlTypes.NpgsqlRange<DateTime> Moment { get; set; }
    }

    private sealed class OnlyComplexContext : DbContext
    {
        public DbSet<OnlyComplexRow> Rows => Set<OnlyComplexRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<OnlyComplexRow>(row =>
            {
                row.ToTable("only_complex");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Outer, outer => outer.ComplexProperty(
                    o => o.Inner, inner => inner.Property(i => i.Moment).HasColumnName("Moment").HasColumnType("daterange")));
            });
    }

    public sealed class FirstDayRow
    {
        public int Id { get; set; }
        public DateOnly Day { get; set; }
        public DateRange Period { get; set; } = DateRange.Empty;
        public DateRangeSet Blocked { get; set; } = DateRangeSet.Empty;
        public FirstDayDocument Doc { get; set; } = new();
    }

    public sealed class FirstDayDocument
    {
        public DateRange Period { get; set; } = DateRange.Empty;
    }

    private sealed class FirstDayContext : DbContext
    {
        public DbSet<FirstDayRow> Rows => Set<FirstDayRow>();

        public static async Task Seed(FirstDayRow row)
        {
            await using var context = new FirstDayContext();
            await context.Database.ExecuteSqlRawAsync(
                "DROP TABLE IF EXISTS first_day; CREATE TABLE first_day (\"Id\" integer PRIMARY KEY, \"Day\" date NOT NULL, \"Period\" daterange NOT NULL, \"Blocked\" datemultirange NOT NULL, \"Doc\" jsonb NOT NULL)");
            context.Rows.Add(row);
            await context.SaveChangesAsync();
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<FirstDayRow>(row =>
            {
                row.ToTable("first_day");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
    }
}
