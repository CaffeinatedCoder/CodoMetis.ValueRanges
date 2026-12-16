using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// <c>ExecuteUpdate</c> tests a list of date ranges it writes as a multirange only where the column holds one (#975).
/// The same <c>NpgsqlRange&lt;DateOnly&gt;[]</c> goes into a <c>daterange[]</c> column through Npgsql's array mapping,
/// and <c>upper</c>, <c>&amp;&amp;</c> and <c>@&gt;</c> take no array: since #919 every <c>ExecuteUpdate</c> into such a
/// column failed with <c>42883</c>, loadable values included. A list on a multirange column is still tested. A file of its own, so the fix cherry-picks onto <c>release/10.x</c>.
/// </summary>
/// <remarks>
/// A range past the last day inside a <c>daterange[]</c> column is refused since #976, which tests the array range by range
/// (<c>UnloadableDateRangeGrid</c>). Npgsql maps no list of ranges to a domain over <c>datemultirange</c> or to a column spelled
/// <c>pg_catalog.datemultirange</c>, so a multirange reaches neither.
/// </remarks>
[TestClass]
public sealed class LastDateArrayColumnTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    private static readonly NpgsqlRange<DateOnly> Week = new(Start, true, Start.AddDays(7), false);

    private static readonly NpgsqlRange<DateOnly> BeforeTheLastDay = new(Start, true, DateOnly.MaxValue, false);

    [TestMethod]
    public async Task AWeekAndARangeEndingBeforeTheLastDay_AreWrittenIntoADaterangeArray()
    {
        ContainerLifecycle.RequireDatabase();
        await ArrayContext.EnsureTable();
        const int id = 97_500, other = 97_501;
        await Seed(id, other);

        foreach (var (value, literal) in new[] { (Week, "[2026-01-01,2026-01-08)"), (BeforeTheLastDay, "[2026-01-01,9999-12-31)") })
        {
            var what = literal + " ";
            await using (var context = new ArrayContext())
            {
                var rows = context.Rows.Where(r => r.Id == id);
                Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Spans, new Spans([value]))), what + "Spans = @value");
                Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Raw, new[] { value })), what + "Raw = @value");
            }

            await Loads(id, value, what + "as a parameter");

            await using (var context = new ArrayContext())
            {
                await Clear(context, id);
#pragma warning disable EF1002 // Literals, never input.
                await context.Database.ExecuteSqlRawAsync(
                    $"UPDATE last_date_array SET \"Spans\" = ARRAY['{literal}'::daterange], \"Raw\" = ARRAY['{literal}'::daterange], \"Library\" = ARRAY['{literal}'::daterange] WHERE \"Id\" = {other}");
#pragma warning restore EF1002
                var rows = context.Rows.Where(r => r.Id == id);
                var source = context.Rows.Where(o => o.Id == other);
                Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Spans, r => source.Select(o => o.Spans).First())), what + "Spans = the other row's");
                Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Raw, r => source.Select(o => o.Raw).First())), what + "Raw = the other row's");
                Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Library, r => source.Select(o => o.Library).First())), what + "Library = the other row's");
            }

            await Loads(id, value, what + "copied");
        }
    }

    /// <summary>
    /// The control: a list of Npgsql's ranges in a multirange column is still tested, of <see cref="DateOnly"/> and of
    /// NodaTime's <see cref="LocalDate"/>.
    /// </summary>
    [TestMethod]
    public async Task ARangePastTheLastDay_IsRefusedWhereExecuteUpdateWritesItIntoAMultirange()
    {
        ContainerLifecycle.RequireDatabase();
        await ArrayContext.EnsureTable();
        const int id = 97_502, other = 97_503;
        await Seed(id, other);

        await using (var context = new ArrayContext())
        {
            var rows = context.Rows.Where(r => r.Id == id);

            async Task Refused(Func<Task> statement, string what)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(statement, what);
                Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, error.SqlState, what);
                StringAssert.Contains(error.MessageText, "cannot reach past the last day", what);
            }

            NpgsqlRange<DateOnly>[] lastDay = [new(Start, true, DateOnly.MaxValue, true)];
            NpgsqlRange<LocalDate>[] lastLocalDay = [new(LocalDate.FromDateOnly(Start), true, LocalDate.MaxIsoValue, true)];
            // A list of Npgsql's ranges passed in is read before the statement runs, as SaveChanges reads it (#910); one
            // the statement copies is refused by the server.
            foreach (var (what, statement) in new (string, Func<Task<int>>)[]
                     {
                         ("Multi = @lastDay, NpgsqlRange<DateOnly>[]", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Multi, lastDay))),
                         ("Local = @lastDay, NpgsqlRange<LocalDate>[]", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Local, lastLocalDay)))
                     })
            {
                var early = await Assert.ThrowsAsync<InvalidOperationException>(statement, what);
                StringAssert.Contains(early.Message, "ends inclusively on the last date", what);
            }

#pragma warning disable EF1002 // Literals, never input.
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE last_date_array SET \"Multi\" = datemultirange(daterange('2026-01-01', '10000-01-01')), \"Local\" = datemultirange(daterange('2026-01-01', '10000-01-01')) WHERE \"Id\" = {other}");
#pragma warning restore EF1002
            var source = context.Rows.Where(o => o.Id == other);
            await Refused(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Multi, r => source.Select(o => o.Multi).First())), "Multi = the other row's");
            await Refused(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Local, r => source.Select(o => o.Local).First())), "Local = the other row's");
        }

        await using var read = new ArrayContext();
        var stored = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        CollectionAssert.AreEqual(new[] { Week }, stored.Multi);
    }

    /// <summary>
    /// A list of Npgsql's ranges ending on the last day that is passed in is read before the statement runs, also for a
    /// <c>daterange[]</c> column, as <c>SaveChanges</c> reads it (#910): 10.7.0 and the line before #1005 wrote it, and the
    /// row did not load. One the statement copies from another row is not tested in SQL there, as above.
    /// </summary>
    [TestMethod]
    public async Task ARangePastTheLastDayPassedIntoADaterangeArray_IsRefusedBeforeTheStatementRuns()
    {
        ContainerLifecycle.RequireDatabase();
        await ArrayContext.EnsureTable();
        const int id = 97_504, other = 97_505;
        await Seed(id, other);

        NpgsqlRange<DateOnly>[] lastDay = [new(Start, true, DateOnly.MaxValue, true)];
        await using (var context = new ArrayContext())
        {
            var rows = context.Rows.Where(r => r.Id == id);
            foreach (var (what, statement) in new (string, Func<Task<int>>)[]
                     {
                         ("Raw = @lastDay, NpgsqlRange<DateOnly>[] in daterange[]", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Raw, lastDay))),
                         ("Spans = @lastDay, converted to NpgsqlRange<DateOnly>[] in daterange[]", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Spans, new Spans(lastDay))))
                     })
            {
                var early = await Assert.ThrowsAsync<InvalidOperationException>(statement, what);
                StringAssert.Contains(early.Message, "ends inclusively on the last date", what);
            }
        }

        await Loads(id, Week, "unchanged");
    }

    // Inserted in SQL: a library DateRange[] is bound as a datemultirange, which a daterange[] column refuses with 42804
    // whether SaveChanges or ExecuteUpdate binds it. That is older than #919 and not this test's subject.
    private static async Task Seed(int id, int other)
    {
        await using var seed = new ArrayContext();
#pragma warning disable EF1002 // Literals, never input.
        await seed.Database.ExecuteSqlRawAsync(
            $$"""
              DELETE FROM last_date_array WHERE "Id" IN ({{id}}, {{other}});
              INSERT INTO last_date_array
              SELECT i, ARRAY[w], ARRAY[w], ARRAY[w], datemultirange(w), datemultirange(w)
              FROM daterange('2026-01-01', '2026-01-08') AS w,
                   unnest(ARRAY[{{id}}, {{other}}]) AS i
              """);
#pragma warning restore EF1002
    }

    private static async Task Clear(ArrayContext context, int id)
    {
#pragma warning disable EF1002 // Literals, never input.
        await context.Database.ExecuteSqlRawAsync($"UPDATE last_date_array SET \"Spans\" = ARRAY[]::daterange[], \"Raw\" = ARRAY[]::daterange[], \"Library\" = ARRAY[]::daterange[] WHERE \"Id\" = {id}");
#pragma warning restore EF1002
    }

    private static async Task Loads(int id, NpgsqlRange<DateOnly> value, string what)
    {
        await using var read = new ArrayContext();
        var stored = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        CollectionAssert.AreEqual(new[] { value }, stored.Spans.Ranges, what + ": Spans");
        CollectionAssert.AreEqual(new[] { value }, stored.Raw, what + ": Raw");
        if (what.EndsWith("copied", StringComparison.Ordinal))
            CollectionAssert.AreEqual(new[] { DateRange.CreateFinite(value.LowerBound, value.UpperBound, true, false) }, stored.Library, what + ": Library");
    }

    public sealed record Spans(NpgsqlRange<DateOnly>[] Ranges);

    public sealed class ArrayRow
    {
        public int Id { get; set; }
        public Spans Spans { get; set; } = new([Week]);
        public NpgsqlRange<DateOnly>[] Raw { get; set; } = [Week];
        public DateRange[] Library { get; set; } = [DateRange.CreateFinite(Start, Start.AddDays(7), true, false)];
        public NpgsqlRange<DateOnly>[] Multi { get; set; } = [Week];
        public NpgsqlRange<LocalDate>[] Local { get; set; } = [new(LocalDate.FromDateOnly(Start), true, LocalDate.FromDateOnly(Start).PlusDays(7), false)];
    }

    private sealed class ArrayContext : DbContext
    {
        public DbSet<ArrayRow> Rows => Set<ArrayRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the tests run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new ArrayContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_array (\"Id\" integer PRIMARY KEY, \"Spans\" daterange[] NOT NULL, \"Raw\" daterange[] NOT NULL, "
              + "\"Library\" daterange[] NOT NULL, \"Multi\" datemultirange NOT NULL, \"Local\" datemultirange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<ArrayRow>(row =>
            {
                row.ToTable("last_date_array");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Spans).HasConversion(v => v.Ranges, v => new Spans(v)).HasColumnType("daterange[]");
                row.Property(r => r.Raw).HasColumnType("daterange[]");
                row.Property(r => r.Library).HasColumnType("daterange[]");
                row.Property(r => r.Multi).HasColumnType("datemultirange");
                row.Property(r => r.Local).HasColumnType("datemultirange");
            });
    }
}
