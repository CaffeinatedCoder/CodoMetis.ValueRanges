using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="YearMonthRange"/> runs as SQL and answers what memory answers over the loaded rows
/// (#691), for every condition on the 10.3.0 parity list (#408).
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="YearMonthRange"/> is stored as a month-aligned <c>daterange</c>, so the SQL counts months, not days:
/// <c>age()</c> over the bounds, which counts them across 1 BC, where the years of the dates themselves skip year 0.
/// The rows reach both: the earliest month PostgreSQL holds (4714-12 BC, -4713-12) and a range from 1 BC into 1 AD.
/// </para>
/// <para>
/// <b>Infinity bounds</b>: memory measures <see langword="null"/> where a range starts in -9998-01 or ends in 9999-12
/// (#662), which is what <c>-infinity</c> and an inclusive <c>infinity</c> load as. At those bounds PostgreSQL 16 and
/// 18 answer <c>age()</c> differently (16 raises <c>timestamp out of range</c> at <c>-infinity</c> and answers 292251
/// years at <c>infinity</c>; 18 answers <c>infinity</c>), and <c>lower_inf</c> and <c>upper_inf</c> are false, so the
/// guard tests the bounds themselves. The rows end in 9999-11, the last month memory measures, and in 9999-12.
/// </para>
/// <para>
/// <b>Rows memory does not load</b>: a <c>daterange</c> whose bounds are not first days of a month, which another
/// tool can write, and the forms of <c>infinity</c> that load as one (<c>(-infinity</c>, <c>infinity)</c>, a point at
/// either, a finite 10000-01-01). Memory refuses the row, so there is nothing to compare; the SQL answers NULL rather
/// than a count or a server error (<see cref="MonthLength_OverARowMemoryRefusesToLoad_IsNull"/>).
/// </para>
/// <para>
/// <b>Nullable operands and composition</b> go through <see cref="CompositionRunner.Judge"/>: a nullable column and the
/// child of an outer join, each value in <c>Where(== null)</c>, <c>Where(!= null)</c> and a final <c>Select</c>, and
/// each predicate built on it (a comparison, a compound one, a coalesce, two lengths compared) in <c>Where</c>,
/// <c>Where(!)</c> and <c>Select</c>. <b>Ordering</b> is checked on its own.
/// </para>
/// </remarks>
[TestClass]
public sealed class MonthLengthParityTests
{
    private const string Oracle = nameof(MonthLengthParityTests);

    private static readonly YearMonth January = new(2026, 1);
    private static readonly YearMonth First   = LocalDate.MinIsoValue.ToYearMonth();
    private static readonly YearMonth Last    = LocalDate.MaxIsoValue.ToYearMonth();

    /// <summary>The earliest month PostgreSQL's dates hold a first day of: 4714-12 BC.</summary>
    private static readonly YearMonth Earliest = new(-4713, 12);

    /// <summary>The last month memory measures to.</summary>
    private static readonly YearMonth LastMeasured = new(9999, 11);

    /// <summary>A shape: <see langword="null"/> is empty; a <see langword="null"/> bound is absent.</summary>
    private static readonly (YearMonth? Start, YearMonth? End, bool StartInclusive, bool EndInclusive)?[] Shapes =
    [
        null,
        (January, January, true, true),
        (new YearMonth(2024, 1), new YearMonth(2024, 3), true, true),
        (new YearMonth(2024, 1), new YearMonth(2024, 3), false, false),
        (new YearMonth(2024, 1), new YearMonth(2024, 3), true, false),
        (new YearMonth(2025, 11), new YearMonth(2026, 2), true, true),
        (new YearMonth(2000, 1), new YearMonth(2029, 12), true, true),
        (null, January, false, true),
        (January, null, true, false),
        (null, null, false, false),
        (new YearMonth(1, 1), January, true, true),
        (new YearMonth(1, 1), LastMeasured, true, true),
        (Earliest, LastMeasured, true, true),
        (new YearMonth(0, 12), new YearMonth(1, 1), true, true),
        (Earliest, new YearMonth(1, 1), true, true),
        (January, LastMeasured, true, true),
        (LastMeasured, LastMeasured, true, true),
        (January, Last, true, true),
        (January, Last, true, false),
        (Last, Last, true, true),
        (First, January, true, true),
        (First, Last, true, true),
        (new YearMonth(2024, 2), new YearMonth(2024, 2), true, true),
    ];

    /// <summary>The rows written by SQL that load, after the shapes and the rows that move them into the other columns.</summary>
    private static readonly int ForeignRow = Shapes.Length + 6;

    private static readonly string[] Foreign =
    [
        "[-infinity,2026-02-01)",
        "[2026-01-01,infinity]",
        "(2025-12-31,2026-01-31]",
        "[\"4714-12-01 BC\",2026-02-01)",
    ];

    /// <summary>What another tool can write that memory refuses to load, each for its own reason.</summary>
    private static readonly string[] Refused =
    [
        "(-infinity,2026-02-01)",
        "[2026-01-01,infinity)",
        "(-infinity,infinity)",
        "[infinity,infinity]",
        "[-infinity,-infinity]",
        "[2026-01-01,10000-01-01)",
        "[\"4714-11-24 BC\",2026-02-01)",
        "[2026-01-15,2026-02-15)",
        "[2026-01-01,2026-01-31)",
        "[2026-01-02,2026-02-01)",
        "[2026-01-01,2026-02-02)",
    ];

    private static YearMonthRange Month(int i) => Shapes[i] switch
    {
        null                           => YearMonthRange.Empty,
        { Start: null, End: null }     => YearMonthRange.Infinite,
        { Start: null, End: { } e } s  => YearMonthRange.CreateUnboundedStart(e, s.EndInclusive),
        { Start: { } b, End: null }    => YearMonthRange.CreateUnboundedEnd(b),
        { Start: { } b, End: { } e } s => YearMonthRange.CreateFinite(b, e, s.StartInclusive, s.EndInclusive),
    };

    [TestMethod]
    public async Task MonthLength_InEveryQueryForm_AnswersWhatMemoryAnswers()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var loaded = await context.Rows.Include(r => r.Child).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(loaded.Any(r => r.MaybeMonth is null) && loaded.Any(r => r.Child is null),
                      "Some rows must hold a NULL column and some no child, or rule (c) is never reached.");
        AssertTheRowsReachTheEdges(loaded);

        var failures = new List<string>();
        foreach (var (name, lambda) in Calls())
        {
            var outcome = await CompositionRunner.Judge(
                "month length", new Call(name, lambda.Body), lambda.Parameters[0], context.Rows.AsNoTracking(), loaded,
                r => r.Id, id => $"{id} ({Describe(loaded.Single(r => r.Id == id))})", failures);

            if (outcome != Outcome.Compared) failures.Add($"{name}: {outcome}, where it must run as SQL and be compared");
        }

        Candidates.Verdict(Oracle, failures, "Length on YearMonthRange in SQL against memory over the loaded rows",
                           method: nameof(MonthLength_InEveryQueryForm_AnswersWhatMemoryAnswers));
    }

    [TestMethod]
    public async Task MonthLength_InAnOrdering_SortsAsMemoryDoes_WithNullWherePostgresPutsIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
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

        await Agree("OrderBy(Month.Length)", r => r.Month.Length, descending: false);
        await Agree("OrderByDescending(Month.Length)", r => r.Month.Length, descending: true);
    }

    [TestMethod]
    public async Task MonthLength_OverARowMemoryRefusesToLoad_IsNull()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var failures = new List<string>();
        foreach (var (text, i) in Refused.Select((text, i) => (text, i)))
        {
            var id = FirstRefused + i;
            try
            {
                var row = await context.Refused.AsNoTracking().SingleAsync(r => r.Id == id);
                failures.Add($"{text}: memory loads it as {row.Month}, where this row is here because it does not load");
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidCastException or ArgumentOutOfRangeException) { }

            try
            {
                var length = await context.Refused.Where(r => r.Id == id).Select(r => r.Month.Length).SingleAsync();
                if (length is not null) failures.Add($"{text}: Length in SQL is {length}, where the row has no month count");
            }
            catch (Exception e) { failures.Add($"{text}: Length in SQL threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}"); }
        }

        try
        {
            var measured = await context.Refused.Where(r => r.Month.Length != null || r.Month.Length > 0).Select(r => r.Id).ToListAsync();
            if (measured.Count > 0) failures.Add($"Where(Length != null || Length > 0) selects {string.Join(",", measured)}");
        }
        catch (Exception e) { failures.Add($"Where over the refused rows threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}"); }

        Candidates.Verdict(Oracle, failures, "Length on YearMonthRange in SQL over rows memory refuses to load",
                           method: nameof(MonthLength_OverARowMemoryRefusesToLoad_IsNull));
    }

    /// <summary>The rows reach what the guard is for, as loaded, so a change to the seed cannot quietly skip it.</summary>
    private static void AssertTheRowsReachTheEdges(List<LengthRow> loaded)
    {
        Assert.IsTrue(loaded.Any(r => r.Month.LowerBound() == First && r.Month.UpperBound() is not null && r.Month.Length is null),
                      "A row must load starting in -9998-01 (-infinity) and measure null.");
        Assert.IsTrue(loaded.Any(r => r.Month.UpperBound() == Last && r.Month.LowerBound() is not null && r.Month.Length is null),
                      "A row must load ending in 9999-12 (infinity) and measure null.");
        Assert.IsTrue(loaded.Any(r => r.Month.LowerBound() == Earliest && r.Month.UpperBound() == LastMeasured && r.Month.Length is { } n && n > 140_000),
                      "The widest range memory measures must be measured.");
        Assert.IsTrue(loaded.Any(r => r.Month.LowerBound() == new YearMonth(0, 12) && r.Month.Length == 2),
                      "A range across 1 BC must be measured.");
        Assert.AreEqual(new YearMonth(2026, 1), loaded.Single(r => r.Id == ForeignRow + 2).Month.LowerBound(),
                        "(2025-12-31,2026-01-31] is stored as [2026-01-01,2026-02-01), January.");
    }

    private static IEnumerable<(string Name, LambdaExpression Lambda)> Calls()
    {
        (string, LambdaExpression) Months(string name, Expression<Func<LengthRow, int?>> lambda) => (name, lambda);
        (string, LambdaExpression) Predicate(string name, Expression<Func<LengthRow, bool>> lambda) => (name, lambda);

        var month = new YearMonth(2026, 1);

        yield return Months("r.Month.Length", r => r.Month.Length);
        yield return Months("r.MaybeMonth.Length", r => r.MaybeMonth!.Length);
        yield return Months("r.Child.Month.Length", r => r.Child!.Month.Length);
        yield return Months("r.Month.Intersect(r.MaybeMonth).Length", r => r.Month.Intersect(r.MaybeMonth!).Length);

        yield return Predicate("r.Month.Length > 3", r => r.Month.Length > 3);
        yield return Predicate("r.Month.Length == 0", r => r.Month.Length == 0);
        yield return Predicate("r.Month.Length >= 12", r => r.Month.Length >= 12);
        yield return Predicate("r.MaybeMonth.Length == 1", r => r.MaybeMonth!.Length == 1);
        yield return Predicate("r.Child.Month.Length > 0", r => r.Child!.Month.Length > 0);
        yield return Predicate("r.Month.Length > 3 && r.Month.Contains(month)", r => r.Month.Length > 3 && r.Month.Contains(month));
        yield return Predicate("r.Month.Length == null || r.Month.IsEmpty()", r => r.Month.Length == null || r.Month.IsEmpty());
        yield return Predicate("(r.MaybeMonth.Length ?? -1) > 0", r => (r.MaybeMonth!.Length ?? -1) > 0);
        yield return Predicate("r.Month.Length < r.MaybeMonth.Length", r => r.Month.Length < r.MaybeMonth!.Length);
    }

    private static string Describe(LengthRow row) =>
        $"Month {row.Month}, MaybeMonth {row.MaybeMonth?.ToString() ?? "NULL"}, "
      + (row.Child is { } child ? $"child {child.Month}" : "no child");

    private const int FirstRefused = 1000;

    /// <summary>
    /// A database of its own: one row per shape, a NULL column every third row, a child every other row, then rows
    /// that put each shape in the nullable column and in the child too, the rows a foreign tool wrote that load, and,
    /// in a table of their own, those that do not.
    /// </summary>
    private static async Task<string> Seed()
    {
        var connectionString = await CompositionDatabase.Create("month_length");
        await using var seed = new LengthContext(connectionString);
        await seed.Database.EnsureCreatedAsync();

        var count = Shapes.Length;
        for (var i = 0; i < count + 5; i++)
        {
            var (a, b, c) = (i % count, (i + 1) % count, (i + 3) % count);
            seed.Rows.Add(new LengthRow
            {
                Id         = i + 1,
                Month      = Month(a),
                MaybeMonth = i % 3 == 0 ? null : Month(b),
                Child      = i % 2 == 0 ? new LengthChild { Id = 100 + i, Month = Month(c) } : null
            });
        }

        for (var i = 0; i < Foreign.Length; i++)
            seed.Rows.Add(new LengthRow { Id = ForeignRow + i, Month = YearMonthRange.Empty, MaybeMonth = Month(1 + i) });
        for (var i = 0; i < Refused.Length; i++)
            seed.Refused.Add(new RefusedRow { Id = FirstRefused + i, Month = YearMonthRange.Empty });
        await seed.SaveChangesAsync();

        for (var i = 0; i < Foreign.Length; i++)
            await seed.Database.ExecuteSqlRawAsync("""UPDATE "Rows" SET "Month" = {0}::daterange WHERE "Id" = {1}""", Foreign[i], ForeignRow + i);
        for (var i = 0; i < Refused.Length; i++)
            await seed.Database.ExecuteSqlRawAsync("""UPDATE "Refused" SET "Month" = {0}::daterange WHERE "Id" = {1}""", Refused[i], FirstRefused + i);

        return connectionString;
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;

        public YearMonthRange? MaybeMonth { get; set; }

        public LengthChild? Child { get; set; }
    }

    public sealed class LengthChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
    }

    public sealed class RefusedRow
    {
        public int Id { get; set; }

        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
    }

    private sealed class LengthContext(string connectionString) : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        public DbSet<RefusedRow> Refused => Set<RefusedRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<LengthRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthChild>().Property(c => c.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthRow>().HasOne(r => r.Child).WithOne().HasForeignKey<LengthChild>(c => c.ParentId);
            modelBuilder.Entity<RefusedRow>().Property(r => r.Id).ValueGeneratedNever();
        }
    }
}
