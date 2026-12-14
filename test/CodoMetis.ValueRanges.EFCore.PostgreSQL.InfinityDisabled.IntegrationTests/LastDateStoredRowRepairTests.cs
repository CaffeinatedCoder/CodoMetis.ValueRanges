using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The statements <c>docs/migration.md#end-date-ranges-before-the-last-day-when-infinity-conversions-are-off</c>
/// gives for rows 10.7.0 already stored, read from the page and run as written (#866): with
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> set, a date range written to end inclusively on the last day
/// was stored as <c>[x,10000-01-01)</c>, in a column or, through <c>ExecuteUpdate</c>, in a JSON document, and the
/// row no longer loaded. Each statement's <c>WHERE</c> finds exactly those rows, the statement rewrites them to the
/// open end, a second run touches nothing, and every row then loads, the healthy ones unchanged.
/// </summary>
[TestClass]
public sealed class LastDateStoredRowRepairTests
{
    private const string Section = "### End date ranges before the last day when infinity conversions are off";

    private static readonly DateOnly Start = new(2026, 1, 1);

    [TestMethod]
    public async Task TheGuidesStatements_FindAndRepairTheRowsStoredPastTheLastDay()
    {
        ContainerLifecycle.RequireDatabase();

        var statements = GuideStatements();
        Assert.HasCount(4, statements, "the section's sql blocks: a column, a range set column, two JSON properties");

        var connectionString = await NewDatabase();
        await using (var create = new RepairContext(connectionString))
            await create.Database.EnsureCreatedAsync();

        // As 10.7.0 stored them: what SaveChanges or ExecuteUpdate wrote for [2026-01-01,9999-12-31], a range bounded
        // at infinity another tool wrote, a healthy row, and two documents the JSON statements must leave alone.
        const string healthyDoc = """{"Period": "[2026-01-01,2027-01-01)", "Blocked": "{[2026-01-01,2026-01-08)}"}""";
        const string emptyDoc   = """{"Period": "empty", "Blocked": "{}"}""";
        (int Id, string Period, string Blocked, string Doc)[] rows =
        [
            (1, "[2026-01-01,10000-01-01)", "{}", emptyDoc),
            (2, "empty", "{[2026-01-01,2026-01-08),[2030-01-01,10000-01-01)}", emptyDoc),
            (3, "[2026-01-01,infinity)", "{}", emptyDoc),
            (4, "empty", "{}", """{"Period": "[2026-01-01,10000-01-01)", "Blocked": "{[2026-01-01,2026-01-08),[2030-01-01,10000-01-01)}"}"""),
            (5, "[2026-01-01,2027-01-01)", "{[2026-01-01,2026-01-08)}", healthyDoc),
            (6, "empty", "{}", "{}"),
            (7, "empty", "{}", """{"Period": null, "Blocked": null}""")
        ];

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            foreach (var (id, period, blocked, doc) in rows)
            {
                await using var insert = new NpgsqlCommand("INSERT INTO bookings (\"Id\", period, blocked, doc) VALUES ($1, $2::daterange, $3::datemultirange, $4::jsonb)", connection);
                insert.Parameters.AddWithValue(id);
                insert.Parameters.AddWithValue(period);
                insert.Parameters.AddWithValue(blocked);
                insert.Parameters.AddWithValue(doc);
                await insert.ExecuteNonQueryAsync();
            }
        }

        foreach (var id in new[] { 1, 2, 3, 4 })
            Assert.IsFalse(await Loads(connectionString, id), $"row {id} loads before the repair: it does not hold what 10.7.0 stored");
        Assert.IsTrue(await Loads(connectionString, 5));
        var untouched = await Text(connectionString, 6, 7);

        int[] expected = [2, 1, 1, 1];
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            for (var i = 0; i < statements.Count; i++)
            {
                var where = statements[i][(statements[i].IndexOf("WHERE ", StringComparison.Ordinal) + "WHERE ".Length)..].TrimEnd(';', ' ', '\n');
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM bookings WHERE {where}", connection);
                Assert.AreEqual((long)expected[i], (long)(await count.ExecuteScalarAsync())!, $"statement {i + 1}: the WHERE clause's count");

                await using var update = new NpgsqlCommand(statements[i], connection);
                Assert.AreEqual(expected[i], await update.ExecuteNonQueryAsync(), $"statement {i + 1}: rows rewritten");
            }

            foreach (var (statement, i) in statements.Select((s, i) => (s, i)))
            {
                await using var again = new NpgsqlCommand(statement, connection);
                Assert.AreEqual(0, await again.ExecuteNonQueryAsync(), $"statement {i + 1}: a second run rewrote rows");
            }
        }

        await using var read = new RepairContext(connectionString);
        var loaded = await read.Bookings.AsNoTracking().OrderBy(b => b.Id).Where(b => b.Id <= 5).ToListAsync();
        Assert.HasCount(5, loaded);

        var openEnd = DateRange.CreateUnboundedEnd(Start);
        var openBlocked = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, new DateOnly(2026, 1, 8), true, false), DateRange.CreateUnboundedEnd(new DateOnly(2030, 1, 1))]);
        Assert.AreEqual(openEnd, loaded[0].Period, "row 1");
        Assert.AreEqual(openBlocked, loaded[1].Blocked, "row 2");
        Assert.AreEqual(openEnd, loaded[2].Period, "row 3, bounded at infinity");
        Assert.AreEqual(openEnd, loaded[3].Doc.Period, "row 4, the document's Period");
        Assert.AreEqual(openBlocked, loaded[3].Doc.Blocked, "row 4, the document's Blocked");

        var healthyPeriod = DateRange.CreateFinite(Start, new DateOnly(2027, 1, 1), true, false);
        var healthyBlocked = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, new DateOnly(2026, 1, 8), true, false)]);
        Assert.AreEqual(healthyPeriod, loaded[4].Period, "row 5 changed");
        Assert.AreEqual(healthyBlocked, loaded[4].Blocked, "row 5 changed");
        Assert.AreEqual(healthyPeriod, loaded[4].Doc.Period, "row 5 changed");
        Assert.AreEqual(healthyBlocked, loaded[4].Doc.Blocked, "row 5 changed");

        CollectionAssert.AreEqual(untouched, await Text(connectionString, 6, 7), "a document without the property, or with null there, changed");
    }

    /// <summary>The section's <c>sql</c> blocks, as the page shows them.</summary>
    private static List<string> GuideStatements()
    {
        var page  = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "migration.md")).ReplaceLineEndings("\n");
        var start = page.IndexOf(Section + "\n", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"docs/migration.md has no '{Section}'");
        var end     = Regex.Match(page[(start + Section.Length)..], @"^#{2,3} ", RegexOptions.Multiline);
        var section = end.Success ? page.Substring(start, Section.Length + end.Index) : page[start..];
        return Regex.Matches(section, @"```sql\n(.*?)```", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
    }

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    private static async Task<bool> Loads(string connectionString, int id)
    {
        await using var context = new RepairContext(connectionString);
        try
        {
            await context.Bookings.AsNoTracking().SingleAsync(b => b.Id == id);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or FormatException or InvalidCastException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task<List<string>> Text(string connectionString, params int[] ids)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var select = new NpgsqlCommand("SELECT \"Id\" || ' ' || period || ' ' || blocked || ' ' || doc::text FROM bookings WHERE \"Id\" = ANY($1) ORDER BY \"Id\"", connection);
        select.Parameters.AddWithValue(ids);
        var text = new List<string>();
        await using var reader = await select.ExecuteReaderAsync();
        while (await reader.ReadAsync()) text.Add(reader.GetString(0));
        return text;
    }

    private static async Task<string> NewDatabase()
    {
        var name = $"repair_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { Database = name }.ConnectionString;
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

    private sealed class RepairContext(string connectionString) : DbContext
    {
        public DbSet<Booking> Bookings => Set<Booking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Booking>(booking =>
            {
                booking.ToTable("bookings");
                booking.Property(b => b.Id).ValueGeneratedNever();
                booking.Property(b => b.Period).HasColumnName("period");
                booking.Property(b => b.Blocked).HasColumnName("blocked");
                booking.ComplexProperty(b => b.Doc, doc => doc.ToJson("doc"));
            });
    }
}
