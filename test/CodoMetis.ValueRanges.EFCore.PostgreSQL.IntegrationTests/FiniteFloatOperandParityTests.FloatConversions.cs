using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

public sealed partial class FiniteFloatOperandParityTests
{
    /// <summary>
    /// A <c>float</c> constant is typed <c>real</c> only where .NET computes it as a <c>float</c>: in <c>float</c>
    /// arithmetic and under a conversion to <c>float</c> or <c>double</c>, never below a conversion to any other type
    /// (#927). Below <c>(decimal)</c>, <c>(int)</c> or <c>Convert.ToInt32</c>, the value is what EF Core computes for the
    /// expression; typed <c>real</c> there, <c>CAST(0.1234567::float4 + r."Small" AS numeric)</c> kept six digits
    /// where EF Core's <c>0.1234567 + r."Small"</c> keeps the sum.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The family: every conversion chain (none, <c>decimal</c>, <c>int</c>, <c>long</c>, <c>short</c>,
    /// <c>double</c>, <c>decimal?</c>, <c>double?</c>, <c>Convert.ToDecimal</c>, <c>Convert.ToInt32</c>,
    /// <c>Convert.ToDouble</c>, <c>(double)(decimal)</c>, <c>(decimal)(double)</c>) over what is under it (the constant
    /// alone, <c>k + r.Small</c>, <c>k * r.Small</c>, <c>r.Small + k</c>, <c>r.Small * k</c>), cast back to
    /// <c>float</c> and widened for a <c>double</c> target, with <c>k</c> written as a literal and as
    /// <c>EF.Constant</c>, handed to <c>Contains</c> on the six float range, range set and set types. Five constants,
    /// 200 operands each; each row holds the value memory computes.
    /// </para>
    /// <para>
    /// The reference: memory where the chain holds no conversion to a type that is not a float, since there .NET
    /// computes in <c>float</c> and the operand must too. Below any other conversion, the value EF Core computes for the
    /// same expression in a projection: the operand test must not change it. That value is not always memory's (EF
    /// Core writes a <c>float</c> constant as its shortest round-trip text, which is not the <c>decimal</c> .NET
    /// converts it to: exact on .NET 11, rounded to seven digits on .NET 10, and PostgreSQL rounds where .NET truncates to an integer), but it is the value
    /// <c>main</c> sent, and the guard has no business changing it.
    /// </para>
    /// <para>
    /// A cell cannot fail where no <c>float</c> constant reaches the operand test: a literal constant alone, which EF
    /// Core folds with its conversions into a constant of the target's type, and a bare <c>EF.Constant</c> into a
    /// <c>float</c> target, which is refused or bound before the test. Those cells run and are counted apart.
    /// </para>
    /// </remarks>
    [TestMethod]
    public async Task AFloatConstantBelowAConversion_IsTypedRealOnlyWhereDotNetComputesAFloat()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("finite_float_conversion_family");

        float[] constants = [0.1234567f, 0.33333334f, 2.7182817f, -13.4567f, 0.011305857f];
        const int perConstant = 200;
        var random = new Random(9272);
        var rows   = new List<SweepRow>();
        var memory = new Dictionary<int, float>();
        for (var c = 0; c < Chains.Length; c++)
        for (var u = 0; u < Unders.Length; u++)
        for (var k = 0; k < constants.Length; k++)
        {
            var inMemory = Value(c, u, "literal", constants[k]).Compile();
            for (var i = 0; i < perConstant; i++)
            {
                var small = (float)(Math.Abs(constants[k]) * 10 * (random.NextDouble() * 2 - 1));
                var row   = new SweepRow { Id = rows.Count + 1, K = k, Op = c * Unders.Length + u, Small = small, Dec = (decimal)small };
                var value = inMemory(row);
                memory[row.Id] = value;
                row.Ratio   = Float32Range.CreateFinite(value, value, true, true);
                row.Ratios  = RangeSet<Float32Range, float>.From([row.Ratio]);
                row.Lights  = Float32Set.From([value]);
                row.Score   = Float64Range.CreateFinite(value, value, true, true);
                row.Bands   = RangeSet<Float64Range, double>.From([row.Score]);
                row.Weights = Float64Set.From([(double)value]);
                rows.Add(row);
            }
        }

        await using (var seed = new SweepContext(connectionString))
        {
            await seed.Database.EnsureDeletedAsync();
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(rows);
            await seed.SaveChangesAsync();
        }

        await using var context = new SweepContext(connectionString);
        var failing  = new List<string>();
        var (cells, canFail, compared) = (0, 0, 0);
        foreach (var form in new[] { "literal", "EF.Constant" })
        for (var c = 0; c < Chains.Length; c++)
        for (var u = 0; u < Unders.Length; u++)
        {
            var op = c * Unders.Length + u;

            // The reference value of each row, memory's or EF Core's.
            var reference = new Dictionary<int, float>();
            for (var k = 0; k < constants.Length; k++)
            {
                var kk    = k;
                var ids   = await context.Rows.Where(r => r.K == kk && r.Op == op).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
                var value = Chains[c].Converts
                    ? await context.Rows.Where(r => r.K == kk && r.Op == op).OrderBy(r => r.Id).Select(Value(c, u, form, constants[k])).ToListAsync()
                    : ids.Select(id => memory[id]).ToList();
                foreach (var (id, v) in ids.Zip(value)) reference[id] = v;
            }

            foreach (var (target, widened, template) in Targets.Where(t => t.Name.EndsWith(".Contains", StringComparison.Ordinal)))
            {
                cells++;
                var mayFail = !(Unders[u].Name == "k" && (form == "literal" || !widened && Chains[c].Name == "none"));
                if (mayFail) canFail++;

                var differ = 0;
                var sample = "";
                for (var k = 0; k < constants.Length; k++)
                {
                    var kk    = k;
                    var value = Value(c, u, form, constants[k]).Body;
                    if (widened) value = Expression.Convert(value, typeof(double));
                    var where = Expression.Lambda<Func<SweepRow, bool>>(new Substitute(template.Parameters[0], FamilyRow, template.Parameters[1], value).Visit(template.Body), FamilyRow);

                    var expected = rows.Where(x => x.K == kk && x.Op == op && reference[x.Id] == memory[x.Id]).Select(x => x.Id).ToHashSet();
                    var answered = (await context.Rows.Where(x => x.K == kk && x.Op == op).Where(where).Select(x => x.Id).ToListAsync()).ToHashSet();
                    compared += perConstant;
                    var d = expected.Count + answered.Count - 2 * expected.Intersect(answered).Count();
                    if (d > 0 && sample.Length == 0)
                    {
                        var sql = context.Rows.Where(where).ToQueryString();
                        sample = string.Create(CultureInfo.InvariantCulture, $" (k = {constants[k]:R}f: {sql[(sql.LastIndexOf("ELSE", StringComparison.Ordinal) + 4)..].Split('\n')[0].Trim()})");
                    }

                    differ += d;
                }

                if (differ > 0)
                    failing.Add($"{target}, {form}, {Chains[c].Name}({Unders[u].Name}){(mayFail ? "" : " [cannot fail]")}: {differ} of {constants.Length * perConstant}{sample}");
            }
        }

        Assert.IsEmpty(failing,
            $"{failing.Count} of {cells} cells ({canFail} can fail; {compared} comparisons) answer away from the reference:{Environment.NewLine}"
          + string.Join(Environment.NewLine, failing));
    }

    private static readonly ParameterExpression FamilyRow = Expression.Parameter(typeof(SweepRow), "r");

    /// <summary>What is under the conversion, over the row and the constant.</summary>
    private static readonly (string Name, Func<Expression, Expression> Build)[] Unders =
    [
        ("k", k => k),
        ("k + Small", k => Expression.Add(k, Expression.Property(FamilyRow, nameof(SweepRow.Small)))),
        ("k * Small", k => Expression.Multiply(k, Expression.Property(FamilyRow, nameof(SweepRow.Small)))),
        ("Small + k", k => Expression.Add(Expression.Property(FamilyRow, nameof(SweepRow.Small)), k)),
        ("Small * k", k => Expression.Multiply(Expression.Property(FamilyRow, nameof(SweepRow.Small)), k))
    ];

    /// <summary>The conversion chains, and whether one converts to a type that is not a float.</summary>
    private static readonly (string Name, bool Converts, Func<Expression, Expression> Build)[] Chains =
    [
        ("none", false, x => x),
        ("(double)", false, x => Expression.Convert(x, typeof(double))),
        ("(double?)", false, x => Expression.Convert(x, typeof(double?))),
        ("Convert.ToDouble", false, x => Expression.Call(typeof(Convert).GetMethod(nameof(Convert.ToDouble), [typeof(float)])!, x)),
        ("(decimal)", true, x => Expression.Convert(x, typeof(decimal))),
        ("(decimal?)", true, x => Expression.Convert(x, typeof(decimal?))),
        ("(int)", true, x => Expression.Convert(x, typeof(int))),
        ("(long)", true, x => Expression.Convert(x, typeof(long))),
        ("(short)", true, x => Expression.Convert(x, typeof(short))),
        ("Convert.ToDecimal", true, x => Expression.Call(typeof(Convert).GetMethod(nameof(Convert.ToDecimal), [typeof(float)])!, x)),
        ("Convert.ToInt32", true, x => Expression.Call(typeof(Convert).GetMethod(nameof(Convert.ToInt32), [typeof(float)])!, x)),
        ("(double)(decimal)", true, x => Expression.Convert(Expression.Convert(x, typeof(decimal)), typeof(double))),
        ("(decimal)(double)", true, x => Expression.Convert(Expression.Convert(x, typeof(double)), typeof(decimal)))
    ];

    /// <summary><c>r =&gt; (float)chain(under(k))</c>, with <c>k</c> written as a literal or as <c>EF.Constant</c>.</summary>
    private static Expression<Func<SweepRow, float>> Value(int chain, int under, string form, float constant)
    {
        Expression k = form == "literal"
            ? Expression.Constant(constant, typeof(float))
            : Expression.Call(
                typeof(EF).GetMethod(nameof(EF.Constant))!.MakeGenericMethod(typeof(float)),
                Expression.Field(Expression.Constant(new Box(constant)), nameof(Box.Value)));
        var value = Chains[chain].Build(Unders[under].Build(k));
        if (value.Type != typeof(float)) value = Expression.Convert(value, typeof(float));
        return Expression.Lambda<Func<SweepRow, float>>(value, FamilyRow);
    }
}
