using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Which statements convert a <c>double</c> or <c>float</c> to <c>decimal</c> digit by digit, and what they leave as EF Core
/// writes it (#1074). <c>DecimalConversionParityTests</c> holds the answers against memory.
/// </summary>
[TestClass]
public sealed class DecimalConversionSqlTests
{
    private const string Exact = "to_char(";

    /// <summary>
    /// On .NET 11 a <c>double</c> and a <c>float</c>, on .NET 10 a <c>float</c> alone, to seven digits: PostgreSQL converts a
    /// <c>double precision</c> as .NET 10 does, so that SQL is EF Core's.
    /// </summary>
    [TestMethod]
    public void AStatementThatAsksADecimalOrFloatRangeOrSet_ConvertsWhatItBringsToDecimal_AsTheRunningDotNetDoes()
    {
        var exact = (decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A) != 0.1m;
        using var context = new ConversionContext();

        foreach (var (what, single, query, parts) in new (string, bool, IQueryable, string[])[]
                 {
                     ("a cast of a float", true, context.Rows.Where(r => r.Prices.Contains((decimal)r.Small)), ["r.\"Prices\" @> CASE", Exact + "r.\"Small\""]),
                     ("a decimal kept as real in a set's array", true, context.Rows.Where(r => r.Set.Contains(r.Lesser)), ["r.\"Set\" @> ARRAY[CASE WHEN", Exact + "r.\"Lesser\""]),
                     ("two columns kept as different types, one real", true, context.Rows.Where(r => r.Prices.Contains(1m) && r.Lesser == r.Stored), [Exact + "r.\"Lesser\"", "END = r.\"Stored\""]),
                     ("a cast", false, context.Rows.Where(r => r.Prices.Contains((decimal)r.Weight)), ["r.\"Prices\" @> CASE WHEN abs(r.\"Weight\") >= 7.922816251426434e28", Exact + "r.\"Weight\""]),
                     ("one in a set's array", false, context.Rows.Where(r => r.Set.Contains(r.Amount)), ["r.\"Set\" @> ARRAY[CASE WHEN", Exact + "r.\"Amount\""]),
                     ("beside the question", false, context.Rows.Where(r => r.Prices.Contains(1m) && (decimal)r.Weight == r.Stored), [Exact + "r.\"Weight\"", "END = r.\"Stored\""]),
                     ("beside a float question", false, context.Rows.Where(r => r.Score.Contains(r.Weight) && (decimal)r.Weight == r.Stored), [Exact + "r.\"Weight\"", "END = r.\"Stored\""]),
                     ("two columns kept as different types", false, context.Rows.Where(r => r.Prices.Contains(1m) && r.Amount == r.Stored), ["r.\"Amount\" = r.\"Stored\" AND", Exact + "r.\"Amount\"", "END = r.\"Stored\""]),
                     ("a sum of a cast", false, context.Rows.Where(r => r.Prices.Contains((decimal)r.Weight + 0.1m)), [Exact + "r.\"Weight\"", "END + 0.1 AS x", "round(vd.x, vk.k)"]),
                     ("a float sum", true, context.Rows.Where(r => r.Prices.Contains((decimal)(r.Small + 0.1f))), ["r.\"Small\" + 0.1::float4"])
                 })
        {
            var sql = Regex.Replace(query.ToQueryString(), @"\s+", " ");
            if (!exact && !single) Assert.DoesNotContain(Exact, sql, what);
            else foreach (var part in parts) StringAssert.Contains(sql, part, $"{what}: {sql}");
        }
    }

    /// <summary>The value .NET computes, and not the literal, which the compiler folds with the runtime it runs on.</summary>
    [TestMethod]
    public void AConstant_IsConvertedByDotNet()
    {
        using var context = new ConversionContext();
        var weight = 0.1 + BitConverter.Int64BitsToDouble(0x3FC999999999999A); // 0.30000000000000004

        var sql = context.Rows.Where(r => r.Prices.Contains((decimal)EF.Constant(weight))).ToQueryString();
        StringAssert.EndsWith(sql, "@> " + ((decimal)weight).ToString(CultureInfo.InvariantCulture).TrimEnd('0'));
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
                     ("no range or set", context.Rows.Where(r => (decimal)r.Weight == r.Stored).Select(r => new { X = (decimal)r.Small, r.Prices })),
                     // Computed in double precision as it was: rounded, picked and added there, half to even as .NET does.
                     ("a sum of a kept one", context.Rows.Where(r => r.Prices.Contains(r.Amount + 0.5m))),
                     ("a sum with a stored one", context.Rows.Where(r => r.Prices.Contains(r.Stored + r.Amount))),
                     ("a rounded kept one", context.Rows.Where(r => r.Prices.Contains(Math.Round(r.Amount)) && Math.Round(r.Amount) == r.Stored)),
                     ("a function of the consumer's own", context.Rows.Where(r => r.Prices.Contains((decimal)ConversionContext.Own(r.Weight)))),
                     ("a random number", context.Rows.Where(r => r.Prices.Contains((decimal)EF.Functions.Random() * 1.5m))),
                     ("a range tested for NULL", context.Rows.Where(r => r.Maybe != null && (decimal)r.Weight == r.Stored)),
                     ("a range of integers", context.Rows.Where(r => r.Days.Contains(r.Id) && (decimal)r.Weight == r.Stored)),
                     // Its sum was computed in double precision; converted as one value it is another number than memory's.
                     ("a derived table that computed one", context.Rows.OrderBy(r => r.Id).Select(r => new { r.Prices, r.Stored, X = r.Lesser + 0.5m }).Distinct().Take(9).Where(x => x.X >= x.Stored && x.Prices.Contains(x.Stored)))
                 })
            Assert.DoesNotContain(Exact, query.ToQueryString(), what);
    }

    /// <summary>
    /// A condition that can raise stands behind the converted one that guards it; one that can't, such as a comparison an index
    /// answers, stays as it is, and so does every filter without a conversion.
    /// </summary>
    [TestMethod]
    public void ACondition_StandsBehindItsGuard_WhereItCanRaise()
    {
        using var context = new ConversionContext();
        const string behind = "ELSE FALSE";

        var guarded = context.Rows.Where(r => r.Stored / r.Id > 1m && r.Prices.Contains((decimal)r.Small)).ToQueryString();
        StringAssert.Contains(guarded, behind);
        StringAssert.EndsWith(guarded.Split("ELSE FALSE")[0].TrimEnd(), "THEN r.\"Stored\" / r.\"Id\"::numeric > 1.0");
        Assert.HasCount(3, guarded.Split("r.\"Prices\" @> CASE"), "the guard, in the CASE and beside it");

        // Written once, in the CASE alone, with all it guards behind it.
        var anew = context.Rows.Where(r => r.Stored / r.Id > 1m && (r.Prices.Contains((decimal)r.Small) || EF.Functions.Random() > 0.5) && r.Id % r.Stored > 2m).ToQueryString();
        StringAssert.Contains(anew, behind);
        Assert.HasCount(2, anew.Split("random()"), "random() is called once a row");
        StringAssert.Contains(anew.Split("random()")[1], "THEN r.\"Stored\" / r.\"Id\"::numeric > 1.0 AND r.\"Id\"::numeric % r.\"Stored\" > 2.0");

        foreach (var (what, query) in new (string, IQueryable)[]
                 {
                     ("a comparison", context.Rows.Where(r => r.Prices.Contains((decimal)r.Small) && r.Stored > 1m && r.Id == 3)),
                     ("no conversion", context.Rows.Where(r => r.Prices.Contains(r.Stored) && r.Stored / r.Id > 1m)),
                     ("no range or set", context.Rows.Where(r => (decimal)r.Small == r.Stored && r.Stored / r.Id > 1m)),
                     ("the written order of an OR", context.Rows.Where(r => r.Prices.Contains((decimal)r.Small) && r.Stored / r.Id > 1m || r.Id == 3))
                 })
            Assert.DoesNotContain(behind, query.ToQueryString(), what);
    }

    private sealed class Row
    {
        public int Id { get; set; }

        public double Weight { get; set; }

        public float Small { get; set; }

        /// <summary><c>double precision</c>.</summary>
        public decimal Amount { get; set; }

        /// <summary><c>real</c>.</summary>
        public decimal Lesser { get; set; }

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
            modelBuilder.Entity<Row>().Property(r => r.Lesser).HasConversion<float>();
            modelBuilder.Entity<Row>().Property(r => r.Amount).HasConversion<double>();
        }
    }
}
