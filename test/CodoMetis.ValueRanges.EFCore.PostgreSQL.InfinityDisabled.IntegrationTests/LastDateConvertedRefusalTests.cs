using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// A type of the consumer's own that a value converter stores as a date range or range set is refused at
/// <c>SaveChanges</c> when it ends on the last day, as a <see cref="DateRange"/> property is (#872, #873).
/// </summary>
/// <remarks>
/// The interceptor read each property's model value, which for such a type holds no range, so
/// <c>[2026-01-01,9999-12-31]</c> was saved as <c>[2026-01-01,10000-01-01)</c> and the row never loaded again. A
/// file of its own, so the fix cherry-picks onto <c>release/10.x</c> as it is.
/// </remarks>
[TestClass]
public sealed class LastDateConvertedRefusalTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    private static readonly DateRange LastDay = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);

    public static IEnumerable<object[]> Refused()
    {
        yield return ["Span, a Window converted to a DateRange", (Action<ConvertedRow>)(r => r.Span = new Window(Start, DateOnly.MaxValue))];
        yield return ["Held, a Stay converted to the DateRange it holds", (Action<ConvertedRow>)(r => r.Held = new Stay(LastDay))];
        yield return ["Many, a Stays converted to the RangeSet<DateRange, DateOnly> it holds", (Action<ConvertedRow>)(r => r.Many = new Stays(RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(1), true, true), LastDay])))];
    }

    // Each row's id is its place in Refused(), counted from its test's first id (#865): an id made from
    // string.GetHashCode differs per process. 89_200 is the exclusive-end test's.
    private const int Added    = 87_200;
    private const int Modified = 88_200;

    private static readonly List<string> RefusedNames = [.. Refused().Select(r => (string)r[0])];

    private static int RowId(int first, string name) => first + RefusedNames.IndexOf(name);

    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AConvertedRangeEndingOnTheLastDay_IsRefusedAtSaveChanges_Added(string name, Action<ConvertedRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedContext.EnsureTable();
        var id = RowId(Added, name);

        await using (var write = new ConvertedContext())
        {
            var row = new ConvertedRow { Id = id };
            set(row);
            write.Rows.Add(row);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync(), name);
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name);
        }

        await using var read = new ConvertedContext();
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == id), $"{name}: a row was written");
    }

    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AConvertedRangeEndingOnTheLastDay_IsRefusedAtSaveChanges_Modified(string name, Action<ConvertedRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedContext.EnsureTable();
        var id = RowId(Modified, name);

        await using (var seed = new ConvertedContext())
        {
            await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            seed.Rows.Add(new ConvertedRow { Id = id });
            await seed.SaveChangesAsync();
        }

        await using (var write = new ConvertedContext())
        {
            var row = await write.Rows.SingleAsync(r => r.Id == id);
            set(row);
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync(), name);
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name);
        }

        await using var read = new ConvertedContext();
        var stored = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(new ConvertedRow { Id = id }.Span, stored.Span, $"{name}: the row changed");
        Assert.AreEqual(new ConvertedRow { Id = id }.Held, stored.Held, $"{name}: the row changed");
        Assert.AreEqual(new ConvertedRow { Id = id }.Many.Ranges, stored.Many.Ranges, $"{name}: the row changed");
    }

    /// <summary>An exclusive end on the last day, and an open end, are stored as they are and load.</summary>
    [TestMethod]
    public async Task AConvertedRangeEndingExclusivelyOnTheLastDay_SavesAndLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedContext.EnsureTable();
        const int id = 89_200;
        var row = new ConvertedRow
        {
            Id   = id,
            Held = new Stay(DateRange.CreateFinite(Start, DateOnly.MaxValue, true, false)),
            Many = new Stays(RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start, true)]))
        };

        await using (var write = new ConvertedContext())
        {
            await write.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            write.Rows.Add(row);
            await write.SaveChangesAsync();
        }

        await using var read = new ConvertedContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(row.Held, loaded.Held);
        Assert.AreEqual(row.Many.Ranges, loaded.Many.Ranges);
    }

    /// <summary>
    /// A <see cref="DateRange"/> a converter stores as text holds the library's literal in its column, which loads, so
    /// it is not refused when it ends on the last day.
    /// </summary>
    [TestMethod]
    public async Task ARangeStoredAsText_EndingOnTheLastDay_SavesAndLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedContext.EnsureTable();
        const int id = 89_201;

        await using (var write = new ConvertedContext())
        {
            await write.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            write.Rows.Add(new ConvertedRow { Id = id, Text = LastDay });
            await write.SaveChangesAsync();
        }

        await using var read = new ConvertedContext();
        Assert.AreEqual(LastDay, (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Text);
    }

    /// <summary>
    /// A converter that writes no range is not run by the check: it runs once per save, as EF Core runs it, and one that
    /// throws surfaces where EF Core runs it, as <see cref="DbUpdateException"/>.
    /// </summary>
    [TestMethod]
    public async Task AnUnrelatedConverter_RunsOnce_AndItsExceptionStaysADbUpdateException()
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedContext.EnsureTable();
        const int counted = 89_202, thrown = 89_203;
        var marker = "count:" + Guid.NewGuid().ToString("N");

        await using (var write = new ConvertedContext())
        {
            await write.Rows.Where(r => r.Id == counted || r.Id == thrown).ExecuteDeleteAsync();
            write.Rows.Add(new ConvertedRow { Id = counted, Note = marker });
            await write.SaveChangesAsync();
        }

        Assert.AreEqual(1, NoteConverter.Calls(marker), "the converter ran more than once");

        await using (var write = new ConvertedContext())
        {
            write.Rows.Add(new ConvertedRow { Id = thrown, Note = NoteConverter.Throws });
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => write.SaveChangesAsync());
            Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
        }
    }

    /// <summary>A <c>string → string</c> converter that counts its calls per value and throws for one.</summary>
    private static class NoteConverter
    {
        public const string Throws = "throw";

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> s_calls = new(StringComparer.Ordinal);

        public static int Calls(string value) => s_calls.GetValueOrDefault(value);

        public static string ToProvider(string value)
        {
            if (value == Throws) throw new InvalidOperationException("The note converter refuses this value.");
            s_calls.AddOrUpdate(value, 1, (_, calls) => calls + 1);
            return value;
        }
    }

    public sealed record Window(DateOnly From, DateOnly To);

    public sealed record Stay(DateRange Range);

    public sealed record Stays(RangeSet<DateRange, DateOnly> Ranges);

    public sealed class ConvertedRow
    {
        public int Id { get; set; }
        public Window Span { get; set; } = new(Start, Start.AddDays(6));
        public Stay Held { get; set; } = new(DateRange.CreateFinite(Start, Start.AddDays(6), true, true));
        public Stays Many { get; set; } = new(RangeSet<DateRange, DateOnly>.Empty);
        public DateRange Text { get; set; } = DateRange.Empty;
        public string Note { get; set; } = "";
    }

    private sealed class ConvertedContext : DbContext
    {
        public DbSet<ConvertedRow> Rows => Set<ConvertedRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the rows run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new ConvertedContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_converted_type (\"Id\" integer PRIMARY KEY, \"Span\" daterange NOT NULL, "
              + "\"Held\" daterange NOT NULL, \"Many\" datemultirange NOT NULL, \"Text\" text NOT NULL, \"Note\" text NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<ConvertedRow>(row =>
            {
                row.ToTable("last_date_converted_type");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Span)
                   .HasConversion(
                       v => DateRange.CreateFinite(v.From, v.To, true, true),
                       v => new Window(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End))
                   .HasColumnType("daterange");
                row.Property(r => r.Held).HasConversion(s => s.Range, r => new Stay(r)).HasColumnType("daterange");
                row.Property(r => r.Many).HasConversion(s => s.Ranges, r => new Stays(r)).HasColumnType("datemultirange");
                row.Property(r => r.Text).HasConversion(v => v.ToString(), v => DateRange.Parse(v, null)).HasColumnType("text");
                row.Property(r => r.Note).HasConversion(v => NoteConverter.ToProvider(v), v => v).HasColumnType("text");
            });
    }
}
