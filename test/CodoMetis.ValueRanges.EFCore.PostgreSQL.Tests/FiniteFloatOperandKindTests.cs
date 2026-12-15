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

    private sealed class Reading
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double Raw { get; set; }

        public double Spare { get; set; }

        public double Plain { get; set; }

        public double Text { get; set; }
    }

    private sealed class BytesContext : DbContext
    {
        public DbSet<Reading> Readings => Set<Reading>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            foreach (var bytes in new System.Linq.Expressions.Expression<Func<Reading, double>>[] { r => r.Raw, r => r.Spare })
                modelBuilder.Entity<Reading>().Property(bytes).HasConversion(v => BitConverter.GetBytes(v), v => BitConverter.ToDouble(v));
            modelBuilder.Entity<Reading>().Property(r => r.Text).HasConversion<string>();
        }
    }
}
