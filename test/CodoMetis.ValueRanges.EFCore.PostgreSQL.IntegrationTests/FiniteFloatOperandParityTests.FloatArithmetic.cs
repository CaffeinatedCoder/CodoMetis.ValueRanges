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
    /// widens.
    /// </summary>
    /// <remarks>
    /// The sweep: twelve constants, three in each magnitude band (0.1, 1, 10, 100) and of both signs; for each, 400
    /// <c>float</c> operands in the same band; the four operators, and the constant alone, which a <c>double</c> target
    /// widens. Each row's range and range set are the singleton at the value memory computes, and its set holds that
    /// value alone, so a query answers every row exactly when it computes what memory does. A captured variable is not
    /// part of it: EF Core binds it as a <c>real</c> parameter, which PostgreSQL computes with in <c>real</c> already.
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
        // Constant: the constant alone, which a double target widens.
        var operators = new[] { ExpressionType.Add, ExpressionType.Subtract, ExpressionType.Multiply, ExpressionType.Divide, ExpressionType.Constant };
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
        foreach (var form in new[] { "literal", "EF.Constant" })
        foreach (var target in new[] { "Float32Range", "Float32RangeSet", "Float32Set", "Float64Range", "Float64RangeSet", "Float64Set" })
        {
            var key = $"{target}, {form}";
            mismatches[key] = 0;
            for (var k = 0; k < constants.Length; k++)
            for (var o = 0; o < operators.Length; o++)
            {
                var (kk, oo) = (k, o);
                var where    = Predicate(target, form, operators[o], constants[k]);
                // EF.Constant runs in a query only; in memory it is the value it holds.
                var inMemory = Predicate(target, "literal", operators[o], constants[k]).Compile();
                var expected = rows.Where(r => r.K == kk && r.Op == oo).Where(inMemory).Select(r => r.Id).ToHashSet();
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

        var total = mismatches.Values.Sum();
        Assert.AreEqual(0, total,
            $"{total} of {compared} comparisons differ from memory:{Environment.NewLine}"
          + string.Join(Environment.NewLine, mismatches.Select(m => $"  {m.Key}: {m.Value}"))
          + Environment.NewLine + string.Join(Environment.NewLine, examples));
    }

    private static float Compute(ExpressionType op, float small, float constant)
        => op switch
        {
            ExpressionType.Add      => small + constant,
            ExpressionType.Subtract => small - constant,
            ExpressionType.Multiply => small * constant,
            ExpressionType.Divide   => small / constant,
            _                       => constant
        };

    /// <summary>
    /// <c>r =&gt; r.Target.Contains(r.Small op k)</c>, with <c>k</c> written as the compiler writes a literal or as
    /// <c>EF.Constant</c> over a captured variable, and the <c>float</c> result widened to <c>double</c> for a
    /// <c>Float64Range</c>, <c>Float64RangeSet</c> or <c>Float64Set</c>, as the compiler widens it.
    /// </summary>
    private static Expression<Func<SweepRow, bool>> Predicate(string target, string form, ExpressionType op, float constant)
    {
        var r = Expression.Parameter(typeof(SweepRow), "r");
        Expression k = form == "literal"
            ? Expression.Constant(constant, typeof(float))
            : Expression.Call(
                typeof(EF).GetMethod(nameof(EF.Constant))!.MakeGenericMethod(typeof(float)),
                Expression.Field(Expression.Constant(new Box(constant)), nameof(Box.Value)));
        var value = op == ExpressionType.Constant ? k : Expression.MakeBinary(op, Expression.Property(r, nameof(SweepRow.Small)), k);
        if (target.StartsWith("Float64", StringComparison.Ordinal)) value = Expression.Convert(value, typeof(double));

        LambdaExpression template = target switch
        {
            "Float32Range"    => (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Ratio.Contains(v)),
            "Float32RangeSet" => (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Ratios.Contains(v)),
            "Float32Set"      => (Expression<Func<SweepRow, float, bool>>)((row, v) => row.Lights.Contains(v)),
            "Float64Range"    => (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Score.Contains(v)),
            "Float64RangeSet" => (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Bands.Contains(v)),
            _                 => (Expression<Func<SweepRow, double, bool>>)((row, v) => row.Weights.Contains(v))
        };
        var body = new Substitute(template.Parameters[0], r, template.Parameters[1], value).Visit(template.Body);
        return Expression.Lambda<Func<SweepRow, bool>>(body, r);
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
