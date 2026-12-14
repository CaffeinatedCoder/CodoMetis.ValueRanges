using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="Float64Range"/> and <see cref="Float32Range"/> runs as SQL and answers what memory
/// answers over the loaded rows, bit for bit (#693), for every condition on the 10.3.0 parity list (#408).
/// </summary>
/// <remarks>
/// <para>
/// <b>Shapes and extremes</b> are the rows: empty, finite with each inclusiveness, unbounded on either side,
/// <c>(,)</c>, the widest range each type holds, whose difference overflows to an infinity in memory and raises
/// <c>value out of range: overflow</c> in PostgreSQL, the pairs on each side of that overflow (the exact difference
/// a tie that rounds up to infinity, and one unit below it), <c>-0</c> bounds, whose difference is <c>+0</c> or
/// <c>-0</c>, subnormal results, and a <c>float4</c> difference that is not a <see cref="float"/>.
/// </para>
/// <para>
/// <b>Nullable operands and composition</b> go through <see cref="CompositionRunner.Judge"/>: a nullable column
/// and the child of an outer join, each value in <c>Where(== null)</c>, <c>Where(!= null)</c> and a final
/// <c>Select</c>, and each predicate built on it (a comparison with a constant, a <see cref="double"/> or
/// <see cref="float"/> parameter, an infinity, a compound one, a coalesce) in <c>Where</c>, <c>Where(!)</c> and
/// <c>Select</c>. The runner compares with <see cref="object.Equals(object, object)"/>, which takes <c>-0</c> for
/// <c>0</c>, so the projection of every row is compared by bits on its own as well.
/// </para>
/// <para>
/// <b>Ordering</b> is checked on its own, with NULL placed where PostgreSQL puts it
/// (<c>docs/ranges.md#sort-ranges</c>, #359).
/// </para>
/// <para>
/// <b>The bits of the difference</b> are checked over 2,000 generated ranges of each type biased to the extremes,
/// to subnormals, to signed zeros and to neighbouring values.
/// </para>
/// </remarks>
[TestClass]
public sealed class FloatLengthParityTests
{
    private const string Oracle = nameof(FloatLengthParityTests);

    private static readonly double P970  = Math.Pow(2, 970);
    private static readonly double P1023 = Math.Pow(2, 1023);
    private static readonly float  P103  = MathF.Pow(2, 103);
    private static readonly float  P127  = MathF.Pow(2, 127);

    private static readonly Float64Range[] Scores =
    [
        Float64Range.Empty,
        Float64Range.CreateFinite(1, 5),
        Float64Range.Infinite,
        Float64Range.CreateUnboundedEnd(1),
        Float64Range.CreateUnboundedStart(10, endInclusive: true),
        // Infinity in memory, an overflow error from upper - lower.
        Float64Range.CreateFinite(double.MinValue, double.MaxValue, endInclusive: true),
        Float64Range.CreateFinite(0, double.MaxValue),
        // The exact difference is double.MaxValue plus half its last unit, a tie that rounds up: Infinity.
        Float64Range.CreateFinite(-P970, double.MaxValue),
        // One unit less: double.MaxValue.
        Float64Range.CreateFinite(-Math.BitDecrement(P970), double.MaxValue),
        Float64Range.CreateFinite(-(P1023 - P970), P1023),
        Float64Range.CreateFinite(-(P1023 - 2 * P970), P1023),
        Float64Range.CreateFinite(-0.0, 0.0, endInclusive: true),
        Float64Range.CreateFinite(0.0, -0.0, endInclusive: true),
        Float64Range.CreateFinite(double.Epsilon, 2 * double.Epsilon),
        Float64Range.CreateFinite(0.1, 0.3),
        Float64Range.CreateFinite(1.5, 4, startInclusive: false, endInclusive: false),
        Float64Range.CreateFinite(double.MinValue, -1),
    ];

    private static readonly Float32Range[] Ratios =
    [
        Float32Range.Empty,
        Float32Range.CreateFinite(1, 5),
        Float32Range.Infinite,
        Float32Range.CreateUnboundedEnd(1),
        Float32Range.CreateUnboundedStart(10, endInclusive: true),
        Float32Range.CreateFinite(float.MinValue, float.MaxValue, endInclusive: true),
        Float32Range.CreateFinite(0, float.MaxValue),
        Float32Range.CreateFinite(-P103, float.MaxValue),
        Float32Range.CreateFinite(-MathF.BitDecrement(P103), float.MaxValue),
        Float32Range.CreateFinite(-(P127 - MathF.Pow(2, 103)), P127),
        Float32Range.CreateFinite(-(P127 - MathF.Pow(2, 104)), P127),
        Float32Range.CreateFinite(-0.0f, 0.0f, endInclusive: true),
        Float32Range.CreateFinite(0.0f, -0.0f, endInclusive: true),
        Float32Range.CreateFinite(float.Epsilon, 2 * float.Epsilon),
        Float32Range.CreateFinite(0.1f, 0.3f),
        // 16777217 is no float, so the difference rounds to 16777216.
        Float32Range.CreateFinite(-16777215f, 1f, startInclusive: false, endInclusive: false),
        Float32Range.CreateFinite(float.MinValue, -1),
    ];

    private static readonly int Agreed = Math.Max(Scores.Length, Ratios.Length);

    [TestMethod]
    public async Task FloatLength_InEveryQueryForm_AnswersWhatMemoryAnswers()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var loaded = await context.Rows.Include(r => r.Child).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(loaded.Any(r => r.MaybeScore is null) && loaded.Any(r => r.MaybeRatio is null) && loaded.Any(r => r.Child is null),
                      "Some rows must hold a NULL column and some no child, or rule (c) is never reached.");
        Assert.IsTrue(loaded.Any(r => r.Score.Length is double.PositiveInfinity) && loaded.Any(r => r.Ratio.Length is float.PositiveInfinity),
                      "Some rows must overflow, or the guard is never reached.");

        var failures = new List<string>();
        foreach (var (name, lambda) in Calls())
        {
            var outcome = await CompositionRunner.Judge(
                "float length", new Call(name, lambda.Body), lambda.Parameters[0], context.Rows.AsNoTracking(), loaded,
                r => r.Id, id => $"{id} ({Describe(loaded.Single(r => r.Id == id))})", failures);

            if (outcome != Outcome.Compared) failures.Add($"{name}: {outcome}, where it must run as SQL and be compared");
        }

        // By bits, which Equals is not: -0 is a different answer from 0.
        var projected = await context.Rows.OrderBy(r => r.Id)
                                     .Select(r => new { r.Id, Score = r.Score.Length, MaybeScore = r.MaybeScore!.Length, Ratio = r.Ratio.Length, MaybeRatio = r.MaybeRatio!.Length })
                                     .ToListAsync();
        foreach (var (row, server) in loaded.Zip(projected))
        {
            if (!Same(server.Score, row.Score.Length)) failures.Add($"Score.Length by bits, row {row.Id} {row.Score}: server {Show(server.Score)}, memory {Show(row.Score.Length)}");
            if (!Same(server.MaybeScore, row.MaybeScore?.Length)) failures.Add($"MaybeScore.Length by bits, row {row.Id}: server {Show(server.MaybeScore)}, memory {Show(row.MaybeScore?.Length)}");
            if (!Same(server.Ratio, row.Ratio.Length)) failures.Add($"Ratio.Length by bits, row {row.Id} {row.Ratio}: server {Show(server.Ratio)}, memory {Show(row.Ratio.Length)}");
            if (!Same(server.MaybeRatio, row.MaybeRatio?.Length)) failures.Add($"MaybeRatio.Length by bits, row {row.Id}: server {Show(server.MaybeRatio)}, memory {Show(row.MaybeRatio?.Length)}");
        }

        Candidates.Verdict(Oracle, failures, "Length on Float64Range and Float32Range in SQL against memory over the loaded rows",
                           method: nameof(FloatLength_InEveryQueryForm_AnswersWhatMemoryAnswers));
    }

    [TestMethod]
    public async Task FloatLength_InAnOrdering_SortsAsMemoryDoes_WithNullWherePostgresPutsIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var rows   = context.Rows.Where(r => r.Id <= Agreed);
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

        await Agree("OrderBy(Score.Length)", r => r.Score.Length, descending: false);
        await Agree("OrderByDescending(Score.Length)", r => r.Score.Length, descending: true);
        await Agree("OrderBy(Ratio.Length)", r => r.Ratio.Length, descending: false);
        await Agree("OrderByDescending(Ratio.Length)", r => r.Ratio.Length, descending: true);
    }

    /// <summary>
    /// The difference of 2,000 generated ranges of each type is memory's bit for bit, <see cref="double.PositiveInfinity"/>
    /// where it overflows, and never an error: the generator reaches the overflow, subnormal differences and
    /// <c>-0</c>.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_OverGeneratedExtremes_IsMemorysDifferenceBitForBit()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("float_length");
        await using (var seed = new LengthContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            var random = new Random(693);
            for (var i = 1; i <= 2000; i++)
            {
                var (a, b) = Pair(random, Double);
                var (c, d) = Pair(random, Single);
                seed.Rows.Add(new LengthRow
                {
                    Id    = i,
                    Score = Float64Range.CreateFinite(a, b, endInclusive: true),
                    Ratio = Float32Range.CreateFinite(c, d, endInclusive: true)
                });
            }

            await seed.SaveChangesAsync();
        }

        await using var context = new LengthContext(connectionString);
        var loaded = await context.Rows.AsNoTracking().ToDictionaryAsync(r => r.Id);
        var server = await context.Rows.Select(r => new { r.Id, Score = r.Score.Length, Ratio = r.Ratio.Length }).ToListAsync();

        var failures = new List<string>();
        var (overflowed, subnormal, negativeZero) = (0, 0, 0);
        foreach (var row in server.OrderBy(r => r.Id))
        {
            var (score, ratio) = (loaded[row.Id].Score.Length, loaded[row.Id].Ratio.Length);
            if (score is double.PositiveInfinity) overflowed++;
            if (ratio is float.PositiveInfinity) overflowed++;
            if (score is { } s && double.IsSubnormal(s)) subnormal++;
            if (ratio is { } q && float.IsSubnormal(q)) subnormal++;
            if (score is { } z && double.IsNegative(z) || ratio is { } y && float.IsNegative(y)) negativeZero++;

            if (!Same(row.Score, score)) failures.Add($"row {row.Id} {loaded[row.Id].Score}: server {Show(row.Score)}, memory {Show(score)}");
            if (!Same(row.Ratio, ratio)) failures.Add($"row {row.Id} {loaded[row.Id].Ratio}: server {Show(row.Ratio)}, memory {Show(ratio)}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Take(25)));
        Assert.IsTrue(overflowed >= 40 && subnormal >= 100 && negativeZero >= 20,
                      $"The generator must reach the overflow, subnormal differences and -0: {overflowed} overflowed, {subnormal} subnormal, {negativeZero} -0.");
    }

    /// <summary>
    /// A range constant at the extremes is folded when the query is planned: the arm that would raise is dropped
    /// with the condition that is true, and the answer is memory's infinity.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_OfAConstantRangeThatOverflows_IsInfinity_WithoutAnError()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var wide   = Float64Range.CreateFinite(double.MinValue, double.MaxValue);
        var wide32 = Float32Range.CreateFinite(float.MinValue, float.MaxValue);

        var lengths = await context.Rows.Where(r => r.Id == 2)
                                   .Select(r => new { Score = EF.Constant(wide).Length, Ratio = EF.Constant(wide32).Length, Parameter = r.Score.Intersect(wide).Length })
                                   .SingleAsync();

        Assert.AreEqual(double.PositiveInfinity, lengths.Score);
        Assert.AreEqual(float.PositiveInfinity, lengths.Ratio);
        Assert.AreEqual(4d, lengths.Parameter);
    }

    /// <summary>
    /// A <c>NaN</c> chosen per row, <c>r.Id &gt; 0 ? nan : 1.0</c>, is refused when the query runs, as one compared
    /// directly is (#788). The comparison it would have run is true on every row with a length, because PostgreSQL
    /// sorts <c>NaN</c> above every number, where memory answers false on every row.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_ComparedWithANaNChosenPerRow_IsRefused_WherePostgresMatchesEveryRow()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var (nan, nanf) = (double.NaN, float.NaN);
        var values = new[] { 1.0, double.NaN, 2.0, double.NaN };
        var loaded = await context.Rows.AsNoTracking().ToListAsync();

        Assert.AreEqual(0, loaded.Count(r => r.Ratio.Length < (r.Id > 0 ? nan : 1.0)), "memory");
        // The comparison as the query would have sent it, over the rows a plain subtraction can measure (an empty
        // range has no bounds to subtract).
        var measurable = loaded.Where(r => !r.Ratio.IsEmpty() && r.Ratio.Length is { } length && float.IsFinite(length)).Select(r => r.Id).ToArray();
        var server = await context.Database
                                  .SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "Rows" r WHERE CASE WHEN r."Id" = ANY({measurable}) THEN CAST(upper(r."Ratio") - lower(r."Ratio") AS double precision) < CASE WHEN r."Id" > 0 THEN 'NaN'::double precision ELSE 1.0 END ELSE false END""")
                                  .SingleAsync();
        Assert.AreEqual(measurable.Length, server, "PostgreSQL answers true for every number compared with NaN.");
        Assert.IsTrue(server > 0);

        foreach (var (name, query) in new (string, IQueryable<LengthRow>)[]
                 {
                     ("Ratio.Length < (Id > 0 ? @nan : 1.0)", context.Rows.Where(r => r.Ratio.Length < (r.Id > 0 ? nan : 1.0))),
                     ("Ratio.Length < (Id > 0 ? NaN : 1.0)", context.Rows.Where(r => r.Ratio.Length < (r.Id > 0 ? double.NaN : 1.0))),
                     ("((double?)MaybeRatio.Length ?? @nan) > 1.0", context.Rows.Where(r => ((double?)r.MaybeRatio!.Length ?? nan) > 1.0)),
                     ("Score.Length < (Id > 0 ? @nanf : 1f)", context.Rows.Where(r => r.Score.Length < (r.Id > 0 ? nanf : 1f))),
                     // Behind arithmetic on the other side, and as an argument of GREATEST (#793).
                     ("Ratio.Length < @nan + Id", context.Rows.Where(r => r.Ratio.Length < nan + r.Id)),
                     ("Score.Length < @nanf + Id", context.Rows.Where(r => r.Score.Length < nanf + r.Id)),
                     ("Math.Max(Score.Length, @nan) > 1.0", context.Rows.Where(r => r.Score.IsEmpty() == false && Math.Max(r.Score.Length ?? 0, nan) > 1.0)),
                     ("Ratio.Length < Math.Max(Id, @nan)", context.Rows.Where(r => r.Ratio.Length < Math.Max((double)r.Id, nan))),
                     // Behind any other function, an index into a captured array, or a subquery (#799).
                     ("Score.Length < Math.Abs(@nan * Id)", context.Rows.Where(r => r.Score.Length < Math.Abs(nan * r.Id))),
                     ("Score.Length < Math.Floor(@nan + Id)", context.Rows.Where(r => r.Score.Length < Math.Floor(nan + r.Id))),
                     ("Score.Length < Math.Pow(@nan, Id)", context.Rows.Where(r => r.Score.Length < Math.Pow(nan, r.Id))),
                     ("Ratio.Length < Math.Abs(@nan * Id)", context.Rows.Where(r => r.Ratio.Length < Math.Abs(nan * r.Id))),
                     ("Score.Length < @values[Id % 4]", context.Rows.Where(r => r.Score.Length < values[r.Id % 4])),
                     ("Score.Length < @values.Where(v > Id).Max()", context.Rows.Where(r => r.Score.Length < values.Where(v => v > r.Id).Max())),
                     ("Score.Length < Rows.Max(@nan + Id)", context.Rows.Where(r => r.Score.Length < context.Rows.Max(o => nan + o.Id)))
                 })
        {
            Exception? error = null;
            try { await query.AsNoTracking().ToListAsync(); }
            catch (Exception thrown) { error = thrown; }

            for (var inner = error; inner is not null && error is not ArgumentException; inner = inner.InnerException)
                if (inner is ArgumentException) error = inner;
            Assert.IsInstanceOfType<ArgumentException>(error, $"{name}: {error?.ToString() ?? "ran"}");
            StringAssert.Contains(error.Message, "Length is compared with a number or an infinity only; got NaN.", name);
        }
    }

    /// <summary>
    /// A value that cannot reach the length keeps the mapping it has (#804). The widening pass gave every
    /// <c>double</c> in a comparison holding a float length the refusing mapping: one compared with a property that has
    /// a value converter was then bound unconverted (wrong rows, or <c>42883</c> where the column is text), and the
    /// <c>NaN</c> Npgsql writes for <c>double.IsNaN</c> was refused as if the length were compared with it.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_BesideAValueItIsNotComparedWith_LeavesThatValueAsItIs()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ReachContext(await SeedReach());
        var (p, pf, nan) = (1.5, 1.5f, double.NaN);
        var loaded = await context.Rows.AsNoTracking().ToListAsync();

        foreach (var (name, query, memory) in new (string, IQueryable<ReachRow>, Func<ReachRow, bool>)[]
                 {
                     // In a subquery's WHERE, compared with a property stored through a converter.
                     ("Score.Length > Count(Cents > @p)",
                      context.Rows.Where(r => r.Score.Length > context.Rows.Count(o => o.Cents > p)),
                      r => r.Score.Length > loaded.Count(o => o.Cents > p)),
                     ("Score.Length > Count(Label == @p)",
                      context.Rows.Where(r => r.Score.Length > context.Rows.Count(o => o.Label == p)),
                      r => r.Score.Length > loaded.Count(o => o.Label == p)),
                     // A converter that keeps double precision: no type error would show it.
                     ("Score.Length > Count(Scaled > @p)",
                      context.Rows.Where(r => r.Score.Length > context.Rows.Count(o => o.Scaled > p)),
                      r => r.Score.Length > loaded.Count(o => o.Scaled > p)),
                     ("(double?)Ratio.Length > Count(Cents > @p)",
                      context.Rows.Where(r => (double?)r.Ratio.Length > context.Rows.Count(o => o.Cents > p)),
                      r => (double?)r.Ratio.Length > loaded.Count(o => o.Cents > p)),
                     // Beside the length's comparison, in a predicate of its own.
                     ("(Score.Length > 1) == (Cents > @p)",
                      context.Rows.Where(r => (r.Score.Length > 1) == (r.Cents > p)),
                      r => (r.Score.Length > 1) == (r.Cents > p)),
                     ("(Score.Length > 1) == (Cents > 1.5)",
                      context.Rows.Where(r => (r.Score.Length > 1) == (r.Cents > 1.5)),
                      r => (r.Score.Length > 1) == (r.Cents > 1.5)),
                     ("(Score.Length > 1) == (Scaled > @p)",
                      context.Rows.Where(r => (r.Score.Length > 1) == (r.Scaled > p)),
                      r => (r.Score.Length > 1) == (r.Scaled > p)),
                     // In the condition of a CASE whose results the length is compared with.
                     ("Score.Length > (Cents > @p ? 1.0 : 3.0)",
                      context.Rows.Where(r => r.Score.Length > (r.Cents > p ? 1.0 : 3.0)),
                      r => r.Score.Length > (r.Cents > p ? 1.0 : 3.0)),
                     // The NaN of double.IsNaN is compared with the column, never with the length.
                     ("(Score.Length > 1) == double.IsNaN(Plain)",
                      context.Rows.Where(r => (r.Score.Length > 1) == double.IsNaN(r.Plain)),
                      r => (r.Score.Length > 1) == double.IsNaN(r.Plain)),
                     ("Score.Length > (double.IsNaN(Plain) ? -1.0 : 3.0)",
                      context.Rows.Where(r => r.Score.Length > (double.IsNaN(r.Plain) ? -1.0 : 3.0)),
                      r => r.Score.Length > (double.IsNaN(r.Plain) ? -1.0 : 3.0)),
                     ("(double?)Ratio.Length > (double.IsNaN(Plain) ? -1.0 : 3.0)",
                      context.Rows.Where(r => (double?)r.Ratio.Length > (double.IsNaN(r.Plain) ? -1.0 : 3.0)),
                      r => (double?)r.Ratio.Length > (double.IsNaN(r.Plain) ? -1.0 : 3.0)),
                     // A subquery's other column, and what only orders its rows, give the comparison no NaN (#825).
                     ("Score.Length > another column beside Plain + @nan",
                      from r in context.Rows join t in context.Rows.Select(x => new { x.Id, Limit = x.F8, Other = x.F8 + nan }).Distinct() on r.Id equals t.Id where r.Score.Length > t.Limit + 1 select r,
                      r => r.Score.Length > r.F8 + 1),
                     ("Score.Length > OrderBy(F8 + @nan).First()",
                      context.Rows.Where(r => r.Score.Length > context.Rows.OrderBy(o => o.F8 + nan).ThenByDescending(o => o.Id).Select(o => o.F8).First()),
                      r => r.Score.Length > 1.75),
                     // A number that takes the mapping of a column declared float8 or float4 is still that number (#806).
                     ("Score.Length > F8 + @p",
                      context.Rows.Where(r => r.Score.Length > r.F8 + p),
                      r => r.Score.Length > r.F8 + p),
                     ("Score.Length > (Id > 4 ? F8 : @p)",
                      context.Rows.Where(r => r.Score.Length > (r.Id > 4 ? r.F8 : p)),
                      r => r.Score.Length > (r.Id > 4 ? r.F8 : p)),
                     ("Ratio.Length > R4 + @pf",
                      context.Rows.Where(r => r.Ratio.Length > r.R4 + pf),
                      r => r.Ratio.Length > r.R4 + pf)
                 })
        {
            var expected = loaded.Where(memory).Select(r => r.Id).Order().ToArray();
            int[] actual;
            try { actual = (await query.AsNoTracking().Select(r => r.Id).ToListAsync()).Order().ToArray(); }
            catch (Exception thrown) { Assert.Fail($"{name}: {thrown.GetType().Name}: {thrown.Message}"); throw; }

            Assert.IsTrue(expected.Length is > 0 and < 8, $"{name}: memory answers [{string.Join(",", expected)}], which tells nothing apart.");
            CollectionAssert.AreEqual(expected, actual, $"{name}: memory [{string.Join(",", expected)}], SQL [{string.Join(",", actual)}]");
        }
    }

    /// <summary>
    /// A <c>NaN</c> that reaches the length beside a property takes that property's mapping, <c>r.Scaled + nan</c>,
    /// and is refused all the same (#806). The mapping is kept, so a number there is bound as the column holds it;
    /// while it was left alone, the <c>NaN</c> ran in SQL and matched every row, where memory matches none.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_ComparedWithANaNThatTookAPropertysMapping_IsRefused()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ReachContext(await SeedReach());
        var (nan, nanf) = (double.NaN, float.NaN);
        var values = new[] { double.NaN, 1.0 };
        var loaded = await context.Rows.AsNoTracking().ToListAsync();

        Assert.AreEqual(0, loaded.Count(r => r.Score.Length < r.Scaled + nan), "memory");

        foreach (var (range, name, query) in new (string, string, IQueryable<ReachRow>)[]
                 {
                     // A converter that keeps double precision: the NaN is bound as NaN.
                     ("Float64Range", "Score.Length < Scaled + @nan", context.Rows.Where(r => r.Score.Length < r.Scaled + nan)),
                     ("Float64Range", "Score.Length < (Id > 0 ? @nan : Scaled)", context.Rows.Where(r => r.Score.Length < (r.Id > 0 ? nan : r.Scaled))),
                     ("Float64Range", "Score.Length < (Id > 0 ? NaN : Scaled)", context.Rows.Where(r => r.Score.Length < (r.Id > 0 ? double.NaN : r.Scaled))),
                     ("Float32Range", "Ratio.Length < Scaled + @nan", context.Rows.Where(r => r.Ratio.Length < r.Scaled + nan)),
                     // A converter to another store type would turn the NaN into a number without a word.
                     ("Float64Range", "Score.Length < Cents + @nan", context.Rows.Where(r => r.Score.Length < r.Cents + nan)),
                     // No converter, a store type spelled another way.
                     ("Float64Range", "Score.Length < F8 + @nan", context.Rows.Where(r => r.Score.Length < r.F8 + nan)),
                     ("Float64Range", "Score.Length < (Id > 1 ? F8 : @nan)", context.Rows.Where(r => r.Score.Length < (r.Id > 1 ? r.F8 : nan))),
                     ("Float32Range", "Ratio.Length < R4 + @nanf", context.Rows.Where(r => r.Ratio.Length < r.R4 + nanf)),
                     ("Float64Range", "Score.Length < R4 + @nanf", context.Rows.Where(r => r.Score.Length < r.R4 + nanf)),
                     ("Float64Range", "Score.Length < @values[Id % 2] + F8", context.Rows.Where(r => r.Score.Length < values[r.Id % 2] + r.F8)),
                     // A nullable property: its converter takes a double? or a float? (#812).
                     ("Float64Range", "Score.Length < MaybeScaled + @nan", context.Rows.Where(r => r.Score.Length < r.MaybeScaled + nan)),
                     ("Float64Range", "Score.Length < MaybeScaled + NaN", context.Rows.Where(r => r.Score.Length < r.MaybeScaled + double.NaN)),
                     ("Float64Range", "Score.Length < (Id > 0 ? @nan : MaybeScaled)", context.Rows.Where(r => r.Score.Length < (r.Id > 0 ? nan : r.MaybeScaled))),
                     ("Float64Range", "Score.Length < (MaybeScaled ?? @nan)", context.Rows.Where(r => r.Score.Length < (r.MaybeScaled ?? nan))),
                     ("Float32Range", "Ratio.Length < MaybeScaled + @nan", context.Rows.Where(r => r.Ratio.Length < r.MaybeScaled + nan)),
                     ("Float32Range", "Ratio.Length < MaybeScaledF + @nanf", context.Rows.Where(r => r.Ratio.Length < r.MaybeScaledF + nanf)),
                     ("Float64Range", "Score.Length < MaybeScaledF + @nanf", context.Rows.Where(r => r.Score.Length < r.MaybeScaledF + nanf)),
                     ("Float64Range", "Score.Length < MaybeCents + @nan", context.Rows.Where(r => r.Score.Length < r.MaybeCents + nan)),
                     ("Float64Range", "Score.Length < MaybePlain + @nan", context.Rows.Where(r => r.Score.Length < r.MaybePlain + nan))
                 })
            await AssertNaNIsRefused(name, () => query.AsNoTracking().ToListAsync(), range);
    }

    /// <summary>
    /// A parameter is bound once per name, with the mapping of its first use, so a <c>NaN</c> that reaches a length is
    /// refused wherever else in the query the same variable stands, before the length or after it (#813). With the
    /// other use first, it was bound unchecked, and the query answered by the order its conditions were written in.
    /// </summary>
    [TestMethod]
    public async Task FloatLength_ComparedWithANaNUsedElsewhereInTheQuery_IsRefused_InEitherOrder()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ReachContext(await SeedReach());
        var (p, pf) = (double.NaN, float.NaN);
        var values = new[] { double.NaN, 1.0 };

        foreach (var (name, query) in new (string, IQueryable<ReachRow>)[]
                 {
                     ("Length < Plain + @p && Plain < @p", context.Rows.Where(r => r.Score.Length < r.Plain + p && r.Plain < p)),
                     ("Plain < @p && Length < Plain + @p", context.Rows.Where(r => r.Plain < p && r.Score.Length < r.Plain + p)),
                     ("Length > Plain + @p || Plain > @p", context.Rows.Where(r => r.Score.Length > r.Plain + p || r.Plain > p)),
                     ("Plain > @p || Length > Plain + @p", context.Rows.Where(r => r.Plain > p || r.Score.Length > r.Plain + p)),
                     ("Plain < @p && Length < @p", context.Rows.Where(r => r.Plain < p && r.Score.Length < p)),
                     ("Scaled < @p && Length < Scaled + @p", context.Rows.Where(r => r.Scaled < p && r.Score.Length < r.Scaled + p)),
                     ("Length < Scaled + @p && Scaled < @p", context.Rows.Where(r => r.Score.Length < r.Scaled + p && r.Scaled < p)),
                     ("MaybeScaled < @p && Length < MaybeScaled + @p", context.Rows.Where(r => r.MaybeScaled < p && r.Score.Length < r.MaybeScaled + p)),
                     ("Cents < @p && Length < Cents + @p", context.Rows.Where(r => r.Cents < p && r.Score.Length < r.Cents + p)),
                     ("F8 < @p && Length < F8 + @p", context.Rows.Where(r => r.F8 < p && r.Score.Length < r.F8 + p)),
                     ("R4 < @pf && Score.Length < R4 + @pf", context.Rows.Where(r => r.R4 < pf && r.Score.Length < r.R4 + pf)),
                     // Two columns with two mappings: one name each, and the second is the one that reaches the length.
                     ("Plain < @p && Length < Scaled + @p", context.Rows.Where(r => r.Plain < p && r.Score.Length < r.Scaled + p)),
                     // The other use in a clause of its own, a subquery, or over a captured array.
                     ("Where(Plain < @p).Where(Length < Plain + @p)", context.Rows.Where(r => r.Plain < p).Where(r => r.Score.Length < r.Plain + p)),
                     ("Any(Plain < @p) && Length < Plain + @p", context.Rows.Where(r => context.Rows.Any(o => o.Plain < p) && r.Score.Length < r.Plain + p)),
                     ("Plain < @values[0] && Length < @values[Id % 2]", context.Rows.Where(r => r.Plain < values[r.Id % 2] && r.Score.Length < values[r.Id % 2])),
                     ("OrderBy(Plain + @p) after the Where", context.Rows.Where(r => r.Score.Length < r.Plain + p).OrderBy(r => r.Plain + p))
                 })
            await AssertNaNIsRefused(name, () => query.AsNoTracking().ToListAsync());

        // The projection is written before the WHERE, and an UPDATE's SET before its own.
        await AssertNaNIsRefused("Select(Plain + @p).Where(Length < Plain + @p)",
                                 () => context.Rows.Where(r => r.Score.Length < r.Plain + p).Select(r => r.Plain + p).ToListAsync());
        await AssertNaNIsRefused("ExecuteUpdate(Plain = Plain + @p).Where(Length < Plain + @p)",
                                 () => context.Rows.Where(r => r.Score.Length < r.Plain + p)
                                              .ExecuteUpdateAsync(set => set.SetProperty(r => r.Plain, r => r.Plain + p)));

        // A number in the same places answers as memory does, in either order, and is bound as each column holds it. A
        // converted column's own comparison comes first there: it loses rows as soon as the number is bound unconverted.
        // The length is then compared with the column's stored thousandths or hundredths, which every length is below.
        (p, pf) = (1.5, 1.5f);
        values  = [1.5, 1.0];
        var loaded = await context.Rows.AsNoTracking().ToListAsync();
        foreach (var (name, query, memory) in new (string, IQueryable<ReachRow>, Func<ReachRow, bool>)[]
                 {
                     ("F8 < @p && Length > F8 + @p", context.Rows.Where(r => r.F8 < p && r.Score.Length > r.F8 + p), r => r.F8 < p && r.Score.Length > r.F8 + p),
                     ("Length > F8 + @p && F8 < @p", context.Rows.Where(r => r.Score.Length > r.F8 + p && r.F8 < p), r => r.F8 < p && r.Score.Length > r.F8 + p),
                     ("R4 < @pf && Ratio.Length > R4 + @pf", context.Rows.Where(r => r.R4 < pf && r.Ratio.Length > r.R4 + pf), r => r.R4 < pf && r.Ratio.Length > r.R4 + pf),
                     ("Length > (MaybePlain ?? @p)", context.Rows.Where(r => r.Score.Length > (r.MaybePlain ?? p)), r => r.Score.Length > (r.MaybePlain ?? p)),
                     ("Length > Whole + @p", context.Rows.Where(r => r.Score.Length > r.Whole + p), r => r.Score.Length > r.Whole + p),
                     ("F8 < @values[…] && Length > @values[…]", context.Rows.Where(r => r.F8 < values[r.Id % 2] && r.Score.Length > values[r.Id % 2]), r => r.F8 < values[r.Id % 2] && r.Score.Length > values[r.Id % 2]),
                     ("Scaled < @p && Length < Scaled + @p", context.Rows.Where(r => r.Scaled < p && r.Score.Length < r.Scaled + p), r => r.Scaled < p),
                     ("Length < Scaled + @p && Scaled < @p", context.Rows.Where(r => r.Score.Length < r.Scaled + p && r.Scaled < p), r => r.Scaled < p),
                     ("MaybeScaled < @p && Length < MaybeScaled + @p", context.Rows.Where(r => r.MaybeScaled < p && r.Score.Length < r.MaybeScaled + p), r => r.MaybeScaled < p),
                     ("MaybeScaledF < @pf && Ratio.Length < MaybeScaledF + @pf", context.Rows.Where(r => r.MaybeScaledF < pf && r.Ratio.Length < r.MaybeScaledF + pf), r => r.MaybeScaledF < pf),
                     ("MaybeCents < @p && Length < MaybeCents + @p", context.Rows.Where(r => r.MaybeCents < p && r.Score.Length < r.MaybeCents + p), r => r.MaybeCents < p)
                 })
        {
            var expected = loaded.Where(memory).Select(r => r.Id).Order().ToArray();
            int[] actual;
            try { actual = (await query.AsNoTracking().Select(r => r.Id).ToListAsync()).Order().ToArray(); }
            catch (Exception thrown) { Assert.Fail($"{name}: {thrown.GetType().Name}: {thrown.Message}"); throw; }

            Assert.IsTrue(expected.Length is > 0 and < 8, $"{name}: memory answers [{string.Join(",", expected)}], which tells nothing apart.");
            CollectionAssert.AreEqual(expected, actual, $"{name}: memory [{string.Join(",", expected)}], SQL [{string.Join(",", actual)}]");
        }
    }

    /// <summary>
    /// A <c>NaN</c> is refused wherever it comes from, and whichever way the length itself comes: through a captured
    /// list, the rows of a <c>VALUES</c>, a subquery's column, an arm of a set operation, a grouping key (#825). The check
    /// looked at what stands in the comparison only, where each of these is a plain column.
    /// </summary>
    [TestMethod]
    public Task FloatLength_ComparedWithANaNThroughAColumn_IsRefused()
        => JudgeNumberThenNaN(
                 [
                     ("values.Any(v => Ratio.Length < v)", (rows, p) => { var values = new[] { p, 1.0 }; return rows.Where(r => values.Any(v => r.Ratio.Length < v)).Select(r => r.Id); }),
                     ("values.Any(v => Score.Length < v)", (rows, p) => { var values = new[] { p, 1.0 }; return rows.Where(r => values.Any(v => r.Score.Length < v)).Select(r => r.Id); }),
                     ("List<double?>.Any(v => Ratio.Length < v)", (rows, p) => { var values = new List<double?> { p, null, 1.0 }; return rows.Where(r => values.Any(v => r.Ratio.Length < v)).Select(r => r.Id); }),
                     ("floats.Any(v => Score.Length < v)", (rows, p) => { var values = new[] { (float)p, 1f }; return rows.Where(r => values.Any(v => r.Score.Length < v)).Select(r => r.Id); }),
                     ("values.All(v => Ratio.Length < v)", (rows, p) => { var values = new[] { p, 9.0 }; return rows.Where(r => values.All(v => r.Ratio.Length < v)).Select(r => r.Id); }),
                     ("values.Any(v => Score.Length < v + F8)", (rows, p) => { var values = new[] { p, 1.0 }; return rows.Where(r => values.Any(v => r.Score.Length < v + r.F8)).Select(r => r.Id); }),
                     ("new[] { @p, F8 }.Any(v => Score.Length < v)", (rows, p) => rows.Where(r => new[] { p, r.F8 }.Any(v => r.Score.Length < v)).Select(r => r.Id)),
                     ("Join(values).Where(Score.Length < v)", (rows, p) => { var values = new[] { p, 1.0 }; return rows.Join(values, r => 1, v => 1, (r, v) => new { r.Id, r.Score, v }).Where(x => x.Score.Length < x.v).Select(x => x.Id); }),
                     ("join to a subquery of F8 + @p", (rows, p) => from r in rows join t in rows.Select(x => new { x.Id, Limit = x.F8 + p }).Distinct() on r.Id equals t.Id where r.Score.Length < t.Limit select r.Id),
                     ("the second arm of a Concat", (rows, p) => rows.Where(r => rows.Select(x => x.F8 - 5).Concat(rows.Select(x => x.F8 + p)).Any(t => r.Score.Length < t)).Select(r => r.Id)),
                     ("two levels of Take", (rows, p) => rows.OrderBy(r => r.Id).Take(7).Select(r => new { r.Id, r.Score.Length, Limit = r.F8 + p }).OrderBy(x => x.Id).Take(6).Where(x => x.Length < x.Limit).Select(x => x.Id)),
                     ("GroupBy(F8 + @p) against the key", (rows, p) => rows.GroupBy(r => r.F8 + p).Where(g => g.Max(r => r.Score.Length) < g.Key).Select(g => g.Min(r => r.Id))),
                     ("GroupBy((double?)Ratio.Length) against the key", (rows, p) => rows.GroupBy(r => (double?)r.Ratio.Length).Where(g => g.Key < p).Select(g => g.Min(r => r.Id))),
                     ("a Union of widened lengths", (rows, p) => rows.Select(r => new { r.Id, L = (double?)r.Ratio.Length }).Union(rows.Select(r => new { r.Id, L = (double?)r.F8 })).Where(x => x.L < p).Select(x => x.Id)),
                 ]);

    /// <summary>
    /// A type of the application's own that a converter stores as a <c>double precision</c> can hold a <c>NaN</c> as well,
    /// which its CLR type doesn't tell (#826).
    /// </summary>
    [TestMethod]
    public Task FloatLength_ComparedWithANaNInAWrapperType_IsRefused()
        => JudgeNumberThenNaN(
                 [
                     ("Score.Length < (Id > 2 ? @limit : Limit)", (rows, p) => { var limit = new Meters(p); return rows.Where(r => r.Score.Length < (double)(r.Id > 2 ? limit : r.Limit)).Select(r => r.Id); }),
                     ("Score.Length < (MaybeLimit ?? @limit)", (rows, p) => { var limit = new Meters(p); return rows.Where(r => r.Score.Length < (double)(r.MaybeLimit ?? limit)).Select(r => r.Id); }),
                     ("Ratio.Length < (Id > 2 ? @limit : Limit)", (rows, p) => { var limit = new Meters(p); return rows.Where(r => r.Ratio.Length < (double)(r.Id > 2 ? limit : r.Limit)).Select(r => r.Id); }),
                     ("Limit == @limit || Score.Length < (Id > 2 ? @limit : Limit)", (rows, p) => { var limit = new Meters(p); return rows.Where(r => r.Limit == limit || r.Score.Length < (double)(r.Id > 2 ? limit : r.Limit)).Select(r => r.Id); }),
                 ]);

    /// <summary>Each query answers a number as memory does, so it is one to rely on, and refuses a <c>NaN</c>.</summary>
    private static async Task JudgeNumberThenNaN((string Name, Func<IQueryable<ReachRow>, double, IQueryable<int>> Query)[] queries)
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ReachContext(await SeedReach());
        var loaded = (await context.Rows.AsNoTracking().ToListAsync()).AsQueryable();

        foreach (var (name, query) in queries)
        {
            var expected = query(loaded, 2.5).Distinct().Order().ToArray();
            var actual   = (await query(context.Rows, 2.5).ToListAsync()).Distinct().Order().ToArray();
            Assert.AreNotEqual(0, expected.Length, $"{name}: no row with 2.5, which tells nothing.");
            CollectionAssert.AreEqual(expected, actual, $"{name} with 2.5: memory [{string.Join(",", expected)}], SQL [{string.Join(",", actual)}]");

            Exception? error = null;
            try { await query(context.Rows, double.NaN).ToListAsync(); }
            catch (Exception thrown) { error = thrown; }
            while (error is not (null or ArgumentException)) error = error.InnerException;
            Assert.IsNotNull(error, $"{name}: a NaN was not refused");
            StringAssert.Contains(error.Message, "Length is compared with a number or an infinity only; got NaN.", name);
        }
    }

    private static async Task AssertNaNIsRefused(string name, Func<Task> run, string range = "Float64Range")
    {
        Exception? error = null;
        try { await run(); }
        catch (Exception thrown) { error = thrown; }

        for (var inner = error; inner is not null && error is not ArgumentException; inner = inner.InnerException)
            if (inner is ArgumentException) error = inner;
        Assert.IsInstanceOfType<ArgumentException>(error, $"{name}: {error?.ToString() ?? "ran"}");
        StringAssert.Contains(error.Message, $"A {range}.Length is compared with a number or an infinity only; got NaN.", name);
    }

    /// <summary>A database of its own with a column of every kind a value may take its mapping from.</summary>
    private static async Task<string> SeedReach()
    {
        var connectionString = await CompositionDatabase.Create("float_length_reach");
        await using var seed = new ReachContext(connectionString);
        await seed.Database.EnsureCreatedAsync();
        for (var i = 0; i < 8; i++)
        {
            seed.Rows.Add(new ReachRow
            {
                Id     = i + 1,
                Score  = Float64Range.CreateFinite(0, i),
                Ratio  = Float32Range.CreateFinite(0, i),
                Cents  = i * 0.5,
                Label  = i * 0.5,
                Scaled = i * 0.5,
                Plain  = i == 0 ? double.NaN : i,
                F8     = i * 0.25,
                R4     = i * 0.25f,
                Whole  = 4 - i,

                Limit      = new Meters(i * 0.5),
                MaybeLimit = i % 3 == 2 ? null : new Meters(i * 0.5),

                MaybeScaled  = i % 3 == 2 ? null : i * 0.5,
                MaybeScaledF = i % 3 == 2 ? null : i * 0.5f,
                MaybeCents   = i % 3 == 2 ? null : i * 0.5,
                MaybePlain   = i % 3 == 2 ? null : i * 0.5
            });
        }

        await seed.SaveChangesAsync();
        return connectionString;
    }

    /// <summary>
    /// A row another tool wrote with a <c>NaN</c> or an infinity bound cannot be loaded, but a query that only
    /// measures it runs in the database, and answers as PostgreSQL's own subtraction does, without an error: the
    /// guard stops at the largest number, because <c>NaN</c> sorts above it (measured on 16 and 18, #693).
    /// </summary>
    [TestMethod]
    public async Task FloatLength_OfARowNoQueryCanLoad_IsPostgresSubtraction_WithoutAnError()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("float_length_unloadable");
        await using var context = new LengthContext(connectionString);
        await context.Database.EnsureCreatedAsync();

        (string Literal, double Expected)[] rows =
        [
            ("[NaN,NaN]", double.NaN), ("[1,NaN)", double.NaN), ("[1,Infinity)", double.PositiveInfinity),
            ("[-Infinity,1]", double.PositiveInfinity), ("[-Infinity,Infinity]", double.PositiveInfinity),
            ("[Infinity,Infinity]", double.NaN), ("[-Infinity,-Infinity]", double.NaN)
        ];
        for (var i = 0; i < rows.Length; i++)
        {
            var (id, literal) = (i + 1, rows[i].Literal);
            await context.Database.ExecuteSqlAsync(
                $"""INSERT INTO "Rows" ("Id", "Score", "Ratio") VALUES ({id}, CAST({literal} AS float8range), CAST({literal} AS float4range))""");
        }

        var lengths = await context.Rows.OrderBy(r => r.Id).Select(r => new { r.Id, Score = r.Score.Length, Ratio = r.Ratio.Length }).ToListAsync();

        foreach (var row in lengths)
        {
            var (literal, expected) = rows[row.Id - 1];
            // NaN by IsNaN: PostgreSQL's is 7ff8…, .NET's double.NaN fff8….
            Assert.IsTrue(double.IsNaN(expected) ? row.Score is { } s && double.IsNaN(s) : Same(row.Score, expected), $"float8range {literal}: {Show(row.Score)}, where PostgreSQL's subtraction gives {Show(expected)}");
            Assert.IsTrue(double.IsNaN(expected) ? row.Ratio is { } q && float.IsNaN(q) : Same(row.Ratio, (float)expected), $"float4range {literal}: {Show(row.Ratio)}, where PostgreSQL's subtraction gives {Show((float)expected)}");
        }
    }

    private static IEnumerable<(string Name, LambdaExpression Lambda)> Calls()
    {
        (string, LambdaExpression) Wide(string name, Expression<Func<LengthRow, double?>> lambda) => (name, lambda);
        (string, LambdaExpression) Narrow(string name, Expression<Func<LengthRow, float?>> lambda) => (name, lambda);
        (string, LambdaExpression) Predicate(string name, Expression<Func<LengthRow, bool>> lambda) => (name, lambda);

        var (twoAndAHalf, infinity, tiny)      = (2.5, double.PositiveInfinity, 2 * double.Epsilon);
        var (twoAndAHalfF, infinityF, nearlyF) = (2.5f, float.PositiveInfinity, 0.20000002f);

        yield return Wide("r.Score.Length", r => r.Score.Length);
        yield return Wide("r.MaybeScore.Length", r => r.MaybeScore!.Length);
        yield return Wide("r.Child.Score.Length", r => r.Child!.Score.Length);
        yield return Wide("r.Score.Intersect(r.MaybeScore).Length", r => r.Score.Intersect(r.MaybeScore!).Length);
        yield return Narrow("r.Ratio.Length", r => r.Ratio.Length);
        yield return Narrow("r.MaybeRatio.Length", r => r.MaybeRatio!.Length);
        yield return Narrow("r.Child.Ratio.Length", r => r.Child!.Ratio.Length);
        yield return Narrow("r.Ratio.Intersect(r.MaybeRatio).Length", r => r.Ratio.Intersect(r.MaybeRatio!).Length);

        yield return Predicate("r.Score.Length > 2.5", r => r.Score.Length > 2.5);
        yield return Predicate("r.Score.Length > @twoAndAHalf", r => r.Score.Length > twoAndAHalf);
        yield return Predicate("r.Score.Length == double.PositiveInfinity", r => r.Score.Length == double.PositiveInfinity);
        yield return Predicate("r.Score.Length == @infinity", r => r.Score.Length == infinity);
        yield return Predicate("r.Score.Length >= double.MaxValue", r => r.Score.Length >= double.MaxValue);
        yield return Predicate("r.Score.Length == 0", r => r.Score.Length == 0d);
        yield return Predicate("r.Score.Length < @tiny", r => r.Score.Length < tiny);
        yield return Predicate("r.Score.Length == 0.19999999999999998", r => r.Score.Length == 0.19999999999999998);
        yield return Predicate("r.MaybeScore.Length == 4", r => r.MaybeScore!.Length == 4d);
        yield return Predicate("r.Child.Score.Length > 0", r => r.Child!.Score.Length > 0d);
        yield return Predicate("r.Score.Length > 2.5 && r.Score.Contains(2)", r => r.Score.Length > 2.5 && r.Score.Contains(2d));
        yield return Predicate("r.Score.Length == null || r.Score.IsEmpty()", r => r.Score.Length == null || r.Score.IsEmpty());
        yield return Predicate("(r.MaybeScore.Length ?? -1) > 0", r => (r.MaybeScore!.Length ?? -1d) > 0d);
        yield return Predicate("r.Score.Length < r.MaybeScore.Length", r => r.Score.Length < r.MaybeScore!.Length);

        yield return Predicate("r.Ratio.Length > 2.5f", r => r.Ratio.Length > 2.5f);
        yield return Predicate("r.Ratio.Length > @twoAndAHalfF", r => r.Ratio.Length > twoAndAHalfF);
        yield return Predicate("r.Ratio.Length == float.PositiveInfinity", r => r.Ratio.Length == float.PositiveInfinity);
        yield return Predicate("r.Ratio.Length == @infinityF", r => r.Ratio.Length == infinityF);
        yield return Predicate("r.Ratio.Length == 0.20000002f", r => r.Ratio.Length == 0.20000002f);
        yield return Predicate("r.Ratio.Length == @nearlyF", r => r.Ratio.Length == nearlyF);
        yield return Predicate("r.Ratio.Length == 16777216f", r => r.Ratio.Length == 16777216f);
        yield return Predicate("r.Ratio.Length >= float.MaxValue", r => r.Ratio.Length >= float.MaxValue);
        yield return Predicate("r.MaybeRatio.Length == 0", r => r.MaybeRatio!.Length == 0f);
        yield return Predicate("r.Child.Ratio.Length > 0", r => r.Child!.Ratio.Length > 0f);
        yield return Predicate("r.Ratio.Length > 2.5f && r.Ratio.Contains(2f)", r => r.Ratio.Length > 2.5f && r.Ratio.Contains(2f));
        yield return Predicate("r.Ratio.Length == null || r.Ratio.IsEmpty()", r => r.Ratio.Length == null || r.Ratio.IsEmpty());
        yield return Predicate("(r.MaybeRatio.Length ?? -1) > 0", r => (r.MaybeRatio!.Length ?? -1f) > 0f);
        yield return Predicate("r.Ratio.Length < r.MaybeRatio.Length", r => r.Ratio.Length < r.MaybeRatio!.Length);

        // A float length compared with a double goes through a widening conversion, whose operand is typed as the
        // length meets it (#734).
        yield return Predicate("r.Ratio.Length > 2.5 (widened)", r => r.Ratio.Length > 2.5);
        yield return Predicate("r.Ratio.Length > @twoAndAHalf (widened)", r => r.Ratio.Length > twoAndAHalf);
        yield return Predicate("r.Ratio.Length == double.PositiveInfinity (widened)", r => r.Ratio.Length == double.PositiveInfinity);
        yield return Predicate("r.Ratio.Length < 0.2 (widened)", r => r.Ratio.Length < 0.2);
        yield return Predicate("r.Ratio.Length + 0.0 > @twoAndAHalf (widened)", r => r.Ratio.Length + 0.0 > twoAndAHalf);

        // A number chosen per row sits in a CASE or a COALESCE, each of whose values is typed the same way (#788).
        yield return Predicate("r.Ratio.Length > (r.Id > 3 ? @twoAndAHalf : 0.2) (widened)", r => r.Ratio.Length > (r.Id > 3 ? twoAndAHalf : 0.2));
        yield return Predicate("((double?)r.MaybeRatio.Length ?? @twoAndAHalf) > 0.2 (widened)", r => ((double?)r.MaybeRatio!.Length ?? twoAndAHalf) > 0.2);
        yield return Predicate("r.Score.Length > (r.Id > 3 ? @twoAndAHalfF : 0.25f) (widened)", r => r.Score.Length > (r.Id > 3 ? twoAndAHalfF : 0.25f));

        // A number computed per row, or the larger of two, is typed the same way and still runs (#793).
        yield return Predicate("r.Ratio.Length > @twoAndAHalf - r.Id (widened)", r => r.Ratio.Length > twoAndAHalf - r.Id);
        yield return Predicate("r.Ratio.Length > Math.Max(r.Id - 5.0, 0.2) (widened)", r => r.Ratio.Length > Math.Max(r.Id - 5.0, 0.2));

        // A number behind any other function, or read from a captured array, still runs (#799).
        var numbers = new[] { 0.2, 2.5, 100.0, double.PositiveInfinity };
        yield return Predicate("r.Score.Length > Math.Abs(@twoAndAHalf - r.Id)", r => r.Score.Length > Math.Abs(twoAndAHalf - r.Id));
        yield return Predicate("r.Ratio.Length > Math.Floor(@twoAndAHalf) (widened)", r => r.Ratio.Length > Math.Floor(twoAndAHalf));
        yield return Predicate("r.Score.Length < @numbers[r.Id % 4]", r => r.Score.Length < numbers[r.Id % 4]);
        yield return Predicate("r.Ratio.Length < @numbers[r.Id % 4] (widened)", r => r.Ratio.Length < numbers[r.Id % 4]);
    }

    private static bool Same(double? left, double? right)
        => left is null ? right is null : right is not null && BitConverter.DoubleToInt64Bits(left.Value) == BitConverter.DoubleToInt64Bits(right.Value);

    private static bool Same(float? left, float? right)
        => left is null ? right is null : right is not null && BitConverter.SingleToInt32Bits(left.Value) == BitConverter.SingleToInt32Bits(right.Value);

    private static string Show(double? value)
        => value is { } v ? $"{v.ToString("R", CultureInfo.InvariantCulture)} ({BitConverter.DoubleToInt64Bits(v):x16})" : "NULL";

    private static string Show(float? value)
        => value is { } v ? $"{v.ToString("R", CultureInfo.InvariantCulture)} ({BitConverter.SingleToInt32Bits(v):x8})" : "NULL";

    /// <summary>
    /// Two bounds in order, by <c>CompareTo</c>, which takes <c>-0</c> for <c>0</c>, so a pair of zeros keeps the order
    /// it was drawn in and <c>[0, -0]</c> measures <c>-0</c>: the next value up, the negation (across zero, where a large
    /// pair overflows), or another draw.
    /// </summary>
    private static (T, T) Pair<T>(Random random, Func<Random, T> one) where T : System.Numerics.IFloatingPointIeee754<T>
    {
        var a = one(random);
        var b = random.Next(4) switch
        {
            0 => T.BitIncrement(a),
            1 => -a,
            _ => one(random)
        };
        if (!T.IsFinite(b)) b = a;
        return a.CompareTo(b) <= 0 ? (a, b) : (b, a);
    }

    /// <summary>A finite double of either sign: any bits, near the largest, subnormal, a power of two near the top, a zero, or anywhere.</summary>
    private static double Double(Random random)
    {
        var sign = random.Next(2) == 0 ? 1.0 : -1.0;
        return random.Next(6) switch
        {
            0 => sign * BitConverter.Int64BitsToDouble(random.NextInt64(0, 0x7FEFFFFFFFFFFFFF + 1L)),
            1 => sign * BitConverter.Int64BitsToDouble(0x7FEFFFFFFFFFFFFF - random.NextInt64(0, 1L << 54)),
            2 => sign * BitConverter.Int64BitsToDouble(random.NextInt64(0, 0x0020000000000000)),
            3 => sign * Math.Pow(2, random.Next(1015, 1024)) * (1 - random.NextDouble() * 1e-10),
            4 => sign * 0.0,
            _ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-320, 309))
        };
    }

    /// <summary>The same for a float.</summary>
    private static float Single(Random random)
    {
        var sign = random.Next(2) == 0 ? 1f : -1f;
        return random.Next(6) switch
        {
            0 => sign * BitConverter.Int32BitsToSingle(random.Next(0, 0x7F7FFFFF + 1)),
            1 => sign * BitConverter.Int32BitsToSingle(0x7F7FFFFF - random.Next(0, 1 << 25)),
            2 => sign * BitConverter.Int32BitsToSingle(random.Next(0, 0x01000000)),
            3 => sign * MathF.Pow(2, random.Next(120, 128)) * (1 - (float)random.NextDouble() * 1e-5f),
            4 => sign * 0f,
            _ => (float)((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-45, 39)))
        };
    }

    private static string Describe(LengthRow row) =>
        $"Score {row.Score}, MaybeScore {row.MaybeScore?.ToString() ?? "NULL"}, Ratio {row.Ratio}, MaybeRatio {row.MaybeRatio?.ToString() ?? "NULL"}, "
      + (row.Child is { } child ? $"child {child.Score} / {child.Ratio}" : "no child");

    /// <summary>A database of its own: one row per extreme, a NULL column every third row, a child every other row.</summary>
    private static async Task<string> Seed()
    {
        var connectionString = await CompositionDatabase.Create("float_length");
        await using var seed = new LengthContext(connectionString);
        await seed.Database.EnsureCreatedAsync();

        for (var i = 0; i < Agreed; i++)
        {
            seed.Rows.Add(new LengthRow
            {
                Id         = i + 1,
                Score      = Scores[i % Scores.Length],
                MaybeScore = i % 3 == 0 ? null : Scores[(i + 1) % Scores.Length],
                Ratio      = Ratios[i % Ratios.Length],
                MaybeRatio = i % 3 == 1 ? null : Ratios[(i + 2) % Ratios.Length],
                Child      = i % 2 == 0 ? new LengthChild { Id = 100 + i, Score = Scores[(i + 3) % Scores.Length], Ratio = Ratios[(i + 4) % Ratios.Length] } : null
            });
        }

        await seed.SaveChangesAsync();
        return connectionString;
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Range? MaybeScore { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public Float32Range? MaybeRatio { get; set; }

        public LengthChild? Child { get; set; }
    }

    public sealed class LengthChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float32Range Ratio { get; set; } = Float32Range.Empty;
    }

    public readonly record struct Meters(double Value)
    {
        public static implicit operator double(Meters meters) => meters.Value;
    }

    public sealed class ReachRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        /// <summary>Stored as a <c>bigint</c> of hundredths.</summary>
        public double Cents { get; set; }

        /// <summary>Stored as text.</summary>
        public double Label { get; set; }

        /// <summary>Stored as a <c>double precision</c> of thousandths: a converter that keeps the store type.</summary>
        public double Scaled { get; set; }

        public double Plain { get; set; }

        /// <summary>Declared <c>float8</c>: the provider's own mapping under another name.</summary>
        public double F8 { get; set; }

        /// <summary>Declared <c>float4</c>.</summary>
        public float R4 { get; set; }

        /// <summary>An <c>int</c> stored as a <c>double precision</c>.</summary>
        public int Whole { get; set; }

        /// <summary>A type of the application's own, stored as a <c>double precision</c>.</summary>
        public Meters Limit { get; set; }

        public Meters? MaybeLimit { get; set; }

        /// <summary><see cref="Scaled"/>, nullable: its converter takes a <c>double?</c>.</summary>
        public double? MaybeScaled { get; set; }

        public float? MaybeScaledF { get; set; }

        /// <summary><see cref="Cents"/>, nullable.</summary>
        public double? MaybeCents { get; set; }

        public double? MaybePlain { get; set; }
    }

    private sealed class ReachContext(string connectionString) : DbContext
    {
        public DbSet<ReachRow> Rows => Set<ReachRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            modelBuilder.Entity<ReachRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<ReachRow>().Property(r => r.Cents).HasConversion(v => (long)Math.Round(v * 100), v => v / 100.0);
            modelBuilder.Entity<ReachRow>().Property(r => r.Label).HasConversion<string>();
            modelBuilder.Entity<ReachRow>().Property(r => r.Scaled).HasConversion(v => v * 1000, v => v / 1000);
            modelBuilder.Entity<ReachRow>().Property(r => r.F8).HasColumnType("float8");
            modelBuilder.Entity<ReachRow>().Property(r => r.R4).HasColumnType("float4");
            modelBuilder.Entity<ReachRow>().Property(r => r.Whole).HasConversion<double>();
            modelBuilder.Entity<ReachRow>().Property(r => r.Limit).HasConversion(v => v.Value, v => new Meters(v));
            modelBuilder.Entity<ReachRow>().Property(r => r.MaybeLimit).HasConversion(v => v!.Value.Value, v => new Meters(v));
            modelBuilder.Entity<ReachRow>().Property(r => r.MaybeScaled).HasConversion(v => v * 1000, v => v / 1000);
            modelBuilder.Entity<ReachRow>().Property(r => r.MaybeScaledF).HasConversion(v => v * 1000, v => v / 1000);
            modelBuilder.Entity<ReachRow>().Property(r => r.MaybeCents).HasConversion(v => (long?)Math.Round(v!.Value * 100), v => v / 100.0);
        }
    }

    private sealed class LengthContext(string connectionString) : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            modelBuilder.Entity<LengthRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthChild>().Property(c => c.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthRow>().HasOne(r => r.Child).WithOne().HasForeignKey<LengthChild>(c => c.ParentId);
        }
    }
}
