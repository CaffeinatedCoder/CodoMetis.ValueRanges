using Microsoft.EntityFrameworkCore;
using NodaTime;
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
        // Bounded at infinity, which doesn't load from a column with the conversions off either: the same open end.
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

        // In a document, an exclusive end at infinity loads, as the day before the last; the statements leave it.
        var infinityDocument = (Period: DateRange.CreateFinite(Start, Last, true, false),
                                Blocked: RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(7), true, false), DateRange.CreateFinite(new DateOnly(2026, 2, 1), Last, true, false)]));
        await using (var documents = new DocumentContext())
        {
            var loadedBefore = await documents.Bookings.AsNoTracking().SingleAsync(b => b.Id == 6);
            Assert.AreEqual(infinityDocument.Period, loadedBefore.Doc.Period, "row 6's document loads before the rewrite");
            Assert.AreEqual(infinityDocument.Blocked, loadedBefore.Doc.Blocked, "row 6's document loads before the rewrite");
        }

        var statements = GuideStatements();
        CollectionAssert.AreEqual(new[] { 5, 5, 4, 4, 0, 0 }, await Run(db, statements),
            "Each column statement: every row but the one that loads. Each document statement: those, less row 6's document, which loads. The month statements: no month property here.");
        CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0, 0 }, await Run(db, statements), "A second run finds nothing.");

        await using var read = new RepairContext();
        foreach (var (id, period, blocked, expected, expectedSet) in Rows)
        {
            var row = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
            Assert.AreEqual(expected, row.Period, $"row {id}, {period}");
            Assert.AreEqual(expectedSet, row.Blocked, $"row {id}, {blocked}");
            Assert.AreEqual(id == 6 ? infinityDocument.Period : expected, row.Doc.Period, $"row {id}, Doc.Period {period}");
            Assert.AreEqual(id == 6 ? infinityDocument.Blocked : expectedSet, row.Doc.Blocked, $"row {id}, Doc.Blocked {blocked}");
        }
    }

    private static async Task<int[]> Run(DbContext db, List<string> statements)
    {
        var touched = new int[statements.Count];
        for (var i = 0; i < statements.Count; i++)
            touched[i] = await db.Database.ExecuteSqlRawAsync(Escaped(statements[i]));
        return touched;
    }

    /// <summary>
    /// A document the library wrote holds its own text, and it loads (#876). An inclusive last day there,
    /// <c>[2026-01-01,9999-12-31]</c>, which PostgreSQL reads as ending on 10000-01-01; the last day as <c>infinity</c>,
    /// which the library writes while the conversions are on; and a year before 1, which PostgreSQL can't read as a date
    /// at all, so the statements must not cast it. Each is left byte for byte as it was. A <see cref="YearMonthRange"/>
    /// is held as dates in a document, and one stored past the last day, or ending at <c>infinity)</c>, doesn't load
    /// and is repaired by the month statements.
    /// </summary>
    /// <remarks>Its own schema: the guide's statements name <c>bookings</c>, as the test above does.</remarks>
    [TestMethod]
    public async Task DocumentsThatLoad_AreLeftAlone_AndAMonthRangeInADocument_IsRepaired()
    {
        ContainerLifecycle.RequireDatabase();
        var connectionString = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { SearchPath = "repair_documents" }.ConnectionString;
        await using (var db = new RepairContext(connectionString))
            await db.Database.ExecuteSqlRawAsync(
                "DROP SCHEMA IF EXISTS repair_documents CASCADE; CREATE SCHEMA repair_documents; "
              + "CREATE TABLE repair_documents.bookings (\"Id\" integer PRIMARY KEY, period daterange NOT NULL, blocked datemultirange NOT NULL, doc jsonb NOT NULL)");

        var week     = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var weeks    = RangeSet<DateRange, DateOnly>.From([week]);
        var february = new DateOnly(2026, 2, 1);
        var lastDay  = DateRange.CreateFinite(Start, Last, true, true);
        var lastDays = RangeSet<DateRange, DateOnly>.From([week, DateRange.CreateFinite(february, Last, true, true)]);
        var january  = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(2026, 1));
        var month    = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(9999, 12));
        var months   = RangeSet<YearMonthRange, YearMonth>.From([month]);
        var nodaFirst = LocalDateRange.CreateFinite(LocalDate.MinIsoValue, new LocalDate(2026, 1, 1), true, true);

        // What each document loads as, for the rows that load. 10.x and the previews stored the others.
        var dates = new Dictionary<int, (DateRange Period, RangeSet<DateRange, DateOnly> Blocked)>
        {
            [11] = (lastDay, lastDays),                                     // SaveChanges, conversions off
            [12] = (lastDay, lastDays),                                     // the same, written while the conversions were on
            [13] = (DateRange.CreateFinite(Last, Last, true, true), RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Last, Last, true, true)])),
            [14] = (DateRange.CreateUnboundedStart(Last, true), RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Last, true, false)]))
        };

        await using (var db = new RepairContext(connectionString))
        {
            db.Bookings.Add(new Booking { Id = 11, Period = week, Blocked = weeks, Doc = new BookingDocument { Period = lastDay, Blocked = lastDays } });
            await db.SaveChangesAsync();
            await InsertDocument(db, 12, "Period", "[2026-01-01,infinity]", "Blocked", "{[2026-01-01,2026-01-07],[2026-02-01,infinity]}");
            await InsertDocument(db, 13, "Period", "[infinity,infinity]", "Blocked", "{[infinity,infinity]}");
            // (,infinity] as the library writes it; {[2026-01-01,infinity)} as to_jsonb of a column holding it.
            await InsertDocument(db, 14, "Period", "(,infinity]", "Blocked", "{[2026-01-01,infinity)}");
        }
        await using (var db = new NodaContext(connectionString))
        {
            db.Bookings.Add(new NodaBooking { Id = 15, Period = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), new LocalDate(2026, 1, 7), true, true), Doc = new NodaDocument { Period = nodaFirst, Blocked = RangeSet<LocalDateRange, LocalDate>.From([nodaFirst]) } });
            await db.SaveChangesAsync();
        }
        await using (var db = new MonthContext(connectionString))
        {
            db.Bookings.Add(new MonthBooking { Id = 21, Period = january, Blocked = RangeSet<YearMonthRange, YearMonth>.From([january]), Doc = new MonthDocument { Month = month, Months = months } });
            await db.SaveChangesAsync();
            // What 10.x and the previews stored for ExecuteUpdate of Doc.Month and Doc.Months: to_jsonb of the canonical range.
            await InsertDocument(db, 22, "Month", "[2026-01-01,10000-01-01)", "Months", "{[2026-01-01,10000-01-01)}");
            await InsertDocument(db, 23, "Month", "[2026-01-01,infinity]", "Months", "{[2026-01-01,infinity]}");
            await InsertDocument(db, 24, "Month", "[2026-01-01,infinity)", "Months", "{[2026-01-01,infinity)}");
            foreach (var id in new[] { 22, 24 })
                await Assert.ThrowsAsync<Exception>(() => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id), $"row {id} loaded before the rewrite");
        }

        int[] kept = [11, 12, 13, 14, 15, 21, 23];
        var before = new List<string>();
        foreach (var id in kept) before.Add(await DocumentText(connectionString, id));
        StringAssert.Contains(before[0], "9999-12-31]", "SaveChanges writes the library's inclusive text into the document.");
        StringAssert.Contains(before[4], " BC", "SaveChanges writes LocalDate.MinIsoValue as a year before 1.");
        await AssertDocumentsLoad(connectionString, dates, nodaFirst, month, months);

        await using (var db = new RepairContext(connectionString))
        {
            var statements = GuideStatements();
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 2, 2 }, await Run(db, statements),
                "Only the month documents that don't load; the columns and every other document load.");
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0, 0 }, await Run(db, statements), "A second run finds nothing.");
        }

        var after = new List<string>();
        foreach (var id in kept) after.Add(await DocumentText(connectionString, id));
        CollectionAssert.AreEqual(before, after, "A document that loads is left as it was.");
        await AssertDocumentsLoad(connectionString, dates, nodaFirst, month, months);

        await using var read = new MonthContext(connectionString);
        foreach (var id in new[] { 22, 24 })
        {
            var repaired = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
            Assert.AreEqual(YearMonthRange.CreateUnboundedEnd(new YearMonth(2026, 1)), repaired.Doc.Month, $"row {id}: the open end");
            Assert.AreEqual(RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateUnboundedEnd(new YearMonth(2026, 1))]), repaired.Doc.Months, $"row {id}: the open end");
        }
    }

    private static async Task AssertDocumentsLoad(string connectionString, Dictionary<int, (DateRange Period, RangeSet<DateRange, DateOnly> Blocked)> dates,
                                                 LocalDateRange nodaFirst, YearMonthRange month, RangeSet<YearMonthRange, YearMonth> months)
    {
        await using (var read = new RepairContext(connectionString))
            foreach (var (id, (period, blocked)) in dates)
            {
                var row = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
                Assert.AreEqual(period, row.Doc.Period, $"row {id}");
                Assert.AreEqual(blocked, row.Doc.Blocked, $"row {id}");
            }
        await using (var read = new NodaContext(connectionString))
        {
            var row = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == 15);
            Assert.AreEqual(nodaFirst, row.Doc.Period, "row 15");
            Assert.AreEqual(RangeSet<LocalDateRange, LocalDate>.From([nodaFirst]), row.Doc.Blocked, "row 15");
        }
        await using (var read = new MonthContext(connectionString))
            foreach (var id in new[] { 21, 23 })
            {
                var row = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
                Assert.AreEqual(month, row.Doc.Month, $"row {id}");
                Assert.AreEqual(months, row.Doc.Months, $"row {id}");
            }
    }

    /// <summary>A row whose columns load and whose document holds the given text, as an earlier write left it.</summary>
    private static Task<int> InsertDocument(DbContext db, int id, string rangeKey, string range, string setKey, string set)
        => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO bookings VALUES ({0}, '[2026-01-01,2026-02-01)', '{{[2026-01-01,2026-02-01)}}', jsonb_build_object({1}, {2}::text, {3}, {4}::text))",
            id, rangeKey, range, setKey, set);

    private static async Task<string> DocumentText(string connectionString, int id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT doc::text FROM bookings WHERE \"Id\" = {id}", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task AssertLoadsUnchanged(RepairContext db, int id)
    {
        var row = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
        var (_, _, _, expected, expectedSet) = Rows.Single(r => r.Id == id);
        Assert.AreEqual(expected, row.Period);
        Assert.AreEqual(expectedSet, row.Blocked);
    }

    /// <summary>The <c>sql</c> blocks of the guide's section, in order: range column, range set column, the two date document properties, the two month ones.</summary>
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

        Assert.HasCount(6, statements, "The section should give a statement for a range column, a range set column, and a range and a range set inside a JSON column, for dates and for months.");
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

    private sealed class RepairContext(string? connectionString = null) : DbContext
    {
        public DbSet<Booking> Bookings => Set<Booking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString ?? ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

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

    public sealed class DocumentBooking
    {
        public int Id { get; set; }
        public BookingDocument Doc { get; set; } = new();
    }

    /// <summary>The same table, its document alone: a column that doesn't load is not read.</summary>
    private sealed class DocumentContext : DbContext
    {
        public DbSet<DocumentBooking> Bookings => Set<DocumentBooking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<DocumentBooking>(row =>
            {
                row.ToTable("bookings");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson("doc"));
            });
    }

    public sealed class MonthBooking
    {
        public int Id { get; set; }
        public YearMonthRange Period { get; set; } = YearMonthRange.Empty;
        public RangeSet<YearMonthRange, YearMonth> Blocked { get; set; } = RangeSet<YearMonthRange, YearMonth>.Empty;
        public MonthDocument Doc { get; set; } = new();
    }

    public sealed class MonthDocument
    {
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public RangeSet<YearMonthRange, YearMonth> Months { get; set; } = RangeSet<YearMonthRange, YearMonth>.Empty;
    }

    public sealed class NodaBooking
    {
        public int Id { get; set; }
        public LocalDateRange Period { get; set; } = LocalDateRange.Empty;
        public RangeSet<LocalDateRange, LocalDate> Blocked { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public NodaDocument Doc { get; set; } = new();
    }

    public sealed class NodaDocument
    {
        public LocalDateRange Period { get; set; } = LocalDateRange.Empty;
        public RangeSet<LocalDateRange, LocalDate> Blocked { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
    }

    /// <summary>The same table, read as NodaTime date ranges.</summary>
    private sealed class NodaContext(string connectionString) : DbContext
    {
        public DbSet<NodaBooking> Bookings => Set<NodaBooking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<NodaBooking>(row =>
            {
                row.ToTable("bookings");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Period).HasColumnName("period");
                row.Property(r => r.Blocked).HasColumnName("blocked");
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson("doc"));
            });
    }

    /// <summary>The same table, read as month ranges.</summary>
    private sealed class MonthContext(string connectionString) : DbContext
    {
        public DbSet<MonthBooking> Bookings => Set<MonthBooking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<MonthBooking>(row =>
            {
                row.ToTable("bookings");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Period).HasColumnName("period");
                row.Property(r => r.Blocked).HasColumnName("blocked");
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson("doc"));
            });
    }
}
