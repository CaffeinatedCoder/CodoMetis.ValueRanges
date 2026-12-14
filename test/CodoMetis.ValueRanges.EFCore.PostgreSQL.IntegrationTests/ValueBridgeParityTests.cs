using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>ToInt32Set()</c>, <c>ToInt64Set()</c>, <c>ToDateSet()</c>, <c>ToLocalDateSet()</c> and <c>ToYearMonthSet()</c>,
/// executed and compared with the same call in memory (#650).
/// </summary>
/// <remarks>
/// <para>
/// <b>Rows.</b> Every subset of a handful of ranges, stored as EF Core writes it, with the value set memory bridges it
/// to beside it. The ranges hold runs, single values and the values at and next to the domain's ends, which a date
/// stores as <c>-infinity</c> and <c>infinity</c>. A nullable copy is NULL on two rows in three.
/// </para>
/// <para>
/// <b>Calls.</b> The bridge is projected and loaded, compared by the server with the set memory computed and EF Core
/// stored (<c>=</c> sees order and every element, so the sentinels and the sort), asked for each bound and its
/// neighbours, and stored by <c>ExecuteUpdate</c>. Over the nullable column it is NULL exactly where the column is.
/// </para>
/// <para>
/// <b>Where memory throws or can't save</b> have tests of their own: an unbounded range raises on both sides, and a
/// range from NodaTime's first date or month raises, since memory's answer has dates PostgreSQL can't hold.
/// Ranges another tool wrote (an exclusive infinity, a finite first date) are compared with what memory loads.
/// <c>RangeBridgeInfinityDisabledTests</c> holds the extremes with Npgsql's infinity conversions off.
/// </para>
/// <para><b>Not in parallel.</b> Each test seeds a database of its own; see <see cref="RangeSetCountParityTests"/>.</para>
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class ValueBridgeParityTests
{
    [TestMethod]
    public Task Int32RangeSet_BridgesAsMemoryDoes() => Sweep<Int32Set, Int32Range, int, Int32RangeSet>(
    [
        Int32Range.CreateFinite(int.MinValue, int.MinValue + 1, true, true), Int32Range.CreateFinite(1, 3, true, true),
        Int32Range.CreateFinite(5, 5, true, true), Int32Range.CreateFinite(int.MaxValue - 2, int.MaxValue - 1, true, true)
    ]);

    [TestMethod]
    public Task Int64RangeSet_BridgesAsMemoryDoes() => Sweep<Int64Set, Int64Range, long, Int64RangeSet>(
    [
        Int64Range.CreateFinite(long.MinValue, long.MinValue + 1, true, true), Int64Range.CreateFinite(-1, 1, true, true),
        Int64Range.CreateFinite(5, 5, true, true), Int64Range.CreateFinite(long.MaxValue - 2, long.MaxValue - 1, true, true)
    ]);

    /// <summary>The first and last dates are stored as <c>-infinity</c> and <c>infinity</c>, in the ranges and in the set.</summary>
    [TestMethod]
    public Task DateRangeSet_BridgesAsMemoryDoes() => Sweep<DateSet, DateRange, DateOnly, DateRangeSet>(
    [
        DateRange.CreateFinite(DateOnly.MinValue, new(1, 1, 2), true, true), DateRange.CreateFinite(new(2024, 2, 27), new(2024, 3, 1), true, true),
        DateRange.CreateFinite(new(2024, 12, 31), new(2025, 1, 1), true, true), DateRange.CreateFinite(new(9999, 12, 30), DateOnly.MaxValue, true, true)
    ]);

    [TestMethod]
    public Task LocalDateRangeSet_BridgesAsMemoryDoes() => Sweep<LocalDateSet, LocalDateRange, LocalDate, LocalDateRangeSet>(
    [
        LocalDateRange.CreateFinite(new(1, 1, 1), new(1, 1, 2), true, true), LocalDateRange.CreateFinite(new(2024, 2, 27), new(2024, 3, 1), true, true),
        LocalDateRange.CreateFinite(new(2024, 12, 31), new(2025, 1, 1), true, true), LocalDateRange.CreateFinite(new(9999, 12, 30), LocalDate.MaxIsoValue, true, true)
    ]);

    /// <summary>A month is its first day in the set; 9999-12 ends at <c>infinity</c> in the range.</summary>
    [TestMethod]
    public Task YearMonthRangeSet_BridgesAsMemoryDoes() => Sweep<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet>(
    [
        YearMonthRange.CreateFinite(new(1, 1), new(1, 2), true, true), YearMonthRange.CreateFinite(new(2024, 11), new(2025, 1), true, true),
        YearMonthRange.CreateFinite(new(2025, 6), new(2025, 6), true, true), YearMonthRange.CreateFinite(new(9999, 11), new(9999, 12), true, true)
    ]);

    /// <summary>Every bridge is measured here, so one added later translates only with its parity shown.</summary>
    [TestMethod]
    public void EveryBridge_HasAParityTest()
    {
        var bridged = Overloads().Select(method => method.GetParameters()[0].ParameterType.Name).ToList();
        Assert.IsGreaterThanOrEqualTo(5, bridged.Count, $"Discovered only {bridged.Count} bridges from a range set: the discovery is broken.");

        var missing = bridged.Where(ranges => typeof(ValueBridgeParityTests).GetMethod($"{ranges}_BridgesAsMemoryDoes") is null).ToList();
        Assert.AreEqual(0, missing.Count, $"These bridges run as SQL, but have no parity test here: {string.Join(", ", missing)}");
    }

    // -------------------------------------------------------------------------
    // Where memory throws, or its answer can't be saved
    // -------------------------------------------------------------------------

    /// <summary>
    /// Memory throws <see cref="NotSupportedException"/> for an unbounded range; <c>generate_series(NULL, …)</c> has no
    /// rows, so without its guard the database would drop the range and answer.
    /// </summary>
    [TestMethod]
    public async Task AnUnboundedRange_Raises_AsMemoryThrows()
    {
        await Raises<Int32Set, Int32Range, int, Int32RangeSet>("22P02", "{[1,3],[5,)}", "{(,0]}");
        await Raises<Int64Set, Int64Range, long, Int64RangeSet>("22P02", "{(,)}");
        await Raises<DateSet, DateRange, DateOnly, DateRangeSet>("22007", "{[2026-01-01,)}");
        await Raises<LocalDateSet, LocalDateRange, LocalDate, LocalDateRangeSet>("22007", "{(,2026-01-01]}");
        await Raises<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet>("22007", "{[2026-01-01,)}");

        var memory = Int32RangeSet.From(Int32Range.CreateFinite(1, 3, true, true), Int32Range.CreateUnboundedEnd(5, true));
        Assert.ThrowsExactly<NotSupportedException>(() => memory.ToInt32Set());
    }

    /// <summary>
    /// PostgreSQL runs the cheaper condition of a <c>WHERE</c> first, so whether an unbounded range raises there does not
    /// follow the order the conditions are written in, as docs/efcore.md says (#807). When a server or an EF Core
    /// version answers one of these as memory does, the page says too much.
    /// </summary>
    [TestMethod]
    public async Task AnUnboundedRange_InAWhere_RaisesInPostgresOrder_NotInTheWrittenOne()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("value_bridge_order");
        await using var context = new OrderContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        var unbounded = Int32RangeSet.From(Int32Range.CreateUnboundedEnd(5, true));
        context.Rows.Add(new OrderRow { Id = 1, Unbounded = unbounded, Other = null });
        context.Rows.Add(new OrderRow { Id = 2, Unbounded = unbounded, Other = Int32RangeSet.From(Int32Range.CreateFinite(1, 3, true, true)) });
        await context.SaveChangesAsync();
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        // A cheaper condition settles the row: memory throws before it gets there, the query leaves the row out.
        Assert.ThrowsExactly<NotSupportedException>(() => loaded.Count(r => r.Unbounded!.ToInt32Set() != null && r.Id < 0));
        Assert.AreEqual(0, await context.Rows.CountAsync(r => r.Unbounded!.ToInt32Set() != null && r.Id < 0));

        // The cheaper condition is one EF Core adds, "Other" IS NOT NULL.
        Assert.ThrowsExactly<NotSupportedException>(() => loaded[0].Unbounded!.ToInt32Set() != null && loaded[0].Other!.ToInt32Set().Contains(2));
        Assert.AreEqual(0, await context.Rows.CountAsync(r => r.Id == 1 && r.Unbounded!.ToInt32Set() != null && r.Other!.ToInt32Set().Contains(2)));

        // The other way round: memory settles the row with its first condition, and the query raises.
        Assert.IsFalse(!(loaded[1].Other!.ToInt32Set().Contains(2) || loaded[1].Unbounded!.ToInt32Set() == null));
        var raised = await Assert.ThrowsExactlyAsync<PostgresException>(
            () => context.Rows.CountAsync(r => r.Id == 2 && !(r.Other!.ToInt32Set().Contains(2) || r.Unbounded!.ToInt32Set() == null)));
        StringAssert.Contains(raised.MessageText, "Cannot enumerate");
        Assert.IsFalse(raised.MessageText.StartsWith("Cannot enumerate", StringComparison.Ordinal), "The page says the message contains the text.");
    }

    private sealed class OrderRow
    {
        public int Id { get; set; }

        public Int32RangeSet? Unbounded { get; set; }

        public Int32RangeSet? Other { get; set; }
    }

    private sealed class OrderContext(string connectionString) : DbContext
    {
        public DbSet<OrderRow> Rows => Set<OrderRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<OrderRow>().Property(r => r.Id).ValueGeneratedNever();
    }

    /// <summary>
    /// NodaTime's first date and month are before PostgreSQL's first date: the days and months after them have no
    /// <c>date</c>, so memory's answer can't be saved, and the bridge raises rather than leave them out.
    /// </summary>
    [TestMethod]
    public async Task ARangeFromNodaTimesFirstDateOrMonth_Raises()
    {
        await Raises<LocalDateSet, LocalDateRange, LocalDate, LocalDateRangeSet>("22007", "{[-infinity,2026-01-01]}");
        await Raises<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet>("22007", "{[-infinity,2026-02-01)}");
    }

    /// <summary>
    /// Ranges another tool wrote: an exclusive infinity, which memory loads one day inside (#489), and a finite first or
    /// last date, which memory loads as the extreme, beside the sentinel's own. The bridge answers with what the row
    /// loads as in memory, and <c>=</c> with what saving that stores.
    /// </summary>
    [TestMethod]
    public async Task RangesAnotherToolWrote_BridgeToWhatMemoryLoads()
    {
        var harness = await Harness<DateSet, DateRange, DateOnly, DateRangeSet>.Create();
        string[] literals =
        [
            "{[9999-12-28,infinity)}", "{(-infinity,0001-01-04)}", "{[-infinity,0001-01-03)}", "{[9999-12-29,infinity]}",
            "{[-infinity,-infinity],[0001-01-01,0001-01-02)}", "{[infinity,infinity]}"
        ];
        for (var i = 0; i < literals.Length; i++) await harness.InsertRaw(i + 1, literals[i]);

        await using var context = harness.Context();
        var rows = await context.Rows.AsNoTracking().ToListAsync();
        foreach (var row in rows) row.Stored = harness.InMemory(row.Ranges);
        await using (var store = harness.Context())
        {
            store.Rows.UpdateRange(rows);
            await store.SaveChangesAsync();
        }

        var failures = new List<string>();
        var loaded   = await context.Rows.AsNoTracking().Select(harness.Rewrite<Pair<DateSet>>(r => new Pair<DateSet> { Id = r.Id, Value = Bridge<DateSet, DateRange, DateOnly, DateRangeSet>(r.Ranges) }))
                                    .ToDictionaryAsync(p => p.Id, p => p.Value);
        var equal = (await context.Rows.Where(harness.Rewrite<bool>(r => Same(Bridge<DateSet, DateRange, DateOnly, DateRangeSet>(r.Ranges), r.Stored))).Select(r => r.Id).ToListAsync()).ToHashSet();
        foreach (var row in rows)
        {
            if (!Equals(loaded[row.Id], row.Stored)) failures.Add($"{literals[row.Id - 1]}: loaded {loaded[row.Id]}, memory {row.Stored}");
            if (!equal.Contains(row.Id)) failures.Add($"{literals[row.Id - 1]}: not = the set memory computed and EF Core stored ({row.Stored})");
        }

        await harness.Close();
        Assert.AreEqual(0, failures.Count, string.Join("\n", failures));
    }

    private static async Task Raises<TSet, TRange, T, TRanges>(string sqlState, params string[] literals)
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var harness = await Harness<TSet, TRange, T, TRanges>.Create();
        for (var i = 0; i < literals.Length; i++) await harness.InsertRaw(i + 1, literals[i]);

        await using (var context = harness.Context())
        {
            for (var i = 0; i < literals.Length; i++)
            {
                var id = i + 1;
                var raised = await Assert.ThrowsExactlyAsync<PostgresException>(
                    () => context.Rows.Where(r => r.Id == id).Select(harness.Rewrite<TSet>(r => Bridge<TSet, TRange, T, TRanges>(r.Ranges))).ToListAsync(),
                    $"{typeof(TRanges).Name} {literals[i]}");
                Assert.AreEqual(sqlState, raised.SqlState, raised.MessageText);
                StringAssert.Contains(raised.MessageText, "Cannot enumerate");

                // A null test of the bridge builds it too over a nullable column, alone and where it settles a chain
                // (#736). Over a required column EF Core folds the test to a constant before the plugin sees it, as
                // docs/efcore.md says.
                foreach (var (form, test) in new (string, Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, bool>>)[]
                         {
                             ("!= null", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) != null),
                             ("== null", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) == null),
                             ("!= null || == Stored", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) != null
                                                         || Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), r.Stored)),
                             ("== null && == Stored", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) == null
                                                         && Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), r.Stored)),
                             // The other use sits where it can be skipped, so the test builds the list itself (#794).
                             // A cheaper condition of the same chain that settles the row is another matter: PostgreSQL
                             // runs it first and never reaches the test, r.Id < 0 && set != null.
                             ("!= null && (Id > 0 || == Stored)", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) != null
                                                         && (r.Id > 0 || Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), r.Stored))),
                             ("== null || (Id < 0 && == Stored)", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) == null
                                                         || (r.Id < 0 && Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), r.Stored))),
                             // The other use sits in a subquery that returns no rows, so it is never reached (#798).
                             ("!= null && Skip(100).Any(== Stored)", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) != null
                                                         && context.Rows.OrderBy(o => o.Id).Skip(100).Any(o => Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), o.Stored))),
                             ("== null || Skip(100).Any(== Stored)", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) == null
                                                         || context.Rows.OrderBy(o => o.Id).Skip(100).Any(o => Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), o.Stored))),
                             ("!= null && Where(Id < 0).Select(== Stored).Contains(true)", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) != null
                                                         && context.Rows.Where(o => o.Id < 0).Select(o => Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), o.Stored)).Contains(true))
                         })
                {
                    var tested = await Assert.ThrowsExactlyAsync<PostgresException>(
                        () => context.Rows.Where(r => r.Id == id).Where(harness.Rewrite(test)).Select(r => r.Id).ToListAsync(),
                        $"{typeof(TRanges).Name} {literals[i]}: MaybeRanges {form}");
                    Assert.AreEqual(sqlState, tested.SqlState, tested.MessageText);
                    StringAssert.Contains(tested.MessageText, "Cannot enumerate");
                }

                var folded = await context.Rows.Where(r => r.Id == id)
                                          .Where(harness.Rewrite<bool>(r => Bridge<TSet, TRange, T, TRanges>(r.Ranges) != null))
                                          .Select(r => r.Id).ToListAsync();
                CollectionAssert.AreEqual(new[] { id }, folded, $"{typeof(TRanges).Name} {literals[i]}: Ranges != null");
            }
        }

        await harness.Close();
    }

    // -------------------------------------------------------------------------
    // The sweep
    // -------------------------------------------------------------------------

    private static async Task Sweep<TSet, TRange, T, TRanges>(TRange[] pool, [System.Runtime.CompilerServices.CallerMemberName] string method = "")
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name    = typeof(TRanges).Name;
        var harness = await Harness<TSet, TRange, T, TRanges>.Create();

        var subsets  = Enumerable.Range(0, 1 << pool.Length).Select(mask => TRanges.From(pool.Where((_, bit) => (mask & 1 << bit) != 0))).ToList();
        var expected = subsets.Select(harness.InMemory).ToList();
        int? Maybe(int index) => index % 3 == 0 ? (index * 5 + 2) % subsets.Count : null;

        await using (var seed = harness.Context())
        {
            for (var i = 0; i < subsets.Count; i++)
            {
                seed.Rows.Add(new BridgeRow<TSet, TRange, T, TRanges>
                {
                    Id          = i + 1,
                    Ranges      = subsets[i],
                    MaybeRanges = Maybe(i) is { } other ? subsets[other] : null,
                    Stored      = expected[i]
                });
            }

            await seed.SaveChangesAsync();
        }

        var failures = new List<string>();
        await using var context = harness.Context();
        var ids = Enumerable.Range(1, subsets.Count).ToList();
        string Row(int id) => $"row {id} {subsets[id - 1]}";

        async Task Values<TValue>(string call, Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, Pair<TValue>>> projection, Func<int, TValue> memory)
        {
            try
            {
                var server = await context.Rows.AsNoTracking().Select(harness.Rewrite(projection)).ToDictionaryAsync(p => p.Id, p => p.Value);
                foreach (var id in ids.Where(id => !Equals(server[id], memory(id))))
                    failures.Add($"{name} {call}, {Row(id)}: server {CompositionRunner.Show(server[id])}, memory {CompositionRunner.Show(memory(id))}");
            }
            catch (Exception e) when (e is InvalidOperationException or NpgsqlException or InvalidCastException or ArgumentException)
            {
                failures.Add($"{name} {call}: server threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}");
            }
        }

        async Task Selects(string call, Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, bool>> predicate, Func<int, bool> memory)
        {
            try
            {
                var server = (await context.Rows.AsNoTracking().Where(harness.Rewrite(predicate)).Select(r => r.Id).ToListAsync()).ToHashSet();
                foreach (var id in ids.Where(id => server.Contains(id) != memory(id)))
                    failures.Add($"{name} {call}, {Row(id)}: server {(server.Contains(id) ? "selects" : "drops")} it, memory {(memory(id) ? "selects" : "drops")} it");
            }
            catch (Exception e) when (e is InvalidOperationException or NpgsqlException or InvalidCastException or ArgumentException)
            {
                failures.Add($"{name} {call}: server threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}");
            }
        }

        // -- Over the required column --
        await Values("Select(bridge)", r => new Pair<TSet> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Ranges) }, id => expected[id - 1]);
        await Selects("Where(bridge == Stored)", r => Same(Bridge<TSet, TRange, T, TRanges>(r.Ranges), r.Stored), _ => true);
        await Selects("Where(bridge != Stored)", r => Differ(Bridge<TSet, TRange, T, TRanges>(r.Ranges), r.Stored), _ => false);

        // Each finite bound and the value on either side of it.
        var probes = pool.OfType<IFiniteRange<T>>()
                         .SelectMany(range => new[] { range.Start, range.End })
                         .SelectMany(bound => new[] { TRange.PreviousValueBefore(bound), bound, TRange.NextValueAfter(bound) })
                         .OfType<T>().Distinct().Where(Storable).ToList();
        foreach (var probe in probes)
        {
            await Selects(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Where(bridge.Contains({probe}))"), r => Bridge<TSet, TRange, T, TRanges>(r.Ranges).Contains(probe), id => expected[id - 1].Contains(probe));
        }

        // -- Over the nullable column: NULL exactly where the column is (#360) --
        TSet? OfMaybe(int id) => Maybe(id - 1) is { } other ? expected[other] : null;
        await Values("Select(MaybeRanges bridge)", r => new Pair<TSet?> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!) }, OfMaybe);
        await Selects("Where(MaybeRanges bridge == null)", r => Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeRanges!), null), id => OfMaybe(id) is null);

        // -- Stored by ExecuteUpdate, then compared by the server with what EF Core stored, and loaded --
        try
        {
            await context.Rows.ExecuteUpdateAsync(setters => setters.SetProperty(r => r.Computed, harness.Rewrite<TSet?>(r => Bridge<TSet, TRange, T, TRanges>(r.Ranges))));
            var differing = await context.Rows.AsNoTracking().Where(harness.Rewrite<bool>(r => Differ(r.Computed, r.Stored) || Same(r.Computed, null))).Select(r => r.Id).ToListAsync();
            failures.AddRange(differing.Select(id => $"{name} ExecuteUpdate(bridge), {Row(id)}: the stored value is not = the one memory computed"));
            foreach (var row in await context.Rows.AsNoTracking().Select(r => new { r.Id, r.Computed }).ToListAsync())
            {
                if (!Equals(row.Computed, expected[row.Id - 1]))
                    failures.Add($"{name} ExecuteUpdate(bridge), {Row(row.Id)}: loaded {CompositionRunner.Show(row.Computed)}, memory {expected[row.Id - 1]}");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NpgsqlException)
        {
            failures.Add($"{name} ExecuteUpdate(bridge): server threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}");
        }

        await harness.Close();
        Console.WriteLine($"{name}: {subsets.Count} rows, {probes.Count} probes");
        Candidates.Verdict(nameof(ValueBridgeParityTests), failures, $"{name}'s bridge to a value set answers differently in the database and in memory", method: method);
    }

    /// <summary>A NodaTime date before PostgreSQL's first can't be a probe.</summary>
    private static bool Storable<T>(T value) => value is not LocalDate date || date >= new LocalDate(1, 1, 1);

    private static IEnumerable<MethodInfo> Overloads()
        => new[] { typeof(Int32Set).Assembly, typeof(LocalDateSet).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.Name.StartsWith("To", StringComparison.Ordinal) && method.Name.EndsWith("Set", StringComparison.Ordinal)
                          && method.Name != nameof(ValueSetRangeExtensions.ToRangeSet)
                          && method.GetParameters() is [{ ParameterType: var operand }]
                          && operand.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRangeSet<,>)));

    /// <summary>Stands for the range set type's bridge in a lambda written once for every type; <see cref="Harness{TSet,TRange,T,TRanges}.Rewrite{TResult}"/> puts the overload in.</summary>
    private static TSet Bridge<TSet, TRange, T, TRanges>(TRanges ranges)
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => throw new InvalidOperationException("A marker: rewritten to the range set type's bridge before the query runs.");

    /// <summary>Stands for <c>left == right</c> between two value sets (CS8927 refuses the interface's operator in an expression tree).</summary>
    private static bool Same<TSet>(TSet? left, TSet? right) where TSet : class
        => throw new InvalidOperationException("A marker: rewritten to the set type's == before the query runs.");

    /// <summary>Stands for <c>left != right</c>, as <see cref="Same{TSet}"/> stands for <c>==</c>.</summary>
    private static bool Differ<TSet>(TSet? left, TSet? right) where TSet : class
        => throw new InvalidOperationException("A marker: rewritten to the set type's != before the query runs.");

    public sealed class Pair<TValue>
    {
        public int Id { get; set; }

        public TValue Value { get; set; } = default!;
    }

    public sealed class BridgeRow<TSet, TRange, T, TRanges>
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        public int Id { get; set; }

        public TRanges Ranges { get; set; } = TRanges.Empty;

        public TRanges? MaybeRanges { get; set; }

        /// <summary>The set memory bridges <see cref="Ranges"/> to, as EF Core stores it.</summary>
        public TSet Stored { get; set; } = TSet.Empty;

        /// <summary>The target of the <c>ExecuteUpdate</c>.</summary>
        public TSet? Computed { get; set; }
    }

    private sealed class BridgeContext<TSet, TRange, T, TRanges>(string connectionString) : DbContext
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        public DbSet<BridgeRow<TSet, TRange, T, TRanges>> Rows => Set<BridgeRow<TSet, TRange, T, TRanges>>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<BridgeRow<TSet, TRange, T, TRanges>>(row =>
            {
                row.ToTable("value_bridge_rows");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }

    /// <summary>One range set type's database, its bridge overload, and the raw writes another tool would make.</summary>
    private sealed class Harness<TSet, TRange, T, TRanges>
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        private readonly string _connectionString;
        private readonly MethodInfo _overload;
        private readonly Func<TRanges, TSet> _inMemory;

        private Harness(string connectionString)
        {
            _connectionString = connectionString;
            _overload         = Overloads().Single(method => method.GetParameters()[0].ParameterType == typeof(TRanges) && method.ReturnType == typeof(TSet));
            _inMemory         = _overload.CreateDelegate<Func<TRanges, TSet>>();
        }

        public static async Task<Harness<TSet, TRange, T, TRanges>> Create()
        {
            ContainerLifecycle.RequireServer();
            var harness = new Harness<TSet, TRange, T, TRanges>(await CompositionDatabase.Create($"vbridge_{typeof(TRanges).Name.ToLowerInvariant()}"));
            await using var create = harness.Context();
            await create.Database.EnsureCreatedAsync();
            return harness;
        }

        public BridgeContext<TSet, TRange, T, TRanges> Context() => new(_connectionString);

        public TSet InMemory(TRanges ranges) => _inMemory(ranges);

        public Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>> Rewrite<TResult>(Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>> lambda)
            => (Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>>)new Marker(_overload).Visit(lambda);

        /// <summary>Writes the multirange literal as given, as another tool would.</summary>
        public async Task InsertRaw(int id, string literal)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"""INSERT INTO value_bridge_rows ("Id", "Ranges", "MaybeRanges", "Stored") SELECT {id}, '{literal}', '{literal}', '{"{}"}'""", connection);
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync(), $"row {id}");
        }

        /// <summary>
        /// Clears the pool and drops the database, which ends any connection still open on it: the tests of this
        /// class create a dozen databases between them, and their idle connections would otherwise count against
        /// the shared server's limit (53300 on CI).
        /// </summary>
        public async Task Close()
        {
            await using (var connection = new NpgsqlConnection(_connectionString)) NpgsqlConnection.ClearPool(connection);

            var name = new NpgsqlConnectionStringBuilder(_connectionString).Database;
            await using var server = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString);
            await server.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", server);
            await drop.ExecuteNonQueryAsync();
        }

        private sealed class Marker(MethodInfo overload) : ExpressionVisitor
        {
            protected override Expression VisitMethodCall(MethodCallExpression node)
                => node.Method.DeclaringType != typeof(ValueBridgeParityTests)
                    ? base.VisitMethodCall(node)
                    : node.Method.Name switch
                      {
                          nameof(Bridge) => Expression.Call(overload, Visit(node.Arguments[0])),
                          nameof(Same)   => Expression.Equal(Visit(node.Arguments[0]), Visit(node.Arguments[1])),
                          nameof(Differ) => Expression.NotEqual(Visit(node.Arguments[0]), Visit(node.Arguments[1])),
                          _              => base.VisitMethodCall(node)
                      };
        }
    }
}
