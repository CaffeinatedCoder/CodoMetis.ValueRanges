using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// A type of the consumer's own that a value converter writes as Npgsql's own <see cref="NpgsqlRange{T}"/> into a
/// <c>daterange</c> or <c>datemultirange</c> column is refused when it ends on the last day, as a <see cref="DateRange"/>
/// is (#891): <see cref="DateOnly"/> can't hold the day after it, so the row would not load through that converter.
/// </summary>
/// <remarks>
/// The refusal read the library's range types only, and <c>ExecuteUpdate</c> tested a value by its CLR type. Both
/// stored <c>[2026-01-01,10000-01-01)</c>. <see cref="NpgsqlRange{T}"/> of <c>double</c> is the opposite case (#883):
/// it holds a <c>NaN</c>, so it loads and is not refused. A file of its own, so the fix cherry-picks onto
/// <c>release/10.x</c>.
/// </remarks>
[TestClass]
public sealed class LastDateNpgsqlRangeRefusalTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    public static IEnumerable<object[]> Refused()
    {
        yield return ["Span, an NpgsqlRange<DateOnly>", (Action<SpanRow>)(r => r.Span = new Span(Start, DateOnly.MaxValue))];
        yield return ["Spans, an NpgsqlRange<DateOnly>[]", (Action<SpanRow>)(r => r.Spans = new Spans([new Span(Start, Start.AddDays(1)), new Span(Start.AddDays(5), DateOnly.MaxValue)]))];
    }

    // Each row's id is its place in Refused(), counted from its test's first id (#865).
    private const int Added    = 89_300;
    private const int Modified = 89_400;

    private static readonly List<string> RefusedNames = [.. Refused().Select(r => (string)r[0])];

    private static int RowId(int first, string name) => first + RefusedNames.IndexOf(name);

    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task ANpgsqlRangeEndingOnTheLastDay_IsRefusedAtSaveChanges(string name, Action<SpanRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await SpanContext.EnsureTable();
        int added = RowId(Added, name), modified = RowId(Modified, name);

        await using (var clean = new SpanContext())
        {
            await clean.Rows.Where(r => r.Id == added || r.Id == modified).ExecuteDeleteAsync();
            clean.Rows.Add(new SpanRow { Id = modified });
            await clean.SaveChangesAsync();
        }

        await using (var write = new SpanContext())
        {
            var row = new SpanRow { Id = added };
            set(row);
            write.Rows.Add(row);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync(), $"{name}: added");
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name);
        }

        await using (var write = new SpanContext())
        {
            var row = await write.Rows.SingleAsync(r => r.Id == modified);
            set(row);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync(), $"{name}: modified");
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name);
        }

        await using var read = new SpanContext();
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == added), $"{name}: a row was written");
        var stored = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == modified);
        Assert.AreEqual(new SpanRow().Span, stored.Span, $"{name}: the row changed");
        CollectionAssert.AreEqual(new SpanRow().Spans.Items, stored.Spans.Items, $"{name}: the row changed");
    }

    /// <summary>
    /// <c>ExecuteUpdate</c> writes the same column: a parameter of the type and a copy of a stored range past the last day
    /// are tested when the statement runs, by the column's store type, and the row stays as it was.
    /// </summary>
    [TestMethod]
    public async Task ANpgsqlRangeEndingOnTheLastDay_IsRefusedWhereExecuteUpdateWritesIt()
    {
        ContainerLifecycle.RequireDatabase();
        await SpanContext.EnsureTable();
        const int id = 89_500;

        await using (var seed = new SpanContext())
        {
            await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            seed.Rows.Add(new SpanRow { Id = id });
            await seed.SaveChangesAsync();
        }

        await using (var context = new SpanContext())
        {
            var rows = context.Rows.Where(r => r.Id == id);
            var last = new Span(Start, DateOnly.MaxValue);

            async Task Refused(Func<Task> statement, string what)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(statement, what);
                Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, error.SqlState, what);
                StringAssert.Contains(error.MessageText, "cannot reach past the last day", what);
            }

            // A value passed in is read before the statement runs, as its converter writes it (#910).
            var early = await Assert.ThrowsAsync<InvalidOperationException>(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Span, last)), "Span = @last");
            StringAssert.Contains(early.Message, "ends inclusively on the last date", "Span = @last");

#pragma warning disable EF1002 // A literal, never input.
            await context.Database.ExecuteSqlRawAsync($"UPDATE last_date_npgsql SET \"Other\" = daterange('2026-01-01', '10000-01-01') WHERE \"Id\" = {id}");
#pragma warning restore EF1002
            await Refused(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Span, r => r.Other)), "Span = Other");
            await context.Database.ExecuteSqlRawAsync($"UPDATE last_date_npgsql SET \"Other\" = daterange('2026-01-01', '2026-01-08') WHERE \"Id\" = {id}");

            // A finite copy is written.
            Assert.AreEqual(1, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Span, r => r.Other)));
        }

        await using var read = new SpanContext();
        Assert.AreEqual(new Span(Start, Start.AddDays(6)), (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Span);
    }

    /// <summary>An exclusive end on the last day saves and loads.</summary>
    [TestMethod]
    public async Task ANpgsqlRangeEndingExclusivelyOnTheLastDay_SavesAndLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SpanContext.EnsureTable();
        const int id = 89_501;
        var row = new SpanRow { Id = id, Span = new Span(Start, DateOnly.MaxValue, EndInclusive: false) };

        await using (var write = new SpanContext())
        {
            await write.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            write.Rows.Add(row);
            await write.SaveChangesAsync();
        }

        // PostgreSQL stores [x,9999-12-31) as it is; it reads back as its inclusive form, ending the day before.
        await using var read = new SpanContext();
        Assert.AreEqual(new Span(Start, DateOnly.MaxValue.AddDays(-1)), (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Span);
    }

    /// <summary>
    /// A converter to a range type that throws is left to EF Core, which runs it when it writes the row and reports it as
    /// <see cref="DbUpdateException"/>: the check ran it first, and its exception escaped bare (#886's review).
    /// </summary>
    [TestMethod]
    public async Task AConverterToARangeThatThrows_SurfacesAsADbUpdateException()
    {
        ContainerLifecycle.RequireDatabase();
        await SpanContext.EnsureTable();
        const int id = 89_502;

        await using var write = new SpanContext();
        await write.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        write.Rows.Add(new SpanRow { Id = id, Odd = new Odd(Throws: true) });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => write.SaveChangesAsync());
        Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
        StringAssert.Contains(error.InnerException!.Message, "The odd converter refuses this value.");
    }

    public sealed record Span(DateOnly From, DateOnly To, bool EndInclusive = true)
    {
        public NpgsqlRange<DateOnly> Range => new(From, true, To, EndInclusive);

        public static Span Of(NpgsqlRange<DateOnly> range)
            => new(range.LowerBound, range.UpperBoundIsInclusive ? range.UpperBound : range.UpperBound.AddDays(-1), true);
    }

    public sealed record Spans(Span[] Items)
    {
        public NpgsqlRange<DateOnly>[] Ranges => [.. Items.Select(span => span.Range)];

        public static Spans Of(NpgsqlRange<DateOnly>[] ranges) => new([.. ranges.Select(Span.Of)]);
    }

    /// <summary>Written as a <see cref="DateRange"/>; throws when asked to.</summary>
    public sealed record Odd(bool Throws)
    {
        public DateRange Range
            => Throws ? throw new InvalidOperationException("The odd converter refuses this value.") : DateRange.CreateFinite(Start, Start, true, true);
    }

    public sealed class SpanRow
    {
        public int Id { get; set; }
        public Span Span { get; set; } = new(Start, Start.AddDays(6));
        public Span Other { get; set; } = new(Start, Start.AddDays(6));
        public Spans Spans { get; set; } = new([new Span(Start, Start.AddDays(1))]);
        public Odd Odd { get; set; } = new(Throws: false);
    }

    private sealed class SpanContext : DbContext
    {
        public DbSet<SpanRow> Rows => Set<SpanRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the rows run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new SpanContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_npgsql (\"Id\" integer PRIMARY KEY, \"Span\" daterange NOT NULL, \"Other\" daterange NOT NULL, "
              + "\"Spans\" datemultirange NOT NULL, \"Odd\" daterange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<SpanRow>(row =>
            {
                row.ToTable("last_date_npgsql");
                row.Property(r => r.Id).ValueGeneratedNever();
                foreach (var span in new System.Linq.Expressions.Expression<Func<SpanRow, Span>>[] { r => r.Span, r => r.Other })
                    row.Property(span).HasConversion(v => v.Range, v => Span.Of(v)).HasColumnType("daterange");
                row.Property(r => r.Spans).HasConversion(v => v.Ranges, v => Spans.Of(v)).HasColumnType("datemultirange");
                row.Property(r => r.Odd).HasConversion(v => v.Range, v => new Odd(false)).HasColumnType("daterange");
            });
    }
}
