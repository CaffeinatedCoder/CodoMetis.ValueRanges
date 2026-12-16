using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A float question inside the operand of another one is decided too, whatever the operand is and whether it is passed as
/// it is or tested (#1018, ported as #1048). A stored element was returned without a look at its index, and a column of a
/// derived table was tested without one, so the placeholder of the inner question was sent and failed with <c>42883</c>,
/// where 10.7.0 answered.
/// </summary>
[TestClass]
public sealed class FiniteFloatNestedOperandTests
{
    [TestMethod]
    public void AFloatQuestionInsideAnOperand_IsDecided_WhateverTheOperandIs()
    {
        using var context = new ReadingContext();
        var derived = context.Readings.Select(r => new { r.Id, r.Score, r.Plain, Value = r.Score.Contains(r.Spare) ? r.Plain : r.Spare }).Distinct();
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
                     ("a computed column of a derived table", () => derived.Where(r => r.Score.Contains(r.Value) && r.Score.Contains(r.Plain))),
                     ("an element of a parameter", () => context.Readings.Where(r => r.Score.Contains(captured[r.Score.Contains(r.Plain) ? 1 : 0]))),
                     // EF Core 10.0.0 throws from its own visit of the path when the index changes.
                     ("an element in a document", () => context.Readings.Where(r => r.Score.Contains(r.Doc.Values[r.Score.Contains(r.Plain) ? 1 : 0]))),
                     ("an element in a document, computed", () => context.Readings.Where(r => r.Score.Contains(r.Doc.Values[r.Score.Contains(r.Single + 0.1f) ? 1 : 0] + 1))),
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

    private sealed class Reading
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double Plain { get; set; }

        public double Spare { get; set; }

        public float Single { get; set; }

        public double[] Values { get; set; } = [];

        public float[] Singles { get; set; } = [];

        public ReadingDoc Doc { get; set; } = new();
    }

    private sealed class ReadingDoc
    {
        public List<double> Values { get; set; } = [];
    }

    private sealed class ReadingContext : DbContext
    {
        public DbSet<Reading> Readings => Set<Reading>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Reading>().ComplexProperty(r => r.Doc, doc => doc.ToJson());
        }
    }
}
