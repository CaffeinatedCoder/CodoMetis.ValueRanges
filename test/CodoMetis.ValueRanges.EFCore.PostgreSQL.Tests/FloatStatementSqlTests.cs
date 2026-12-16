using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The SQL of a statement that asks a float range or set (#1016): every <c>float</c> constant is <c>real</c>, a
/// <c>sum</c> adds in <c>double precision</c>, a <c>decimal</c> is converted from it, and a statement without such a
/// question is sent as EF Core writes it. <c>FloatStatementParityTests</c> holds the answers against memory.
/// </summary>
[TestClass]
public sealed class FloatStatementSqlTests
{
    [TestMethod]
    public void AStatementThatAsksAFloatRange_TypesEveryFloatConstant()
    {
        using var context = new StatementContext();
        var k = 0.7f;

        foreach (var (what, query, parts) in new (string, IQueryable, string[])[]
                 {
                     ("behind a derived table", context.Rows.Select(r => new { r.Id, r.Ratio, V = r.Small + 0.1f }).Distinct().Where(x => x.Ratio.Contains(x.V) && x.V == 0.6f), ["\"Small\" + 0.1::float4", "= 0.6::float4"]),
                     ("both sides of another comparison", context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Other == r.Small + 0.1f), ["= r.\"Small\" + 0.1::float4"]),
                     ("a bare constant beside a stored column", context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Small == 0.2f), ["r.\"Small\" = 0.2::float4"]),
                     ("an inlined parameter", context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Other == r.Small * EF.Constant(k)), ["r.\"Small\" * 0.7::float4"]),
                     ("the question in the last Select", context.Rows.Where(r => r.Other == r.Small + 0.1f).Select(r => r.Ratio.Contains(r.Small)), ["+ 0.1::float4"]),
                     ("below a conversion", context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => (r.Small + 0.1f).ToString()), ["(r.\"Small\" + 0.1::float4)::text"]),
                     // On 10.x as EF Core writes it, real to numeric: .NET 10 keeps seven digits, not the fifteen of double precision (#1051, #1074).
                     ("decimal", context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => (decimal)(r.Small + 0.1f)), ["CAST(r.\"Small\" + 0.1::float4 AS numeric)"]),
                     ("sum", context.Rows.Where(r => r.Ratio.Contains(r.Small)).GroupBy(r => r.K).Select(g => g.Sum(r => r.Small * 0.1f)), ["sum((r.\"Small\" * 0.1::float4)::double precision)::float4"]),
                     ("an integer", context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => (int)(r.Small * 10f)), ["trunc(r.\"Small\" * 10::float4)::int"]),
                     ("a rounded integer", context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => Convert.ToInt32(r.Small)), ["SELECT r.\"Small\"::int"]),
                     ("a function", context.Rows.Where(r => r.Ratio.Contains(r.Small) && MathF.Sqrt(r.Small) >= 0.6f), ["sqrt(r.\"Small\")::float4 >= 0.6::float4"]),
                     ("a float kept as numeric", context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Exact == r.Small), ["r.\"Exact\"::float4 = r.\"Small\""]),
                     ("a constant given to a mapped function", context.Rows.Where(r => r.Ratio.Contains(r.Small) && StatementContext.Scaled(0.3f) > r.Small), ["scaled(0.3)::float4"]),
                     ("a constant given to a mapped table function", context.Rows.Where(r => r.Ratio.Contains(r.Small)).SelectMany(r => context.Named(0.3f), (r, named) => named.Id), ["named(0.3)"]),
                     ("a float kept as double precision", context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Wide == r.Small), ["r.\"Wide\" = r.\"Small\""]),
                     ("sum of distinct values", context.Rows.Where(r => r.Ratio.Contains(r.Small)).GroupBy(r => r.K).Select(g => g.Select(r => r.Small).Distinct().Sum()), ["sum(DISTINCT r.\"Small\"::double precision)::float4"])
                 })
        {
            var sql = query.ToQueryString().Replace("CAST(r.\"Small\" + 0.1::float4 AS text)", "(r.\"Small\" + 0.1::float4)::text", StringComparison.Ordinal)
                           .Replace("CAST(r.\"Small\" + 0.1::float4 AS double precision)", "(r.\"Small\" + 0.1::float4)::double precision", StringComparison.Ordinal)
                           .Replace("CAST(r.\"Small\" * 0.1::float4 AS double precision)", "(r.\"Small\" * 0.1::float4)::double precision", StringComparison.Ordinal);
            foreach (var part in parts) StringAssert.Contains(sql, part, what);
        }
    }

    [TestMethod]
    public void AFloatHeldAsAnotherType_AndAStatementWithoutAQuestion_StayAsEfCoreWritesThem()
    {
        using var context = new StatementContext();

        // A float kept as numeric or text and compared with a constant is compared as what it is, by its index.
        var held = context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Exact == 0.1f && r.Text == 0.1f).Select(r => r.Exact).ToQueryString();
        StringAssert.Contains(held, "SELECT r.\"Exact\"");
        StringAssert.Contains(held, "r.\"Exact\" = 0.1 ");
        StringAssert.Contains(held, "r.\"Text\" = '0.1'");
        Assert.IsFalse(held.Contains("\"Exact\"::", StringComparison.Ordinal), held);

        // No question, and one that passes a range a value, which no column or computation reaches.
        foreach (var query in new IQueryable[]
                 {
                     context.Rows.Where(r => r.Other == r.Small + 0.1f).GroupBy(r => r.K).Select(g => new { Sum = g.Sum(r => r.Small * 0.1f), Max = (decimal)g.Max(r => r.Small) }),
                     context.Rows.Where(r => r.Ratio.Contains(0.5f) && r.Other == r.Small + 0.1f)
                 })
        {
            var sql = query.ToQueryString();
            StringAssert.Contains(sql, "r.\"Small\" + 0.1");
            Assert.IsFalse(sql.Contains("float4", StringComparison.Ordinal) || sql.Contains("double precision", StringComparison.Ordinal), sql);
        }
    }

    /// <summary><c>Convert.ToInt32</c> is told apart from a cast by its mapping (<c>RoundedConversion</c>), and sent as before.</summary>
    [TestMethod]
    public void ARoundedConversion_IsSentAsNpgsqlSendsIt()
    {
        using var context = new StatementContext();
        Assert.AreEqual(context.Rows.Select(r => new { A = (int)r.Small, B = (long)r.Exact }).ToQueryString(),
                        context.Rows.Select(r => new { A = Convert.ToInt32(r.Small), B = Convert.ToInt64(r.Exact) }).ToQueryString());
        // The other side of a comparison and the other branch of a condition take its mapping, and still truncate.
        foreach (var query in new IQueryable[]
                 {
                     context.Rows.Where(r => r.Ratio.Contains(r.Small) && Convert.ToInt32(r.Small * 2f) == (int)(r.Small * 3f)),
                     context.Rows.Where(r => r.Ratio.Contains(r.Small) && (int)(r.Small * 3f) == Convert.ToInt32(r.Small * 2f)),
                     context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => r.K > 3 ? Convert.ToInt32(r.Small * 2f) : (int)(r.Small * 3f))
                 })
        {
            StringAssert.Contains(query.ToQueryString(), "trunc(r.\"Small\" * 3::float4)");
            Assert.IsFalse(query.ToQueryString().Contains("trunc(r.\"Small\" * 2::float4)", StringComparison.Ordinal), query.ToQueryString());
        }

        // The two conversions of one value are two columns.
        var both = context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => new { A = (int)r.Small, B = Convert.ToInt32(r.Small) }).ToQueryString();
        StringAssert.Contains(both, "trunc(r.\"Small\")::int AS \"A\", r.\"Small\"::int AS \"B\"");

        // Two equal ones are one grouping key.
        StringAssert.Contains(context.Rows.GroupBy(r => Convert.ToInt32(r.Small)).Select(g => new { g.Key, N = g.Count() }).ToQueryString(), "GROUP BY");
    }

    /// <summary>
    /// A float question inside the operand of another, in a condition, an index, a subquery or a query filter, is written. The
    /// rewrite once handed such a node back and forth until the stack was full, which ends the process.
    /// </summary>
    [TestMethod]
    public void AQuestionInsideTheOperandOfAnother_IsWritten()
    {
        using var context = new StatementContext();
        using var filtered = new StatementContext(filtered: true);

        foreach (var (what, query, questions) in new (string, IQueryable, int)[]
                 {
                     ("a condition", context.Rows.Where(r => r.Ratio.Contains(r.Ratio.Contains(r.Small) ? r.Small : 0f)), 2),
                     ("an index", context.Rows.Where(r => r.Ratio.Contains(r.Values[r.Ratio.Contains(r.Small) ? 1 : 0])), 2),
                     ("a condition, a set", context.Rows.Where(r => r.Lights.Contains(r.Ratio.Contains(r.Small) ? r.Small : 0f)), 2),
                     ("a subquery", context.Rows.Where(r => r.Ratio.Contains(context.Rows.Where(o => o.Ratio.Contains(o.Small)).Max(o => o.Small))), 2),
                     ("a query filter", filtered.Rows.Where(r => r.Lights.Contains(filtered.Rows.Max(o => o.Small))), 3),
                     ("a float question inside a double one", context.Rows.Where(r => r.Score.Contains(r.Ratio.Contains(r.Small) ? (double)r.Small : 0)), 2),
                     ("a double question inside a float one", context.Rows.Where(r => r.Ratio.Contains(r.Score.Contains(1.5 * r.Id) ? r.Small : 0f)), 2),
                     ("three deep", context.Rows.Where(r => r.Ratio.Contains(r.Ratio.Contains(r.Ratio.Contains(r.Small) ? r.Small : 0f) ? r.Small : 0f)), 3)
                 })
        {
            var sql = query.ToQueryString();
            Assert.IsGreaterThanOrEqualTo(questions, sql.Split("@>").Length - 1, $"{what}: {sql}");
            Assert.IsFalse(sql.Contains("valueranges_", StringComparison.Ordinal), $"{what}: {sql}");
        }
    }

    /// <summary>Each argument is visited once, so the work grows with the calls and does not double with each level.</summary>
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = false)]
    public void ADeeplyNestedCall_IsWrittenInTimeThatGrowsWithIt()
    {
        using var context = new StatementContext();
        var r = System.Linq.Expressions.Expression.Parameter(typeof(Row), "r");
        System.Linq.Expressions.Expression nested = System.Linq.Expressions.Expression.Property(r, nameof(Row.Small));
        for (var level = 0; level < 40; level++)
            nested = System.Linq.Expressions.Expression.Call(typeof(MathF), level % 2 == 0 ? nameof(MathF.Max) : nameof(MathF.Min), null, nested, System.Linq.Expressions.Expression.Constant(level / 10f));

        var sql = context.Rows.Where(row => row.Ratio.Contains(row.Small)).Select(System.Linq.Expressions.Expression.Lambda<Func<Row, float>>(nested, r)).ToQueryString();
        StringAssert.Contains(sql, "3.9::float4");
    }

    /// <summary>A value refused when the SQL is written is refused beside a question too, where its constant is typed first.</summary>
    [TestMethod]
    public void ANaNComparedWithALength_IsRefusedBesideAQuestion_AsItIsAlone()
    {
        using var context = new StatementContext();
        var nan = float.NaN;

        foreach (var (what, where) in new (string, System.Linq.Expressions.Expression<Func<Row, bool>>)[]
                 {
                     ("float, EF.Constant", r => r.Ratio.Length > EF.Constant(nan)), ("double, EF.Constant", r => r.Score.Length > EF.Constant(nan)),
                     ("float", r => r.Ratio.Length > nan), ("double", r => r.Score.Length > nan), ("float, a literal", r => r.Ratio.Length > float.NaN)
                 })
        {
            var alone  = Assert.Throws<Exception>(() => context.Rows.Where(where).ToQueryString(), $"{what}, alone");
            var beside = Assert.Throws<Exception>(() => context.Rows.Where(r => r.Ratio.Contains(r.Small)).Where(where).ToQueryString(), $"{what}, beside a question");
            // On 10.x a float range's Length is not translated, so both are EF Core's refusal, whose text quotes the query.
            Assert.AreEqual((alone.GetType(), Unquoted(alone.Message)), (beside.GetType(), Unquoted(beside.Message)), what);
        }
    }

    private static string Unquoted(string message) => System.Text.RegularExpressions.Regex.Replace(message, "The LINQ expression '.*?' could not", "The LINQ expression could not", System.Text.RegularExpressions.RegexOptions.Singleline);

    private sealed class Row
    {
        public int Id { get; set; }

        public int K { get; set; }

        public float Small { get; set; }

        public float Other { get; set; }

        /// <summary><c>numeric</c>.</summary>
        public float Exact { get; set; }

        /// <summary>Text.</summary>
        public float Text { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public float[] Values { get; set; } = [];

        /// <summary><c>double precision</c>.</summary>
        public float Wide { get; set; }
    }

    private sealed class Found
    {
        public int Id { get; set; }
    }

    private sealed class StatementContext(bool filtered = false) : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        public IQueryable<Found> Named(float value) => FromExpression(() => Named(value));

        public static float Scaled(float value) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges()).EnableServiceProviderCaching(!filtered);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float4range", "real").HasPostgresRange("float8range", "double precision");
            modelBuilder.HasDbFunction(() => Scaled(default)).HasName("scaled");
            modelBuilder.HasDbFunction(() => Named(default)).HasName("named");
            modelBuilder.Entity<Found>().HasNoKey().ToView("found");
            modelBuilder.Entity<Row>().Property(r => r.Wide).HasConversion<double>();
            if (filtered) modelBuilder.Entity<Row>().HasQueryFilter(r => r.Ratio.Contains(r.Small));
            modelBuilder.Entity<Row>().Property(r => r.Exact).HasColumnType("numeric");
            modelBuilder.Entity<Row>().Property(r => r.Text).HasConversion<string>();
        }
    }
}
