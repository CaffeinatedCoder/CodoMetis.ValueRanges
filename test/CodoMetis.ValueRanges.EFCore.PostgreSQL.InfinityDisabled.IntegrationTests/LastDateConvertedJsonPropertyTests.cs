using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The last-day rule for a property inside a JSON column that a value converter stores as a <see cref="DateRange"/>, which
/// can be saved since #892: <c>SaveChanges</c> writes the library's text, which loads, and <c>ExecuteUpdate</c> fails for a
/// range PostgreSQL would print past the last day, passed, read from a column or copied from another document.
/// </summary>
[TestClass]
public sealed class LastDateConvertedJsonPropertyTests
{
    private static readonly Stay Week = new(DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7)));
    private static readonly Stay Last = new(DateRange.CreateFinite(new DateOnly(2026, 1, 1), DateOnly.MaxValue, true, true));

    [TestMethod]
    public async Task AConvertedRangeInADocument_IsSavedToTheLastDay_AndRefusedWhereExecuteUpdateWouldWritePastIt()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new StayContext();
        await context.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS last_date_json_stay; CREATE TABLE last_date_json_stay (\"Id\" integer PRIMARY KEY, \"Held\" daterange NOT NULL, \"Doc\" jsonb NOT NULL)");
        context.AddRange(new StayRow { Id = 1 }, new StayRow { Id = 2, Doc = new() { Held = Last } });
        await context.SaveChangesAsync();
        Assert.AreEqual(Last, (await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 2)).Doc.Held);

        var rows = context.Rows.Where(r => r.Id == 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Held, Last)));

        // Another tool's range past the last day, in a column and in a document.
        await context.Database.ExecuteSqlRawAsync(
            """UPDATE last_date_json_stay SET "Held" = '[2026-01-01,10000-01-01)', "Doc" = '{{"Held": "[2026-01-01,10000-01-01)"}}' WHERE "Id" = 2""");
        var pairs = rows.Join(context.Rows.Where(o => o.Id == 2), r => 1, o => 1, (r, o) => new { R = r, O = o });
        foreach (var (name, statement) in new (string, Func<Task<int>>)[]
                 {
                     ("from a column", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Held, x => x.O.Held))),
                     ("from a document", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Held, x => x.O.Doc.Held))),
                     ("the whole document", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(statement, name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
        }

        Assert.AreEqual(Week, (await rows.AsNoTracking().SingleAsync()).Doc.Held);
    }

    public sealed record Stay(DateRange Range);

    public sealed class StayRow
    {
        public int Id { get; set; }
        public Stay Held { get; set; } = Week;
        public StayDocument Doc { get; set; } = new();
    }

    public sealed class StayDocument
    {
        public Stay Held { get; set; } = Week;
    }

    private sealed class StayContext : DbContext
    {
        public DbSet<StayRow> Rows => Set<StayRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<StayRow>(row =>
            {
                row.ToTable("last_date_json_stay");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Held).HasConversion(v => v.Range, v => new Stay(v));
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Held).HasConversion(v => v.Range, v => new Stay(v));
                });
            });
    }
}
