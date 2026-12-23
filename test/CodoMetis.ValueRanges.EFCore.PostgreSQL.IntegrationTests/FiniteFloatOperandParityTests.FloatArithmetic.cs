using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

public sealed partial class FiniteFloatOperandParityTests
{
    /// <summary>
    /// A <c>float</c> computed in a query is computed in <c>real</c>, as .NET computes it, wherever the value goes and
    /// however its constant is written (#927). #894 typed a literal <c>float</c> constant in a <c>Float32Range</c> or
    /// <c>Float32Set</c> operand. Two forms were left in <c>double precision</c>: a constant written with
    /// <c>EF.Constant</c>, which EF Core inlines after translation, and a <c>float</c> expression handed to a
    /// <c>Float64Range</c>, <c>Float64RangeSet</c> or <c>Float64Set</c>, which .NET computes in <c>float</c> and then
    /// widens. A <c>float</c> constant below a conversion to <c>decimal</c> stays as EF Core writes it (the family is
    /// <see cref="AFloatConstantBelowAConversion_IsTypedRealOnlyWhereDotNetComputesAFloat"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sweep: twelve constants, three in each magnitude band (0.1, 1, 10, 100) and of both signs; for each, 400
    /// <c>float</c> operands in the same band; the four operators, the constant alone, which a <c>double</c> target
    /// widens, and <c>(float)(r.Dec + (decimal)k)</c> over an unconstrained <c>numeric</c> column, whose reference is
    /// the value EF Core computes for it in a projection (see the comment there). Each row's range and
    /// range set are the singleton at the value memory computes, and its set holds that value alone, so a query
    /// answers every row exactly when it computes what memory does. The value goes to <c>Contains</c> on each of the
    /// six types, to <c>Overlaps</c> and <c>==</c> with a factory, and to <c>Float64Set.Add</c>; and
    /// <c>ExecuteUpdate</c> stores it through a factory and <c>Add</c>, and the stored rows are compared with memory's.
    /// </para>
    /// <para>
    /// Left out because they cannot fail: the constant alone asked of a <c>float</c> target, a bare constant or
    /// parameter there, which the operand test never sees; and the literal <c>(decimal)k</c>, which the compiler folds
    /// into a <c>decimal</c> constant. Counted though it cannot fail: the <c>Float32Range</c> the <c>ExecuteUpdate</c>
    /// pass stores from the constant alone (its <c>Float64Range</c> and <c>Float64Set</c> can). A captured variable is
    /// not part of the sweep: EF Core binds it as a <c>real</c> parameter, which PostgreSQL computes with in
    /// <c>real</c> already.
    /// </para>
    /// </remarks>
    [TestMethod]
    public async Task AFloatComputedInAQuery_IsComputedInReal_ForEveryTargetAndEveryConstantForm()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_arithmetic_sweep");

        var random    = new Random(927);
        var constants = new float[12];
        for (var i = 0; i < constants.Length; i++)
            constants[i] = (float)((i % 2 == 0 ? 1 : -1) * Math.Pow(10, i / 3 - 1) * (0.1 + 0.9 * random.NextDouble()));

        const int perConstant = 400;
        // Constant: the constant alone, which a double target widens. Convert: (float)(r.Dec + (decimal)k).
        var operators = new[] { ExpressionType.Add, ExpressionType.Subtract, ExpressionType.Multiply, ExpressionType.Divide, ExpressionType.Constant, ExpressionType.Convert };
        var rows      = new List<SweepRow>();
        for (var k = 0; k < constants.Length; k++)
        for (var o = 0; o < operators.Length; o++)
        for (var i = 0; i < perConstant; i++)
        {
            var magnitude = Math.Pow(10, k / 3 - 1);
            var small     = (float)(magnitude * (random.NextDouble() * 2 - 1));
            var memory    = Compute(operators[o], small, constants[k]);
            rows.Add(new SweepRow
            {
                Id      = rows.Count + 1,
                K       = k,
                Op      = o,
                Small   = small,
                Dec     = (decimal)small,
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
        var mismatches = new Dictionary<string, int>(StringComparer.Ordinal);
        var examples   = new List<string>();
        var compared   = 0;
        var converted = Array.IndexOf(operators, ExpressionType.Convert);
        foreach (var form in new[] { "literal", "EF.Constant" })
        {
            // (decimal)k: EF Core writes an inlined float as its shortest round-trip text, which is not the decimal
            // .NET converts it to (exact on .NET 11, seven digits on .NET 10), outside any range or set too. That form's reference is the value EF Core computes in a
            // projection: the operand test must not change it, as typing k real did (0.1234567::float4::numeric is
            // 0.123457).
            var reference = rows.ToDictionary(r => r.Id, r => Compute(operators[r.Op], r.Small, constants[r.K]));
            for (var k = 0; k < constants.Length; k++)
            {
                var kk    = k;
                var value = Lambda<float>((Expression<Func<SweepRow, float, float>>)((row, v) => v), form, ExpressionType.Convert, constants[k], false);
                var ids   = await context.Rows.Where(r => r.K == kk && r.Op == converted).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
                var sums  = await context.Rows.Where(r => r.K == kk && r.Op == converted).OrderBy(r => r.Id).Select(value).ToListAsync();
                foreach (var (id, sum) in ids.Zip(sums)) reference[id] = sum;
            }

            foreach (var (target, widened, template) in Targets)
            {
                var key = $"{target}, {form}";
                mismatches[key] = 0;
                for (var k = 0; k < constants.Length; k++)
                for (var o = 0; o < operators.Length; o++)
                {
                    if (operators[o] == ExpressionType.Constant && !widened || o == converted && form == "literal") continue;

                    var (kk, oo) = (k, o);
                    var where    = Lambda<bool>(template, form, operators[o], constants[k], widened);
                    // EF.Constant runs in a query only; in memory it is the value it holds.
                    var inMemory = Lambda<bool>(template, "literal", operators[o], constants[k], widened).Compile();
                    var expected = o == converted
                        ? rows.Where(r => r.K == kk && r.Op == oo && reference[r.Id] == Compute(operators[o], r.Small, constants[k])).Select(r => r.Id).ToHashSet()
                        : rows.Where(r => r.K == kk && r.Op == oo).Where(inMemory).Select(r => r.Id).ToHashSet();
                    var answered = (await context.Rows.Where(r => r.K == kk && r.Op == oo).Where(where).Select(r => r.Id).ToListAsync()).ToHashSet();
                    compared += perConstant;
                    var differ = expected.Count + answered.Count - 2 * expected.Intersect(answered).Count();
                    mismatches[key] += differ;
                    if (differ > 0 && mismatches[key] == differ)
                    {
                        var id  = expected.Except(answered).Concat(answered.Except(expected)).First();
                        var row = rows[id - 1];
                        var sql = context.Rows.Where(where).ToQueryString();
                        examples.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{key}: {row.Small:R} {operators[o]} {constants[k]:R}f = {Compute(operators[o], row.Small, constants[k]):R}, memory {(expected.Contains(id) ? "holds" : "misses")} row {id}, {sql[(sql.IndexOf("WHERE", StringComparison.Ordinal))..]}"));
                    }
                }
            }

            // ExecuteUpdate stores the value through a factory and Add: the singleton at it, and the set with it added.
            var stored = $"ExecuteUpdate, {form}";
            mismatches[stored] = 0;
            await using var transaction = await context.Database.BeginTransactionAsync();
            for (var k = 0; k < constants.Length; k++)
            for (var o = 0; o < operators.Length; o++)
            {
                if (o == converted && form == "literal") continue;

                var (kk, oo) = (k, o);
                var ratio    = Lambda<Float32Range>((Expression<Func<SweepRow, float, Float32Range>>)((row, v) => Float32Range.CreateFinite(v, v, true, true)), form, operators[o], constants[k], false);
                var score    = Lambda<Float64Range>((Expression<Func<SweepRow, double, Float64Range>>)((row, v) => Float64Range.CreateFinite(v, v, true, true)), form, operators[o], constants[k], true);
                var weights  = Lambda<Float64Set>((Expression<Func<SweepRow, double, Float64Set>>)((row, v) => row.Weights.Add(v)), form, operators[o], constants[k], true);
                if (operators[o] == ExpressionType.Constant)
                {
                    // EF Core 10 reads a setter lambda that mentions no row as a client value and cannot run it as a
                    // setter, so the bare constant, which never reaches Tested either way, is handed over as that value.
                    var c = constants[k];
                    var (constantRatio, constantScore) = (Float32Range.CreateFinite(c, c, true, true), Float64Range.CreateFinite(c, c, true, true));
                    await context.Rows.Where(r => r.K == kk && r.Op == oo)
                                 .ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, constantRatio).SetProperty(r => r.Score, constantScore).SetProperty(r => r.Weights, weights));
                }
                else
                    await context.Rows.Where(r => r.K == kk && r.Op == oo)
                                 .ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, ratio).SetProperty(r => r.Score, score).SetProperty(r => r.Weights, weights));
                compared += perConstant;
            }

            foreach (var row in await context.Rows.AsNoTracking().ToListAsync())
            {
                if (row.Op == converted && form == "literal") continue;

                var before  = rows[row.Id - 1];
                // What a setter writes is converted as .NET does (#1074). A filter casts the sum back to float, which can raise, and keeps its SQL.
                var v       = Compute(operators[row.Op], before.Small, constants[row.K]);
                var ratio   = Float32Range.CreateFinite(v, v, true, true);
                var score   = Float64Range.CreateFinite(v, v, true, true);
                var weights = before.Weights.Add(v);
                if (row.Ratio == ratio && row.Score == score && row.Weights == weights) continue;
                if (mismatches[stored]++ == 0)
                    examples.Add($"{stored}: row {row.Id} ({operators[row.Op]}) stores {row.Ratio}, {row.Score}, {row.Weights} where memory stores {ratio}, {score}, {weights}");
            }

            await transaction.RollbackAsync();
        }

        var total = mismatches.Values.Sum();
        Assert.AreEqual(0, total,
            $"{total} of {compared} comparisons differ from memory:{Environment.NewLine}"
          + string.Join(Environment.NewLine, mismatches.Select(m => $"  {m.Key}: {m.Value}"))
          + Environment.NewLine + string.Join(Environment.NewLine, examples));
    }

    /// <summary>Where the sweep hands the value: a template over the row and the value, and whether it takes a <c>double</c>.</summary>
    private static readonly (string Name, bool Widened, LambdaExpression Template)[] Targets =
    [
        ("Float32Range.Contains", false, (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Ratio.Contains(v))),
        ("Float32RangeSet.Contains", false, (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Ratios.Contains(v))),
        ("Float32Set.Contains", false, (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Lights.Contains(v))),
        ("Float32Range.Overlaps(CreateFinite)", false, (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Ratio.Overlaps(Float32Range.CreateFinite(v, v, true, true)))),
        ("Float64Range.Contains", true, (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Score.Contains(v))),
        ("Float64RangeSet.Contains", true, (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Bands.Contains(v))),
        ("Float64Set.Contains", true, (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Weights.Contains(v))),
        ("Float64Range == CreateFinite", true, (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Score == Float64Range.CreateFinite(v, v, true, true))),
        ("Float64Set.Add(v).Count == 1", true, (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Weights.Add(v).Count == 1))
    ];

    private static float Compute(ExpressionType op, float small, float constant)
        => op switch
        {
            ExpressionType.Add      => small + constant,
            ExpressionType.Subtract => small - constant,
            ExpressionType.Multiply => small * constant,
            ExpressionType.Divide   => small / constant,
            ExpressionType.Convert  => (float)((decimal)small + (decimal)constant),
            _                       => constant
        };

    /// <summary>
    /// <paramref name="template"/> over <c>r.Small op k</c>, with <c>k</c> written as the compiler writes a literal or
    /// as <c>EF.Constant</c> over a captured variable, and the <c>float</c> result widened to <c>double</c> where the
    /// template takes one, as the compiler widens it.
    /// </summary>
    private static Expression<Func<SweepRow, TResult>> Lambda<TResult>(LambdaExpression template, string form, ExpressionType op, float constant, bool widened)
    {
        var r = Expression.Parameter(typeof(SweepRow), "r");
        Expression k = form == "literal"
            ? Expression.Constant(constant, typeof(float))
            : Expression.Call(
                typeof(EF).GetMethod(nameof(EF.Constant))!.MakeGenericMethod(typeof(float)),
                Expression.Field(Expression.Constant(new Box(constant)), nameof(Box.Value)));
        var value = op switch
        {
            ExpressionType.Constant => k,
            ExpressionType.Convert  => Expression.Convert(
                Expression.Add(Expression.Property(r, nameof(SweepRow.Dec)), Expression.Convert(k, typeof(decimal))), typeof(float)),
            _ => Expression.MakeBinary(op, Expression.Property(r, nameof(SweepRow.Small)), k)
        };
        if (widened) value = Expression.Convert(value, typeof(double));

        var body = new Substitute(template.Parameters[0], r, template.Parameters[1], value).Visit(template.Body);
        return Expression.Lambda<Func<SweepRow, TResult>>(body, r);
    }

    private sealed class Substitute(ParameterExpression row, Expression rowWith, ParameterExpression value, Expression valueWith) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == row ? rowWith : node == value ? valueWith : node;
    }

    /// <summary>The captured variable <c>EF.Constant</c> reads, as the compiler's closure holds it.</summary>
    private sealed class Box(float value)
    {
        public readonly float Value = value;
    }

    public sealed class SweepRow
    {
        public int Id { get; set; }

        public int K { get; set; }

        public int Op { get; set; }

        public float Small { get; set; }

        public decimal Dec { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public RangeSet<Float32Range, float> Ratios { get; set; } = RangeSet<Float32Range, float>.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;
    }

    private sealed class SweepContext(string connectionString) : DbContext
    {
        public DbSet<SweepRow> Rows => Set<SweepRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            modelBuilder.Entity<SweepRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<SweepRow>().HasIndex(r => new { r.K, r.Op });
        }
    }
}
