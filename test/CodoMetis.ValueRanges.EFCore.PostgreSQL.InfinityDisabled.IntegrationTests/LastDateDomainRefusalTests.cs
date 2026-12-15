using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>ExecuteUpdate</c> tests a date range it writes by what the column holds, a range, not by its type's name (#919).
/// A consumer's converter to Npgsql's <see cref="NpgsqlRange{T}"/> may write into a domain over <c>daterange</c> or into
/// a column spelled <c>pg_catalog.daterange</c>, neither of which is a store type the registry names: a range past the last day was written without an error, and the row no longer loaded. <c>SaveChanges</c>
/// refused the same value. The library's own range types map to <c>daterange</c> only, and Npgsql maps no list of
/// ranges to a domain over <c>datemultirange</c>, so a single range is what reaches a domain. A file of its own, so the fix
/// cherry-picks onto <c>release/10.x</c>.
/// </summary>
[TestClass]
public sealed class LastDateDomainRefusalTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    private static readonly Win LastDay = new(Start, DateOnly.MaxValue);

    private static readonly Win Week = new(Start, Start.AddDays(6));

    [TestMethod]
    public async Task ARangePastTheLastDay_IsRefusedWhereExecuteUpdateWritesItIntoADomain()
    {
        ContainerLifecycle.RequireDatabase();
        await DomainContext.EnsureTable();
        const int id = 91_900, other = 91_901;

        await using (var seed = new DomainContext())
        {
            await seed.Rows.Where(r => r.Id == id || r.Id == other).ExecuteDeleteAsync();
            seed.Rows.Add(new DomainRow { Id = id });
            seed.Rows.Add(new DomainRow { Id = other });
            await seed.SaveChangesAsync();
        }

        await using (var context = new DomainContext())
        {
            var rows = context.Rows.Where(r => r.Id == id);

            async Task Refused(Func<Task> statement, string what)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(statement, what);
                Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, error.SqlState, what);
                StringAssert.Contains(error.MessageText, "cannot reach past the last day", what);
            }

            // A value passed in is read before the statement runs, as SaveChanges reads it, whatever the column's type is
            // called (#910); a value the statement copies is refused by the server.
            async Task RefusedBefore(Func<Task> statement, string what)
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(statement, what);
                StringAssert.Contains(error.Message, "ends inclusively on the last date", what);
            }

            await RefusedBefore(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Win, LastDay)), "Win = @lastDay, in a domain over daterange");
            await RefusedBefore(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Qualified, LastDay)), "Qualified = @lastDay, pg_catalog.daterange");

#pragma warning disable EF1002 // Literals, never input.
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE last_date_domain SET \"Win\" = daterange('2026-01-01', '10000-01-01'), \"Qualified\" = daterange('2026-01-01', '10000-01-01') WHERE \"Id\" = {other}");
#pragma warning restore EF1002
            var source = context.Rows.Where(o => o.Id == other);
            await Refused(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Win, r => source.Select(o => o.Win).First())), "Win = the other row's Win");
            await Refused(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Qualified, r => source.Select(o => o.Qualified).First())), "Qualified = the other row's");

            // A finite value is written.
            Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Win, new Win(Start, Start.AddDays(2)))));
        }

        await using var read = new DomainContext();
        var stored = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(new Win(Start, Start.AddDays(2)), stored.Win);
        Assert.AreEqual(Week, stored.Qualified);
    }

    /// <summary>The control: <c>SaveChanges</c> refuses the same value, whatever the column's type is called.</summary>
    [TestMethod]
    public async Task ARangePastTheLastDay_IsRefusedAtSaveChangesIntoADomain()
    {
        ContainerLifecycle.RequireDatabase();
        await DomainContext.EnsureTable();
        const int id = 91_902;

        await using var write = new DomainContext();
        await write.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        write.Rows.Add(new DomainRow { Id = id, Win = LastDay });
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync());
        StringAssert.Contains(refusal.Message, "ends inclusively on the last date");
    }

    public sealed record Win(DateOnly From, DateOnly To)
    {
        public NpgsqlRange<DateOnly> Range => new(From, true, To, true);

        public static Win Of(NpgsqlRange<DateOnly> range) => new(range.LowerBound, range.UpperBound.AddDays(-1));
    }

    public sealed class DomainRow
    {
        public int Id { get; set; }
        public Win Win { get; set; } = Week;
        public Win Qualified { get; set; } = Week;
    }

    private sealed class DomainContext : DbContext
    {
        public DbSet<DomainRow> Rows => Set<DomainRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the tests run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new DomainContext();
            await context.Database.ExecuteSqlRawAsync(
                """
                DO $$ BEGIN
                    CREATE DOMAIN daterange_dom AS daterange;
                EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                CREATE TABLE IF NOT EXISTS last_date_domain ("Id" integer PRIMARY KEY, "Win" daterange_dom NOT NULL,
                    "Qualified" pg_catalog.daterange NOT NULL);
                """);
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<DomainRow>(row =>
            {
                row.ToTable("last_date_domain");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Win).HasConversion(v => v.Range, v => Win.Of(v)).HasColumnType("daterange_dom");
                row.Property(r => r.Qualified).HasConversion(v => v.Range, v => Win.Of(v)).HasColumnType("pg_catalog.daterange");
            });
    }
}
