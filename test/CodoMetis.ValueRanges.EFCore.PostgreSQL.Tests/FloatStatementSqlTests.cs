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
                     ("decimal", context.Rows.Where(r => r.Ratio.Contains(r.Small)).Select(r => (decimal)(r.Small + 0.1f)), ["(r.\"Small\" + 0.1::float4)::double precision::numeric"]),
                     ("sum", context.Rows.Where(r => r.Ratio.Contains(r.Small)).GroupBy(r => r.K).Select(g => g.Sum(r => r.Small * 0.1f)), ["sum((r.\"Small\" * 0.1::float4)::double precision)::float4"]),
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

        // A float kept as numeric or text takes its constant as one: 0.1::float4 is another number than the 0.1 stored.
        var held = context.Rows.Where(r => r.Ratio.Contains(r.Small) && r.Exact == 0.1f && r.Text == 0.1f).GroupBy(r => r.K).Select(g => g.Sum(r => r.Exact)).ToQueryString();
        StringAssert.Contains(held, "r.\"Exact\" = 0.1 ");
        StringAssert.Contains(held, "r.\"Text\" = '0.1'");
        StringAssert.Contains(held, "sum(r.\"Exact\")");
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
            Assert.AreEqual((alone.GetType(), alone.Message), (beside.GetType(), beside.Message), what);
        }
    }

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
    }

    private sealed class StatementContext : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float4range", "real").HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Row>().Property(r => r.Exact).HasColumnType("numeric");
            modelBuilder.Entity<Row>().Property(r => r.Text).HasConversion<string>();
        }
    }
}
