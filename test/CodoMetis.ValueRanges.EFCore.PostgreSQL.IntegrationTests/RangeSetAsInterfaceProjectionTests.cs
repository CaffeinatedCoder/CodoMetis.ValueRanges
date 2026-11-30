using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A range set column projected as a collection interface it implements loads the ranges the set holds
/// (#585), on every range type.
/// </summary>
/// <remarks>
/// EF Core translated the conversion to <c>IReadOnlyList&lt;TRange&gt;</c>, <c>IReadOnlyCollection&lt;TRange&gt;</c>
/// or <c>IEnumerable&lt;TRange&gt;</c> as a cast to the array type Npgsql maps a list of ranges to, and PostgreSQL
/// refused it: <c>42846: cannot cast type datemultirange to daterange[]</c>. Each projection here is written the
/// two ways a consumer meets it, as a cast into an anonymous type and as a DTO member of the interface type,
/// for which the compiler writes the conversion; the indexer and <c>Count</c> read through the interface too.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class RangeSetAsInterfaceProjectionTests
{
    [TestMethod]
    public Task Int32Range_LoadsAsItsInterfaces() => Run<Int32Range, int, Int32RangeSet>("int4", [1, 3, 10, 20]);

    [TestMethod]
    public Task Int64Range_LoadsAsItsInterfaces() => Run<Int64Range, long, Int64RangeSet>("int8", [1, 3, 10, 20]);

    [TestMethod]
    public Task DecimalRange_LoadsAsItsInterfaces() => Run<DecimalRange, decimal, DecimalRangeSet>("numeric", [1.5m, 3m, 10m, 20.25m]);

    [TestMethod]
    public Task Float64Range_LoadsAsItsInterfaces() => Run<Float64Range, double, Float64RangeSet>("float8", [1.5, 3, 10, 20.25]);

    [TestMethod]
    public Task Float32Range_LoadsAsItsInterfaces() => Run<Float32Range, float, Float32RangeSet>("float4", [1.5f, 3f, 10f, 20.25f]);

    [TestMethod]
    public Task DateRange_LoadsAsItsInterfaces() => Run<DateRange, DateOnly, DateRangeSet>(
        "date", [new(2026, 1, 1), new(2026, 1, 3), new(2026, 2, 1), new(2026, 2, 3)]);

    [TestMethod]
    public Task DateTimeRange_LoadsAsItsInterfaces() => Run<DateTimeRange, DateTime, DateTimeRangeSet>(
        "timestamp", [new(2026, 1, 1), new(2026, 1, 1, 12, 30, 0), new(2026, 1, 2), new(2026, 1, 3)]);

    [TestMethod]
    public Task DateTimeOffsetRange_LoadsAsItsInterfaces() => Run<DateTimeOffsetRange, DateTimeOffset, DateTimeOffsetRangeSet>(
        "timestamptz",
        [new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new(2026, 1, 1, 12, 30, 0, TimeSpan.Zero), new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero), new(2026, 1, 3, 0, 0, 0, TimeSpan.Zero)]);

    [TestMethod]
    public Task TimeRange_LoadsAsItsInterfaces() => Run<TimeRange, TimeOnly, TimeRangeSet>("time", [new(8, 0), new(12, 30), new(14, 0), new(17, 0)]);

    [TestMethod]
    public Task LocalDateRange_LoadsAsItsInterfaces() => Run<LocalDateRange, LocalDate, LocalDateRangeSet>(
        "localdate", [new(2026, 1, 1), new(2026, 1, 3), new(2026, 2, 1), new(2026, 2, 3)]);

    [TestMethod]
    public Task LocalDateTimeRange_LoadsAsItsInterfaces() => Run<LocalDateTimeRange, LocalDateTime, LocalDateTimeRangeSet>(
        "localdatetime", [new(2026, 1, 1, 0, 0), new(2026, 1, 1, 12, 30), new(2026, 1, 2, 0, 0), new(2026, 1, 3, 0, 0)]);

    [TestMethod]
    public Task InstantRange_LoadsAsItsInterfaces() => Run<InstantRange, Instant, InstantRangeSet>(
        "instant", [Instant.FromUtc(2026, 1, 1, 0, 0), Instant.FromUtc(2026, 1, 1, 12, 30), Instant.FromUtc(2026, 1, 2, 0, 0), Instant.FromUtc(2026, 1, 3, 0, 0)]);

    [TestMethod]
    public Task YearMonthRange_LoadsAsItsInterfaces() => Run<YearMonthRange, YearMonth, YearMonthRangeSet>(
        "yearmonth", [new(2026, 1), new(2026, 2), new(2026, 5), new(2026, 7)]);

    /// <summary>Every range type is measured here, so a range type added later is covered only with its projection shown.</summary>
    [TestMethod]
    public void EveryRangeType_HasAProjectionTest()
    {
        var rangeTypes = new[] { typeof(Int32Range).Assembly, typeof(LocalDateRange).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type.IsAbstract && type.GetInterfaces().Any(i => i.IsGenericType
                                                                         && i.GetGenericTypeDefinition() == typeof(IRangeFactory<,>)
                                                                         && i.GenericTypeArguments[0] == type))
            .ToList();
        Assert.IsGreaterThanOrEqualTo(13, rangeTypes.Count, $"Discovered only {rangeTypes.Count} range types: the discovery is broken.");

        var missing = rangeTypes.Where(type => typeof(RangeSetAsInterfaceProjectionTests).GetMethod($"{type.Name}_LoadsAsItsInterfaces") is null)
                                .Select(type => type.Name)
                                .ToList();
        Assert.IsEmpty(missing, $"These range types have no projection test here: {string.Join(", ", missing)}");
    }

    private static async Task Run<TRange, T, TSet>(string name, T[] points)
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create($"as_interface_{name}");
        try
        {
            await Project<TRange, T, TSet>(name, points, connectionString);
        }
        finally
        {
            // EF Core's own data source holds the pool, which NpgsqlConnection.ClearPool does not reach; dropping the
            // database ends its server connections, so thirteen databases never add to the shared server's limit.
            await using var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE {new NpgsqlConnectionStringBuilder(connectionString).Database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task Project<TRange, T, TSet>(string name, T[] points, string connectionString)
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {

        var first  = TRange.CreateFinite(points[0], points[1], true, false);
        var second = TRange.CreateFinite(points[2], points[3], true, false);
        TSet[] sets = [TSet.Empty, TSet.From([first]), TSet.From([first, second])];

        await using (var seed = new ProjectionContext<TRange, T, TSet>(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            for (var i = 0; i < sets.Length; i++) seed.Rows.Add(new Row<TRange, T, TSet> { Id = i + 1, A = sets[i] });
            await seed.SaveChangesAsync();
        }

        await using var context = new ProjectionContext<TRange, T, TSet>(connectionString);
        var rows     = context.Rows.AsNoTracking().OrderBy(r => r.Id);
        var expected = (await rows.ToListAsync()).Select(r => r.A.ToList()).ToList();
        Assert.HasCount(sets.Length, expected);

        var failures = new List<string>();

        void Compare(string projection, IEnumerable<IEnumerable<TRange>> actual)
        {
            var loaded = actual.Select(ranges => ranges.ToList()).ToList();
            if (!loaded.Zip(expected).All(pair => pair.First.SequenceEqual(pair.Second)))
                failures.Add($"{projection} [{name}]: {string.Join(" | ", loaded.Select(l => string.Join(",", l)))}");
        }

        async Task Measure(string projection, Func<Task> run)
        {
            try { await run(); }
            catch (Exception exception) { failures.Add($"{projection} [{name}]: {exception.GetType().Name}: {exception.Message}"); }
        }

        await Measure("(IReadOnlyList<TRange>)r.A", async ()
            => Compare("(IReadOnlyList<TRange>)r.A", (await rows.Select(r => new { L = (IReadOnlyList<TRange>)r.A }).ToListAsync()).Select(x => x.L)));
        await Measure("(IReadOnlyCollection<TRange>)r.A", async ()
            => Compare("(IReadOnlyCollection<TRange>)r.A", (await rows.Select(r => new { L = (IReadOnlyCollection<TRange>)r.A }).ToListAsync()).Select(x => x.L)));
        await Measure("(IEnumerable<TRange>)r.A", async ()
            => Compare("(IEnumerable<TRange>)r.A", await rows.Select(r => (IEnumerable<TRange>)r.A).ToListAsync()));
        await Measure("(IRangeSet<TRange, T>)r.A", async ()
            => Compare("(IRangeSet<TRange, T>)r.A", await rows.Select(r => (IRangeSet<TRange, T>)r.A).ToListAsync()));

        await Measure("DTO members", async () =>
        {
            var dtos = await rows.Select(r => new Dto<TRange> { List = r.A, Collection = r.A, Enumerable = r.A }).ToListAsync();
            Compare("DTO List", dtos.Select(d => d.List!));
            Compare("DTO Collection", dtos.Select(d => d.Collection!));
            Compare("DTO Enumerable", dtos.Select(d => d.Enumerable!));
        });

        await Measure("((IReadOnlyCollection<TRange>)r.A).Count", async () =>
        {
            var counts = await rows.Select(r => ((IReadOnlyCollection<TRange>)r.A).Count).ToListAsync();
            if (!counts.SequenceEqual(expected.Select(e => e.Count)))
                failures.Add($"((IReadOnlyCollection<TRange>)r.A).Count [{name}]: {string.Join(",", counts)}");
        });

        await Measure("((IReadOnlyList<TRange>)r.A)[0]", async () =>
        {
            var firsts = await rows.Where(r => r.Id > 1).Select(r => ((IReadOnlyList<TRange>)r.A)[0]).ToListAsync();
            if (!firsts.SequenceEqual(expected.Skip(1).Select(e => e[0])))
                failures.Add($"((IReadOnlyList<TRange>)r.A)[0] [{name}]: {string.Join(",", firsts)}");
        });

        Assert.IsEmpty(failures, $"{failures.Count} projections failed:{Environment.NewLine}" + string.Join(Environment.NewLine, failures));
    }

    public sealed class Dto<TRange>
    {
        public IReadOnlyList<TRange>? List { get; init; }

        public IReadOnlyCollection<TRange>? Collection { get; init; }

        public IEnumerable<TRange>? Enumerable { get; init; }
    }

    public sealed class Row<TRange, T, TSet>
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        public int Id { get; set; }

        public TSet A { get; set; } = TSet.Empty;
    }

    private sealed class ProjectionContext<TRange, T, TSet>(string connectionString) : DbContext
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        public DbSet<Row<TRange, T, TSet>> Rows => Set<Row<TRange, T, TSet>>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");
            modelBuilder.Entity<Row<TRange, T, TSet>>(row =>
            {
                row.ToTable("as_interface_rows");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
        }
    }
}
