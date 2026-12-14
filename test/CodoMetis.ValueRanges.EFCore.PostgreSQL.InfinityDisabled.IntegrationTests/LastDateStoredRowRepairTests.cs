using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The rows that 10.x and the 11.0.0 previews stored past the last day with
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> set (#627, #852), and the statements
/// <c>docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off</c> gives to
/// rewrite them. The statements are read from the guide, so what runs here is what a reader copies.
/// </summary>
/// <remarks>
/// <para>
/// The rows are written with SQL, as the values those versions sent: <c>SaveChanges</c> of an inclusive last day
/// stored <c>[x,10000-01-01)</c>, and <c>ExecuteUpdate</c> stored what PostgreSQL computed, a range that starts
/// after the last day included, and handed the same value to <c>to_jsonb</c> for a property of a JSON document.
/// Before the rewrite none of them loads. After it every row loads, with the value memory has where memory has
/// one, and with the open end the guide gives for a range that held the last day.
/// </para>
/// <para>
/// The statements run over the whole table, which no other test uses.
/// </para>
/// </remarks>
[TestClass]
public sealed class LastDateStoredRowRepairTests
{
    private const string Section = "### End date ranges before the last day when infinity conversions are off";

    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly Last  = DateOnly.MaxValue;

    // Each row: what PostgreSQL holds, and what loads after the guide's statements.
    private static readonly (int Id, string Period, string Blocked, DateRange Expected, RangeSet<DateRange, DateOnly> ExpectedSet)[] Rows =
    [
        // Starts after the last day: memory has the empty range, and what lies before it.
        (1, "[10000-01-01,)", "{[2026-01-01,2026-01-08),[10000-01-01,)}",
         DateRange.CreateUnboundedEnd(Last, false),
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start)]).Except(DateRange.CreateFinite(Start.AddDays(7), Last, true, true))),
        (2, "[10000-01-01,10000-01-05)", "{[10000-01-01,)}",
         DateRange.Empty,
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start)]).Except(DateRange.CreateFinite(Start, Last, true, true))),
        // Ends on the last day, inclusively: the open end the guide names.
        (3, "[2026-01-01,10000-01-01)", "{[2026-01-01,10000-01-01)}",
         DateRange.CreateUnboundedEnd(Start),
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start)])),
        // Holds the last day and ends after it.
        (4, "[9999-12-31,10000-01-05)", "{[2026-01-01,2026-01-08),[9999-12-31,10000-01-05)}",
         DateRange.CreateUnboundedEnd(Last),
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(7), true, false), DateRange.CreateUnboundedEnd(Last)])),
        // Bounded at infinity, which doesn't load with the conversions off either: the same open end.
        (6, "[2026-01-01,infinity)", "{[2026-01-01,2026-01-08),[2026-02-01,infinity)}",
         DateRange.CreateUnboundedEnd(Start),
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(7), true, false), DateRange.CreateUnboundedEnd(new DateOnly(2026, 2, 1))])),
        // Loads already, and the statements leave it alone.
        (5, "[2026-01-01,9999-12-31)", "{[2026-01-01,2026-01-08),[9999-12-31,)}",
         DateRange.CreateFinite(Start, Last, true, false),
         RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(7), true, false), DateRange.CreateUnboundedEnd(Last)]))
    ];

    [TestMethod]
    public async Task RowsStoredPastTheLastDay_AreRewrittenByTheGuidesStatements_AndLoadAsMemoryHasThem()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new RepairContext();
        await db.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS bookings; CREATE TABLE bookings (\"Id\" integer PRIMARY KEY, period daterange NOT NULL, blocked datemultirange NOT NULL, doc jsonb NOT NULL)");
        foreach (var (id, period, blocked, _, _) in Rows)
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO bookings VALUES ({0}, {1}::daterange, {2}::datemultirange, "
              + "jsonb_build_object('Period', to_jsonb({1}::daterange), 'Blocked', to_jsonb({2}::datemultirange)))",
                id, period, blocked);

        foreach (var (id, period, _, _, _) in Rows.Where(r => r.Id != 5))
            await Assert.ThrowsAsync<Exception>(() => db.Bookings.AsNoTracking().Where(b => b.Id == id).Select(b => b.Period).SingleAsync(), $"row {id}, {period}, loaded before the rewrite");
        await AssertLoadsUnchanged(db, 5);

        var statements = GuideStatements();
        foreach (var statement in statements)
            Assert.AreEqual(5, await db.Database.ExecuteSqlRawAsync(Escaped(statement)), $"Every row but the one that loads:\n{statement}");
        foreach (var statement in statements)
            Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(Escaped(statement)), $"A second run finds nothing:\n{statement}");

        await using var read = new RepairContext();
        foreach (var (id, period, blocked, expected, expectedSet) in Rows)
        {
            var row = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
            Assert.AreEqual(expected, row.Period, $"row {id}, {period}");
            Assert.AreEqual(expectedSet, row.Blocked, $"row {id}, {blocked}");
            Assert.AreEqual(expected, row.Doc.Period, $"row {id}, Doc.Period {period}");
            Assert.AreEqual(expectedSet, row.Doc.Blocked, $"row {id}, Doc.Blocked {blocked}");
        }
    }

    private static async Task AssertLoadsUnchanged(RepairContext db, int id)
    {
        var row = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
        var (_, _, _, expected, expectedSet) = Rows.Single(r => r.Id == id);
        Assert.AreEqual(expected, row.Period);
        Assert.AreEqual(expectedSet, row.Blocked);
    }

    /// <summary>The <c>sql</c> blocks of the guide's section, in order: range column, range set column, then the two document properties.</summary>
    private static List<string> GuideStatements()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "migration.md"));
        var start = guide.IndexOf(Section, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"docs/migration.md has no '{Section}'.");
        var end   = guide.IndexOf("\n### ", start + Section.Length, StringComparison.Ordinal);
        var body  = guide[start..(end < 0 ? guide.Length : end)];

        var statements = new List<string>();
        for (var open = body.IndexOf("```sql\n", StringComparison.Ordinal); open >= 0; open = body.IndexOf("```sql\n", open + 1, StringComparison.Ordinal))
        {
            var from = open + "```sql\n".Length;
            statements.Add(body[from..body.IndexOf("```", from, StringComparison.Ordinal)]);
        }

        Assert.HasCount(4, statements, "The section should give a statement for a range column, a range set column and each kind inside a JSON column.");
        return statements;
    }

    /// <summary><c>ExecuteSqlRaw</c> reads braces as format items.</summary>
    private static string Escaped(string sql) => sql.Replace("{", "{{").Replace("}", "}}");

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    public sealed class Booking
    {
        public int Id { get; set; }
        public DateRange Period { get; set; } = DateRange.Empty;
        public RangeSet<DateRange, DateOnly> Blocked { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public BookingDocument Doc { get; set; } = new();
    }

    public sealed class BookingDocument
    {
        public DateRange Period { get; set; } = DateRange.Empty;
        public RangeSet<DateRange, DateOnly> Blocked { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
    }

    private sealed class RepairContext : DbContext
    {
        public DbSet<Booking> Bookings => Set<Booking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Booking>(row =>
            {
                row.ToTable("bookings");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Period).HasColumnName("period");
                row.Property(r => r.Blocked).HasColumnName("blocked");
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson("doc"));
            });
    }
}
