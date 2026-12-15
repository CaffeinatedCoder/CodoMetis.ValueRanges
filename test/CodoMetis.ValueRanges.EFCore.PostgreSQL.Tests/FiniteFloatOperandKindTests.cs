using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A computed float operand is tested by what its mapping holds: a number as it is, text cast first (#850). One that
/// holds neither was returned untested (#871); PostgreSQL's range operators take no coercion, so it failed on the
/// server with 42883 (#881). It is refused when the query is translated, naming its column and what the converter writes (#1012).
/// </summary>
[TestClass]
public sealed class FiniteFloatOperandKindTests
{
    [TestMethod]
    public void AComputedOperandHeldAsNeitherANumberNorText_IsRefusedNamingItsStoreType()
    {
        using var context = new BytesContext();

        foreach (var (what, query) in new (string, Func<IQueryable<Reading>>)[]
                 {
                     ("Float64Range.Contains", () => context.Readings.Where(r => r.Score.Contains(r.Id > 1 ? r.Raw : r.Spare))),
                     ("Float64Set.Contains", () => context.Readings.Where(r => r.Weights.Contains(r.Id > 1 ? r.Raw : r.Spare)))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            // Since #1012 the converter is asked first, and its message names the column and what it writes.
            StringAssert.Contains(e.Message, "The column 'Raw' is stored through a value converter", what);
            StringAssert.Contains(e.Message, "Byte[]", what);
        }

        // A number and text are tested, as before.
        StringAssert.Contains(context.Readings.Where(r => r.Score.Contains(r.Id > 1 ? r.Plain : r.Plain)).ToQueryString(), "abs(");
        StringAssert.Contains(context.Readings.Where(r => r.Score.Contains(r.Id > 1 ? r.Text : r.Text)).ToQueryString(), "abs(");
    }

    /// <summary>
    /// A float question inside an operand is decided too, whatever the operand is and whether it is passed as it is or
    /// tested (#1018). A stored element was returned without a look at its index, and a column of a derived table was
    /// tested without one, so the placeholder of the inner question was sent and failed with <c>42883</c>.
    /// </summary>
    [TestMethod]
    public void AFloatQuestionInsideAnOperand_IsDecided_WhateverTheOperandIs()
    {
        using var context = new BytesContext();
        var derived = context.Readings.Select(r => new { r.Id, r.Score, r.Plain, Values = new[] { r.Plain, r.Spare2 } }).Distinct();
        double[] captured = [1, 2];
        var index = 1;

        foreach (var (what, query) in new (string, Func<IQueryable>)[]
                 {
                     ("a stored element", () => context.Readings.Where(r => r.Score.Contains(r.Values[r.Score.Contains(r.Plain) ? index : 0]))),
                     ("a stored element, converted", () => context.Readings.Where(r => r.Score.Contains((double)r.Singles[r.Score.Contains(r.Plain) ? index : 0]))),
                     ("a stored element, two deep", () => context.Readings.Where(r => r.Score.Contains(r.Values[r.Score.Contains(r.Values[r.Score.Contains(r.Plain) ? 1 : 0]) ? 1 : 0]))),
                     ("a stored element of a set", () => context.Readings.Where(r => r.Weights.Contains(r.Values[r.Weights.Contains(r.Plain) ? index : 0]))),
                     ("a stored element in a factory", () => context.Readings.Where(r => r.Score.Overlaps(Float64Range.CreateUnboundedEnd(r.Values[r.Score.Contains(r.Plain) ? 1 : 0])))),
                     ("a stored element, Add", () => context.Readings.Select(r => r.Weights.Add(r.Values[r.Score.Contains(r.Plain) ? 1 : 0]))),
                     ("an element of a built array", () => derived.Where(r => r.Score.Contains(r.Values[r.Score.Contains(r.Plain) ? 1 : 0]))),
                     ("an element of a parameter", () => context.Readings.Where(r => r.Score.Contains(captured[r.Score.Contains(r.Plain) ? 1 : 0]))),
                     ("a condition", () => context.Readings.Where(r => r.Score.Contains(r.Score.Contains(r.Plain) ? r.Plain : 0))),
                     ("a subquery", () => context.Readings.Where(r => r.Score.Contains(context.Readings.Where(o => o.Score.Contains(r.Plain)).Max(o => o.Plain))))
                 })
        {
            var sql = query().ToQueryString();
            Assert.IsFalse(sql.Contains("valueranges_", StringComparison.Ordinal), $"{what}: {sql}");
        }

        // The element is still passed as it is: no test around it.
        var stored = context.Readings.Where(r => r.Score.Contains(r.Values[r.Score.Contains(r.Plain) ? 1 : 0])).ToQueryString();
        Assert.IsFalse(stored.Contains("abs(", StringComparison.Ordinal), stored);
    }

    /// <summary>
    /// A <c>float</c> constant in a row source is typed <c>real</c> only where it is written as a number and its neighbours
    /// do not give it a type (#1016): one beside a property stored as text is text, and one beside a column takes the
    /// column's type.
    /// </summary>
    [TestMethod]
    public void AFloatConstantBesideAValueWithATypeOfItsOwn_IsLeftAsItIs()
    {
        using var context = new BytesContext();
        var readings = context.Readings;

        foreach (var (what, query, typed) in new (string, IQueryable, string?)[]
                 {
                     ("beside text, in a list", readings.Where(r => new[] { r.SmallText, 0.5f }.Any(x => r.Score.Contains(x))), null),
                     ("beside a column, in a list", readings.Where(r => new[] { r.Small, 0.5f }.Any(x => r.Score.Contains(x))), null),
                     ("beside a column, in an arm",
                      readings.Select(r => new { r.Score, V = r.Small }).Concat(readings.Select(r => new { r.Score, V = 0.5f })).Where(x => x.Score.Contains(x.V)), null),
                     ("computed with a column", readings.Where(r => new[] { r.Small, r.Small + 0.5f }.Any(x => r.Score.Contains(x))), "(r.\"Small\" + 0.5::float4)"),
                     // Npgsql types the first row of a list of constants, which gives the others its type.
                     ("constants only, in a list", readings.Where(r => new[] { 0.5f, 0.25f }.Any(x => r.Score.Contains(x))), "(VALUES (0.5::real), (0.25))"),
                     ("a constant only, in a projection", readings.Select(r => new { r.Score, V = 0.5f }).Distinct().OrderBy(x => x.V).Take(5).Where(x => x.Score.Contains(x.V)), "0.5::float4 AS \"V\""),
                     ("read by no float range", readings.Where(r => new[] { r.Small, r.Small + 0.5f }.Any(x => x > 1)), null)
                 })
        {
            var sql = query.ToQueryString();
            if (typed is null) Assert.IsFalse(sql.Contains("0.5::float4", StringComparison.Ordinal) || sql.Contains("'0.5'::float4", StringComparison.Ordinal), $"{what}: {sql}");
            else StringAssert.Contains(sql, typed, what);
        }
    }

    /// <summary>
    /// A placeholder no step replaced is refused when the command is built, by name, and not sent (#1018). A function of
    /// the consumer's under such a name stands for one a step missed.
    /// </summary>
    [TestMethod]
    public void APlaceholderLeftInTheSql_IsRefusedWithTheLibrarysOwnMessage()
    {
        using var context = new BytesContext();

        foreach (var (what, query) in new (string, Func<IQueryable>)[]
                 {
                     ("a filter", () => context.Readings.Where(r => BytesContext.LeftOver(r.Plain) > 1)),
                     ("a projection", () => context.Readings.Select(r => BytesContext.LeftOver(r.Plain))),
                     ("a subquery", () => context.Readings.Where(r => context.Readings.Any(o => BytesContext.LeftOver(o.Plain) > r.Plain)))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "'valueranges_left_over_without_sql_guard'", what);
            StringAssert.Contains(e.Message, "CodoMetis.ValueRanges", what);
        }
    }

    private sealed class Reading
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double Raw { get; set; }

        public double Spare { get; set; }

        public double Plain { get; set; }

        public double Text { get; set; }

        public double Spare2 { get; set; }

        public float Small { get; set; }

        public float SmallText { get; set; }

        public double[] Values { get; set; } = [];

        public float[] Singles { get; set; } = [];
    }

    private sealed class BytesContext : DbContext
    {
        public DbSet<Reading> Readings => Set<Reading>();

        public static double LeftOver(double value) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasDbFunction(() => LeftOver(default)).HasName("valueranges_left_over_without_sql_guard");
            foreach (var bytes in new System.Linq.Expressions.Expression<Func<Reading, double>>[] { r => r.Raw, r => r.Spare })
                modelBuilder.Entity<Reading>().Property(bytes).HasConversion(v => BitConverter.GetBytes(v), v => BitConverter.ToDouble(v));
            modelBuilder.Entity<Reading>().Property(r => r.Text).HasConversion<string>();
            modelBuilder.Entity<Reading>().Property(r => r.SmallText).HasConversion<string>();
        }
    }
}
