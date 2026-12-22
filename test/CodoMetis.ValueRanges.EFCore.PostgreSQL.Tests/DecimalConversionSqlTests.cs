using System.Globalization;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Which statements convert a <c>double</c> or <c>float</c> to <c>decimal</c> digit by digit, and what they leave as EF Core
/// writes it (#1078). <c>DecimalConversionParityTests</c> holds the answers against memory.
/// </summary>
[TestClass]
public sealed class DecimalConversionSqlTests
{
    private const string Exact = "to_char(";

    [TestMethod]
    public void AStatementThatAsksADecimalOrFloatRangeOrSet_ConvertsEveryDoubleItBringsToDecimal()
    {
        using var context = new ConversionContext();
        var price = 0.1m;

        foreach (var (what, query, parts) in new (string, IQueryable, string[])[]
                 {
                     ("a cast", context.Rows.Where(r => r.Prices.Contains((decimal)r.Weight)), ["LATERAL ( SELECT CASE WHEN abs(r.\"Weight\") >= 7.922816251426434e28", "r.\"Prices\" @> numeric_uplus(vc0.x)", Exact + "r.\"Weight\""]),
                     ("a decimal kept as double precision", context.Rows.Where(r => r.Prices.Contains(r.Amount)), [Exact + "r.\"Amount\""]),
                     ("one in a set's array", context.Rows.Where(r => r.Set.Contains(r.Amount)), ["r.\"Set\" @> ARRAY[numeric_uplus(vc0.x)]", Exact + "r.\"Amount\""]),
                     ("beside the question", context.Rows.Where(r => r.Prices.Contains(1m) && (decimal)r.Weight == r.Stored), [Exact + "r.\"Weight\"", "numeric_uplus(vc0.x) = r.\"Stored\""]),
                     ("beside a float question", context.Rows.Where(r => r.Score.Contains(r.Weight) && (decimal)r.Weight == r.Stored), [Exact + "r.\"Weight\"", "numeric_uplus(vc0.x) = r.\"Stored\""]),
                     ("two columns kept as different types", context.Rows.Where(r => r.Prices.Contains(1m) && r.Amount == r.Stored), ["r.\"Amount\" = r.\"Stored\" AND", Exact + "r.\"Amount\"", "numeric_uplus(vc0.x) = r.\"Stored\""]),
                     ("one picked beside a parameter", context.Rows.Where(r => r.Prices.Contains(r.Id > 1 ? r.Amount : price)), ["@price='0.1'", Exact + "r.\"Amount\"", "ELSE @price"]),
                     ("a sum of a cast", context.Rows.Where(r => r.Prices.Contains((decimal)r.Weight + 0.1m)), [Exact + "r.\"Weight\"", "END + 0.1 AS x", "round(vd.x, vk.k)"]),
                     ("a float sum", context.Rows.Where(r => r.Prices.Contains((decimal)(r.Small + 0.1f))), ["r.\"Small\" + 0.1::float4"])
                 })
        {
            var sql = Regex.Replace(query.ToQueryString(), @"\s+", " ");
            foreach (var part in parts) StringAssert.Contains(sql, part, $"{what}: {sql}");
        }
    }

    /// <summary>The value .NET computes, and not the literal, which the compiler folds with the runtime it runs on.</summary>
    [TestMethod]
    public void AConstant_IsConvertedByDotNet()
    {
        using var context = new ConversionContext();
        var weight = 0.1;

        var sql = context.Rows.Where(r => r.Prices.Contains((decimal)EF.Constant(weight))).ToQueryString();
        StringAssert.Contains(sql, "@> " + ((decimal)weight).ToString(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void WhatNeedsNoNumeric_AndAStatementWithoutAQuestion_StayAsEfCoreWritesThem()
    {
        using var context = new ConversionContext();
        var price = 0.1m;

        // Compared as the double precision it is kept as, by its index; selected as it is.
        var held = context.Rows.Where(r => r.Prices.Contains(1m) && r.Amount == price && r.Amount > 0.5m).Select(r => new { r.Amount, Sum = r.Amount + 1m }).ToQueryString();
        StringAssert.Contains(held, "r.\"Amount\" = @price");
        StringAssert.Contains(held, "r.\"Amount\" > 0.5");
        StringAssert.Contains(held, "SELECT r.\"Amount\", r.\"Amount\" + 1.0");
        Assert.DoesNotContain(Exact, held);

        foreach (var (what, query) in new (string, IQueryable)[]
                 {
                     ("no range or set", context.Rows.Where(r => (decimal)r.Weight == r.Stored).Select(r => new { X = (decimal)r.Weight, r.Prices })),
                     // With every digit in the step the pieces' boundaries fit no decimal, and the database raises.
                     ("the step of a Split", context.Rows.Select(r => r.Prices.Split((decimal)r.Weight).Count())),
                     // Computed in double precision as it was: rounded, picked and added there, half to even as .NET does.
                     ("a sum of a kept one", context.Rows.Where(r => r.Prices.Contains(r.Amount + 0.5m))),
                     ("a sum with a stored one", context.Rows.Where(r => r.Prices.Contains(r.Stored + r.Amount))),
                     ("a rounded kept one", context.Rows.Where(r => r.Prices.Contains(Math.Round(r.Amount)) && Math.Round(r.Amount) == r.Stored)),
                     ("a function of the consumer's own", context.Rows.Where(r => r.Prices.Contains((decimal)ConversionContext.Own(r.Weight)))),
                     ("a random number", context.Rows.Where(r => r.Prices.Contains((decimal)EF.Functions.Random() * 1.5m))),
                     ("a range tested for NULL", context.Rows.Where(r => r.Maybe != null && (decimal)r.Weight == r.Stored)),
                     ("a range of integers", context.Rows.Where(r => r.Days.Contains(r.Id) && (decimal)r.Weight == r.Stored)),
                     // Its sum was computed in double precision; converted as one value it is another number than memory's.
                     ("a derived table that computed one", context.Rows.OrderBy(r => r.Id).Select(r => new { r.Prices, r.Stored, X = r.Amount + 0.5m }).Distinct().Take(9).Where(x => x.X >= x.Stored && x.Prices.Contains(x.X)))
                 })
            Assert.DoesNotContain(Exact, query.ToQueryString(), what);
    }

    /// <summary>
    /// <c>Length</c> writes its range dozens of times. With the conversion in each the statement had 590,000 characters, and three
    /// million with a factory around it.
    /// </summary>
    [TestMethod]
    public void ALengthOverAConvertedRange_NamesTheRangeOnce()
    {
        using var context = new ConversionContext();

        var sql = context.Rows.Where(r => r.Prices.Contains(DecimalRange.CreateFinite((decimal)r.Weight, (decimal)r.Weight + 1m, true, true).Length!.Value)).ToQueryString();
        StringAssert.Contains(sql, "upper(vd.x) - lower(vd.x)");
        Assert.IsLessThan(40_000, sql.Length);
    }

    /// <summary>
    /// A converted value is computed in a join and costs the filter what the cast did: one unary plus for each operator and cast. Where no
    /// join can stand, the conditions of the row are one, except those an index can answer.
    /// </summary>
    [TestMethod]
    public void AConvertedCondition_KeepsItsCost_OrRunsWithTheOthersOfItsRow()
    {
        using var context = new ConversionContext();

        var one = context.Rows.Where(r => r.Prices.Contains((decimal)r.Small) && r.Stored / r.Id > 1m).ToQueryString();
        StringAssert.Contains(one, "AS vc0 ON TRUE");
        StringAssert.Contains(one, "WHERE r.\"Prices\" @> numeric_uplus(vc0.x) AND r.\"Stored\" / r.\"Id\"::numeric > 1.0");
        StringAssert.Contains(context.Rows.Where(r => r.Prices.Contains((decimal)r.Small * 1.1m)).ToQueryString(), "@> numeric_uplus(numeric_uplus(vc0.x))");
        Assert.HasCount(2, context.Rows.Where(r => r.Prices.Contains((decimal)r.Small) && r.Maybe!.Contains((decimal)r.Small)).ToQueryString().Split("LEFT JOIN LATERAL"), "the same value, computed once");

        // Over an aggregate: one condition, and the key's own stays in the WHERE.
        var group = context.Rows.GroupBy(r => r.Id).Where(g => DecimalRange.CreateFinite(0m, 1m).Contains((decimal)g.Max(r => r.Small)) && g.Sum(r => r.Stored) / g.Count() > 1m && g.Key > 3).Select(g => g.Key).ToQueryString();
        StringAssert.EndsWith(group.TrimEnd(), "THEN TRUE" + Environment.NewLine + "    ELSE FALSE" + Environment.NewLine + "END AND r.\"Id\" > 3");

        foreach (var (what, query) in new (string, IQueryable)[]
                 {
                     ("no conversion", context.Rows.Where(r => r.Prices.Contains(r.Stored) && r.Stored / r.Id > 1m)),
                     ("no range or set", context.Rows.Where(r => (decimal)r.Small == r.Stored && r.Stored / r.Id > 1m)),
                     ("selected", context.Rows.Select(r => r.Prices.Contains((decimal)r.Small)))
                 })
            Assert.DoesNotContain("LATERAL", query.ToQueryString(), what);
    }

    /// <summary>Of all the nodes EF Core and Npgsql have, those a condition can be to stay beside the others. A new one is not.</summary>
    [TestMethod]
    public void OnlyListedConditions_StayBesideTheOnesThatRunTogether()
    {
        var nodes = new[] { typeof(SqlExpression).Assembly, typeof(NpgsqlDbContextOptionsBuilderExtensions).Assembly, typeof(PublishedOrder).Assembly }
                   .SelectMany(assembly => assembly.GetTypes()).Where(type => type.IsAssignableTo(typeof(SqlExpression)) && !type.IsAbstract).ToList();
        Assert.IsGreaterThan(28, nodes.Count);
        CollectionAssert.AreEquivalent(
            new[] { "ColumnExpression", "InExpression", "LikeExpression", "PgAnyExpression", "PgBinaryExpression", "SqlBinaryExpression", "SqlUnaryExpression" },
            nodes.Where(PublishedOrder.PlainKinds.Contains).Select(type => type.Name).ToList());
    }

    private sealed class Row
    {
        public int Id { get; set; }

        public double Weight { get; set; }

        public float Small { get; set; }

        /// <summary><c>double precision</c>.</summary>
        public decimal Amount { get; set; }

        public decimal Stored { get; set; }

        public DecimalRange Prices { get; set; } = DecimalRange.Empty;

        public DecimalRange? Maybe { get; set; }

        public DecimalSet Set { get; set; } = DecimalSet.Empty;

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Int32Range Days { get; set; } = Int32Range.Empty;
    }

    private sealed class ConversionContext : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        public static double Own(double value) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasDbFunction(() => Own(default)).HasName("own");
            modelBuilder.Entity<Row>().Property(r => r.Amount).HasConversion<double>();
        }
    }
}
