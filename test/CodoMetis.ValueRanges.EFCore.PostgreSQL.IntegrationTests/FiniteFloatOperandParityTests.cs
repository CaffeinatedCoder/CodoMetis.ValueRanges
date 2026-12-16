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
public sealed partial class FiniteFloatOperandParityTests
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
    /// A <c>float</c> computed with a constant, <c>r.Small + 0</c>, is written with a bare literal, and PostgreSQL
    /// computes <c>real + integer</c> as <c>double precision</c>. The range operators are polymorphic and take no
    /// implicit coercion, so <c>float4range @&gt; double precision</c> failed with <c>42883</c> on finite data, in a
    /// query and in an <c>ExecuteUpdate</c> factory (#884). The operand is cast to the range's element type.
    /// </summary>
    [TestMethod]
    public async Task AFloatComputedWithAConstant_AnswersAsMemoryDoes_AndANaNIsStillTested()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed("finite_float_constant_arithmetic");
        await using var context = new FiniteContext(connectionString);
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var differences = new List<string>();

        foreach (var value in new[] { 1.5, double.NaN })
        {
            var pf = (float)value;
            foreach (var (name, where) in new (string, Expression<Func<FiniteRow, bool>>)[]
                     {
                         ("Ratio.Contains(Small + 0)", r => r.Ratio.Contains(r.Small + 0)),
                         ("Ratio.Contains(Small + 0.5f)", r => r.Ratio.Contains(r.Small + 0.5f)),
                         ("Ratio.Contains(Small * 2)", r => r.Ratio.Contains(r.Small * 2)),
                         ("Ratio.Contains((Small + 0) * @pf)", r => r.Ratio.Contains((r.Small + 0) * pf)),
                         ("Ratio.Overlaps(CreateUnboundedEnd(Small + 0))", r => r.Ratio.Overlaps(Float32Range.CreateUnboundedEnd(r.Small + 0))),
                         ("Ratio.Overlaps(CreateFinite(Small - 1, Small + 1))", r => r.Ratio.Overlaps(Float32Range.CreateFinite(r.Small - 1, r.Small + 1))),
                         ("Lights.Contains(Small + 0)", r => r.Lights.Contains(r.Small + 0)),
                         ("Score.Contains(Plain + 1)", r => r.Score.Contains(r.Plain + 1)),
                         ("Score.Contains(Plain * 2.5)", r => r.Score.Contains(r.Plain * 2.5)),
                         ("Score.Contains(Small + 0)", r => r.Score.Contains(r.Small + 0))
                     })
            {
                string expected;
                try { expected = string.Join(",", loaded.Where(where.Compile()).Select(r => r.Id)); }
                catch (ArgumentException) { expected = "throws"; }

                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = Root(error) is PostgresException { SqlState: PostgresErrorCodes.InvalidTextRepresentation } p && p.MessageText.Contains("finite numbers only", StringComparison.Ordinal) ? "throws" : FirstLine(error); }

                if (answered != expected) differences.Add($"{name}, @pf = {value}: memory [{expected}], the query [{answered}]");
            }
        }

        // A value the query takes from a derived table's column of such an expression.
        var keys = context.Rows.SelectMany(r => context.Rows.Select(x => x.Small + 0).Distinct(), (r, k) => new { r.Id, r.Ratio, k })
                          .Where(x => x.Ratio.Contains(x.k)).Select(x => x.Id);
        var keysInMemory = loaded.SelectMany(r => loaded.Select(x => x.Small + 0).Distinct(), (r, k) => new { r.Id, r.Ratio, k })
                                 .Where(x => x.Ratio.Contains(x.k)).Select(x => x.Id).Order();
        try
        {
            var answered = (await keys.ToListAsync()).Order();
            if (!answered.SequenceEqual(keysInMemory)) differences.Add($"a derived table's Small + 0: memory [{string.Join(",", keysInMemory)}], the query [{string.Join(",", answered)}]");
        }
        catch (Exception error) { differences.Add($"a derived table's Small + 0: {FirstLine(error)}"); }

        // ExecuteUpdate builds the range from the same expression.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            try
            {
                await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, r => Float32Range.CreateUnboundedEnd(r.Small + 0)));
                foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
                    if (row.Ratio != Float32Range.CreateUnboundedEnd(loaded.Single(r => r.Id == row.Id).Small + 0))
                        differences.Add($"Ratio = CreateUnboundedEnd(Small + 0): row {row.Id} holds {row.Ratio}");
            }
            catch (Exception error) { differences.Add($"Ratio = CreateUnboundedEnd(Small + 0): {FirstLine(error)}"); }

            await transaction.RollbackAsync();
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// A <c>float</c> constant in <c>real</c> arithmetic, <c>r.Small + 0.1f</c>, was written bare, so PostgreSQL typed it
    /// <c>numeric</c> and computed the sum in <c>double precision</c>, which rounds once to <c>real</c> where .NET adds in
    /// <c>float</c>: one ulp apart, and a bound at the memory value answered the other way (#894). The pairs were found
    /// by a search over random floats; the constant is now typed <c>real</c>.
    /// </summary>
    [TestMethod]
    public async Task AFloatConstantInRealArithmetic_AnswersAsMemoryDoes_ToTheUlp()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_real_constants");
        var differences = new List<string>();

        foreach (var (small, op, constant) in new (float, char, float)[] { (0.14932491f, '+', 0.1f), (72.47867f, '*', 0.1f), (0.9685632f, '+', 0.3f) })
        {
            var memory = op == '+' ? small + constant : small * constant;
            await using (var seed = new FiniteContext(connectionString))
            {
                await seed.Database.EnsureDeletedAsync();
                await seed.Database.EnsureCreatedAsync();
                // Row 1 ends exclusively at the value memory computes and holds it in Lights; row 2 ends one ulp
                // later and holds that. One ulp off on the server answers the other row.
                seed.Rows.AddRange(Real(1, small, memory), Real(2, small, memory));
                await seed.SaveChangesAsync();
            }

            await using var context = new FiniteContext(connectionString);
            var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            foreach (var (name, where) in op == '+'
                         ? new (string, Expression<Func<FiniteRow, bool>>)[]
                           {
                               ($"Ratio.Contains(Small + {constant}f)", r => r.Ratio.Contains(r.Small + 0.1f)),
                               ($"Ratio.Contains(Small + 0.3f)", r => r.Ratio.Contains(r.Small + 0.3f)),
                               ($"Lights.Contains(Small + 0.1f)", r => r.Lights.Contains(r.Small + 0.1f)),
                               ($"Lights.Contains(Small + 0.3f)", r => r.Lights.Contains(r.Small + 0.3f)),
                               ($"Ratio.Overlaps(CreateUnboundedEnd(Small + 0.1f))", r => r.Ratio.Overlaps(Float32Range.CreateUnboundedEnd(r.Small + 0.1f)))
                           }
                         : new (string, Expression<Func<FiniteRow, bool>>)[]
                           {
                               ($"Ratio.Contains(Small * 0.1f)", r => r.Ratio.Contains(r.Small * 0.1f)),
                               ($"Lights.Contains(Small * 0.1f)", r => r.Lights.Contains(r.Small * 0.1f))
                           })
            {
                var expected = string.Join(",", loaded.Where(where.Compile()).Select(r => r.Id));
                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = FirstLine(error); }
                if (answered != expected) differences.Add($"Small = {small:R} {op} {constant:R}f = {memory:R}: {name}: memory [{expected}], the query [{answered}]");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>A row whose Small is <paramref name="small"/>, whose Ratio ends exclusively at <paramref name="end"/>, and whose Lights hold it.</summary>
    private static FiniteRow Real(int id, float small, float end) => new()
    {
        Id     = id,
        Score  = Float64Range.Infinite,
        Other  = Float64Range.Infinite,
        Ratio  = id == 1 ? Float32Range.CreateFinite(0, end) : Float32Range.CreateFinite(0, MathF.BitIncrement(end)),
        Bands  = RangeSet<Float64Range, double>.Empty,
        Lights = Float32Set.From([id == 1 ? end : MathF.BitIncrement(end)]),
        Small  = small,
        Plain  = small
    };

    private static readonly Func<FiniteContext, float, IAsyncEnumerable<int>> ScoreByFloat =
        EF.CompileAsyncQuery((FiniteContext c, float p) => c.Rows.Where(r => r.Score.Contains(p)).OrderBy(r => r.Id).Select(r => r.Id));

    private static readonly Func<FiniteContext, float, IAsyncEnumerable<int>> WeightsByFloat =
        EF.CompileAsyncQuery((FiniteContext c, float p) => c.Rows.Where(r => r.Weights.Contains(p)).OrderBy(r => r.Id).Select(r => r.Id));

    private static readonly Func<FiniteContext, double, IAsyncEnumerable<int>> RatioByDouble =
        EF.CompileAsyncQuery((FiniteContext c, double p) => c.Rows.Where(r => r.Ratio.Contains((float)p)).OrderBy(r => r.Id).Select(r => r.Id));

    private static readonly Func<FiniteContext, double, IAsyncEnumerable<int>> LightsByDouble =
        EF.CompileAsyncQuery((FiniteContext c, double p) => c.Rows.Where(r => r.Lights.Contains((float)p)).OrderBy(r => r.Id).Select(r => r.Id));

    /// <summary>
    /// A parameter or constant of the other float type reaches the operator behind a conversion, <c>@p::double
    /// precision</c>, and the mapping that refuses a <c>NaN</c> sits on the conversion, not on the parameter: it was
    /// taken for a bare parameter, left untested, and a <c>NaN</c> matched every range with an open end (#851).
    /// </summary>
    [TestMethod]
    public async Task AParameterOrConstantOfTheOtherFloatType_ThatIsNotFinite_Fails_AndANumberAnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new FiniteContext(await Seed("finite_float_widened"));
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var differences = new List<string>();

        foreach (var value in NotFinite.Append(1.5).Append(-2.5))
        {
            var (p, pf) = (value, (float)value);

            foreach (var (name, server, memory) in new (string, Func<Task<List<int>>>, Func<FiniteRow, bool>)[]
                     {
                         ("compiled (float p) => Score.Contains(p)", () => ScoreByFloat(context, pf).ToListAsync().AsTask(), r => r.Score.Contains(pf)),
                         ("compiled (float p) => Weights.Contains(p)", () => WeightsByFloat(context, pf).ToListAsync().AsTask(), r => r.Weights.Contains(pf)),
                         ("compiled (double p) => Ratio.Contains((float)p)", () => RatioByDouble(context, p).ToListAsync().AsTask(), r => r.Ratio.Contains((float)p)),
                         ("compiled (double p) => Lights.Contains((float)p)", () => LightsByDouble(context, p).ToListAsync().AsTask(), r => r.Lights.Contains((float)p)),
                         ("Score.Contains(EF.Parameter(pf))", () => Ids(r => r.Score.Contains(EF.Parameter(pf))), r => r.Score.Contains(pf)),
                         ("Bands.Contains(EF.Parameter(pf))", () => Ids(r => r.Bands.Contains(EF.Parameter(pf))), r => r.Bands.Contains(pf)),
                         ("Ratio.Contains((float)EF.Parameter(p))", () => Ids(r => r.Ratio.Contains((float)EF.Parameter(p))), r => r.Ratio.Contains((float)p)),
                         ("Score.Contains(EF.Constant(pf))", () => Ids(r => r.Score.Contains(EF.Constant(pf))), r => r.Score.Contains(pf)),
                         ("Weights.Contains(EF.Constant(pf))", () => Ids(r => r.Weights.Contains(EF.Constant(pf))), r => r.Weights.Contains(pf)),
                         ("Ratio.Contains((float)EF.Constant(p))", () => Ids(r => r.Ratio.Contains((float)EF.Constant(p))), r => r.Ratio.Contains((float)p)),
                         ("Lights.Contains((float)EF.Constant(p))", () => Ids(r => r.Lights.Contains((float)EF.Constant(p))), r => r.Lights.Contains((float)p)),
                         // A captured float is converted before the query, so the double parameter is refused when bound.
                         ("Score.Contains(pf), captured", () => Ids(r => r.Score.Contains(pf)), r => r.Score.Contains(pf))
                     })
            {
                string expected;
                try { expected = string.Join(",", loaded.Where(memory).Select(r => r.Id)); }
                catch (ArgumentException) { expected = "throws"; }

                Exception? error = null;
                var answered = "";
                try { answered = string.Join(",", await server()); }
                catch (Exception thrown) { error = thrown; }

                var what = $"{name}, value {value}";
                if (expected != "throws")
                {
                    if (error is not null || expected != answered) differences.Add($"{what}: memory [{expected}], the query {(error is null ? $"[{answered}]" : FirstLine(error))}");
                    continue;
                }

                if (!double.IsFinite(value) && error is not null && Root(error).Message.Contains("finite numbers only", StringComparison.Ordinal)
                 && (name.EndsWith("captured", StringComparison.Ordinal) ? Root(error) is ArgumentException : Root(error) is PostgresException { SqlState: PostgresErrorCodes.InvalidTextRepresentation })) continue;
                differences.Add($"{what}: memory throws, the query {(error is null ? $"answered [{answered}]" : FirstLine(error))}");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));

        Task<List<int>> Ids(Expression<Func<FiniteRow, bool>> where) => context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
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
                         // The computed arm is a captured list.
                         ("Select(Plain).Concat(values).Count(t => Score.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain).Concat(values).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain).Concat(values).Count(t => r.Score.Contains(t)) > 0).Select(r => r.Id)),
                         ("Select(Plain).Union(values).Count(t => Bands.Contains(t)) > 0",
                          context.Rows.Where(r => context.Rows.Select(x => x.Plain).Union(values).Count(t => r.Bands.Contains(t)) > 0).Select(r => r.Id),
                          () => loaded.Where(r => loaded.Select(x => x.Plain).Union(values).Count(t => r.Bands.Contains(t)) > 0).Select(r => r.Id)),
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
    /// <remarks>
    /// With the server version unset and with <c>SetPostgresVersion(16, 0)</c>: the provider writes the setter as
    /// <c>jsonb_set</c>, as <c>jsonb_set_lax</c>, or with <c>COALESCE(…, 'null'::jsonb)</c> around the value, by its
    /// own version and that setting (#303).
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExecuteUpdate_ThatWouldPutAValueThatIsNotFiniteIntoAJsonDocument_Fails_AndEveryRowStillLoads(bool serverVersionSet)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_json");
        DocumentRow[] seeded =
        [
            Document(1, double.NaN), Document(2, double.PositiveInfinity), Document(3, double.NegativeInfinity), Document(4, 2.5), Document(5, -7)
        ];
        await using (var seed = new DocumentContext(connectionString, serverVersionSet))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(seeded);
            await seed.SaveChangesAsync();
        }

        await using var context = new DocumentContext(connectionString, serverVersionSet);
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

        await using var reread = new DocumentContext(connectionString, serverVersionSet);
        var loaded = await reread.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.AreEqual(5, loaded.Count, "the rows no longer load");
        foreach (var (row, before) in loaded.Zip(seeded))
        {
            var written = row.Id > 3;
            Assert.AreEqual(written ? Float64Range.CreateUnboundedStart(before.Plain, true) : before.Doc.Score, row.Doc.Score, $"row {row.Id}: Doc.Score");
            Assert.AreEqual(written ? before.Bands.Union(Float64Range.CreateUnboundedEnd(before.Plain)) : before.Doc.Bands, row.Doc.Bands, $"row {row.Id}: Doc.Bands");
        }
    }

    /// <summary>
    /// A wrapper arity's element holds a <c>NaN</c> behind its own type, so the operand is not a <c>double</c> or a
    /// <c>float</c> in the query. It is tested all the same where it takes a column's mapping instead of the set's.
    /// </summary>
    [TestMethod]
    public async Task AWrappedValueThatIsNotFinite_Fails_AndANumberAnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_wrapped");
        await using var context = new WrappedContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        for (var i = 1; i <= 3; i++)
            context.Rows.Add(new WrappedRow
            {
                Id      = i,
                Level   = new(i),
                Light   = new(i),
                Levels  = Float64Set<Measure<double>>.From(new(1), new(i)),
                Lights  = Float32Set<Measure<float>>.From(new(1), new(i))
            });
        await context.SaveChangesAsync();
        var loaded = await context.Rows.AsNoTracking().ToListAsync();

        foreach (var value in NotFinite.Append(1.5).Append(3))
        {
            var (p, pf) = (new Measure<double>(value), new Measure<float>((float)value));

            foreach (var (name, where) in new (string, Expression<Func<WrappedRow, bool>>)[]
                     {
                         ("Levels.Contains(Id > 0 ? @p : Level)", r => r.Levels.Contains(r.Id > 0 ? p : r.Level)),
                         ("Lights.Contains(Id > 0 ? @pf : Light)", r => r.Lights.Contains(r.Id > 0 ? pf : r.Light)),
                         ("new[] { @p, Level }.Count(v => Levels.Contains(v)) > 1", r => new[] { p, r.Level }.Count(v => r.Levels.Contains(v)) > 1),
                         ("new[] { @pf, Light }.Count(v => Lights.Contains(v)) > 1", r => new[] { pf, r.Light }.Count(v => r.Lights.Contains(v)) > 1),
                         ("Levels.Add(Id > 0 ? @p : Level).Count > 2", r => r.Levels.Add(r.Id > 0 ? p : r.Level).Count > 2)
                     })
            {
                var what   = $"{name}, value {value}";
                var server = context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id);
                if (double.IsFinite(value))
                {
                    CollectionAssert.AreEqual(loaded.Where(where.Compile()).Select(r => r.Id).Order().ToList(), await server.ToListAsync(), what);
                    continue;
                }

                Assert.ThrowsExactly<ArgumentException>(() => loaded.Where(where.Compile()).ToList(), $"{what}: memory");
                var error = await Assert.ThrowsAsync<PostgresException>(() => server.ToListAsync(), $"{what}: ran");
                StringAssert.Contains(error.MessageText, "operands are finite numbers only; got", what);
            }
        }
    }

    /// <summary>
    /// A mapped table's column that reaches the operator over a detour is still what the table stores: it is not
    /// tested, and a <c>NaN</c> another tool wrote answers in PostgreSQL's order. The detours are a TPC hierarchy,
    /// whose union EF Core wraps in a select of the same alias, an outer join, and set operations.
    /// </summary>
    [TestMethod]
    public async Task AStoredColumnOverADetour_IsNotTested_AndAComputedOneIs()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_detours");
        await using var context = new HierarchyContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        context.AddRange(
            new FirstGauge { Id = 1, Score = Float64Range.CreateUnboundedEnd(0), Plain = 1 },
            new SecondGauge { Id = 2, Score = Float64Range.CreateFinite(0, 10), Plain = 2 },
            new ThirdGauge { Id = 3, Score = Float64Range.CreateFinite(0, 10), Plain = 30 });
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlRawAsync("""UPDATE "FirstGauge" SET "Plain" = 'NaN'""");

        var (gauges, nan) = (context.Gauges, double.NaN);
        foreach (var (name, query, expected) in new (string, IQueryable<int>, string)[]
                 {
                     ("a TPC hierarchy", gauges.Where(g => g.Score.Contains(g.Plain)).Select(g => g.Id), "1,2"),
                     ("an outer join", from g in gauges
                                       join o in gauges on g.Id equals o.Id into others
                                       from o in others.DefaultIfEmpty()
                                       where g.Score.Contains(o.Plain)
                                       select g.Id, "1,2"),
                     ("an outer join of one table", from g in gauges
                                                    join o in context.Firsts on g.Id equals o.Id into others
                                                    from o in others.DefaultIfEmpty()
                                                    where g.Score.Contains(o.Plain)
                                                    select g.Id, "1"),
                     ("three arms", gauges.Where(g => context.Firsts.Select(x => x.Plain).Concat(context.Firsts.Select(x => x.Plain)).Concat(context.Firsts.Select(x => x.Plain))
                                                             .Count(v => g.Score.Contains(v)) == 3).Select(g => g.Id), "1")
                 })
        {
            Assert.IsFalse(query.ToQueryString().Contains("finite numbers only", StringComparison.Ordinal), $"{name}: {query.ToQueryString()}");
            Assert.AreEqual(expected, string.Join(",", (await query.ToListAsync()).Order()), name);
        }

        foreach (var (name, query) in new (string, IQueryable<int>)[]
                 {
                     ("a TPC hierarchy", gauges.Where(g => g.Score.Contains(g.Plain + nan)).Select(g => g.Id)),
                     ("a TPC hierarchy in a computed arm",
                      gauges.Where(g => gauges.Select(x => x.Plain).Concat(gauges.Select(x => x.Plain + nan)).Count(v => g.Score.Contains(v)) > 0).Select(g => g.Id))
                 })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => query.ToListAsync(), $"{name}: ran");
            StringAssert.Contains(error.MessageText, "operands are finite numbers only; got", name);
        }
    }

    /// <summary>
    /// A float range, set or element stored through a value converter is held in SQL as its store type. The tests
    /// chose by the CLR type and applied <c>abs</c>, <c>lower</c> or <c>&amp;&amp;</c> to text, so finite data failed
    /// with <c>42883</c> (#850). A text store type is now cast to the float before it is tested, a range or set held
    /// as text is not a float range or set in SQL and is written as it is, and a converter to a number or to the
    /// family's own store type stays tested.
    /// </summary>
    [TestMethod]
    public async Task AValueStoredThroughAConverter_IsTestedByItsStoreType()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_converted");
        ConvertedRow[] seeded = [Converted(1, 0.5, 2), Converted(2, 1, 3), Converted(3, 2, 9)];
        await using (var seed = new ConvertedContext(connectionString))
        {
            await seed.Database.ExecuteSqlRawAsync("CREATE DOMAIN my_float AS double precision");
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(seeded);
            await seed.SaveChangesAsync();
        }

        await using var context = new ConvertedContext(connectionString);
        var next = Float64Range.CreateFinite(-1, 1);

        // Finite data: every statement runs and answers or writes what memory does.
        foreach (var (name, where) in new (string, Expression<Func<ConvertedRow, bool>>)[]
                 {
                     ("Weights.Contains(Id > 1 ? Level : Fallback), text", r => r.Weights.Contains(r.Id > 1 ? r.Level : r.Fallback)),
                     ("Score.Contains(Id > 1 ? Level : Fallback), text", r => r.Score.Contains(r.Id > 1 ? r.Level : r.Fallback)),
                     ("Weights.Contains(Id > 1 ? Amount : Spare), numeric", r => r.Weights.Contains(r.Id > 1 ? r.Amount : r.Spare)),
                     ("Score.Contains(Id > 1 ? Amount : Spare), numeric", r => r.Score.Contains(r.Id > 1 ? r.Amount : r.Spare)),
                     ("Score.Contains(AsFloat + 0), float", r => r.Score.Contains(r.AsFloat + 0)),
                     ("Score.Contains(AsFloat53 + 0), float(53)", r => r.Score.Contains(r.AsFloat53 + 0)),
                     ("Score.Contains(AsDomain + 0), a domain", r => r.Score.Contains(r.AsDomain + 0)),
                     ("Score.Contains(Id > 0 ? AsFloat : AsDomain), float first", r => r.Score.Contains(r.Id > 0 ? r.AsFloat : r.AsDomain))
                 })
        {
            var expected = string.Join(",", seeded.Where(where.Compile()).Select(r => r.Id));
            Assert.AreEqual(expected, string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()), name);
        }

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            Assert.AreEqual(3, await context.Rows.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Final, r => r.Draft)
                .SetProperty(r => r.FinalSet, r => r.DraftSet)
                .SetProperty(r => r.Kept, r => r.Other)), "Final = Draft, FinalSet = DraftSet, Kept = Other");
            var copied = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            Assert.AreEqual(3, await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Final, r => r.Id == 1 ? next : r.Draft)), "Final = Id == 1 ? @next : Draft");
            foreach (var row in copied)
            {
                var before = seeded.Single(r => r.Id == row.Id);
                Assert.AreEqual(before.Draft, row.Final, $"{row.Id}: Final");
                Assert.AreEqual(before.DraftSet, row.FinalSet, $"{row.Id}: FinalSet");
                Assert.AreEqual(before.Other, row.Kept, $"{row.Id}: Kept");
            }

            foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
            {
                var before = seeded.Single(r => r.Id == row.Id);
                Assert.AreEqual(row.Id == 1 ? next : before.Draft, row.Final, $"{row.Id}: Final");
            }

            await transaction.RollbackAsync();
        }

        // A NaN another tool stored: an element held as text or as a number is tested where the query computes it,
        // and a range copied between columns held as the range type is tested where ExecuteUpdate writes it.
#pragma warning disable EF1002 // Literals, never input.
        await context.Database.ExecuteSqlRawAsync(
            """UPDATE "Rows" SET "Level" = 'NaN', "Amount" = 'NaN', "AsFloat" = 'NaN', "AsFloat53" = 'NaN', "AsDomain" = 'NaN', "Other" = float8range('-Infinity', 'NaN', '[]') WHERE "Id" = 3""");
#pragma warning restore EF1002
        foreach (var (name, statement) in new (string, Func<Task>)[]
                 {
                     ("Weights.Contains(Id > 1 ? Level : Fallback), text", () => context.Rows.Where(r => r.Weights.Contains(r.Id > 1 ? r.Level : r.Fallback)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(Id > 1 ? Level : Fallback), text", () => context.Rows.Where(r => r.Score.Contains(r.Id > 1 ? r.Level : r.Fallback)).Select(r => r.Id).ToListAsync()),
                     ("Weights.Contains(Id > 1 ? Amount : Spare), numeric", () => context.Rows.Where(r => r.Weights.Contains(r.Id > 1 ? r.Amount : r.Spare)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(Id > 1 ? Amount : Spare), numeric", () => context.Rows.Where(r => r.Score.Contains(r.Id > 1 ? r.Amount : r.Spare)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(AsFloat + 0), float", () => context.Rows.Where(r => r.Score.Contains(r.AsFloat + 0)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(AsFloat53 + 0), float(53)", () => context.Rows.Where(r => r.Score.Contains(r.AsFloat53 + 0)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(AsDomain + 0), a domain", () => context.Rows.Where(r => r.Score.Contains(r.AsDomain + 0)).Select(r => r.Id).ToListAsync()),
                     ("Score.Contains(Id > 0 ? AsFloat : AsDomain), float first", () => context.Rows.Where(r => r.Score.Contains(r.Id > 0 ? r.AsFloat : r.AsDomain)).Select(r => r.Id).ToListAsync()),
                     ("ExecuteDelete where Score.Contains(AsFloat + 0)", () => context.Rows.Where(r => r.Score.Contains(r.AsFloat + 0)).ExecuteDeleteAsync()),
                     ("Kept = Other, a converter to float8range", () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Kept, r => r.Other)))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(statement, $"{name}: ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "finite numbers only", name);
        }
    }

    private static ConvertedRow Converted(int id, double level, double amount) => new()
    {
        Id       = id,
        Score    = Float64Range.CreateFinite(0, 2),
        Weights  = Float64Set.From([0.5, 1.0, 9.0]),
        Draft    = Float64Range.CreateFinite(id, id + 1),
        Final    = Float64Range.Empty,
        DraftSet = Float64Set.From([id, 7.0]),
        FinalSet = Float64Set.Empty,
        Other    = Float64Range.CreateUnboundedEnd(id),
        Kept     = Float64Range.Empty,
        Level    = level,
        Fallback = level + 0.5,
        Amount   = amount,
        Spare    = 1,
        AsFloat   = level,
        AsFloat53 = level,
        AsDomain  = level
    };

    public sealed class ConvertedRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        /// <summary>Stored as text.</summary>
        public Float64Range Draft { get; set; } = Float64Range.Empty;

        /// <summary>Stored as text.</summary>
        public Float64Range Final { get; set; } = Float64Range.Empty;

        /// <summary>Stored as text.</summary>
        public Float64Set DraftSet { get; set; } = Float64Set.Empty;

        /// <summary>Stored as text.</summary>
        public Float64Set FinalSet { get; set; } = Float64Set.Empty;

        /// <summary>Stored as <c>float8range</c> through a converter of its own.</summary>
        public Float64Range Other { get; set; } = Float64Range.Empty;

        /// <summary>Stored as <c>float8range</c> through a converter of its own.</summary>
        public Float64Range Kept { get; set; } = Float64Range.Empty;

        /// <summary>Stored as text.</summary>
        public double Level { get; set; }

        /// <summary>Stored as text.</summary>
        public double Fallback { get; set; }

        /// <summary>Stored as <c>numeric</c>.</summary>
        public double Amount { get; set; }

        /// <summary>Stored as <c>numeric</c>.</summary>
        public double Spare { get; set; }

        /// <summary>Declared <c>float</c>, which Npgsql keeps as the store type's name.</summary>
        public double AsFloat { get; set; }

        /// <summary>Declared <c>float(53)</c>.</summary>
        public double AsFloat53 { get; set; }

        /// <summary>Declared as a domain over <c>double precision</c>.</summary>
        public double AsDomain { get; set; }
    }

    private sealed class ConvertedContext(string connectionString) : DbContext
    {
        public DbSet<ConvertedRow> Rows => Set<ConvertedRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var rows = modelBuilder.Entity<ConvertedRow>();
            rows.ToTable("Rows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            foreach (var range in new Expression<Func<ConvertedRow, Float64Range>>[] { r => r.Draft, r => r.Final })
                rows.Property(range).HasConversion(v => v.ToString(), v => Float64Range.Parse(v, null));
            foreach (var set in new Expression<Func<ConvertedRow, Float64Set>>[] { r => r.DraftSet, r => r.FinalSet })
                rows.Property(set).HasConversion(v => v.ToString(), v => Float64Set.Parse(v, null));
            foreach (var range in new Expression<Func<ConvertedRow, Float64Range>>[] { r => r.Other, r => r.Kept })
                rows.Property(range).HasConversion(v => v, v => v).HasColumnType("float8range");
            rows.Property(r => r.Level).HasConversion<string>();
            rows.Property(r => r.Fallback).HasConversion<string>();
            rows.Property(r => r.Amount).HasConversion<decimal>();
            rows.Property(r => r.Spare).HasConversion<decimal>();
            rows.Property(r => r.AsFloat).HasColumnType("float");
            rows.Property(r => r.AsFloat53).HasColumnType("float(53)");
            rows.Property(r => r.AsDomain).HasColumnType("my_float");
        }
    }

    /// <summary>
    /// What a mapped table stores answers in PostgreSQL's order wherever it reaches the operator from (#853): a
    /// property only one type of a TPC hierarchy has, whose union EF Core fills with <c>NULL AS "Weight"</c> for the
    /// others; a set operation with a NULL or finite constant arm; an element of a <c>double precision[]</c> column;
    /// and a column of an entity mapped to a table-valued function. A list the query builds, and an arm that adds a
    /// <c>NaN</c>, stay tested.
    /// </summary>
    [TestMethod]
    public async Task AStoredValueFromAnyMappedSource_Answers_AndAListTheQueryBuildsIsTested()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_stored_sources");
        await using var context = new StoredContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        context.AddRange(
            new Dog { Id = 1, Score = Float64Range.CreateUnboundedEnd(0), Weight = 1 },
            new Dog { Id = 2, Score = Float64Range.CreateFinite(0, 10), Weight = 5 },
            new Dog { Id = 3, Score = Float64Range.CreateFinite(0, 10), Weight = 2 },
            new Cat { Id = 4, Score = Float64Range.CreateUnboundedEnd(0), Lives = 9 });
        context.Readings.AddRange(
            new StoredReading { Id = 1, Score = Float64Range.CreateUnboundedEnd(0), Plain = 1, Values = [1, 2] },
            new StoredReading { Id = 2, Score = Float64Range.CreateFinite(0, 10), Plain = 5, Values = [5, 1] },
            new StoredReading { Id = 3, Score = Float64Range.CreateFinite(0, 10), Plain = 2, Values = [20] });
        await context.SaveChangesAsync();
        // Another tool stored a NaN: in a dog's weight, in two plain columns and in two arrays.
        await context.Database.ExecuteSqlRawAsync(
            """
            UPDATE "Dogs" SET "Weight" = 'NaN' WHERE "Id" IN (1, 3);
            UPDATE "Readings" SET "Plain" = 'NaN' WHERE "Id" IN (1, 3);
            UPDATE "Readings" SET "Values" = ARRAY['NaN', 1]::double precision[] WHERE "Id" = 1;
            UPDATE "Readings" SET "Values" = ARRAY[5, 'NaN']::double precision[] WHERE "Id" = 2;
            CREATE FUNCTION readings_from(first integer) RETURNS SETOF "Readings" LANGUAGE sql STABLE AS $$ SELECT * FROM "Readings" WHERE "Id" >= first $$;
            CREATE FUNCTION readings_times_nan() RETURNS TABLE ("Id" integer, "Plain" double precision, "Score" float8range, "Values" double precision[])
                LANGUAGE sql STABLE AS $$ SELECT r."Id", r."Plain" * 'NaN'::float8, r."Score", r."Values" FROM "Readings" AS r $$;
            """);

        var (animals, readings, nan) = (context.Animals, context.Readings, double.NaN);
        double[] values = [nan, 1];
        // [0,) holds NaN in PostgreSQL's order and [0,10] does not.
        foreach (var (name, query, expected) in new (string, IQueryable<int>, string)[]
                 {
                     ("a property only Dog has", animals.Where(a => a is Dog && a.Score.Contains(((Dog)a).Weight)).Select(a => a.Id), "1,2"),
                     ("a property only Dog has, through OfType", animals.OfType<Dog>().Where(d => d.Score.Contains(d.Weight)).Select(d => d.Id), "1,2"),
                     ("Concat with a NULL arm",
                      animals.Where(a => context.Dogs.Select(d => (double?)d.Weight).Concat(context.Cats.Select(c => (double?)null))
                                                .Count(w => a.Score.Contains(w!.Value)) == 1).Select(a => a.Id), "2,3"),
                     ("Concat with a finite constant arm",
                      animals.Where(a => context.Dogs.Select(d => d.Weight).Concat(context.Cats.Select(c => 20.0))
                                                .Count(w => a.Score.Contains(w)) > 0).Select(a => a.Id), "1,2,3,4"),
                     ("Score.Contains(Values[0])", readings.Where(r => r.Score.Contains(r.Values[0])).Select(r => r.Id), "1,2"),
                     ("Values.Any(v => Score.Contains(v))", readings.Where(r => r.Values.Any(v => r.Score.Contains(v))).Select(r => r.Id), "1,2"),
                     ("Values.Count(v => Score.Contains(v)) == 2", readings.Where(r => r.Values.Count(v => r.Score.Contains(v)) == 2).Select(r => r.Id), "1"),
                     ("a table-valued function", context.ReadingsFrom(1).Where(r => r.Score.Contains(r.Plain)).Select(r => r.Id), "1,2"),
                     ("a table-valued function, an array element", context.ReadingsFrom(1).Where(r => r.Score.Contains(r.Values[0])).Select(r => r.Id), "1,2"),
                     // An index that asks a float question itself (#1018): the element is still passed as it is stored.
                     ("Score.Contains(Values[a question ? 0 : 1])", readings.Where(r => r.Score.Contains(r.Values[r.Score.Contains(r.Plain) ? 0 : 1])).Select(r => r.Id), "1,2"),
                     // EF Core forgets the function's mapping where it rewrote the argument (#1048).
                     ("a table-valued function, a rewritten argument",
                      readings.Where(r => context.ReadingsFrom(readings.Where(o => o.Id == r.Id).Select(o => (int?)o.Id).FirstOrDefault() ?? 9).Any(f => f.Id == r.Id && r.Score.Contains(f.Plain))).Select(r => r.Id), "1,2"),
                     // Its columns are taken for stored values: one it computes answers in PostgreSQL's order too.
                     ("a table-valued function that computes the NaN", context.ReadingsTimesNan().Where(r => r.Score.Contains(r.Plain)).Select(r => r.Id), "1")
                 })
        {
            Assert.IsFalse(query.ToQueryString().Contains("finite numbers only", StringComparison.Ordinal), $"{name}: {query.ToQueryString()}");
            Assert.AreEqual(expected, string.Join(",", (await query.ToListAsync()).Order()), name);
        }

        foreach (var (name, query) in new (string, IQueryable<int>)[]
                 {
                     ("new[] { Plain }.Any(v => Score.Contains(v))", readings.Where(r => new[] { r.Plain }.Any(v => r.Score.Contains(v))).Select(r => r.Id)),
                     ("@values.Any(v => Score.Contains(v))", readings.Where(r => values.Any(v => r.Score.Contains(v))).Select(r => r.Id)),
                     ("Score.Contains(@values[Id % 2])", readings.Where(r => r.Score.Contains(values[r.Id % 2])).Select(r => r.Id)),
                     ("Score.Contains(Values[0] + 0)", readings.Where(r => r.Score.Contains(r.Values[0] + 0)).Select(r => r.Id)),
                     ("Values.Skip(0).Any(v => Score.Contains(v)), a slice", readings.Where(r => r.Values.Skip(0).Any(v => r.Score.Contains(v))).Select(r => r.Id)),
                     ("Score.Contains(a value a subquery picks)",
                      readings.Where(r => r.Score.Contains(readings.OrderBy(o => o.Id).Select(o => o.Values[0]).First())).Select(r => r.Id)),
                     ("Concat with a NaN arm",
                      animals.Where(a => context.Dogs.Select(d => d.Weight).Concat(context.Cats.Select(c => double.NaN))
                                                .Count(w => a.Score.Contains(w)) > 0).Select(a => a.Id)),
                     ("Concat with an arm computed from a Dog property",
                      animals.Where(a => context.Dogs.Select(d => d.Weight).Concat(context.Dogs.Select(d => d.Weight + nan))
                                                .Count(w => a.Score.Contains(w)) > 0).Select(a => a.Id))
                 })
        {
            // In SQL where the list is built in the query; a captured list is refused when it is bound.
            var error = await Assert.ThrowsAsync<Exception>(() => query.ToListAsync(), $"{name}: ran");
            StringAssert.Contains(Root(error).Message, "operands are finite numbers only; got", name);
        }
    }

    public abstract class Animal
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;
    }

    public sealed class Dog : Animal
    {
        public double Weight { get; set; }
    }

    public sealed class Cat : Animal
    {
        public int Lives { get; set; }
    }

    public sealed class StoredReading
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public double Plain { get; set; }

        public double[] Values { get; set; } = [];
    }

    private sealed class StoredContext(string connectionString) : DbContext
    {
        public DbSet<Animal> Animals => Set<Animal>();

        public IQueryable<Dog> Dogs => Set<Dog>();

        public IQueryable<Cat> Cats => Set<Cat>();

        public DbSet<StoredReading> Readings => Set<StoredReading>();

        public IQueryable<StoredReading> ReadingsFrom(int first) => FromExpression(() => ReadingsFrom(first));

        public IQueryable<StoredReading> ReadingsTimesNan() => FromExpression(() => ReadingsTimesNan());

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Animal>().UseTpcMappingStrategy().Property(a => a.Id).ValueGeneratedNever();
            modelBuilder.Entity<Dog>().ToTable("Dogs");
            modelBuilder.Entity<Cat>().ToTable("Cats");
            modelBuilder.Entity<StoredReading>().ToTable("Readings").Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.HasDbFunction(typeof(StoredContext).GetMethod(nameof(ReadingsFrom))!).HasName("readings_from");
            modelBuilder.HasDbFunction(typeof(StoredContext).GetMethod(nameof(ReadingsTimesNan))!).HasName("readings_times_nan");
        }
    }

    /// <summary>
    /// A type of the consumer's own that a value converter stores as a float range or set is one in SQL, so a value
    /// <c>ExecuteUpdate</c> writes into it is tested as such. The lookup went by the CLR type only and missed it: a
    /// <c>NaN</c> another tool stored was copied, and the row no longer loaded (#867).
    /// </summary>
    [TestMethod]
    public async Task AConsumersTypeStoredAsAFloatRangeOrSet_IsTestedWhereExecuteUpdateWritesIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_custom_types");
        await using (var seed = new CustomContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            for (var id = 1; id <= 3; id++)
                seed.Holders.Add(new Holder
                {
                    Id = id, Custom = new Interval(id, id + 1), Copy = new Interval(0, 1), Bag = new Bag([id, 9]), BagCopy = new Bag([0]),
                    Npg = new Interval(id, id + 1), NpgCopy = new Interval(0, 1)
                });
            await seed.SaveChangesAsync();
        }

        await using var context = new CustomContext(connectionString);
        // Finite data: the copies are written as memory writes them.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            Assert.AreEqual(3, await context.Holders.ExecuteUpdateAsync(s => s.SetProperty(h => h.Copy, h => h.Custom).SetProperty(h => h.BagCopy, h => h.Bag)));
            foreach (var holder in await context.Holders.AsNoTracking().OrderBy(h => h.Id).ToListAsync())
            {
                Assert.AreEqual(new Interval(holder.Id, holder.Id + 1), holder.Copy, $"{holder.Id}: Copy");
                CollectionAssert.AreEqual(new double[] { holder.Id, 9 }, holder.BagCopy.Values, $"{holder.Id}: BagCopy");
            }

            await transaction.RollbackAsync();
        }

        // Another tool stored a NaN in row 2: copying it into row 1 raises, and every row still loads.
#pragma warning disable EF1002 // Literals, never input.
        await context.Database.ExecuteSqlRawAsync(
            """UPDATE "Holders" SET "Custom" = float8range(0, 'NaN', '[]'), "Bag" = ARRAY[1, 'NaN']::double precision[], "Npg" = float8range(0, 'NaN', '[]') WHERE "Id" = 2""");
#pragma warning restore EF1002
        var one = context.Holders.Where(h => h.Id == 1);
        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Copy = row 2's Custom", () => one.ExecuteUpdateAsync(s => s.SetProperty(h => h.Copy, h => context.Holders.Where(o => o.Id == 2).Select(o => o.Custom).First()))),
                     ("BagCopy = row 2's Bag", () => one.ExecuteUpdateAsync(s => s.SetProperty(h => h.BagCopy, h => context.Holders.Where(o => o.Id == 2).Select(o => o.Bag).First())))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "finite numbers only", name);
        }

        // A type converted straight to Npgsql's NpgsqlRange<double> never passes through a Float64Range and loads a
        // NaN: its copy is written, as before #867, and the row loads (#883).
        Assert.AreEqual(1, await one.ExecuteUpdateAsync(s => s.SetProperty(h => h.NpgCopy, h => context.Holders.Where(o => o.Id == 2).Select(o => o.Npg).First())),
                        "NpgCopy = row 2's Npg");

        await using var reread = new CustomContext(connectionString);
        var first = await reread.Holders.AsNoTracking().SingleAsync(h => h.Id == 1);
        Assert.AreEqual(new Interval(0, 1), first.Copy, "row 1 changed");
        CollectionAssert.AreEqual(new double[] { 0 }, first.BagCopy.Values, "row 1 changed");
        Assert.AreEqual(0, first.NpgCopy.From, "NpgCopy");
        Assert.IsTrue(double.IsNaN(first.NpgCopy.To), $"NpgCopy holds {first.NpgCopy}");
    }

    public sealed record Interval(double From, double To);

    public sealed class Bag(double[] values)
    {
        public double[] Values { get; } = values;
    }

    public sealed class Holder
    {
        public int Id { get; set; }

        public Interval Custom { get; set; } = new(0, 1);

        public Interval Copy { get; set; } = new(0, 1);

        public Bag Bag { get; set; } = new([]);

        public Bag BagCopy { get; set; } = new([]);

        /// <summary>Converted to Npgsql's <c>NpgsqlRange&lt;double&gt;</c>, not to a <c>Float64Range</c>.</summary>
        public Interval Npg { get; set; } = new(0, 1);

        public Interval NpgCopy { get; set; } = new(0, 1);
    }

    private sealed class CustomContext(string connectionString) : DbContext
    {
        public DbSet<Holder> Holders => Set<Holder>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var holders = modelBuilder.Entity<Holder>();
            holders.ToTable("Holders");
            holders.Property(h => h.Id).ValueGeneratedNever();
            foreach (var interval in new Expression<Func<Holder, Interval>>[] { h => h.Custom, h => h.Copy })
                holders.Property(interval)
                       .HasConversion(
                           v => Float64Range.CreateFinite(v.From, v.To),
                           v => new Interval(((Float64Range.Finite)v).Start, ((Float64Range.Finite)v).End))
                       .HasColumnType("float8range");
            foreach (var bag in new Expression<Func<Holder, Bag>>[] { h => h.Bag, h => h.BagCopy })
                holders.Property(bag)
                       .HasConversion(v => Float64Set.From(v.Values), v => new Bag(v.Values.ToArray()))
                       .HasColumnType("double precision[]");
            foreach (var npg in new Expression<Func<Holder, Interval>>[] { h => h.Npg, h => h.NpgCopy })
                holders.Property(npg)
                       .HasConversion(
                           v => new NpgsqlTypes.NpgsqlRange<double>(v.From, true, v.To, false),
                           v => new Interval(v.LowerBound, v.UpperBound))
                       .HasColumnType("float8range");
        }
    }

    /// <summary>
    /// A setter that copies a whole JSON document, or a complex collection inside one, holding a float range or set:
    /// EF Core writes the column or the element as it is, and a <c>NaN</c> another tool stored in an item or a property
    /// was copied into a row that no longer loads (#920). Every case ends with a row that loads; a string property that
    /// spells NaN or Infinity is not a float and is copied.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAWholeDocumentOrCollectionHoldingANaN_Fails_AndEveryRowStillLoads()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_json_document_copy");
        await using (var seed = new JsonCopyContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            for (var id = 1; id <= 3; id++) seed.Rows.Add(JsonCopy(id));
            await seed.SaveChangesAsync();
        }

        await using var context = new JsonCopyContext(connectionString);
        var third = context.Rows.Join(context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new JsonCopyPair { R = r, O = o }).Where(x => x.R.Id == 3);

        // Finite documents: both copies are written, the note that spells NaN and Infinity with them.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            Assert.AreEqual(1, await third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), "Doc.Items");
            Assert.AreEqual(1, await third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)), "Doc");
            var row = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
            Assert.AreEqual(JsonCopy(1).Doc.Range, row.Doc.Range, "Doc.Range");
            Assert.AreEqual(JsonCopy(1).Doc.Items[0].Range, row.Doc.Items[0].Range, "Doc.Items[0].Range");
            Assert.AreEqual(JsonCopy(1).Doc.Note, row.Doc.Note, "Doc.Note");
            await transaction.RollbackAsync();
        }

        foreach (var (item, set) in new[] { ("[0,NaN]", "{1,NaN}"), ("[-Infinity,0]", "{1,Infinity}") })
        {
            await context.Database.ExecuteSqlAsync(
                $$"""UPDATE "JsonCopyRows" SET "Doc" = jsonb_set(jsonb_set("Doc", '{Items,0,Range}', to_jsonb({{item}}::text)), '{Set}', to_jsonb({{set}}::text)) WHERE "Id" = 1""");
            foreach (var (name, update) in new (string, Func<Task<int>>)[]
                     {
                         ("Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items))),
                         ("Doc = other.Doc", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)))
                     })
            {
                var what   = $"{name}, {item}";
                var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{what}: the statement ran");
                Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, what);
                StringAssert.Contains(raised.MessageText, "finite numbers only", what);
            }

            await using var reread = new JsonCopyContext(connectionString);
            var row = await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
            Assert.AreEqual(JsonCopy(3).Doc.Items[0].Range, row.Doc.Items[0].Range, $"{item}: row 3 changed");
        }
    }

    /// <summary>
    /// A setter that copies a float range, range set or set from one JSON property into another is written by EF Core
    /// as the other document's element, <c>jsonb_set(r."Doc", '{Range}', o."Doc" -&gt; 'Range')</c>. The test went
    /// around a value handed to <c>to_jsonb</c> only, so a <c>NaN</c> another tool stored in a document was copied, and
    /// the row no longer loaded (#880). Every case ends with a row that loads.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAJsonPropertyHoldingANaN_Fails_AndEveryRowStillLoads()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_json_copy");
        await using (var seed = new JsonCopyContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            for (var id = 1; id <= 3; id++) seed.Rows.Add(JsonCopy(id));
            await seed.SaveChangesAsync();
        }

        await using var context = new JsonCopyContext(connectionString);
        var pairs = context.Rows.Join(context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new JsonCopyPair { R = r, O = o });

        // Finite documents: every copy is written as memory has it.
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            Assert.AreEqual(3, await pairs.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range)
                .SetProperty(x => x.R.Doc.Bands, x => x.O.Doc.Bands)
                .SetProperty(x => x.R.Doc.Set, x => x.O.Doc.Set)));
            foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
            {
                var from = JsonCopy(row.Id % 3 + 1).Doc;
                Assert.AreEqual(from.Range, row.Doc.Range, $"row {row.Id}: Doc.Range");
                Assert.AreEqual(from.Bands, row.Doc.Bands, $"row {row.Id}: Doc.Bands");
                Assert.AreEqual(from.Set, row.Doc.Set, $"row {row.Id}: Doc.Set");
            }

            await transaction.RollbackAsync();
        }

        // Another tool stored a NaN, then an infinity, in row 1's document; row 3 copies from row 1.
        // Text that overflows, 1E+400, does not load either. A copy into a JSON property refuses it as a NaN, with the
        // same message as a whole document's copy (#972); a copy into a range column fails as the column's own cast does.
        foreach (var (range, bands, set) in new[] { ("[0,NaN]", "{[0,1],[2,NaN]}", "{1,NaN}"), ("[-Infinity,0]", "{(,0],[1,Infinity]}", "{1,Infinity}"), ("[0,1E+400]", "{[0,1],[2,1E+400]}", "{1,1E+400}") })
        {
            await context.Database.ExecuteSqlAsync(
                $$"""UPDATE "JsonCopyRows" SET "Doc" = jsonb_set(jsonb_set(jsonb_set("Doc", '{Range}', to_jsonb({{range}}::text)), '{Bands}', to_jsonb({{bands}}::text)), '{Set}', to_jsonb({{set}}::text)) WHERE "Id" = 1""");
            var third = pairs.Where(x => x.R.Id == 3);
            foreach (var (name, update) in new (string, Func<Task<int>>)[]
                     {
                         ("Doc.Range = other.Doc.Range", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range))),
                         ("Doc.Bands = other.Doc.Bands", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Bands, x => x.O.Doc.Bands))),
                         ("Doc.Set = other.Doc.Set", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Set, x => x.O.Doc.Set))),
                         ("RangeOwn = other.Doc.Range", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.RangeOwn, x => x.O.Doc.Range)))
                     })
            {
                var what = $"{name}, {range}";
                var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{what}: the statement ran");
                if (range.Contains("E+400", StringComparison.Ordinal) && name.StartsWith("RangeOwn", StringComparison.Ordinal))
                {
                    Assert.AreEqual(PostgresErrorCodes.NumericValueOutOfRange, raised.SqlState, what);
                    continue;
                }

                Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, what);
                StringAssert.Contains(raised.MessageText, "finite numbers only", what);
            }

            await using var reread = new JsonCopyContext(connectionString);
            Assert.AreEqual(JsonCopy(3).Doc.Range, (await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == 3)).Doc.Range, $"{range}: row 3 changed");
        }
    }

    private static JsonCopyRow JsonCopy(int id) => new()
    {
        Id       = id,
        RangeOwn = Float64Range.CreateFinite(0, 1),
        Doc      = new JsonCopyDoc
        {
            Range = Float64Range.CreateFinite(id, id + 1, true, true),
            Bands = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(id, id + 1)]),
            Set   = Float64Set.From([id, 7.0]),
            Items = [new JsonCopyItem { Range = Float64Range.CreateFinite(id, id + 1, true, true) }],
            Note  = $"[NaN, Infinity] are words in row {id}"
        }
    };

    public sealed class JsonCopyRow
    {
        public int Id { get; set; }

        public Float64Range RangeOwn { get; set; } = Float64Range.Empty;

        public JsonCopyDoc Doc { get; set; } = new();
    }

    public sealed class JsonCopyDoc
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

        public Float64Set Set { get; set; } = Float64Set.Empty;

        public List<JsonCopyItem> Items { get; set; } = [];

        /// <summary>A string, which may spell NaN or Infinity and is no float.</summary>
        public string Note { get; set; } = "";
    }

    public sealed class JsonCopyItem
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;
    }

    public sealed class JsonCopyPair
    {
        public JsonCopyRow R { get; set; } = null!;

        public JsonCopyRow O { get; set; } = null!;
    }

    private sealed class JsonCopyContext(string connectionString) : DbContext
    {
        public DbSet<JsonCopyRow> Rows => Set<JsonCopyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var rows = modelBuilder.Entity<JsonCopyRow>();
            rows.ToTable("JsonCopyRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => doc.ToJson());
        }
    }

    /// <summary>A wrapper over a float that does not check its value, as a consumer's may not.</summary>
    public readonly record struct Measure<T>(T Value) : IComparable<Measure<T>>, ISpanParsable<Measure<T>>, ISpanFormattable
        where T : struct, System.Numerics.IFloatingPointIeee754<T>
    {
        public int CompareTo(Measure<T> other) => Value.CompareTo(other.Value);

        public static Measure<T> Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);

        public static Measure<T> Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => new(T.Parse(s, provider));

        public static bool TryParse(string? s, IFormatProvider? provider, out Measure<T> result) => TryParse(s.AsSpan(), provider, out result);

        public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out Measure<T> result)
        {
            var parsed = T.TryParse(s, provider, out var value);
            result = new(value);
            return parsed;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
            => Value.TryFormat(destination, out charsWritten, format, provider);
    }

    public sealed class WrappedRow
    {
        public int Id { get; set; }

        public Measure<double> Level { get; set; }

        public Measure<float> Light { get; set; }

        public Float64Set<Measure<double>> Levels { get; set; } = Float64Set<Measure<double>>.Empty;

        public Float32Set<Measure<float>> Lights { get; set; } = Float32Set<Measure<float>>.Empty;
    }

    private sealed class WrappedContext(string connectionString) : DbContext
    {
        public DbSet<WrappedRow> Rows => Set<WrappedRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var rows = modelBuilder.Entity<WrappedRow>();
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.Property(r => r.Level).HasConversion(level => level.Value, value => new Measure<double>(value));
            rows.Property(r => r.Light).HasConversion(light => light.Value, value => new Measure<float>(value));
        }
    }

    public abstract class Gauge
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public double Plain { get; set; }
    }

    public sealed class FirstGauge : Gauge;

    public sealed class SecondGauge : Gauge;

    public sealed class ThirdGauge : Gauge;

    private sealed class HierarchyContext(string connectionString) : DbContext
    {
        public DbSet<Gauge> Gauges => Set<Gauge>();

        public IQueryable<FirstGauge> Firsts => Set<FirstGauge>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Gauge>().UseTpcMappingStrategy().Property(g => g.Id).ValueGeneratedNever();
            modelBuilder.Entity<FirstGauge>().ToTable("FirstGauge");
            modelBuilder.Entity<SecondGauge>().ToTable("SecondGauge");
            modelBuilder.Entity<ThirdGauge>().ToTable("ThirdGauge");
        }
    }

    private static DocumentRow Document(int id, double plain) => new()
    {
        Id    = id,
        Plain = plain,
        Score = Float64Range.CreateFinite(0, 10),
        Bands = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(0, 1)]),
        Doc   = new FloatDocument { Score = Float64Range.CreateFinite(0, 10), Bands = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(0, 1)]) }
    };

    public sealed class DocumentRow
    {
        public int Id { get; set; }

        /// <summary>A plain column: it holds a <c>NaN</c> or an infinity on three rows.</summary>
        public double Plain { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

        public FloatDocument Doc { get; set; } = new();
    }

    public sealed class FloatDocument
    {
        public Float64Range Score { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;
    }

    private sealed class DocumentContext(string connectionString, bool serverVersionSet) : DbContext
    {
        public DbSet<DocumentRow> Rows => Set<DocumentRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql =>
                {
                    npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                    if (serverVersionSet) npgsql.SetPostgresVersion(16, 0);
                })
                // The model does not differ between the two; the provider's SQL does, so each gets its own cache.
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, PerVersionModelCacheKey>();

        public bool ServerVersionSet => serverVersionSet;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<DocumentRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<DocumentRow>().ComplexProperty(r => r.Doc, doc => doc.ToJson());
        }
    }

    private sealed class PerVersionModelCacheKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((DocumentContext)context).ServerVersionSet, designTime);
    }
    private static string FirstLine(Exception error) => $"{Root(error).GetType().Name}: {Root(error).Message.Split('\n')[0]}";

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
        Bands   = RangeSet<Float64Range, double>.From([score]),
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

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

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

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double ForeignValue { get; set; }

        public Float64Range ForeignRange { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> ForeignBands { get; set; } = RangeSet<Float64Range, double>.Empty;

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
