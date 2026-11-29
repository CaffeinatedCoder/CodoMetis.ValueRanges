using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>ToRangeSet()</c> on <c>Int32Set</c>, <c>Int64Set</c>, <c>DateSet</c>, <c>LocalDateSet</c> and
/// <c>YearMonthSet</c>, executed and compared with the same call in memory (#487).
/// </summary>
/// <remarks>
/// <para>
/// <b>Rows.</b> Every subset of a handful of points is stored three times: canonical, as EF Core writes it; out
/// of order and twice, as another tool might; and with a NULL element, which a set never holds and the bridge
/// drops. The points hold runs of consecutive values, gaps, and the values one step inside the domain's ends.
/// A NULL-bearing array can't be loaded, so each row's expected value is computed from the subset it was built
/// from, and the rows that do load are first shown to hold that subset. A nullable copy of the column is NULL on
/// two rows in three.
/// </para>
/// <para>
/// <b>Calls.</b> The bridge is projected, compared by the server with the multirange memory computed and EF Core
/// stored (<c>=</c> sees every bound), counted, asked for each point and its neighbours, put under a range and a
/// multirange operator and <c>IsEmpty</c>, taken over a set the server computes, and stored by
/// <c>ExecuteUpdate</c>. Over the nullable column it is NULL exactly where the column is.
/// </para>
/// <para>
/// <b>The domain's ends</b> have tests of their own, one per decision recorded on #487: the largest integer
/// raises as saving memory's result does, a date at an extreme stays apart from its neighbour until the row is
/// read, and the first month keeps a range. <c>RangeBridgeInfinityDisabledTests</c>, in the project whose
/// process sets <c>Npgsql.DisableDateTimeInfinityConversions</c>, holds the date extremes as dates.
/// </para>
/// <para>
/// <b>Not in parallel.</b> Each test seeds a database of its own; see <see cref="RangeSetCountParityTests"/>.
/// </para>
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class RangeBridgeParityTests
{
    /// <summary>The same subsets, stored out of order and twice.</summary>
    private const int Foreign = 1000;

    /// <summary>The same subsets, with a NULL element.</summary>
    private const int WithNull = 2000;

    private static readonly YearMonth FirstMonth = LocalDate.MinIsoValue.ToYearMonth();

    [TestMethod]
    public Task Int32Set_BridgesAsMemoryDoes() => Sweep<Int32Set, Int32Range, int, Int32RangeSet>(
        "integer[]", [int.MinValue, int.MinValue + 1, -1, 0, 1, int.MaxValue - 1], Invariant);

    [TestMethod]
    public Task Int64Set_BridgesAsMemoryDoes() => Sweep<Int64Set, Int64Range, long, Int64RangeSet>(
        "bigint[]", [long.MinValue, long.MinValue + 1, 0, 1, 3, long.MaxValue - 1], Invariant);

    [TestMethod]
    public Task DateSet_BridgesAsMemoryDoes() => Sweep<DateSet, DateRange, DateOnly, DateRangeSet>(
        "date[]", [new(1, 1, 2), new(1, 1, 3), new(2024, 2, 28), new(2024, 2, 29), new(2024, 3, 1), new(9999, 12, 30)],
        day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    [TestMethod]
    public Task LocalDateSet_BridgesAsMemoryDoes() => Sweep<LocalDateSet, LocalDateRange, LocalDate, LocalDateRangeSet>(
        "date[]", [new(1, 1, 1), new(1, 1, 2), new(2024, 2, 28), new(2024, 2, 29), new(2024, 3, 1), new(9999, 12, 30)],
        LocalDatePattern.Iso.Format);

    /// <summary>
    /// A month spans its days, so consecutive months merge across a year's end, and 9999-12 ends at
    /// <c>infinity</c> as a stored <c>YearMonthRange</c> does, alone and merged with 9999-11.
    /// </summary>
    [TestMethod]
    public Task YearMonthSet_BridgesAsMemoryDoes() => Sweep<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet>(
        "date[]", [new(1, 1), new(1, 2), new(2024, 11), new(2024, 12), new(2025, 1), new(9999, 11), new(9999, 12)],
        month => LocalDatePattern.Iso.Format(month.OnDayOfMonth(1)));

    /// <summary>Every bridge is measured here, so one added later translates only with its parity shown.</summary>
    [TestMethod]
    public void EveryBridge_HasAParityTest()
    {
        var bridged = new[] { typeof(Int32Set).Assembly, typeof(LocalDateSet).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.Name == nameof(ValueSetRangeExtensions.ToRangeSet) && method.GetParameters().Length == 1)
            .Select(method => method.GetParameters()[0].ParameterType.Name)
            .ToList();
        Assert.IsGreaterThanOrEqualTo(5, bridged.Count, $"Discovered only {bridged.Count} ToRangeSet overloads: the discovery is broken.");

        var missing = bridged.Where(set => typeof(RangeBridgeParityTests).GetMethod($"{set}_BridgesAsMemoryDoes") is null).ToList();
        Assert.AreEqual(0, missing.Count, $"ToRangeSet() runs as SQL, but these sets have no parity test here: {string.Join(", ", missing)}");
    }

    // -------------------------------------------------------------------------
    // The domain's ends (decided on #487)
    // -------------------------------------------------------------------------

    /// <summary>
    /// <c>[int.MaxValue,int.MaxValue]</c> has no stored form: PostgreSQL's canonical form needs <c>x + 1</c>.
    /// Saving memory's result raises <c>22003</c>, and so does the bridge, rather than return <c>[max,)</c>,
    /// which would load as an unbounded range (<c>docs/architecture.md#domain-width-and-the-boundary</c>).
    /// </summary>
    [TestMethod]
    public async Task TheLargestInteger_RaisesOutOfRange_AsSavingMemorysResultDoes()
    {
        await Raises<Int32Set, Int32Range, int, Int32RangeSet>("integer[]", int.MaxValue, int.MaxValue - 1, Invariant);
        await Raises<Int64Set, Int64Range, long, Int64RangeSet>("bigint[]", long.MaxValue, long.MaxValue - 1, Invariant);

        static async Task Raises<TSet, TRange, T, TRanges>(string arrayType, T max, T below, Func<T, string> literal)
            where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
            where TRange : class, IRange<T>, IRangeFactory<TRange, T>
            where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
            where T : struct, IComparable<T>, IEquatable<T>
        {
            var harness = await Harness<TSet, TRange, T, TRanges>.Create(arrayType, literal);
            await harness.InsertRaw(1, [max], stored: null);
            await harness.InsertRaw(2, [below], stored: null);

            await using var context = harness.Context();
            var atMax = await Assert.ThrowsExactlyAsync<PostgresException>(
                () => context.Rows.Where(harness.Rewrite<bool>(r => r.Id == 1 && Bridge<TSet, TRange, T, TRanges>(r.Set).Contains(below))).AnyAsync());
            Assert.AreEqual("22003", atMax.SqlState, atMax.MessageText);

            Assert.IsTrue(await context.Rows.Where(harness.Rewrite<bool>(r => r.Id == 2 && Bridge<TSet, TRange, T, TRanges>(r.Set).Contains(below))).AnyAsync(),
                          $"{typeof(TSet).Name} {{{below}}}: one below the maximum bridges");

            // What memory returns can't be saved either, which is why the error is the answer.
            context.Rows.Add(new BridgeRow<TSet, TRange, T, TRanges> { Id = 3, Set = TSet.From([max]), Stored = harness.InMemory(TSet.From([max])) });
            var saving = await Assert.ThrowsExactlyAsync<DbUpdateException>(() => context.SaveChangesAsync());
            Assert.AreEqual("22003", (saving.InnerException as PostgresException)?.SqlState, saving.InnerException?.Message);

            await harness.Close();
        }
    }

    /// <summary>
    /// Npgsql writes a date extreme as an infinity, and so the bridge builds <c>[infinity,infinity]</c>, which is
    /// what saving memory's <c>[max,max]</c> stores. No date is next to an infinity, so beside its neighbour the
    /// extreme stays a range of its own in SQL: <c>Count</c> is one more than in memory and <c>=</c> against the
    /// merged value is <c>false</c>, the boundary <c>docs/efcore.md#what-runs-where</c> states for every multirange
    /// the database computes. The row loads as memory's value, because the reader merges.
    /// </summary>
    [TestMethod]
    public async Task ADateAtAnExtreme_IsTheStoredSentinel_AndStaysApartFromItsNeighbourUntilRead()
    {
        // LocalDate.MinIsoValue has no neighbour PostgreSQL can hold (4714 BC is its first date).
        await Extremes<DateSet, DateRange, DateOnly, DateRangeSet>(
            day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            alone: [[DateOnly.MaxValue], [DateOnly.MinValue], [DateOnly.MinValue, new(2024, 2, 29), DateOnly.MaxValue]],
            beside: [[new(9999, 12, 30), DateOnly.MaxValue], [DateOnly.MinValue, new(1, 1, 2)]]);
        await Extremes<LocalDateSet, LocalDateRange, LocalDate, LocalDateRangeSet>(
            LocalDatePattern.Iso.Format,
            alone: [[LocalDate.MaxIsoValue], [LocalDate.MinIsoValue], [LocalDate.MinIsoValue, new(2024, 2, 29), LocalDate.MaxIsoValue]],
            beside: [[new(9999, 12, 30), LocalDate.MaxIsoValue]]);

        static async Task Extremes<TSet, TRange, T, TRanges>(Func<T, string> literal, T[][] alone, T[][] beside)
            where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
            where TRange : class, IRange<T>, IRangeFactory<TRange, T>
            where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
            where T : struct, IComparable<T>, IEquatable<T>
        {
            var harness = await Harness<TSet, TRange, T, TRanges>.Create("date[]", literal);
            var sets    = alone.Concat(beside).Select(values => TSet.From(values)).ToList();
            await using (var seed = harness.Context())
            {
                seed.Rows.AddRange(sets.Select((set, i) => new BridgeRow<TSet, TRange, T, TRanges> { Id = i + 1, Set = set, Stored = harness.InMemory(set) }));
                await seed.SaveChangesAsync();
            }

            await using var context = harness.Context();
            var name      = typeof(TSet).Name;
            var projected = await context.Rows.Select(harness.Rewrite<Pair<TRanges>>(
                r => new Pair<TRanges> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set) })).ToDictionaryAsync(p => p.Id, p => p.Value);
            var counted = await context.Rows.Select(harness.Rewrite<Pair<int>>(
                r => new Pair<int> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set).Count })).ToDictionaryAsync(p => p.Id, p => p.Value);
            var equal = (await context.Rows.Where(harness.Rewrite<bool>(r => Same(Bridge<TSet, TRange, T, TRanges>(r.Set), r.Stored))).Select(r => r.Id).ToListAsync()).ToHashSet();

            for (var i = 0; i < sets.Count; i++)
            {
                var (id, memory) = (i + 1, harness.InMemory(sets[i]));
                Assert.AreEqual(memory, projected[id], $"{name} {sets[i]}: the loaded value");
                foreach (var value in sets[i].Values)
                {
                    Assert.IsTrue(await context.Rows.Where(harness.Rewrite<bool>(r => r.Id == id && Bridge<TSet, TRange, T, TRanges>(r.Set).Contains(value))).AnyAsync(),
                                  $"{name} {sets[i]}: Contains({value})");
                }

                if (i < alone.Length)
                {
                    Assert.AreEqual(memory.Count, counted[id], $"{name} {sets[i]}: Count");
                    Assert.IsTrue(equal.Contains(id), $"{name} {sets[i]}: equals the value memory computed and EF Core stored");
                }
                else
                {
                    Assert.AreEqual(1, memory.Count, $"{name} {sets[i]}: one range in memory");
                    Assert.AreEqual(2, counted[id], $"{name} {sets[i]}: the extreme and its neighbour are two ranges in SQL, the documented boundary");
                    Assert.IsFalse(equal.Contains(id), $"{name} {sets[i]}: not = the merged value in SQL, the documented boundary");
                }
            }

            await harness.Close();
        }
    }

    /// <summary>
    /// The first month, -9998-01, is stored as <c>-infinity</c>, which no interval moves: stepping a month would
    /// leave an empty range and the month would vanish from the result. It keeps <c>[-infinity,-infinity]</c>,
    /// which answers the predicates as memory does and fails on load, as saving memory's result fails (its last
    /// day is before PostgreSQL's first date).
    /// </summary>
    [TestMethod]
    public async Task TheFirstMonth_KeepsARange_AndDoesNotLoad_AsSavingMemorysResultDoesNotSave()
    {
        var harness = await Harness<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet>.Create("date[]", month => LocalDatePattern.Iso.Format(month.OnDayOfMonth(1)));
        var sets    = new[] { YearMonthSet.From(FirstMonth), YearMonthSet.From(FirstMonth, new YearMonth(1, 1), new YearMonth(1, 2)) };
        await using (var seed = harness.Context())
        {
            seed.Rows.AddRange(sets.Select((set, i) => new BridgeRow<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet> { Id = i + 1, Set = set }));
            await seed.SaveChangesAsync();
        }

        await using var context = harness.Context();
        for (var i = 0; i < sets.Length; i++)
        {
            var (id, memory) = (i + 1, sets[i].ToRangeSet());
            Assert.AreEqual(memory.Count, await context.Rows.Where(r => r.Id == id).Select(r => r.Set.ToRangeSet().Count).SingleAsync(), $"{sets[i]}: Count");
            foreach (var month in new[] { FirstMonth, new YearMonth(1, 1), new YearMonth(1, 2), new YearMonth(1, 3) })
            {
                Assert.AreEqual(memory.Contains(month), await context.Rows.Where(r => r.Id == id && r.Set.ToRangeSet().Contains(month)).AnyAsync(),
                                $"{sets[i]}: Contains({month})");
            }

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => context.Rows.Where(r => r.Id == id).Select(r => r.Set.ToRangeSet()).SingleAsync(), $"{sets[i]}: loading the bridged value");
        }

        context.Rows.Add(new BridgeRow<YearMonthSet, YearMonthRange, YearMonth, YearMonthRangeSet> { Id = 9, Stored = sets[0].ToRangeSet() });
        var saving = await Assert.ThrowsExactlyAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.AreEqual("22008", (saving.InnerException as PostgresException)?.SqlState, saving.InnerException?.Message);

        await harness.Close();
    }

    // -------------------------------------------------------------------------
    // The sweep
    // -------------------------------------------------------------------------

    private static string Invariant<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);

    private static async Task Sweep<TSet, TRange, T, TRanges>(string arrayType, T[] points, Func<T, string> literal, [System.Runtime.CompilerServices.CallerMemberName] string method = "")
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        ContainerLifecycle.RequireServer();
        var name    = typeof(TSet).Name;
        var harness = await Harness<TSet, TRange, T, TRanges>.Create(arrayType, literal);

        // Every subset of the points, and the multirange memory bridges each to.
        var subsets  = Enumerable.Range(0, 1 << points.Length).Select(mask => points.Where((_, bit) => (mask & 1 << bit) != 0).ToArray()).ToList();
        var expected = subsets.Select(subset => harness.InMemory(TSet.From(subset))).ToList();
        int? Maybe(int index) => index % 3 == 0 ? (index * 5 + 2) % subsets.Count : null;

        await using (var seed = harness.Context())
        {
            for (var i = 0; i < subsets.Count; i++)
            {
                seed.Rows.Add(new BridgeRow<TSet, TRange, T, TRanges>
                {
                    Id       = i + 1,
                    Set      = TSet.From(subsets[i]),
                    MaybeSet = Maybe(i) is { } other ? TSet.From(subsets[other]) : null,
                    Stored   = expected[i]
                });
            }

            await seed.SaveChangesAsync();
        }

        for (var i = 0; i < subsets.Count; i++)
        {
            // Out of order and twice; then with a NULL element, first, last or between two values.
            await harness.InsertRaw(Foreign + i + 1, [.. subsets[i].Reverse(), .. subsets[i]], stored: i + 1);
            var withNull = subsets[i].Select(value => (T?)value).ToList();
            withNull.Insert(i % (withNull.Count + 1), null);
            await harness.InsertRaw(WithNull + i + 1, [.. withNull], stored: i + 1);
        }

        int Subset(int id) => id % Foreign - 1;
        string Row(int id) => $"row {id} ({(id > WithNull ? "with a NULL element" : id > Foreign ? "out of order and twice" : "canonical")} {TSet.From(subsets[Subset(id)])})";

        var failures = new List<string>();
        await using var context = harness.Context();
        var ids = Enumerable.Range(1, subsets.Count).SelectMany(id => new[] { id, Foreign + id, WithNull + id }).ToList();

        // The rows that load hold the subsets they were built from, so the expected values are the rows' own.
        foreach (var row in await context.Rows.AsNoTracking().Where(r => r.Id < WithNull).ToListAsync())
        {
            if (!row.Set.Equals(TSet.From(subsets[Subset(row.Id)])))
                failures.Add($"{name} {Row(row.Id)}: loaded as {row.Set}");
        }

        async Task Values<TValue>(string call, Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, Pair<TValue>>> projection, Func<int, TValue> memory)
        {
            try
            {
                var server = await context.Rows.AsNoTracking().Select(harness.Rewrite(projection)).ToDictionaryAsync(p => p.Id, p => p.Value);
                foreach (var id in ids)
                {
                    if (!server.TryGetValue(id, out var value))
                        failures.Add($"{name} {call}, {Row(id)}: no row came back");
                    else if (!Equals(value, memory(id)))
                        failures.Add($"{name} {call}, {Row(id)}: server {CompositionRunner.Show(value)}, memory {CompositionRunner.Show(memory(id))}");
                }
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
        await Values("Select(ToRangeSet())", r => new Pair<TRanges> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set) }, id => expected[Subset(id)]);
        await Values("Select(ToRangeSet().Count)", r => new Pair<int> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set).Count }, id => expected[Subset(id)].Count);
        await Selects("Where(ToRangeSet() == Stored)", r => Same(Bridge<TSet, TRange, T, TRanges>(r.Set), r.Stored), _ => true);
        await Selects("Where(ToRangeSet() != Stored)", r => Differ(Bridge<TSet, TRange, T, TRanges>(r.Set), r.Stored), _ => false);
        await Selects("Where(ToRangeSet().IsEmpty())", r => Bridge<TSet, TRange, T, TRanges>(r.Set).IsEmpty(), id => expected[Subset(id)].IsEmpty());

        // Each point, and the value on either side of it where the store can hold one.
        var probes = points.SelectMany(point => new[] { TRange.PreviousValueBefore(point), point, TRange.NextValueAfter(point) })
                           .OfType<T>().Distinct().Where(harness.Storable).ToList();
        foreach (var probe in probes)
            await Selects($"Where(ToRangeSet().Contains({literal(probe)}))", r => Bridge<TSet, TRange, T, TRanges>(r.Set).Contains(probe), id => expected[Subset(id)].Contains(probe));

        var window = TRange.CreateFinite(points[1], points[^2], true, true);
        await Selects($"Where(ToRangeSet().IsContainedBy({window}))", r => Bridge<TSet, TRange, T, TRanges>(r.Set).IsContainedBy(window), id => expected[Subset(id)].IsContainedBy(window));
        var others = expected[subsets.Count / 3];
        await Selects($"Where(ToRangeSet().Overlaps({others}))", r => Bridge<TSet, TRange, T, TRanges>(r.Set).Overlaps(others), id => expected[Subset(id)].Overlaps(others));

        // -- Over a set the server computes: range_agg merges whatever its order and repeats --
        var extra = TSet.From([points[0], points[^1]]);
        await Values("Select(Union(extra).ToRangeSet())", r => new Pair<TRanges> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set.Union(extra)) },
                     id => harness.InMemory(TSet.From(subsets[Subset(id)]).Union(extra)));
        await Values("Select(Union(extra).ToRangeSet().Count)", r => new Pair<int> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.Set.Union(extra)).Count },
                     id => harness.InMemory(TSet.From(subsets[Subset(id)]).Union(extra)).Count);

        // -- Over the nullable column: NULL exactly where the column is (#360), and a predicate over NULL is false (#355) --
        TRanges? OfMaybe(int id) => id < Foreign && Maybe(id - 1) is { } other ? expected[other] : null;
        await Values("Select(MaybeSet.ToRangeSet())", r => new Pair<TRanges?> { Id = r.Id, Value = Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!) }, OfMaybe);
        await Selects("Where(MaybeSet.ToRangeSet() == null)", r => Same(Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!), null), id => OfMaybe(id) is null);
        await Selects("Where(MaybeSet.ToRangeSet() != null)", r => Differ(Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!), null), id => OfMaybe(id) is not null);
        await Selects("Where(MaybeSet.ToRangeSet().IsEmpty())", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!).IsEmpty(), id => OfMaybe(id) is { } set && set.IsEmpty());
        foreach (var probe in probes.Take(3))
        {
            await Selects($"Where(MaybeSet.ToRangeSet().Contains({literal(probe)}))", r => Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!).Contains(probe),
                          id => OfMaybe(id) is { } set && set.Contains(probe));
            await Selects($"Where(!MaybeSet.ToRangeSet().Contains({literal(probe)}))", r => !Bridge<TSet, TRange, T, TRanges>(r.MaybeSet!).Contains(probe),
                          id => OfMaybe(id) is not { } set || !set.Contains(probe));
        }

        // -- Stored by ExecuteUpdate, then compared by the server with what EF Core stored, and loaded --
        try
        {
            await context.Rows.ExecuteUpdateAsync(setters => setters.SetProperty(r => r.Computed, harness.Rewrite<TRanges?>(r => Bridge<TSet, TRange, T, TRanges>(r.Set))));
            var differing = await context.Rows.AsNoTracking().Where(harness.Rewrite<bool>(r => Differ(r.Computed, r.Stored) || Same(r.Computed, null))).Select(r => r.Id).ToListAsync();
            failures.AddRange(differing.Select(id => $"{name} ExecuteUpdate(ToRangeSet()), {Row(id)}: the stored value is not = the one memory computed"));
            foreach (var row in await context.Rows.AsNoTracking().Select(r => new { r.Id, r.Computed }).ToListAsync())
            {
                if (!Equals(row.Computed, expected[Subset(row.Id)]))
                    failures.Add($"{name} ExecuteUpdate(ToRangeSet()), {Row(row.Id)}: loaded {CompositionRunner.Show(row.Computed)}, memory {expected[Subset(row.Id)]}");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NpgsqlException)
        {
            failures.Add($"{name} ExecuteUpdate(ToRangeSet()): server threw {e.GetType().Name}: {CompositionRunner.FirstLine(e)}");
        }

        await harness.Close();
        Console.WriteLine($"{name}: {ids.Count} rows over {subsets.Count} subsets of {points.Length} points, {probes.Count} probes");
        Candidates.Verdict(nameof(RangeBridgeParityTests), failures,
                           $"{name}.ToRangeSet() answers differently in the database and in memory", method: method);
    }

    /// <summary>Stands for <c>set.ToRangeSet()</c> in a lambda written once for every set type; <see cref="Harness{TSet,TRange,T,TRanges}.Rewrite{TResult}"/> puts the overload in.</summary>
    private static TRanges Bridge<TSet, TRange, T, TRanges>(TSet set)
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => throw new InvalidOperationException("A marker: rewritten to the set type's ToRangeSet() before the query runs.");

    /// <summary>
    /// Stands for <c>left == right</c> between two range sets. Written with the operator in a method generic over
    /// the set, it would be the interface's static abstract one, which C# refuses in an expression tree (CS8927);
    /// <see cref="Harness{TSet,TRange,T,TRanges}.Rewrite{TResult}"/> puts the set type's own operator in, as a query
    /// written against the type names it.
    /// </summary>
    private static bool Same<TRanges>(TRanges? left, TRanges? right) where TRanges : class
        => throw new InvalidOperationException("A marker: rewritten to the set type's == before the query runs.");

    /// <summary>Stands for <c>left != right</c>, as <see cref="Same{TRanges}"/> stands for <c>==</c>.</summary>
    private static bool Differ<TRanges>(TRanges? left, TRanges? right) where TRanges : class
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

        public TSet Set { get; set; } = TSet.Empty;

        public TSet? MaybeSet { get; set; }

        /// <summary>The multirange memory bridges <see cref="Set"/> to, as EF Core stores it.</summary>
        public TRanges Stored { get; set; } = TRanges.Empty;

        /// <summary>The target of the <c>ExecuteUpdate</c>.</summary>
        public TRanges? Computed { get; set; }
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
                row.ToTable("bridge_rows");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }

    /// <summary>One set type's database, its <c>ToRangeSet</c> overload, and the raw writes another tool would make.</summary>
    private sealed class Harness<TSet, TRange, T, TRanges>
        where TSet : class, IValueSetFactory<TSet, T>, IValueSet<T>
        where TRange : class, IRange<T>, IRangeFactory<TRange, T>
        where TRanges : class, IRangeSetFactory<TRanges, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        private readonly string _connectionString;
        private readonly string _arrayType;
        private readonly Func<T, string> _literal;
        private readonly MethodInfo _overload;
        private readonly Func<TSet, TRanges> _inMemory;

        private Harness(string connectionString, string arrayType, Func<T, string> literal)
        {
            (_connectionString, _arrayType, _literal) = (connectionString, arrayType, literal);
            _overload = typeof(TSet).Assembly.GetExportedTypes()
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Single(method => method.Name == nameof(ValueSetRangeExtensions.ToRangeSet)
                               && method.GetParameters() is [{ ParameterType: var operand }] && operand == typeof(TSet));
            _inMemory = _overload.CreateDelegate<Func<TSet, TRanges>>();
        }

        public static async Task<Harness<TSet, TRange, T, TRanges>> Create(string arrayType, Func<T, string> literal)
        {
            ContainerLifecycle.RequireServer();
            var harness = new Harness<TSet, TRange, T, TRanges>(await CompositionDatabase.Create($"bridge_{typeof(TSet).Name.ToLowerInvariant()}"), arrayType, literal);
            await using var create = harness.Context();
            await create.Database.EnsureCreatedAsync();
            return harness;
        }

        public BridgeContext<TSet, TRange, T, TRanges> Context() => new(_connectionString);

        public TRanges InMemory(TSet set) => _inMemory(set);

        /// <summary>Whether the store holds the value at all: a NodaTime date before PostgreSQL's first can't be a probe.</summary>
        public bool Storable(T value) => value is not LocalDate date || date >= new LocalDate(1, 1, 1);

        /// <summary>The lambda with every <see cref="Bridge{TSet,TRange,T,TRanges}"/> marker replaced by the set type's own <c>ToRangeSet</c>, and <see cref="Same{TRanges}"/> and <see cref="Differ{TRanges}"/> by its <c>==</c> and <c>!=</c>.</summary>
        public Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>> Rewrite<TResult>(Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>> lambda)
            => (Expression<Func<BridgeRow<TSet, TRange, T, TRanges>, TResult>>)new Marker(_overload).Visit(lambda);

        /// <summary>
        /// Writes the array as given, as another tool would: in any order, with repeats and NULL elements.
        /// <paramref name="stored"/> names the row whose expected multirange it shares.
        /// </summary>
        public async Task InsertRaw(int id, T?[] elements, int? stored)
        {
            var array = "{" + string.Join(",", elements.Select(element => element is { } value ? _literal(value) : "NULL")) + "}";
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                stored is null
                    ? $"""INSERT INTO bridge_rows ("Id", "Set", "Stored") VALUES ({id}, '{array}'::{_arrayType}, '{"{}"}')"""
                    : $"""INSERT INTO bridge_rows ("Id", "Set", "Stored") SELECT {id}, '{array}'::{_arrayType}, "Stored" FROM bridge_rows WHERE "Id" = {stored}""",
                connection);
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync(), $"row {id}");
        }

        /// <summary>Each test has a database of its own, so its idle connections would otherwise stay open beside every other's.</summary>
        public async Task Close()
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            NpgsqlConnection.ClearPool(connection);
        }

        private sealed class Marker(MethodInfo overload) : ExpressionVisitor
        {
            protected override Expression VisitMethodCall(MethodCallExpression node)
                => node.Method.DeclaringType != typeof(RangeBridgeParityTests)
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
