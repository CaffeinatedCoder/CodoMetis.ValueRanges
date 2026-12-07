using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="DateRange"/> and <see cref="LocalDateRange"/> runs as SQL and answers what memory
/// answers over the loaded rows (#689), for every condition on the 10.3.0 parity list (#408).
/// </summary>
/// <remarks>
/// <para>
/// <b>Infinity bounds</b> are the rows this slice is about. Memory measures <see langword="null"/> where a bound
/// stands for an infinity (#662), and a <c>daterange</c> loads more of them than <c>infinity</c> itself:
/// <c>(-infinity,x)</c> loads starting on 0001-01-02 (#664) and <c>[x,infinity)</c> ending on 9999-12-30, and so do
/// the finite <c>[0001-01-02,x)</c> and <c>[x,9999-12-31)</c>. At an <c>infinity</c> bound PostgreSQL 16 and 18 both
/// raise <c>cannot subtract infinite dates</c>, and <c>lower_inf</c> and <c>upper_inf</c> are false there, so an
/// unguarded translation fails the whole query. The rows hold <c>infinity</c> as an upper bound, inclusive and
/// exclusive, <c>-infinity</c> as a lower one, both, a point at each, the first two and the last two days, and rows
/// written by SQL with the finite 0001-01-01 and 0001-01-02 starts and 9999-12-31 end, and with a start in 4714 BC,
/// which a <see cref="LocalDate"/> loads and measures from and a <see cref="DateOnly"/> does not reach.
/// </para>
/// <para>
/// <b>Shapes</b>: empty, finite with each inclusiveness, a single point, unbounded on either side, <c>(,)</c>, the
/// widest ranges each type measures and a leap February.
/// </para>
/// <para>
/// <b>Nullable operands and composition</b> go through <see cref="CompositionRunner.Judge"/>: a nullable column
/// and the child of an outer join, each value in <c>Where(== null)</c>, <c>Where(!= null)</c> and a final
/// <c>Select</c>, and each predicate built on it (a comparison, a compound one, a coalesce, two lengths compared)
/// in <c>Where</c>, <c>Where(!)</c> and <c>Select</c>, with the NodaTime package registered and, for
/// <see cref="DateRange"/>, without it. <b>Ordering</b> is checked on its own.
/// </para>
/// </remarks>
[TestClass]
public sealed class DateLengthParityTests
{
    private const string Oracle = nameof(DateLengthParityTests);

    private static readonly DateOnly NewYear = new(2026, 1, 1);
    private static readonly DateOnly January = new(2026, 1, 31);
    private static readonly DateOnly Min     = DateOnly.MinValue;
    private static readonly DateOnly Max     = DateOnly.MaxValue;

    /// <summary>The first and last day memory measures a <see cref="DateRange"/> from and to.</summary>
    private static readonly DateOnly FirstMeasured = new(1, 1, 3);

    private static readonly DateOnly LastMeasured = new(9999, 12, 29);

    /// <summary>A shape: <see langword="null"/> is empty; a <see langword="null"/> bound is absent.</summary>
    private static readonly (DateOnly? Start, DateOnly? End, bool StartInclusive, bool EndInclusive)?[] Shapes =
    [
        null,
        (NewYear, January, true, true),
        (NewYear, January, true, false),
        (NewYear, January, false, false),
        (NewYear, NewYear, true, true),
        (null, January, false, true),
        (NewYear, null, true, false),
        (null, null, false, false),
        (Min, January, true, true),
        (Min, January, false, false),
        (NewYear, Max, true, true),
        (NewYear, Max, true, false),
        (Min, Max, true, true),
        (Max, Max, true, true),
        (Min, Min, true, true),
        (FirstMeasured, LastMeasured, true, true),
        (new DateOnly(1, 1, 2), NewYear, true, true),
        (NewYear, new DateOnly(9999, 12, 30), true, true),
        (NewYear, LastMeasured, true, true),
        (new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29), true, true),
    ];

    /// <summary>The rows written by SQL, after the shapes and the rows that move them into the other columns.</summary>
    private static readonly int ForeignRow = Shapes.Length + 6;

    private static readonly (string Day, string Noda)[] Foreign =
    [
        ("[0001-01-01,2026-01-01)", "[0001-01-01,2026-01-01)"),
        ("(-infinity,2026-01-31)", "(-infinity,2026-01-31)"),
        ("[0001-01-02,2026-01-01)", "[0001-01-02,2026-01-01)"),
        ("[2026-01-01,9999-12-31)", "[2026-01-01,9999-12-31)"),
        ("[infinity,infinity]", "[\"4714-11-24 BC\",2026-01-01)"),
        ("(-infinity,infinity)", "[\"4714-11-24 BC\",9999-12-30)"),
    ];

    private static DateRange Day(int i) => Shapes[i] switch
    {
        null                                    => DateRange.Empty,
        { Start: null, End: null }              => DateRange.Infinite,
        { Start: null, End: { } e } s           => DateRange.CreateUnboundedStart(e, s.EndInclusive),
        { Start: { } b, End: null } s           => DateRange.CreateUnboundedEnd(b, s.StartInclusive),
        { Start: { } b, End: { } e } s          => DateRange.CreateFinite(b, e, s.StartInclusive, s.EndInclusive),
    };

    private static LocalDateRange Noda(int i) => Shapes[i] switch
    {
        null                                    => LocalDateRange.Empty,
        { Start: null, End: null }              => LocalDateRange.Infinite,
        { Start: null, End: { } e } s           => LocalDateRange.CreateUnboundedStart(ToNoda(e), s.EndInclusive),
        { Start: { } b, End: null } s           => LocalDateRange.CreateUnboundedEnd(ToNoda(b), s.StartInclusive),
        { Start: { } b, End: { } e } s          => LocalDateRange.CreateFinite(ToNoda(b), ToNoda(e), s.StartInclusive || b == Min, s.EndInclusive),
    };

    /// <summary>
    /// The extremes stay the extremes; the rest are the same day. An exclusive <c>(-infinity</c> is written by SQL
    /// (<see cref="Foreign"/>): in memory it starts on -9998-01-02, which PostgreSQL has no date for, so it does not
    /// save (<c>docs/efcore.md</c>), and <see cref="Noda"/> makes that shape inclusive.
    /// </summary>
    private static LocalDate ToNoda(DateOnly value) =>
        value == Min ? LocalDate.MinIsoValue
      : value == Max ? LocalDate.MaxIsoValue
      : LocalDate.FromDateOnly(value);

    [TestMethod]
    [DataRow(true, DisplayName = "with the NodaTime package")]
    [DataRow(false, DisplayName = "without the NodaTime package")]
    public async Task DateLength_InEveryQueryForm_AnswersWhatMemoryAnswers(bool nodaTime)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime);
        var loaded = await context.Rows.Include(r => r.Child).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(loaded.Any(r => r.MaybeDay is null) && loaded.Any(r => r.Child is null),
                      "Some rows must hold a NULL column and some no child, or rule (c) is never reached.");
        AssertTheRowsReachTheInfinities(loaded, nodaTime);

        var failures = new List<string>();
        foreach (var (name, lambda) in Calls(nodaTime))
        {
            var outcome = await CompositionRunner.Judge(
                "date length", new Call(name, lambda.Body), lambda.Parameters[0], context.Rows.AsNoTracking(), loaded,
                r => r.Id, id => $"{id} ({Describe(loaded.Single(r => r.Id == id), nodaTime)})", failures);

            if (outcome != Outcome.Compared) failures.Add($"{name}: {outcome}, where it must run as SQL and be compared");
        }

        Candidates.Verdict(Oracle, failures, "Length on the date ranges in SQL against memory over the loaded rows",
                           method: nameof(DateLength_InEveryQueryForm_AnswersWhatMemoryAnswers));
    }

    [TestMethod]
    public async Task DateLength_InAnOrdering_SortsAsMemoryDoes_WithNullWherePostgresPutsIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime: true);
        var rows   = context.Rows;
        var loaded = await rows.AsNoTracking().ToListAsync();

        async Task Agree(string label, Expression<Func<LengthRow, int?>> key, bool descending)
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

        await Agree("OrderBy(Day.Length)", r => r.Day.Length, descending: false);
        await Agree("OrderByDescending(Day.Length)", r => r.Day.Length, descending: true);
        await Agree("OrderBy(Noda.Length)", r => r.Noda!.Length, descending: false);
        await Agree("OrderByDescending(Noda.Length)", r => r.Noda!.Length, descending: true);
    }

    /// <summary>The rows reach what the guard is for, as loaded, so a change to the seed cannot quietly skip it.</summary>
    private static void AssertTheRowsReachTheInfinities(List<LengthRow> loaded, bool nodaTime)
    {
        foreach (var (start, label) in new[] { (Min, "-infinity"), (new DateOnly(1, 1, 2), "(-infinity,x) and the finite 0001-01-02") })
            Assert.IsTrue(loaded.Any(r => r.Day.LowerBound() == start && r.Day.UpperBound() is not null), $"A DateRange row must load starting on {start} ({label}).");
        foreach (var (end, label) in new[] { (Max, "infinity]"), (new DateOnly(9999, 12, 30), "infinity) and the finite 9999-12-31)") })
            Assert.IsTrue(loaded.Any(r => r.Day.UpperBound() == end && r.Day.LowerBound() is not null), $"A DateRange row must load ending on {end} ({label}).");
        Assert.IsTrue(loaded.Any(r => r.Day.LowerBound() == FirstMeasured && r.Day.UpperBound() == LastMeasured && r.Day.Length == LastMeasured.DayNumber - FirstMeasured.DayNumber + 1),
                      "The widest range memory measures must be measured.");

        var foreign = loaded.Single(r => r.Id == ForeignRow);
        Assert.AreEqual(Min, foreign.Day.LowerBound(), "The finite 0001-01-01 loads as DateOnly.MinValue");
        Assert.IsNull(foreign.Day.Length, "and measures null in memory.");

        if (!nodaTime) return;
        Assert.IsTrue(loaded.Any(r => r.Noda!.LowerBound() == LocalDate.MinIsoValue && r.Noda!.UpperBound() is not null), "A LocalDateRange row must load starting on -infinity.");
        Assert.AreEqual(LocalDate.MinIsoValue.PlusDays(1), loaded.Single(r => r.Id == ForeignRow + 1).Noda!.LowerBound(), "(-infinity,x) loads starting on -9998-01-02.");
        Assert.IsTrue(loaded.Any(r => r.Noda!.UpperBound() == LocalDate.MaxIsoValue.PlusDays(-1) && r.Noda!.LowerBound() is not null), "A LocalDateRange row must load ending on 9999-12-30.");
        Assert.AreEqual(739_616, foreign.Noda!.Length, "The finite 0001-01-01 is a plain LocalDate, which memory measures from.");
        Assert.IsTrue(loaded.Any(r => r.Noda!.LowerBound()?.Year < 0 && r.Noda!.Length is not null), "A LocalDateRange row must start before year 1 and measure.");
    }

    private static IEnumerable<(string Name, LambdaExpression Lambda)> Calls(bool nodaTime)
    {
        (string, LambdaExpression) Days(string name, Expression<Func<LengthRow, int?>> lambda) => (name, lambda);
        (string, LambdaExpression) Predicate(string name, Expression<Func<LengthRow, bool>> lambda) => (name, lambda);

        var day = new DateOnly(2026, 1, 15);

        yield return Days("r.Day.Length", r => r.Day.Length);
        yield return Days("r.MaybeDay.Length", r => r.MaybeDay!.Length);
        yield return Days("r.Child.Day.Length", r => r.Child!.Day.Length);
        yield return Days("r.Day.Intersect(r.MaybeDay).Length", r => r.Day.Intersect(r.MaybeDay!).Length);

        yield return Predicate("r.Day.Length > 7", r => r.Day.Length > 7);
        yield return Predicate("r.Day.Length == 0", r => r.Day.Length == 0);
        yield return Predicate("r.Day.Length >= 31", r => r.Day.Length >= 31);
        yield return Predicate("r.MaybeDay.Length == 31", r => r.MaybeDay!.Length == 31);
        yield return Predicate("r.Child.Day.Length > 0", r => r.Child!.Day.Length > 0);
        yield return Predicate("r.Day.Length > 7 && r.Day.Contains(day)", r => r.Day.Length > 7 && r.Day.Contains(day));
        yield return Predicate("r.Day.Length == null || r.Day.IsEmpty()", r => r.Day.Length == null || r.Day.IsEmpty());
        yield return Predicate("(r.MaybeDay.Length ?? -1) > 0", r => (r.MaybeDay!.Length ?? -1) > 0);
        yield return Predicate("r.Day.Length < r.MaybeDay.Length", r => r.Day.Length < r.MaybeDay!.Length);

        if (!nodaTime) yield break;

        var noda = new LocalDate(2026, 1, 15);

        yield return Days("r.Noda.Length", r => r.Noda!.Length);
        yield return Days("r.MaybeNoda.Length", r => r.MaybeNoda!.Length);
        yield return Days("r.Child.Noda.Length", r => r.Child!.Noda!.Length);
        yield return Days("r.Noda.Intersect(r.MaybeNoda).Length", r => r.Noda!.Intersect(r.MaybeNoda!).Length);

        yield return Predicate("r.Noda.Length > 7", r => r.Noda!.Length > 7);
        yield return Predicate("r.Noda.Length == 0", r => r.Noda!.Length == 0);
        yield return Predicate("r.Noda.Length >= 31", r => r.Noda!.Length >= 31);
        yield return Predicate("r.MaybeNoda.Length == 29", r => r.MaybeNoda!.Length == 29);
        yield return Predicate("r.Child.Noda.Length > 0", r => r.Child!.Noda!.Length > 0);
        yield return Predicate("r.Noda.Length > 7 && r.Noda.Contains(noda)", r => r.Noda!.Length > 7 && r.Noda.Contains(noda));
        yield return Predicate("r.Noda.Length == null || r.Noda.IsEmpty()", r => r.Noda!.Length == null || r.Noda.IsEmpty());
        yield return Predicate("(r.MaybeNoda.Length ?? -1) > 0", r => (r.MaybeNoda!.Length ?? -1) > 0);
        yield return Predicate("r.Noda.Length != r.Day.Length", r => r.Noda!.Length != r.Day.Length);
    }

    private static string Describe(LengthRow row, bool nodaTime) =>
        $"Day {row.Day}, MaybeDay {row.MaybeDay?.ToString() ?? "NULL"}, "
      + (nodaTime ? $"Noda {row.Noda}, MaybeNoda {row.MaybeNoda?.ToString() ?? "NULL"}, " : "")
      + (row.Child is { } child ? $"child {child.Day}" + (nodaTime ? $" / {child.Noda}" : "") : "no child");

    /// <summary>
    /// A database of its own: one row per shape, a NULL column every third row, a child every other row, then rows
    /// that put each shape in the nullable columns and in the child too, and the rows a foreign tool wrote.
    /// </summary>
    private static async Task<string> Seed()
    {
        var connectionString = await CompositionDatabase.Create("date_length");
        await using var seed = new LengthContext(connectionString, nodaTime: true);
        await seed.Database.EnsureCreatedAsync();

        var count = Shapes.Length;
        for (var i = 0; i < count + 5; i++)
        {
            var (a, b, c) = (i % count, (i + 1) % count, (i + 3) % count);
            seed.Rows.Add(new LengthRow
            {
                Id         = i + 1,
                Day        = Day(a),
                MaybeDay   = i % 3 == 0 ? null : Day(b),
                Noda       = Noda(a),
                MaybeNoda  = i % 3 == 1 ? null : Noda(c),
                Child      = i % 2 == 0 ? new LengthChild { Id = 100 + i, Day = Day(c), Noda = Noda(b) } : null
            });
        }

        for (var i = 0; i < Foreign.Length; i++)
            seed.Rows.Add(new LengthRow { Id = ForeignRow + i, Day = DateRange.Empty, MaybeDay = Day(1 + i), Noda = LocalDateRange.Empty });
        await seed.SaveChangesAsync();

        for (var i = 0; i < Foreign.Length; i++)
            await seed.Database.ExecuteSqlRawAsync(
                """UPDATE "Rows" SET "Day" = {0}::daterange, "Noda" = {1}::daterange WHERE "Id" = {2}""",
                Foreign[i].Day, Foreign[i].Noda, ForeignRow + i);

        return connectionString;
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public DateRange Day { get; set; } = DateRange.Empty;

        public DateRange? MaybeDay { get; set; }

        /// <summary>Not mapped without the NodaTime package; required in the table.</summary>
        public LocalDateRange? Noda { get; set; }

        public LocalDateRange? MaybeNoda { get; set; }

        public LengthChild? Child { get; set; }
    }

    public sealed class LengthChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public DateRange Day { get; set; } = DateRange.Empty;

        public LocalDateRange? Noda { get; set; }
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
                modelBuilder.Entity<LengthRow>().Property(r => r.Noda).IsRequired();
                modelBuilder.Entity<LengthChild>().Property(c => c.Noda).IsRequired();
                return;
            }

            modelBuilder.Entity<LengthRow>().Ignore(r => r.Noda).Ignore(r => r.MaybeNoda);
            modelBuilder.Entity<LengthChild>().Ignore(c => c.Noda);
        }
    }
}
