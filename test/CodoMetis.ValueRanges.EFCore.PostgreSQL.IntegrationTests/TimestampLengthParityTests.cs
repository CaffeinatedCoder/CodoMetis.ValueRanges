using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="DateTimeRange"/>, <see cref="DateTimeOffsetRange"/> and <see cref="InstantRange"/>
/// runs as SQL and answers what memory answers over the loaded rows (#684), for every condition on the 10.3.0
/// parity list (#408).
/// </summary>
/// <remarks>
/// <para>
/// <b>Infinity bounds</b> are the rows this slice is about. Memory measures <see langword="null"/> where a bound
/// stands for an infinity (#662). At such a bound PostgreSQL 16 raises <c>cannot subtract infinite
/// timestamps</c>, and 18 answers an infinite <c>interval</c> that Npgsql cannot read, so an unguarded
/// translation fails the whole query on both; <c>lower_inf</c> and <c>upper_inf</c> are false there. The rows hold
/// <c>infinity</c> as an upper bound, inclusive and exclusive, <c>-infinity</c> as a lower one, both, a point at
/// each, and an unbounded side beside each. One row is written by SQL with the finite lower bound
/// <c>0001-01-01 00:00:00</c>, which loads as <see cref="DateTime.MinValue"/> and <see cref="DateTimeOffset.MinValue"/>
/// and so measures <see langword="null"/> in memory, and as a finite <see cref="Instant"/>, which measures.
/// </para>
/// <para>
/// <b>Shapes and extremes</b>: empty, finite with each inclusiveness, a single point, unbounded on either side,
/// <c>(,)</c>, the widest finite ranges each type loads (for an <see cref="Instant"/> from 4714 BC, which no
/// <see cref="DateTime"/> reaches), a span of days, a daylight-saving change in the session's time zone
/// (Europe/Berlin: 23 hours on the <c>timestamptz</c> types, 24 on the wall clock), and a bound one microsecond
/// past a whole time.
/// </para>
/// <para>
/// <b>Nullable operands and composition</b> go through <see cref="CompositionRunner.Judge"/>: a nullable column
/// and the child of an outer join, each value in <c>Where(== null)</c>, <c>Where(!= null)</c> and a final
/// <c>Select</c>, and each predicate built on it (a comparison, a compound one, a coalesce, two lengths compared)
/// in <c>Where</c>, <c>Where(!)</c> and <c>Select</c>, with the NodaTime package registered and, for the BCL
/// types, without it. <b>Ordering</b> and <b>a parameter with a sub-microsecond part</b> are checked on their own.
/// </para>
/// </remarks>
[TestClass]
public sealed class TimestampLengthParityTests
{
    private const string Oracle = nameof(TimestampLengthParityTests);

    private static readonly DateTime Nine         = new(2026, 1, 1, 9, 0, 0);
    private static readonly DateTime HalfPastFive = new(2026, 1, 1, 17, 30, 0);

    /// <summary>The first and last microsecond a <c>timestamp</c> holds that loads as neither extreme.</summary>
    private static readonly DateTime FirstMeasured = new(1, 1, 1, 0, 0, 0, 0, 1);

    private static readonly DateTime LastFinite = new(9999, 12, 31, 23, 59, 59, 999, 999);

    private static readonly (DateTime Start, DateTime End, bool StartInclusive, bool EndInclusive)?[] Shapes =
    [
        null, // empty
        (Nine, HalfPastFive, true, false),
        (Nine, DateTime.MaxValue, true, false),
        (DateTime.MinValue, HalfPastFive, false, false),
        (DateTime.MinValue, DateTime.MaxValue, true, false),
        (FirstMeasured, LastFinite, true, true),
        (DateTime.MaxValue, DateTime.MaxValue, true, true),
        (DateTime.MinValue, DateTime.MinValue, true, true),
        (Nine, Nine, true, true),
        (new DateTime(2026, 1, 1), new DateTime(2026, 3, 1, 12, 0, 0), false, true),
        (new DateTime(2026, 3, 28, 12, 0, 0), new DateTime(2026, 3, 29, 12, 0, 0), true, false),
        (Nine, HalfPastFive.AddTicks(10), true, false),
        (Nine, DateTime.MaxValue, false, true),
        (DateTime.MinValue, HalfPastFive, true, true),
    ];

    /// <summary>The row whose length is <c>08:30:00.000001</c>, for the parameter test.</summary>
    private const int MicrosecondRow = 12;

    /// <summary>The row with the finite lower bound <c>0001-01-01 00:00:00</c>, written by SQL.</summary>
    private static readonly int ForeignRow = Shapes.Length + 6;

    /// <summary>The DST row: the wall clock of <c>Local</c>, and the same wall clock in Berlin for the others.</summary>
    private static readonly int DaylightSavingIndex = 10;

    private static DateTimeRange Local(int i) => Shapes[i] is { } s
        ? DateTimeRange.CreateFinite(s.Start, s.End, s.StartInclusive, s.EndInclusive)
        : DateTimeRange.Empty;

    private static DateTimeOffsetRange Offset(int i) => Shapes[i] is { } s
        ? DateTimeOffsetRange.CreateFinite(ToOffset(s.Start, i), ToOffset(s.End, i), s.StartInclusive, s.EndInclusive)
        : DateTimeOffsetRange.Empty;

    private static InstantRange Window(int i) => Shapes[i] is { } s
        ? InstantRange.CreateFinite(ToInstant(s.Start, i), ToInstant(s.End, i), s.StartInclusive, s.EndInclusive)
        : InstantRange.Empty;

    /// <summary>The extremes stay the extremes; the DST row is Berlin's wall clock; the rest are UTC.</summary>
    private static DateTimeOffset ToOffset(DateTime value, int i) =>
        value == DateTime.MinValue ? DateTimeOffset.MinValue
      : value == DateTime.MaxValue ? DateTimeOffset.MaxValue
      : i == DaylightSavingIndex ? new DateTimeOffset(value, value.Day == 28 ? TimeSpan.FromHours(1) : TimeSpan.FromHours(2))
      : new DateTimeOffset(value, TimeSpan.Zero);

    /// <summary>
    /// As <see cref="ToOffset"/>, except that the widest finite range starts in 4714 BC, which a
    /// <c>timestamptz</c> holds and an <see cref="Instant"/> loads.
    /// </summary>
    private static Instant ToInstant(DateTime value, int i) =>
        value == DateTime.MinValue ? Instant.MinValue
      : value == DateTime.MaxValue ? Instant.MaxValue
      : value == FirstMeasured ? Instant.FromUtc(-4713, 11, 24, 0, 0)
      : Instant.FromDateTimeOffset(ToOffset(value, i));

    [TestMethod]
    [DataRow(true, DisplayName = "with the NodaTime package")]
    [DataRow(false, DisplayName = "without the NodaTime package")]
    public async Task TimestampLength_InEveryQueryForm_AnswersWhatMemoryAnswers(bool nodaTime)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime);
        var loaded = await context.Rows.Include(r => r.Child).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(loaded.Any(r => r.MaybeLocal is null) && loaded.Any(r => r.MaybeOffset is null) && loaded.Any(r => r.Child is null),
                      "Some rows must hold a NULL column and some no child, or rule (c) is never reached.");
        AssertTheRowsReachTheInfinities(loaded, nodaTime);

        var failures = new List<string>();
        foreach (var (name, lambda) in Calls(nodaTime))
        {
            var outcome = await CompositionRunner.Judge(
                "timestamp length", new Call(name, lambda.Body), lambda.Parameters[0], context.Rows.AsNoTracking(), loaded,
                r => r.Id, id => $"{id} ({Describe(loaded.Single(r => r.Id == id), nodaTime)})", failures);

            if (outcome != Outcome.Compared) failures.Add($"{name}: {outcome}, where it must run as SQL and be compared");
        }

        Candidates.Verdict(Oracle, failures, "Length on the timestamp ranges in SQL against memory over the loaded rows",
                           method: nameof(TimestampLength_InEveryQueryForm_AnswersWhatMemoryAnswers));
    }

    [TestMethod]
    public async Task TimestampLength_InAnOrdering_SortsAsMemoryDoes_WithNullWherePostgresPutsIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime: true);
        var rows   = context.Rows;
        var loaded = await rows.AsNoTracking().ToListAsync();

        async Task Agree<TKey>(string label, Expression<Func<LengthRow, TKey?>> key, bool descending) where TKey : struct
        {
            var compiled = key.Compile();
            var server = descending
                ? await rows.OrderByDescending(key).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync()
                : await rows.OrderBy(key).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync();
            var memory = descending
                ? loaded.OrderBy(r => compiled(r) is not null).ThenByDescending(compiled).ThenBy(r => r.Id).Select(r => r.Id).ToList()
                : loaded.OrderBy(r => compiled(r) is null).ThenBy(compiled).ThenBy(r => r.Id).Select(r => r.Id).ToList();

            CollectionAssert.AreEqual(memory, server, $"{label}: server {string.Join(",", server)}, memory {string.Join(",", memory)}");
        }

        await Agree("OrderBy(Local.Length)", r => r.Local.Length, descending: false);
        await Agree("OrderByDescending(Local.Length)", r => r.Local.Length, descending: true);
        await Agree("OrderBy(Offset.Length)", r => r.Offset.Length, descending: false);
        await Agree("OrderByDescending(Offset.Length)", r => r.Offset.Length, descending: true);
        await Agree("OrderBy(Window.Length)", r => r.Window!.Length, descending: false);
        await Agree("OrderByDescending(Window.Length)", r => r.Window!.Length, descending: true);
    }

    /// <summary>
    /// A <see cref="TimeSpan"/> or <see cref="Duration"/> a query compares the length with is sent as an
    /// <c>interval</c>, which holds a microsecond: Npgsql drops a seventh fraction digit and a nanosecond part
    /// (measured on PostgreSQL 16 and 18, #661), as for a <c>TimeRange</c> (#669).
    /// </summary>
    [TestMethod]
    public async Task TimestampLength_ComparedWithASubMicrosecondPart_IsComparedAtTheMicrosecond()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime: true);
        var row    = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == MicrosecondRow);
        var length = TimeSpan.FromTicks(306_000_000_010);
        Assert.AreEqual(length, row.Local.Length, "The row measures 08:30:00.000001.");
        Assert.AreEqual(length, row.Offset.Length, "The row measures 08:30:00.000001.");
        Assert.AreEqual(Duration.FromTimeSpan(length), row.Window!.Length, "The row measures 08:30:00.000001.");

        foreach (var ticks in new[] { 0L, 5L, 9L })
        {
            var finer = length + TimeSpan.FromTicks(ticks);
            var noda  = Duration.FromTimeSpan(length) + Duration.FromNanoseconds(ticks * 100 + (ticks > 0 ? 99 : 0));
            Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Local.Length == finer), $"Local == a TimeSpan {ticks} ticks longer");
            Assert.IsFalse(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Offset.Length < finer), $"Offset < a TimeSpan {ticks} ticks longer");
            Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Window!.Length == noda), $"Window == {noda}");
            Assert.IsFalse(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Window!.Length < noda), $"Window < {noda}");
        }

        var next = length + TimeSpan.FromTicks(10);
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Local.Length < next), "< the next microsecond");
        Assert.IsFalse(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Offset.Length == next), "== the next microsecond");
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == MicrosecondRow && r.Window!.Length < Duration.FromTimeSpan(next)), "Window < the next microsecond");
    }

    /// <summary>The rows reach what the guard is for, as loaded, so a change to the seed cannot quietly skip it.</summary>
    private static void AssertTheRowsReachTheInfinities(List<LengthRow> loaded, bool nodaTime)
    {
        Assert.IsTrue(loaded.Any(r => r.Local.UpperBound() == DateTime.MaxValue) && loaded.Any(r => r.Local.LowerBound() == DateTime.MinValue),
                      "Some DateTimeRange rows must load an infinity bound.");
        Assert.IsTrue(loaded.Any(r => r.Offset.UpperBound() == DateTimeOffset.MaxValue) && loaded.Any(r => r.Offset.LowerBound() == DateTimeOffset.MinValue),
                      "Some DateTimeOffsetRange rows must load an infinity bound.");

        var foreign = loaded.Single(r => r.Id == ForeignRow);
        Assert.AreEqual(DateTime.MinValue, foreign.Local.LowerBound(), "The finite 0001-01-01 00:00:00 loads as DateTime.MinValue.");
        Assert.IsNull(foreign.Local.Length, "and measures null in memory.");
        Assert.AreEqual(DateTimeOffset.MinValue, foreign.Offset.LowerBound(), "The finite 0001-01-01 00:00:00+00 loads as DateTimeOffset.MinValue.");

        if (!nodaTime) return;
        Assert.IsTrue(loaded.Any(r => r.Window!.UpperBound() == Instant.MaxValue) && loaded.Any(r => r.Window!.LowerBound() == Instant.MinValue),
                      "Some InstantRange rows must load an infinity bound.");
        Assert.IsNotNull(foreign.Window!.Length, "The finite 0001-01-01 00:00:00+00 is a finite Instant, which memory measures from.");
        Assert.IsTrue(loaded.Any(r => r.Window!.LowerBound()?.InUtc().Year < 0), "An InstantRange row must start before year 1.");
    }

    private static IEnumerable<(string Name, LambdaExpression Lambda)> Calls(bool nodaTime)
    {
        (string, LambdaExpression) Span(string name, Expression<Func<LengthRow, TimeSpan?>> lambda) => (name, lambda);
        (string, LambdaExpression) Elapsed(string name, Expression<Func<LengthRow, Duration?>> lambda) => (name, lambda);
        (string, LambdaExpression) Predicate(string name, Expression<Func<LengthRow, bool>> lambda) => (name, lambda);

        var eightHours = TimeSpan.FromHours(8);
        var oneDay     = TimeSpan.FromDays(1);
        var noon       = new DateTime(2026, 1, 1, 12, 0, 0);
        var noonUtc    = new DateTimeOffset(noon, TimeSpan.Zero);

        yield return Span("r.Local.Length", r => r.Local.Length);
        yield return Span("r.MaybeLocal.Length", r => r.MaybeLocal!.Length);
        yield return Span("r.Child.Local.Length", r => r.Child!.Local.Length);
        yield return Span("r.Local.Intersect(r.MaybeLocal).Length", r => r.Local.Intersect(r.MaybeLocal!).Length);
        yield return Span("r.Offset.Length", r => r.Offset.Length);
        yield return Span("r.MaybeOffset.Length", r => r.MaybeOffset!.Length);
        yield return Span("r.Child.Offset.Length", r => r.Child!.Offset.Length);
        yield return Span("r.Offset.Intersect(r.MaybeOffset).Length", r => r.Offset.Intersect(r.MaybeOffset!).Length);

        yield return Predicate("r.Local.Length > 8h", r => r.Local.Length > eightHours);
        yield return Predicate("r.Local.Length == TimeSpan.Zero", r => r.Local.Length == TimeSpan.Zero);
        yield return Predicate("r.Local.Length >= 1 day", r => r.Local.Length >= oneDay);
        yield return Predicate("r.MaybeLocal.Length == 8h30", r => r.MaybeLocal!.Length == new TimeSpan(8, 30, 0));
        yield return Predicate("r.Child.Local.Length > TimeSpan.Zero", r => r.Child!.Local.Length > TimeSpan.Zero);
        yield return Predicate("r.Local.Length > 8h && r.Local.Contains(noon)", r => r.Local.Length > eightHours && r.Local.Contains(noon));
        yield return Predicate("r.Local.Length == null || r.Local.IsEmpty()", r => r.Local.Length == null || r.Local.IsEmpty());
        yield return Predicate("(r.MaybeLocal.Length ?? -1h) > TimeSpan.Zero", r => (r.MaybeLocal!.Length ?? TimeSpan.FromHours(-1)) > TimeSpan.Zero);
        yield return Predicate("r.Local.Length < r.MaybeLocal.Length", r => r.Local.Length < r.MaybeLocal!.Length);

        yield return Predicate("r.Offset.Length > 8h", r => r.Offset.Length > eightHours);
        yield return Predicate("r.Offset.Length == 23h", r => r.Offset.Length == TimeSpan.FromHours(23));
        yield return Predicate("r.Offset.Length >= 1 day", r => r.Offset.Length >= oneDay);
        yield return Predicate("r.MaybeOffset.Length == TimeSpan.Zero", r => r.MaybeOffset!.Length == TimeSpan.Zero);
        yield return Predicate("r.Child.Offset.Length > TimeSpan.Zero", r => r.Child!.Offset.Length > TimeSpan.Zero);
        yield return Predicate("r.Offset.Length > 8h && r.Offset.Contains(noon)", r => r.Offset.Length > eightHours && r.Offset.Contains(noonUtc));
        yield return Predicate("r.Offset.Length == null || r.Offset.IsEmpty()", r => r.Offset.Length == null || r.Offset.IsEmpty());
        yield return Predicate("(r.MaybeOffset.Length ?? -1h) > TimeSpan.Zero", r => (r.MaybeOffset!.Length ?? TimeSpan.FromHours(-1)) > TimeSpan.Zero);
        yield return Predicate("r.Offset.Length != r.Local.Length", r => r.Offset.Length != r.Local.Length);

        if (!nodaTime) yield break;

        var eight = Duration.FromHours(8);
        var noonInstant = Instant.FromDateTimeOffset(noonUtc);

        yield return Elapsed("r.Window.Length", r => r.Window!.Length);
        yield return Elapsed("r.MaybeWindow.Length", r => r.MaybeWindow!.Length);
        yield return Elapsed("r.Child.Window.Length", r => r.Child!.Window!.Length);
        yield return Elapsed("r.Window.Intersect(r.MaybeWindow).Length", r => r.Window!.Intersect(r.MaybeWindow!).Length);

        yield return Predicate("r.Window.Length > 8h", r => r.Window!.Length > eight);
        yield return Predicate("r.Window.Length == 23h", r => r.Window!.Length == Duration.FromHours(23));
        yield return Predicate("r.Window.Length >= 1 day", r => r.Window!.Length >= Duration.FromDays(1));
        yield return Predicate("r.MaybeWindow.Length == Duration.Zero", r => r.MaybeWindow!.Length == Duration.Zero);
        yield return Predicate("r.Child.Window.Length > Duration.Zero", r => r.Child!.Window!.Length > Duration.Zero);
        yield return Predicate("r.Window.Length > 8h && r.Window.Contains(noon)", r => r.Window!.Length > eight && r.Window.Contains(noonInstant));
        yield return Predicate("r.Window.Length == null || r.Window.IsEmpty()", r => r.Window!.Length == null || r.Window.IsEmpty());
        yield return Predicate("(r.MaybeWindow.Length ?? -1h) > Duration.Zero", r => (r.MaybeWindow!.Length ?? Duration.FromHours(-1)) > Duration.Zero);
        yield return Predicate("r.Window.Length < r.MaybeWindow.Length", r => r.Window!.Length < r.MaybeWindow!.Length);
    }

    private static string Describe(LengthRow row, bool nodaTime) =>
        $"Local {row.Local}, MaybeLocal {row.MaybeLocal?.ToString() ?? "NULL"}, Offset {row.Offset}, MaybeOffset {row.MaybeOffset?.ToString() ?? "NULL"}, "
      + (nodaTime ? $"Window {row.Window}, MaybeWindow {row.MaybeWindow?.ToString() ?? "NULL"}, " : "")
      + (row.Child is { } child ? $"child {child.Local} / {child.Offset}" + (nodaTime ? $" / {child.Window}" : "") : "no child");

    /// <summary>
    /// A database of its own, in a session time zone with daylight saving: one row per shape, a NULL column every
    /// third row, a child every other row, then rows that put each shape in the nullable columns and in the child
    /// too, and the row a foreign tool wrote with the finite lower bound <c>0001-01-01 00:00:00</c>.
    /// </summary>
    private static async Task<string> Seed()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(await CompositionDatabase.Create("timestamp_length")) { Timezone = "Europe/Berlin" }
            .ConnectionString;
        await using (var seed = new LengthContext(connectionString, nodaTime: true))
        {
            await seed.Database.EnsureCreatedAsync();

            var count = Shapes.Length;
            for (var i = 0; i < count + 5; i++)
            {
                var (a, b, c) = (i % count, (i + 1) % count, (i + 3) % count);
                seed.Rows.Add(new LengthRow
                {
                    Id          = i + 1,
                    Local       = Local(a),
                    MaybeLocal  = i % 3 == 0 ? null : Local(b),
                    Offset      = Offset(a),
                    MaybeOffset = i % 3 == 1 ? null : Offset(c),
                    Window      = Window(a),
                    MaybeWindow = i % 3 == 2 ? null : Window(b),
                    Child       = i % 2 == 0 ? new LengthChild { Id = 100 + i, Local = Local(c), Offset = Offset(b), Window = Window(c) } : null
                });
            }

            seed.Rows.Add(new LengthRow { Id = ForeignRow, Local = DateTimeRange.Empty, Offset = DateTimeOffsetRange.Empty, Window = InstantRange.Empty });
            await seed.SaveChangesAsync();

            await seed.Database.ExecuteSqlRawAsync(
                """
                UPDATE "Rows" SET "Local"  = '[0001-01-01 00:00:00,2026-01-01 09:00:00)'::tsrange,
                                  "Offset" = '[0001-01-01 00:00:00+00,2026-01-01 09:00:00+00)'::tstzrange,
                                  "Window" = '[0001-01-01 00:00:00+00,2026-01-01 09:00:00+00)'::tstzrange
                WHERE "Id" = {0}
                """,
                ForeignRow);
        }

        return connectionString;
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public DateTimeRange Local { get; set; } = DateTimeRange.Empty;

        public DateTimeRange? MaybeLocal { get; set; }

        public DateTimeOffsetRange Offset { get; set; } = DateTimeOffsetRange.Empty;

        public DateTimeOffsetRange? MaybeOffset { get; set; }

        /// <summary>Not mapped without the NodaTime package; required in the table.</summary>
        public InstantRange? Window { get; set; }

        public InstantRange? MaybeWindow { get; set; }

        public LengthChild? Child { get; set; }
    }

    public sealed class LengthChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public DateTimeRange Local { get; set; } = DateTimeRange.Empty;

        public DateTimeOffsetRange Offset { get; set; } = DateTimeOffsetRange.Empty;

        public InstantRange? Window { get; set; }
    }

    private sealed class LengthContext(string connectionString, bool nodaTime) : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => _ = nodaTime ? npgsql.UseValueRangesNodaTime() : npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<LengthRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthChild>().Property(c => c.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthRow>().HasOne(r => r.Child).WithOne().HasForeignKey<LengthChild>(c => c.ParentId);

            if (nodaTime)
            {
                modelBuilder.Entity<LengthRow>().Property(r => r.Window).IsRequired();
                modelBuilder.Entity<LengthChild>().Property(c => c.Window).IsRequired();
                return;
            }

            modelBuilder.Entity<LengthRow>().Ignore(r => r.Window).Ignore(r => r.MaybeWindow);
            modelBuilder.Entity<LengthChild>().Ignore(c => c.Window);
        }
    }
}
