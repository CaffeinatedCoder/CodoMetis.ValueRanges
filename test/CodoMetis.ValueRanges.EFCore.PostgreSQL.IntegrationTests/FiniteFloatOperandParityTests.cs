using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The finite-only rule of the float ranges, range sets and sets holds wherever the value comes from (#827).
/// </summary>
/// <remarks>
/// <para>
/// The rule was a converter on the mapping a bare parameter or constant takes. A value behind arithmetic, a function
/// or an array index took another mapping and reached the operator: PostgreSQL sorts <c>NaN</c> above every number,
/// so <c>[0,) @&gt; NaN</c> matched, and an <c>ExecuteUpdate</c> stored a <c>NaN</c> bound, after which no row of the
/// table loaded. Memory throws <see cref="ArgumentException"/> for every one of them.
/// </para>
/// <para>
/// <b>The axis is where the value comes from</b>, not which member takes it: bare (refused before the query runs),
/// behind arithmetic, a function, an array index, a factory. Each form runs with <c>NaN</c> and both infinities and
/// must fail, and with a number and must answer what memory answers, so a check that refused everything would fail
/// here too.
/// </para>
/// <para>
/// <b>A bare column</b> is the one source that differs between a query and a write: in a query a row another tool
/// wrote answers in PostgreSQL's order (<c>docs/efcore.md#keep-nan-and-infinity-out-of-a-float-column</c>), and an
/// <c>ExecuteUpdate</c> that would copy its <c>NaN</c> into a float range, range set or set column raises.
/// </para>
/// </remarks>
[TestClass]
public sealed class FiniteFloatOperandParityTests
{
    private static readonly double[] NotFinite = [double.NaN, double.PositiveInfinity, double.NegativeInfinity];

    [TestMethod]
    public async Task AComputedOperandThatIsNotFinite_Fails_AndANumberAnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new FiniteContext(await Seed("finite_float_query"));
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        foreach (var value in NotFinite.Append(1.5).Append(-2.5))
        {
            var (p, pf) = (value, (float)value);
            double[] values = [p, p];

            foreach (var (name, bare, where) in new (string, bool, Expression<Func<FiniteRow, bool>>)[]
                     {
                         ("Score.Contains(@p)", true, r => r.Score.Contains(p)),
                         ("Score.Contains(Plain + @p)", false, r => r.Score.Contains(r.Plain + p)),
                         ("Score.Contains(@values[Id % 2])", false, r => r.Score.Contains(values[r.Id % 2])),
                         ("Score.Contains(Math.Max(Plain, @p))", false, r => r.Score.Contains(Math.Max(r.Plain, p))),
                         ("Score.Contains(Id > 2 ? Plain : Plain * @p)", false, r => r.Score.Contains(r.Id > 2 ? r.Plain : r.Plain * p)),
                         ("Ratio.Contains(Small + @pf)", false, r => r.Ratio.Contains(r.Small + pf)),
                         ("Bands.Contains(Plain + @p)", false, r => r.Bands.Contains(r.Plain + p)),
                         ("Weights.Contains(Plain + @p)", false, r => r.Weights.Contains(r.Plain + p)),
                         ("Lights.Contains(Small + @pf)", false, r => r.Lights.Contains(r.Small + pf)),
                         ("Weights.Add(Plain + @p).Count == 3", false, r => r.Weights.Add(r.Plain + p).Count == 3),
                         ("Weights.Remove(Plain + @p).Count == 1", false, r => r.Weights.Remove(r.Plain + p).Count == 1),
                         ("Score.Overlaps(CreateFinite(Plain, @p))", true, r => r.Score.Overlaps(Float64Range.CreateFinite(r.Plain, p))),
                         ("Score.Overlaps(CreateFinite(Plain - 1, Plain + @p))", false,
                          r => r.Score.Overlaps(Float64Range.CreateFinite(r.Plain - 1, r.Plain + p))),
                         ("Score.Overlaps(CreateUnboundedEnd(Plain + @p))", false, r => r.Score.Overlaps(Float64Range.CreateUnboundedEnd(r.Plain + p))),
                         ("Score.Clamp(Plain + @p) > 0", false, r => r.Score.Clamp(r.Plain + p) > 0)
                     })
            {
                string memory;
                try { memory = string.Join(",", loaded.Where(where.Compile()).Select(r => r.Id)); }
                catch (ArgumentException) { memory = "throws"; }

                Exception? error = null;
                var server = "";
                try { server = string.Join(",", await context.Rows.AsNoTracking().Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception thrown) { error = thrown; }

                var what = $"{name}, value {value}";
                // Math.Max(Plain, -Infinity) is Plain, in memory and in SQL: what counts is the value that is used.
                if (memory != "throws")
                {
                    Assert.IsNull(error, $"{what}: {error}");
                    Assert.AreEqual(memory, server, what);
                    continue;
                }

                Assert.IsFalse(double.IsFinite(value), $"{what}: memory throws for a number");
                Assert.IsNotNull(error, $"{what}: ran and answered [{server}]");
                if (bare)
                {
                    // Before the query runs, by the mapping's converter.
                    for (var inner = error; inner is not null && error is not ArgumentException; inner = inner.InnerException)
                        if (inner is ArgumentException) error = inner;
                    Assert.IsInstanceOfType<ArgumentException>(error, what);
                }
                else
                {
                    // In SQL, where the value is used.
                    Assert.IsInstanceOfType<PostgresException>(error, $"{what}: {error}");
                    Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, ((PostgresException)error).SqlState, what);
                }

                StringAssert.Contains(error.Message, "operands are finite numbers only; got", what);
            }
        }
    }

    /// <summary>
    /// A value that arrives as a column is still a computed value when the column is not a mapped table's: the
    /// element of a list, a grouping key, a derived table's <c>Plain + @p</c>. The first cut of #827 left every
    /// column alone, so these ran.
    /// </summary>
    [TestMethod]
    public async Task AValueThatArrivesAsAColumnOfAListOrASubquery_Fails_WhereItIsNotFinite()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new FiniteContext(await Seed("finite_float_sources"));
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        foreach (var value in NotFinite.Append(1.5).Append(-2.5))
        {
            var (p, pf) = (value, (float)value);
            double[] values = [p, 0.5];
            float[] floats = [pf, 0.5f];

            foreach (var (name, server, memory) in new (string, IQueryable<int>, Func<IEnumerable<int>>)[]
                     {
                         ("floats.Any(v => Score.Contains(v))",
                          context.Rows.Where(r => floats.Any(v => r.Score.Contains(v))).Select(r => r.Id),
                          () => loaded.Where(r => floats.Any(v => r.Score.Contains(v))).Select(r => r.Id)),
                         ("values.Any(v => Ratio.Contains((float)v))",
                          context.Rows.Where(r => values.Any(v => r.Ratio.Contains((float)v))).Select(r => r.Id),
                          () => loaded.Where(r => values.Any(v => r.Ratio.Contains((float)v))).Select(r => r.Id)),
                         ("new[] { @p, Plain }.Any(v => Score.Contains(v))",
                          context.Rows.Where(r => new[] { p, r.Plain }.Any(v => r.Score.Contains(v))).Select(r => r.Id),
                          () => loaded.Where(r => new[] { p, r.Plain }.Any(v => r.Score.Contains(v))).Select(r => r.Id)),
                         ("new[] { @p, Plain }.Any(v => Bands.Contains(v))",
                          context.Rows.Where(r => new[] { p, r.Plain }.Any(v => r.Bands.Contains(v))).Select(r => r.Id),
                          () => loaded.Where(r => new[] { p, r.Plain }.Any(v => r.Bands.Contains(v))).Select(r => r.Id)),
                         ("new[] { @p, Plain }.Any(v => Weights.Contains(v))",
                          context.Rows.Where(r => new[] { p, r.Plain }.Any(v => r.Weights.Contains(v))).Select(r => r.Id),
                          () => loaded.Where(r => new[] { p, r.Plain }.Any(v => r.Weights.Contains(v))).Select(r => r.Id)),
                         ("Rows.Join(values, on a constant).Where(Score.Contains(v))",
                          context.Rows.Join(values, r => 1, v => 1, (r, v) => new { r.Id, r.Score, v }).Where(x => x.Score.Contains(x.v)).Select(x => x.Id),
                          () => loaded.Join(values, r => 1, v => 1, (r, v) => new { r.Id, r.Score, v }).Where(x => x.Score.Contains(x.v)).Select(x => x.Id)),
                         ("from r, from k in Select(Plain + @p).Distinct() where Score.Contains(k)",
                          context.Rows.SelectMany(r => context.Rows.Select(x => x.Plain + p).Distinct(), (r, k) => new { r.Id, r.Score, k })
                                 .Where(x => x.Score.Contains(x.k)).Select(x => x.Id),
                          () => loaded.SelectMany(r => loaded.Select(x => x.Plain + p).Distinct(), (r, k) => new { r.Id, r.Score, k })
                                      .Where(x => x.Score.Contains(x.k)).Select(x => x.Id)),
                         ("from r, from k in GroupBy(Plain + @p).Key where Bands.Contains(k)",
                          context.Rows.SelectMany(r => context.Rows.GroupBy(x => x.Plain + p).Select(g => g.Key), (r, k) => new { r.Id, r.Bands, k })
                                 .Where(x => x.Bands.Contains(x.k)).Select(x => x.Id),
                          () => loaded.SelectMany(r => loaded.GroupBy(x => x.Plain + p).Select(g => g.Key), (r, k) => new { r.Id, r.Bands, k })
                                      .Where(x => x.Bands.Contains(x.k)).Select(x => x.Id)),
                         ("from r, from t in Select(Plain + @p).Distinct() where Score.Overlaps(CreateUnboundedEnd(t))",
                          context.Rows.SelectMany(r => context.Rows.Select(x => x.Plain + p).Distinct(), (r, t) => new { r.Id, r.Score, t })
                                 .Where(x => x.Score.Overlaps(Float64Range.CreateUnboundedEnd(x.t))).Select(x => x.Id),
                          () => loaded.SelectMany(r => loaded.Select(x => x.Plain + p).Distinct(), (r, t) => new { r.Id, r.Score, t })
                                      .Where(x => x.Score.Overlaps(Float64Range.CreateUnboundedEnd(x.t))).Select(x => x.Id)),
                         // A set operation: EF Core gives its column the first arm's mapped column, so the column alone
                         // does not say that the second arm is computed. Count, because Any stops in memory at the
                         // first arm's match.
                         ("Select(Plain).Concat(Select(Plain + @p)).Count(t => Score.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain).Concat(context.Rows.Select(x => x.Plain + p)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain).Concat(loaded.Select(x => x.Plain + p)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id)),
                         ("Select(Plain).Union(Select(Plain + @p)).Count(t => Score.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain).Union(context.Rows.Select(x => x.Plain + p)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain).Union(loaded.Select(x => x.Plain + p)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id)),
                         ("Select(Plain + @p).Concat(Select(Plain)).Count(t => Bands.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain + p).Concat(context.Rows.Select(x => x.Plain)).Count(t => r.Bands.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain + p).Concat(loaded.Select(x => x.Plain)).Count(t => r.Bands.Contains(t)) > 0).Select(r => r.Id)),
                         ("Select(new { Id, T = Plain }).Concat(Select(new { Id, T = Plain + @p })).Count(s => Score.Contains(s.T)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => new { x.Id, T = x.Plain }).Concat(context.Rows.Select(x => new { x.Id, T = x.Plain + p }))
                                                         .Count(s => r.Score.Contains(s.T)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => new { x.Id, T = x.Plain }).Concat(loaded.Select(x => new { x.Id, T = x.Plain + p }))
                                                        .Count(s => r.Score.Contains(s.T)) > 0).Select(r => r.Id)),
                         // Both arms a mapped table's column: read as stored, no test, the same answer.
                         ("Select(Plain).Concat(Select(Plain)).Count(t => Score.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain).Concat(context.Rows.Select(x => x.Plain)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain).Concat(loaded.Select(x => x.Plain)).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id)),
                         // A mapped table's column that only passes through a derived table is still read as stored.
                         ("from r, from k in Select(Plain).Distinct() where Score.Contains(k)",
                          context.Rows.SelectMany(r => context.Rows.Select(x => x.Plain).Distinct(), (r, k) => new { r.Id, r.Score, k })
                                 .Where(x => x.Score.Contains(x.k)).Select(x => x.Id),
                          () => loaded.SelectMany(r => loaded.Select(x => x.Plain).Distinct(), (r, k) => new { r.Id, r.Score, k })
                                      .Where(x => x.Score.Contains(x.k)).Select(x => x.Id))
                     })
            {
                string expected;
                try { expected = string.Join(",", memory().Order()); }
                catch (ArgumentException) { expected = "throws"; }

                Exception? error = null;
                var answered = "";
                try { answered = string.Join(",", (await server.ToListAsync()).Order()); }
                catch (Exception thrown) { error = thrown; }

                var what = $"{name}, value {value}";
                if (expected != "throws")
                {
                    Assert.IsNull(error, $"{what}: {error}");
                    Assert.AreEqual(expected, answered, what);
                    continue;
                }

                Assert.IsNotNull(error, $"{what}: ran and answered [{answered}]");
                StringAssert.Contains(Root(error).Message, "finite numbers only", what);
            }
        }
    }

    [TestMethod]
    public async Task ExecuteUpdate_ThatWouldStoreAValueThatIsNotFinite_Fails_AndEveryRowStillLoads()
    {
        ContainerLifecycle.RequireServer();
        // One database for every statement: each must fail, so the rows stay as seeded.
        var connectionString = await Seed("finite_float_update");

        foreach (var value in NotFinite)
        {
            var (p, pf) = (value, (float)value);

            foreach (var (name, update) in new (string, Func<FiniteContext, Task<int>>)[]
                     {
                         ("Score = CreateFinite(Plain, Plain + @p)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => Float64Range.CreateFinite(r.Plain, r.Plain + p)))),
                         ("Score = CreateUnboundedEnd(Plain * @p)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => Float64Range.CreateUnboundedEnd(r.Plain * p)))),
                         ("Ratio = CreateFinite(Small, Small + @pf)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, r => Float32Range.CreateFinite(r.Small, r.Small + pf)))),
                         ("Weights = Weights.Add(Plain + @p)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Weights, r => r.Weights.Add(r.Plain + p)))),
                         ("Lights = Lights.Add(Small + @pf)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Lights, r => r.Lights.Add(r.Small + pf)))),
                         ("Bands = Bands.Union(CreateFinite(Plain, Plain + @p))",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Bands, r => r.Bands.Union(Float64Range.CreateFinite(r.Plain, r.Plain + p))))),
                         // A bare parameter: refused by the mapping before the statement runs.
                         ("Score = CreateFinite(Plain, @p)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => Float64Range.CreateFinite(r.Plain, p)))),
                         ("Weights = Weights.Add(@p)",
                          c => c.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Weights, r => r.Weights.Add(p))))
                     })
            {
                await using var context = new FiniteContext(connectionString);

                var error = await Assert.ThrowsAsync<Exception>(() => update(context), $"{name}, value {value}: the statement ran");
                StringAssert.Contains(Root(error).Message, "finite numbers only", $"{name}, value {value}");

                await using var reread = new FiniteContext(connectionString);
                var rows = await reread.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
                Assert.AreEqual(4, rows.Count, $"{name}, value {value}: the rows no longer load");
                foreach (var (row, seeded) in rows.Zip(Rows()))
                {
                    Assert.AreEqual(seeded.Score, row.Score, $"{name}, value {value}: row {row.Id} changed");
                    Assert.AreEqual(seeded.Weights, row.Weights, $"{name}, value {value}: row {row.Id} changed");
                    Assert.AreEqual(seeded.Bands, row.Bands, $"{name}, value {value}: row {row.Id} changed");
                }
            }
        }
    }

    [TestMethod]
    public async Task ExecuteUpdate_ThatWritesANumber_StoresWhatMemoryBuilds()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed("finite_float_update_number");
        var (p, pf) = (2.5, 2.5f);

        await using (var context = new FiniteContext(connectionString))
        {
            Assert.AreEqual(4, await context.Rows.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Score, r => Float64Range.CreateFinite(r.Plain, r.Plain + p))
                .SetProperty(r => r.Ratio, r => Float32Range.CreateFinite(r.Small, r.Small + pf))
                .SetProperty(r => r.Weights, r => r.Weights.Add(r.Plain + p))
                .SetProperty(r => r.Lights, r => r.Lights.Add(r.Small + pf))
                .SetProperty(r => r.Bands, r => r.Bands.Union(Float64Range.CreateFinite(r.Plain, r.Plain + p)))));
            // A copy of a column, and NULL into a nullable one: neither is refused.
            Assert.AreEqual(4, await context.Rows.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.MaybeScore, r => r.Score)
                .SetProperty(r => r.Other, r => r.MaybeOther ?? r.Score)));
            Assert.AreEqual(4, await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.MaybeScore, r => r.MaybeOther)));
        }

        await using var reread = new FiniteContext(connectionString);
        foreach (var row in await reread.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
        {
            var before = Rows().Single(r => r.Id == row.Id);
            Assert.AreEqual(Float64Range.CreateFinite(before.Plain, before.Plain + p), row.Score, $"{row.Id}: Score");
            Assert.AreEqual(Float32Range.CreateFinite(before.Small, before.Small + pf), row.Ratio, $"{row.Id}: Ratio");
            Assert.AreEqual(before.Weights.Add(before.Plain + p), row.Weights, $"{row.Id}: Weights");
            Assert.AreEqual(before.Lights.Add(before.Small + pf), row.Lights, $"{row.Id}: Lights");
            Assert.AreEqual(before.Bands.Union(Float64Range.CreateFinite(before.Plain, before.Plain + p)), row.Bands, $"{row.Id}: Bands");
            Assert.AreEqual(row.Score, row.Other, $"{row.Id}: Other");
            Assert.IsNull(row.MaybeScore, $"{row.Id}: MaybeScore");
        }
    }

    /// <summary>
    /// A <c>NaN</c> or an infinity another tool stored in a plain column, a range, a range set or an array. In a query
    /// the row answers in PostgreSQL's order, as the guide says; an <c>ExecuteUpdate</c> that would copy the value
    /// into a float range, range set or set column fails, because the row it wrote would never load.
    /// </summary>
    [TestMethod]
    public async Task AColumnAnotherToolWrote_AnswersInAQuery_AndIsNotCopiedByExecuteUpdate()
    {
        ContainerLifecycle.RequireServer();

        foreach (var foreign in new[] { "NaN", "Infinity", "-Infinity" })
        {
            var connectionString = await Seed("finite_float_foreign");
            await using var context = new ForeignContext(connectionString);
            // Row 1 only; the sources are columns FiniteRow does not read, so every row still loads through it.
#pragma warning disable EF1002 // The three literals of the loop above, never input.
            await context.Database.ExecuteSqlRawAsync(
                $$"""
                  ALTER TABLE "Rows" ADD "ForeignValue" double precision, ADD "ForeignRange" float8range, ADD "ForeignBands" float8multirange, ADD "ForeignWeights" double precision[];
                  UPDATE "Rows" SET "ForeignValue" = '{{foreign}}', "ForeignRange" = float8range('-Infinity', '{{foreign}}', '[]'),
                                    "ForeignBands" = float8multirange(float8range(1, 2), float8range('-Infinity', '{{foreign}}', '[]')),
                                    "ForeignWeights" = ARRAY[1, '{{foreign}}'::float8] WHERE "Id" = 1;
                  """);
#pragma warning restore EF1002

            // A query over the column runs and answers as PostgreSQL orders the value.
            var unbounded = await context.Rows.Where(r => r.Id == 3 || r.Id == 1)
                                         .CountAsync(r => r.Score.Contains(r.ForeignValue));
            Assert.AreEqual(foreign == "-Infinity" ? 0 : 1, unbounded, $"{foreign}: [0,) holds NaN and Infinity in PostgreSQL's order");

            foreach (var (name, update) in new (string, Func<Task<int>>)[]
                     {
                         // A bound that is a bare column. (CreateFinite would store the empty range for -Infinity,
                         // which loads: the range is inverted.)
                         ("Score = CreateUnboundedStart(ForeignValue)",
                          () => context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(
                              r => r.Score, r => Float64Range.CreateUnboundedStart(r.ForeignValue, true)))),
                         ("Score = ForeignRange",
                          () => context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(
                              r => r.Score, r => r.ForeignRange))),
                         ("Bands = ForeignBands",
                          () => context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(
                              r => r.Bands, r => r.ForeignBands))),
                         ("Weights = ForeignWeights",
                          () => context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(
                              r => r.Weights, r => r.ForeignWeights))),
                         ("Weights = Weights.Add(ForeignValue)",
                          () => context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(
                              r => r.Weights, r => r.Weights.Add(r.ForeignValue))))
                     })
            {
                var error = await Assert.ThrowsAsync<PostgresException>(update, $"{name}, {foreign}: the statement ran");
                StringAssert.Contains(error.MessageText, "finite numbers only", $"{name}, {foreign}");
            }

            // The rows without such a value are written as before.
            Assert.AreEqual(3, await context.Rows.Where(r => r.Id != 1).ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => r.Other)));

            await using var reread = new FiniteContext(connectionString);
            Assert.AreEqual(4, (await reread.Rows.AsNoTracking().ToListAsync()).Count, $"{foreign}: the rows no longer load");
        }
    }

    /// <summary>
    /// A float range or range set a setter builds from a bare column and writes into a JSON document. The column
    /// holds what the table stores, a <c>NaN</c> or an infinity here, so nothing tested the operand; <c>to_jsonb</c>
    /// put it into the document, and the row never loaded again. The value is tested before it is serialized.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatWouldPutAValueThatIsNotFiniteIntoAJsonDocument_Fails_AndEveryRowStillLoads()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_json");
        DocumentRow[] seeded =
        [
            Document(1, double.NaN), Document(2, double.PositiveInfinity), Document(3, double.NegativeInfinity), Document(4, 2.5), Document(5, -7)
        ];
        await using (var seed = new DocumentContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(seeded);
            await seed.SaveChangesAsync();
        }

        await using var context = new DocumentContext(connectionString);
        foreach (var id in new[] { 1, 2, 3 })
        {
            var rows = context.Rows.Where(r => r.Id == id);
            foreach (var (name, update) in new (string, Func<Task<int>>)[]
                     {
                         ("Doc.Score = CreateUnboundedStart(Plain)",
                          () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Score, r => Float64Range.CreateUnboundedStart(r.Plain, true)))),
                         ("Doc.Score = CreateUnboundedEnd(Plain)",
                          () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Score, r => Float64Range.CreateUnboundedEnd(r.Plain)))),
                         ("Doc.Bands = Bands.Union(CreateUnboundedStart(Plain))",
                          () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Bands, r => r.Bands.Union(Float64Range.CreateUnboundedStart(r.Plain, true))))),
                         ("Doc.Score = Id > 0 ? CreateUnboundedStart(Plain) : Score",
                          () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Score, r => r.Id > 0 ? Float64Range.CreateUnboundedStart(r.Plain, true) : r.Score)))
                     })
            {
                var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}, row {id}: the statement ran");
                StringAssert.Contains(raised.MessageText, "finite numbers only", $"{name}, row {id}");
            }
        }

        // The same statements over the rows that hold a number are written, and load as memory builds them.
        var finite = context.Rows.Where(r => r.Id > 3);
        Assert.AreEqual(2, await finite.ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Doc.Score, r => Float64Range.CreateUnboundedStart(r.Plain, true))
            .SetProperty(r => r.Doc.Bands, r => r.Bands.Union(Float64Range.CreateUnboundedEnd(r.Plain)))));

        await using var reread = new DocumentContext(connectionString);
        var loaded = await reread.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.AreEqual(5, loaded.Count, "the rows no longer load");
        foreach (var (row, before) in loaded.Zip(seeded))
        {
            var written = row.Id > 3;
            Assert.AreEqual(written ? Float64Range.CreateUnboundedStart(before.Plain, true) : before.Doc.Score, row.Doc.Score, $"row {row.Id}: Doc.Score");
            Assert.AreEqual(written ? before.Bands.Union(Float64Range.CreateUnboundedEnd(before.Plain)) : before.Doc.Bands, row.Doc.Bands, $"row {row.Id}: Doc.Bands");
        }
    }

    private static DocumentRow Document(int id, double plain) => new()
    {
        Id    = id,
        Plain = plain,
        Score = Float64Range.CreateFinite(0, 10),
        Bands = Float64RangeSet.From([Float64Range.CreateFinite(0, 1)]),
        Doc   = new FloatDocument { Score = Float64Range.CreateFinite(0, 10), Bands = Float64RangeSet.From([Float64Range.CreateFinite(0, 1)]) }
    };

    public sealed class DocumentRow
    {
        public int Id { get; set; }

        /// <summary>A plain column: it holds a <c>NaN</c> or an infinity on three rows.</summary>
        public double Plain { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;

        public FloatDocument Doc { get; set; } = new();
    }

    public sealed class FloatDocument
    {
        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;
    }

    private sealed class DocumentContext(string connectionString) : DbContext
    {
        public DbSet<DocumentRow> Rows => Set<DocumentRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<DocumentRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<DocumentRow>().ComplexProperty(r => r.Doc, doc => doc.ToJson());
        }
    }

    private static Exception Root(Exception error)
    {
        while (error.InnerException is { } inner) error = inner;
        return error;
    }

    private static FiniteRow[] Rows() =>
    [
        Row(1, Float64Range.CreateUnboundedEnd(0), Float32Range.CreateUnboundedEnd(0), 1),
        Row(2, Float64Range.CreateFinite(0, 10), Float32Range.CreateFinite(0, 10), 2),
        Row(3, Float64Range.Infinite, Float32Range.Infinite, 3),
        Row(4, Float64Range.CreateUnboundedStart(0), Float32Range.CreateUnboundedStart(0), -4)
    ];

    private static FiniteRow Row(int id, Float64Range score, Float32Range ratio, double plain) => new()
    {
        Id      = id,
        Score   = score,
        Other   = score,
        Ratio   = ratio,
        Bands   = Float64RangeSet.From([score]),
        Weights = Float64Set.From([1.0, 2.0]),
        Lights  = Float32Set.From([1f, 2f]),
        Plain   = plain,
        Small   = (float)plain
    };

    private static async Task<string> Seed(string name)
    {
        var connectionString = await CompositionDatabase.Create(name);
        await using var seed = new FiniteContext(connectionString);
        await seed.Database.EnsureCreatedAsync();
        seed.Rows.AddRange(Rows());
        await seed.SaveChangesAsync();
        return connectionString;
    }

    public sealed class FiniteRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Range Other { get; set; } = Float64Range.Empty;

        public Float64Range? MaybeScore { get; set; }

        public Float64Range? MaybeOther { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public double Plain { get; set; }

        public float Small { get; set; }
    }

    /// <summary>The same table with the four columns the test adds; used to write and to count, never to load.</summary>
    public sealed class ForeignRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Range Other { get; set; } = Float64Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double ForeignValue { get; set; }

        public Float64Range ForeignRange { get; set; } = Float64Range.Empty;

        public Float64RangeSet ForeignBands { get; set; } = Float64RangeSet.Empty;

        public Float64Set ForeignWeights { get; set; } = Float64Set.Empty;
    }

    private sealed class ForeignContext(string connectionString) : DbContext
    {
        public DbSet<ForeignRow> Rows => Set<ForeignRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<ForeignRow>().ToTable("Rows");
    }

    private sealed class FiniteContext(string connectionString) : DbContext
    {
        public DbSet<FiniteRow> Rows => Set<FiniteRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            modelBuilder.Entity<FiniteRow>().Property(r => r.Id).ValueGeneratedNever();
        }
    }
}
