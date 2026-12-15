using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A step past the domain fails the statement, as memory throws (#940): <c>r.Stay.UpperBound()!.Value.AddDays(n)</c> of a
/// range ending on 9999-12-30, with <c>n = 2</c>. Memory short-circuits <c>&amp;&amp;</c>, <c>||</c> and <c>? :</c>, and
/// evaluates a projection, an ordering or a join's other side only for the rows that reach them, so it never evaluates
/// the step for a row another condition excludes. PostgreSQL does not promise the order it evaluates conditions in.
/// This measures, form by form, whether a row memory never evaluates fails the statement in the database, over 20,000
/// ordinary rows and that one row, with and without an index on the column that excludes it.
/// </summary>
/// <remarks>
/// The table is the measured answer, not a promise: a plan can change with the data, the statistics and the server.
/// <c>docs/efcore.md#what-runs-where</c> names the forms that can fail where memory would not.
/// </remarks>
[TestClass]
public sealed class DatePartFailureHazardTests
{
    private const string HazardDatabase = "valueranges_date_part_hazards";
    private const int    Poison   = 100_000;
    private const int    Limit    = 50_000;

    public TestContext TestContext { get; set; } = null!;

    /// <summary>One form: the query in the database, and whether memory, over the loaded rows, evaluates the step for the poison row.</summary>
    private sealed record Form(string Name, bool MemoryFails, Func<HazardDbContext, int, DateOnly, Task> Run);

    private static IReadOnlyList<Form> Forms() =>
    [
        new("Where(r => r.Note < k && step > x)", false,
            (db, n, x) => db.Rows.Where(r => r.Note < Limit && r.Stay.UpperBound()!.Value.AddDays(n) > x).CountAsync()),
        new("Where(r => step > x && r.Note < k)", true,
            (db, n, x) => db.Rows.Where(r => r.Stay.UpperBound()!.Value.AddDays(n) > x && r.Note < Limit).CountAsync()),
        new("Where(r => r.Note >= k || step > x)", false,
            (db, n, x) => db.Rows.Where(r => r.Note >= Limit || r.Stay.UpperBound()!.Value.AddDays(n) > x).CountAsync()),
        new("Where(r => step > x || r.Note >= k)", true,
            (db, n, x) => db.Rows.Where(r => r.Stay.UpperBound()!.Value.AddDays(n) > x || r.Note >= Limit).CountAsync()),
        new("Where(r => r.Note < k).Where(r => step > x)", false,
            (db, n, x) => db.Rows.Where(r => r.Note < Limit).Where(r => r.Stay.UpperBound()!.Value.AddDays(n) > x).CountAsync()),
        new("Select(r => r.Open ? null : step)", false,
            (db, n, x) => db.Rows.Select(r => r.Open ? (DateOnly?)null : r.Stay.UpperBound()!.Value.AddDays(n)).ToListAsync()),
        new("Where(r => (r.Open ? x : step) >= x)", false,
            (db, n, x) => db.Rows.Where(r => (r.Open ? x : r.Stay.UpperBound()!.Value.AddDays(n)) >= x).CountAsync()),
        new("Where(r => r.Note < k).Select(r => step)", false,
            (db, n, x) => db.Rows.Where(r => r.Note < Limit).Select(r => r.Stay.UpperBound()!.Value.AddDays(n)).ToListAsync()),
        new("Where(r => r.Note < k).OrderBy(r => step)", false,
            (db, n, x) => db.Rows.Where(r => r.Note < Limit).OrderBy(r => r.Stay.UpperBound()!.Value.AddDays(n)).Select(r => r.Id).ToListAsync()),
        new("Where(a => a.Note < k).Join(rows, a.Id, b.Id).Where(b => step(b) > x)", false,
            (db, n, x) => db.Rows.Where(a => a.Note < Limit).Join(db.Rows, a => a.Id, b => b.Id, (a, b) => b)
                            .Where(b => b.Stay.UpperBound()!.Value.AddDays(n) > x).CountAsync()),
        new("Join(rows, a.Id, b.Id) on a.Note < k && step(b) > x", false,
            (db, n, x) => (from a in db.Rows
                           from b in db.Rows.Where(b => b.Id == a.Id && a.Note < Limit && b.Stay.UpperBound()!.Value.AddDays(n) > x)
                           select b.Id).CountAsync()),
        new("Where(r => r.Note < k && rows.Any(o => o.Id == r.Id && step(o) > x))", false,
            (db, n, x) => db.Rows.Where(r => r.Note < Limit && db.Rows.Any(o => o.Id == r.Id && o.Stay.UpperBound()!.Value.AddDays(n) > x)).CountAsync()),
    ];

    [TestMethod]
    public async Task ARowMemoryNeverEvaluates_FailsTheStatementOnlyInTheFormsTheGuideNames()
    {
        ContainerLifecycle.RequireServer();
        await Create();

        var table = new List<string>();
        var differs = new List<string>();
        foreach (var indexed in new[] { false, true })
        {
            await Index(indexed);
            foreach (var form in Forms())
            {
                await using var db = new HazardDbContext();
                string outcome;
                try
                {
                    await form.Run(db, 2, new DateOnly(2026, 1, 1));
                    outcome = "answers";
                }
                catch (Exception exception) when ((exception.InnerException ?? exception) is PostgresException { SqlState: "22007" })
                {
                    outcome = "fails (22007)";
                }

                var memory = form.MemoryFails ? "throws" : "answers";
                table.Add($"| `{form.Name}` | {(indexed ? "yes" : "no")} | {memory} | {outcome} |");
                if ((outcome == "answers") == form.MemoryFails)
                    differs.Add($"{form.Name}, index on Note {(indexed ? "yes" : "no")}: memory {memory}, database {outcome}");
            }
        }

        TestContext.WriteLine($"PostgreSQL {PostgresServer.Image}\n| form | index on Note | memory | database |\n|---|---|---|---|\n" + string.Join('\n', table));

        // The forms that are documented to fail where memory does not (docs/efcore.md#what-runs-where) are listed there; this
        // asserts that no other form does, and that the forms memory throws for fail.
        Assert.IsEmpty(differs.Where(d => !Documented.Any(d.StartsWith)).ToList(),
            "rows memory never evaluates failed the statement, or a statement memory throws for answered:\n" + string.Join('\n', differs));
    }

    /// <summary>
    /// The forms the guide names (<c>docs/efcore.md#what-runs-where</c>), from the measurement on PostgreSQL 16 and 18. A step
    /// in a filter of its own on a join's other side is evaluated below the join, where no condition of the other side
    /// reaches it: PostgreSQL 16 failed on the row the join excludes, 18 did not. A step written before the condition that
    /// excludes the row throws in memory, while PostgreSQL evaluates the cheaper condition first and answers. Every form
    /// whose excluding condition shares the step's <c>&amp;&amp;</c> or <c>||</c> is guarded and answers as memory does.
    /// </summary>
    private static readonly string[] Documented =
    [
        "Where(a => a.Note < k).Join(rows, a.Id, b.Id).Where(b => step(b) > x)",
        "Where(r => step > x && r.Note < k)",
    ];

    private static async Task Create()
    {
        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
        {
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {HazardDatabase} WITH (FORCE); CREATE DATABASE {HazardDatabase}", connection);
            await drop.ExecuteNonQueryAsync();
        }

        await using var db = new HazardDbContext();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Rows" ("Id", "Stay", "Open", "Note")
            SELECT g, daterange(DATE '2026-02-01' + g % 300, DATE '2026-02-01' + g % 300 + 5), false, g FROM generate_series(1, 20000) g;
            INSERT INTO "Rows" ("Id", "Stay", "Open", "Note") VALUES (100000, daterange('9999-12-25', '9999-12-31'), true, 100000);
            ANALYZE "Rows";
            """);
    }

    private static async Task Index(bool indexed)
    {
        await using var db = new HazardDbContext();
        await db.Database.ExecuteSqlRawAsync(indexed
            ? """CREATE INDEX IF NOT EXISTS "IX_Rows_Note" ON "Rows" ("Note"); ANALYZE "Rows";"""
            : """DROP INDEX IF EXISTS "IX_Rows_Note"; ANALYZE "Rows";""");
    }

    public sealed class HazardRow
    {
        public int Id { get; set; }
        public DateRange Stay { get; set; } = DateRange.Empty;
        public bool Open { get; set; }
        public int Note { get; set; }
    }

    private sealed class HazardDbContext : DbContext
    {
        public DbSet<HazardRow> Rows => Set<HazardRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = HazardDatabase }.ConnectionString,
                npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<HazardRow>(row =>
            {
                row.ToTable("Rows");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
