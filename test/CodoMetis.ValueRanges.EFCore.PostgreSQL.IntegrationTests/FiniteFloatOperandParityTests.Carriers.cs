using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

public sealed partial class FiniteFloatOperandParityTests
{
    /// <summary>
    /// A <c>float</c> computed with a constant is computed in <c>real</c> wherever the query puts it before a float range
    /// or set reads it (#1016). #894 and #927 typed the constant inside the operand; behind a <c>VALUES</c> list, an
    /// array element, a subquery's projection, an arm of a set operation or a <c>GroupBy</c> key the operand is a column,
    /// and the sum was computed in <c>double precision</c> in the row source, one ulp away from memory.
    /// </summary>
    /// <remarks>
    /// Each row's ranges and sets hold the value memory computes and nothing else, so a query answers every row exactly
    /// when it computes what memory does. A query runs over the table and over the loaded rows; <c>EF.Constant</c>, which
    /// runs in a query only, is judged by the same query with the literal.
    /// </remarks>
    [TestMethod]
    public async Task AFloatComputedBehindARowSource_IsComputedInReal_ForEveryCarrierAndTarget()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_carriers");

        var random = new Random(1016);
        var rows   = new List<SweepRow>();
        for (var i = 0; i < 400; i++)
        {
            // The issue's own row first: -0.1f + 0.1f is zero in real and is not in double precision.
            var small  = i == 0 ? -0.1f : (float)(random.NextDouble() * 2 - 1);
            var memory = small + 0.1f;
            rows.Add(new SweepRow
            {
                Id      = i + 1,
                K       = i % 2,
                Small   = small,
                Ratio   = Float32Range.CreateFinite(memory, memory, true, true),
                Ratios  = RangeSet<Float32Range, float>.From([Float32Range.CreateFinite(memory, memory, true, true)]),
                Lights  = Float32Set.From([memory]),
                Score   = Float64Range.CreateFinite(memory, memory, true, true),
                Bands   = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(memory, memory, true, true)]),
                Weights = Float64Set.From([(double)memory])
            });
        }

        await using (var seed = new SweepContext(connectionString))
        {
            await seed.Database.EnsureDeletedAsync();
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(rows);
            await seed.SaveChangesAsync();
        }

        await using var context = new SweepContext(connectionString);
        var failures = new List<string>();
        var compared = 0;

        async Task Agree(string name, Func<IQueryable<SweepRow>, IQueryable<int>> query, Func<IQueryable<SweepRow>, IQueryable<int>>? inMemory = null)
        {
            var expected = (inMemory ?? query)(rows.AsQueryable()).Order().ToList();
            Assert.IsGreaterThanOrEqualTo(rows.Count / 2, expected.Count, $"{name}: memory answers too few rows to judge by.");
            var sent = "";
            try
            {
                sent = query(context.Rows.AsNoTracking()).ToQueryString();
                var answered = (await query(context.Rows.AsNoTracking()).ToListAsync()).Order().ToList();
                compared++;
                if (!expected.SequenceEqual(answered)) failures.Add($"{name}: {expected.Count} rows in memory, {answered.Count} in the database; {sent}");
            }
            catch (Exception e) { failures.Add($"{name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}; {sent}"); }
        }

        foreach (var (carrier, source, literal) in Carriers)
        foreach (var (target, where) in CarrierTargets)
            await Agree($"{target} over {carrier}", q => source(q).Where(where).Select(x => x.Id), literal is null ? null : q => literal(q).Where(where).Select(x => x.Id));

        // A VALUES list, asked inside the row's own filter, for every target and in both orders.
        foreach (var (target, widened, template) in Targets)
        foreach (var first in new[] { true, false })
        {
            var where = InAList(template, widened, first);
            await Agree($"{target} over a VALUES list, the sum {(first ? "first" : "last")}", q => q.Where(where).Select(r => r.Id));
        }

        // The issue's own query, and the other ways a list is read there.
        await Agree("new[] { Small + 0.1f, Small }.Any(Lights.Contains)", q => q.Where(r => new[] { r.Small + 0.1f, r.Small }.Any(x => r.Lights.Contains(x))).Select(r => r.Id));
        await Agree("new[] { Small, Small + 0.1f }.Any(Ratio.Contains)", q => q.Where(r => new[] { r.Small, r.Small + 0.1f }.Any(x => r.Ratio.Contains(x))).Select(r => r.Id));
        await Agree("new[] { Small + 0.1f, Small }.Any(Score.Contains)", q => q.Where(r => new[] { r.Small + 0.1f, r.Small }.Any(x => r.Score.Contains(x))).Select(r => r.Id));
        await Agree("new double[] { Small + 0.1f, Small }.Any(Weights.Contains)", q => q.Where(r => new double[] { r.Small + 0.1f, r.Small }.Any(x => r.Weights.Contains(x))).Select(r => r.Id));
        await Agree("Ratio.Contains(the first of an ordered list)", q => q.Where(r => r.Ratio.Contains(new[] { r.Small + 0.1f, r.Small + 5f }.OrderBy(x => x).First())).Select(r => r.Id));
        await Agree("Ratio.Contains(the Max of a filtered list)", q => q.Where(r => r.Ratio.Contains(new[] { r.Small + 0.1f, r.Small }.Where(x => x < 5f).Max())).Select(r => r.Id));
        await Agree("new[] { Small + 0.1f }.Any(Ratio.Overlaps(CreateFinite))",
                    q => q.Where(r => new[] { r.Small + 0.1f, r.Small }.Any(x => r.Ratio.Overlaps(Float32Range.CreateFinite(x, x, true, true)))).Select(r => r.Id));
        await Agree("an element of a projected list of double",
                    q => q.Select(r => new { r.Id, r.Weights, Vs = new double[] { r.Small, r.Small + 0.1f } }).Distinct().OrderBy(x => x.Id).Take(1000).Where(x => x.Weights.Contains(x.Vs[1])).Select(x => x.Id));

        // Computed further outside: the column is inside the operand, and its own sum is still the source's.
        await Agree("Ratio.Contains(V * 1f) over a projection",
                    q => q.Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Distinct().Where(x => x.Ratio.Contains(x.V * 1f)).Select(x => x.Id));
        await Agree("Ratio.Contains(K > 0 ? V : V) over a projection",
                    q => q.Select(r => new { r.Id, r.K, r.Ratio, V = r.Small + 0.1f, W = 0.1f + r.Small }).Distinct().Where(x => x.Ratio.Contains(x.K > 0 ? x.V : x.W)).Select(x => x.Id));
        // A constant alone: it is finite, so the operand is passed without a test, and it is still a float: 0.1f widens to
        // another double than 0.1 is.
        await Agree("a constant column, Float64Set",
                    q => q.Select(r => new { r.Id, Held = Float64Set.From(new double[] { 0.1f }), V = 0.1f }).Distinct().Where(x => x.Held.Contains(x.V)).Select(x => x.Id));
        var tenth = Float64Set.From([(double)0.1f]);
        await Agree("a list of constants, Float64Set", q => q.Where(r => new[] { 0.1f, 0.2f }.Any(x => tenth.Contains(x)) && r.Id > 0).Select(r => r.Id));
        foreach (var (order, first) in new[] { ("first", true), ("last", false) })
            await Agree($"a constant arm {order}, beside a column",
                        q =>
                        {
                            var (constant, column) = (q.Select(r => new { r.Id, V = 0.1f }), q.Select(r => new { r.Id, V = r.Small }));
                            return (first ? constant.Concat(column) : column.Concat(constant)).Where(x => tenth.Contains(x.V)).Select(x => x.Id);
                        });
        // Read by a subquery that is the operand itself, over a set operation.
        await Agree("Ratio.Contains(the Max of a Concat)",
                    q => q.Where(r => r.Ratio.Contains(q.Where(o => o.Id == r.Id).Select(o => o.Small + 0.1f).Concat(q.Where(o => o.Id == r.Id).Select(o => o.Small)).Max())).Select(r => r.Id));
        // Two derived tables deep.
        await Agree("a projection of a projection",
                    q => q.Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Distinct().OrderBy(x => x.Id).Take(1000).Select(x => new { x.Id, x.Ratio, V = x.V }).Distinct()
                          .Where(x => x.Ratio.Contains(x.V)).Select(x => x.Id));
        // A source ordered by the value it projects, and a key asked in the HAVING.
        await Agree("a Distinct projection ordered by the value",
                    q => q.Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Distinct().OrderBy(x => x.V).ThenBy(x => x.Id).Take(1000).Where(x => x.Ratio.Contains(x.V)).Select(x => x.Id));
        await Agree("an ordered projection, then Distinct",
                    q => q.Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).OrderBy(x => x.V).ThenBy(x => x.Id).Take(1000).Distinct().Where(x => x.Ratio.Contains(x.V)).Select(x => x.Id));
        await Agree("a projection ordered by the value",
                    q => q.OrderBy(r => r.Small + 0.1f).ThenBy(r => r.Id).Take(1000).Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Where(x => x.Ratio.Contains(x.V)).Select(x => x.Id));
        await Agree("a GroupBy key asked in the HAVING",
                    q => q.GroupBy(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Where(g => g.Key.Ratio.Contains(g.Key.V) && g.Count() > 0).Select(g => g.Key.Id));

        Assert.IsGreaterThan(0, compared, "No query ran.");
        Assert.IsEmpty(failures, $"{failures.Count} cells differ from memory:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    /// <summary>
    /// A setter reads a computed column of a joined source too (#1016): the range stored is the one memory computes.
    /// </summary>
    [TestMethod]
    public async Task AnExecuteUpdateThatReadsAComputedFloatFromARowSource_StoresWhatMemoryComputes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_carrier_update");
        await using var context = new SweepContext(connectionString);
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        context.Rows.AddRange(Enumerable.Range(1, 100).Select(i => new SweepRow { Id = i, Small = i == 1 ? -0.1f : i / 37f }));
        await context.SaveChangesAsync();

        await context.Rows
                     .Join(context.Rows.Select(o => new { o.Id, V = o.Small + 0.1f }).Distinct(), r => r.Id, o => o.Id, (r, o) => new { r, o.V })
                     .ExecuteUpdateAsync(s => s.SetProperty(x => x.r.Ratio, x => Float32Range.CreateFinite(x.V, x.V, true, true))
                                               .SetProperty(x => x.r.Lights, x => x.r.Lights.Add(x.V)));

        foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
        {
            var value = row.Small + 0.1f;
            Assert.AreEqual(Float32Range.CreateFinite(value, value, true, true), row.Ratio, $"row {row.Id}");
            Assert.AreEqual(Float32Set.From([value]), row.Lights, $"row {row.Id}");
        }
    }

    /// <summary><c>r =&gt; new[] { r.Small + 0.1f, r.Small }.Any(x =&gt; template(r, x))</c>, or with the sum last.</summary>
    private static Expression<Func<SweepRow, bool>> InAList(LambdaExpression template, bool widened, bool sumFirst)
    {
        var (r, x) = (Expression.Parameter(typeof(SweepRow), "r"), Expression.Parameter(typeof(float), "x"));
        Expression small = Expression.Property(r, nameof(SweepRow.Small));
        Expression sum   = Expression.Add(small, Expression.Constant(0.1f));
        var asked = new Substitute(template.Parameters[0], r, template.Parameters[1], widened ? Expression.Convert(x, typeof(double)) : x).Visit(template.Body);
        return Expression.Lambda<Func<SweepRow, bool>>(
            Expression.Call(
                typeof(Enumerable), nameof(Enumerable.Any), [typeof(float)],
                Expression.NewArrayInit(typeof(float), sumFirst ? [sum, small] : [small, sum]),
                Expression.Lambda<Func<float, bool>>(asked, x)),
            r);
    }

    /// <summary>A row of a carrier: what the targets ask, and the value the carrier brought.</summary>
    public sealed class Carried
    {
        public int Id { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public RangeSet<Float32Range, float> Ratios { get; set; } = RangeSet<Float32Range, float>.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public float V { get; set; }
    }

    private static readonly (string Name, Expression<Func<Carried, bool>> Where)[] CarrierTargets =
    [
        ("Float32Range.Contains", x => x.Ratio.Contains(x.V)),
        ("RangeSet<Float32Range, float>.Contains", x => x.Ratios.Contains(x.V)),
        ("Float32Set.Contains", x => x.Lights.Contains(x.V)),
        ("Float64Range.Contains", x => x.Score.Contains(x.V)),
        ("RangeSet<Float64Range, double>.Contains", x => x.Bands.Contains(x.V)),
        ("Float64Set.Contains", x => x.Weights.Contains(x.V))
    ];

    private static IQueryable<Carried> Plain(IQueryable<SweepRow> rows) => rows.Select(r => new Carried
    {
        Id = r.Id, Ratio = r.Ratio, Ratios = r.Ratios, Lights = r.Lights, Score = r.Score, Bands = r.Bands, Weights = r.Weights, V = r.Small
    });

    private static IQueryable<Carried> Sum(IQueryable<SweepRow> rows) => rows.Select(r => new Carried
    {
        Id = r.Id, Ratio = r.Ratio, Ratios = r.Ratios, Lights = r.Lights, Score = r.Score, Bands = r.Bands, Weights = r.Weights, V = r.Small + 0.1f
    });

    private static IQueryable<Carried> InlinedSum(IQueryable<SweepRow> rows)
    {
        var k = 0.1f;
        return rows.Select(r => new Carried
        {
            Id = r.Id, Ratio = r.Ratio, Ratios = r.Ratios, Lights = r.Lights, Score = r.Score, Bands = r.Bands, Weights = r.Weights, V = r.Small + EF.Constant(k)
        });
    }

    /// <summary>Where the value sits between the sum and the range: the same query without <c>EF.Constant</c> where it has one.</summary>
    private static readonly (string Name, Func<IQueryable<SweepRow>, IQueryable<Carried>> Source, Func<IQueryable<SweepRow>, IQueryable<Carried>>? InMemory)[] Carriers =
    [
        ("an array element", q => q.Select(r => new { r.Id, r.Ratio, r.Ratios, r.Lights, r.Score, r.Bands, r.Weights, Vs = new[] { r.Small, r.Small + 0.1f } }).Distinct().OrderBy(x => x.Id).Take(1000).Where(x => x.Id > 0).Select(x => new Carried
        {
            Id = x.Id, Ratio = x.Ratio, Ratios = x.Ratios, Lights = x.Lights, Score = x.Score, Bands = x.Bands, Weights = x.Weights, V = x.Vs[1]
        }), null),
        ("a projection, limited", q => Sum(q.OrderBy(r => r.Id).Take(1000)), null),
        ("a projection, Distinct", q => Sum(q).Distinct(), null),
        ("a projection, Distinct, EF.Constant", q => InlinedSum(q).Distinct(), q => Sum(q).Distinct()),
        ("Concat, the sum first", q => Sum(q).Concat(Plain(q)), null),
        ("Concat, the sum last", q => Plain(q).Concat(Sum(q)), null),
        ("Union, the sum last", q => Plain(q).Union(Sum(q)), q => Sum(q)),
        ("three arms, the sum in the middle", q => Plain(q).Concat(Sum(q)).Concat(Plain(q)), null),
        ("a GroupBy key", q => q.GroupBy(r => new { r.Id, r.Ratio, r.Ratios, r.Lights, r.Score, r.Bands, r.Weights, V = r.Small + 0.1f }).Select(g => new Carried
        {
            Id = g.Key.Id, Ratio = g.Key.Ratio, Ratios = g.Key.Ratios, Lights = g.Key.Lights, Score = g.Key.Score, Bands = g.Key.Bands, Weights = g.Key.Weights, V = g.Key.V
        }), null),
        ("a GroupBy aggregate", q => q.GroupBy(r => new { r.Id, r.Ratio, r.Ratios, r.Lights, r.Score, r.Bands, r.Weights }).Select(g => new Carried
        {
            Id = g.Key.Id, Ratio = g.Key.Ratio, Ratios = g.Key.Ratios, Lights = g.Key.Lights, Score = g.Key.Score, Bands = g.Key.Bands, Weights = g.Key.Weights, V = g.Max(r => r.Small + 0.1f)
        }), null)
    ];
}
