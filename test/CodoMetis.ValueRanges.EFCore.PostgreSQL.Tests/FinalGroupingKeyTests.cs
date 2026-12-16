using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The key of a <c>GroupBy</c> that ends the query is declared as nullable and its SQL is left as it is, and only the key
/// that reads a value of this library and is no plain column is touched (#1032, #1047).
/// </summary>
/// <remarks>
/// EF Core 10 writes a conversion as a <c>CAST</c> to the mapping it inferred for the node, which can be narrower than the
/// value (<c>numeric(10,2)</c> for <c>Rate * lower(x)</c>), so a key declared by a conversion rounded or merged its groups.
/// </remarks>
[TestClass]
public sealed class FinalGroupingKeyTests
{
    private static string Sql(Func<KeyDbContext, IQueryable<object?>> query)
    {
        using var context = new KeyDbContext();
        return query(context).ToQueryString();
    }

    /// <summary>Whether the key of the last <c>GroupBy</c> of <paramref name="query"/> is marked once the interceptor has rewritten it.</summary>
    private static bool Marked(Func<KeyDbContext, IQueryable> query)
    {
        using var context = new KeyDbContext();
        var rewritten = FinalGroupingKey.Rewrite(query(context).Expression, context);
        return new Finder().Found(rewritten);
    }

    private sealed class Finder : ExpressionVisitor
    {
        private bool _found;

        public bool Found(Expression expression)
        {
            Visit(expression);
            return _found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            _found |= node.Method.DeclaringType == typeof(FinalGroupingKey);
            return base.VisitMethodCall(node);
        }
    }

    [TestMethod]
    public void TheKeyIsWrittenWithoutACast()
    {
        Func<KeyDbContext, IQueryable<object?>>[] queries =
        [
            db => db.Rows.GroupBy(x => x.P.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.Rate * x.P.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.Price ?? x.P.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.DayN ?? x.W.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.Stamp0 ?? x.W.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.P.IsEmpty() ? (decimal?)null : x.Rate * x.Rate, x => x.Id),
            db => db.Rows.GroupBy(x => new { A = x.Rate * x.P.LowerBound(), B = x.DayN ?? x.W.LowerBound() }, x => x.Id),
            db => db.Rows.GroupBy(x => (object?)(x.Rate * x.P.LowerBound()), x => x.Id),
            db => db.Rows.Select(x => new { x.Id, K = x.Rate * x.P.LowerBound() }).Distinct().GroupBy(a => a.K, a => a.Id),
            db => db.Rows.GroupBy(x => x.P.LowerBound(), x => x.Id),
            db => db.Rows.GroupBy(x => x.W.Clamp(x.Stamp0 ?? default), x => x.Id)
        ];

        string[] sql = [.. queries.Select((q, i) =>
        {
            try { return Sql(q); }
            catch (Exception e) { throw new InvalidOperationException($"query {i}: {e.Message}", e); }
        })];

        foreach (var text in sql)
        {
            Assert.DoesNotContain("CAST(", text, text);
            Assert.DoesNotContain("::", text, text);
            Assert.DoesNotContain("valueranges_", text, text);
        }
    }

    [TestMethod]
    public void TheKeyIsMarkedWhereItReadsAValueOfTheLibrary()
    {
        Assert.IsTrue(Marked(db => db.Rows.GroupBy(x => x.P.LowerBound())));
        Assert.IsTrue(Marked(db => db.Rows.GroupBy(x => x.Rate * x.P.LowerBound())));
        Assert.IsTrue(Marked(db => db.Rows.GroupBy(x => (object?)(x.Rate * x.P.LowerBound()))));
    }

    /// <summary>A key that reads nothing of this library stays EF Core's own, whatever the type of its value.</summary>
    [TestMethod]
    public void AKeyThatReadsNothingOfTheLibraryIsLeftAlone()
    {
        Assert.IsFalse(Marked(db => db.Rows.GroupBy(x => (int?)(x.Number + 1))));
        Assert.IsFalse(Marked(db => db.Rows.Where(x => x.P.IsEmpty()).GroupBy(x => (int?)(x.Number + 1))));
    }

    /// <summary>A nullable struct mapped as a complex type is no scalar, and a query that reads a range elsewhere does not make it one.</summary>
    [TestMethod]
    public void AKeyWithoutAScalarMappingIsLeftAlone()
    {
        Assert.IsFalse(Marked(db => db.Rows.Where(x => x.P.IsEmpty()).Select(x => x.Place).GroupBy(p => p)));
        Assert.IsTrue(Marked(db => db.Rows.Where(x => x.P.IsEmpty()).Select(x => x.NumberN).GroupBy(n => n)));
    }

    /// <summary>A plain column is EF Core's own even where the query reads a range, and its SQL has no subquery for a key.</summary>
    [TestMethod]
    public void APlainColumnIsLeftAsItIs()
    {
        var sql = Sql(db => db.Rows.Where(x => x.P.IsEmpty()).Select(x => x.NumberN).GroupBy(n => n, n => n));

        Assert.DoesNotContain("\"Key\"", sql);
        Assert.DoesNotContain("valueranges_", sql);
    }

    private sealed class KeyDbContext : DbContext
    {
        public DbSet<KeyRow> Rows => Set<KeyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var row = modelBuilder.Entity<KeyRow>();
            row.Property(r => r.Rate).HasColumnType("numeric(10,2)");
            row.Property(r => r.Price).HasColumnType("numeric(10,2)");
            row.Property(r => r.DayN).HasColumnType("date");
            row.Property(r => r.Stamp0).HasColumnType("timestamp(0) without time zone");
            row.ComplexProperty(r => r.Place);
        }
    }

    private sealed class KeyRow
    {
        public int Id { get; set; }

        public int Number { get; set; }

        public int? NumberN { get; set; }

        public decimal Rate { get; set; }

        public decimal? Price { get; set; }

        public DateTime? DayN { get; set; }

        public DateTime? Stamp0 { get; set; }

        public DecimalRange P { get; set; } = DecimalRange.Empty;

        public DateTimeRange W { get; set; } = DateTimeRange.Empty;

        public Place? Place { get; set; }
    }

    private record struct Place
    {
        public int Shelf { get; set; }
    }
}
