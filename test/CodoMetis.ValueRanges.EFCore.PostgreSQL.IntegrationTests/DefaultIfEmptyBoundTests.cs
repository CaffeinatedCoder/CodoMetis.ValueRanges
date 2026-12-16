using System.Globalization;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A <c>DefaultIfEmpty</c> over a bound gives <c>null</c>, not <c>0</c>, for a parent without children and for a child whose
/// range has no such bound (#1047).
/// </summary>
/// <remarks>
/// EF Core 10.0.0 and 10.0.1 wrote <c>COALESCE(lower(x), 0)</c> over a projection typed as the type under the nullable
/// (dotnet/efcore#37178, fixed in 10.0.2), which the bound has been since #1032.
/// </remarks>
[TestClass]
public sealed class DefaultIfEmptyBoundTests
{
    private static string s_connectionString = "";

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        s_connectionString = await CompositionDatabase.Create("default_if_empty_bound");
        await using var db = new BoundContext(s_connectionString);
        await db.Database.EnsureCreatedAsync();
        db.Parents.AddRange(
            new Parent { Id = 1, Subs = [new Child { Id = 1, I = Int32Range.CreateFinite(2, 5), M = DecimalRange.Parse("[1.5,2]", null) }] },
            new Parent { Id = 2 },
            new Parent { Id = 3, Subs = [new Child { Id = 2, I = Int32Range.Empty, M = DecimalRange.Empty }, new Child { Id = 3, I = Int32Range.CreateUnboundedStart(4), M = DecimalRange.Parse("(,3)", null) }] });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task AnIntegerBound()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new BoundContext(s_connectionString);
        var server = await db.Parents.OrderBy(p => p.Id)
                             .SelectMany(p => p.Subs.OrderBy(s => s.Id).Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l }).ToListAsync();
        var loaded = await db.Parents.Include(p => p.Subs).AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        var memory = loaded.SelectMany(p => p.Subs.OrderBy(s => s.Id).Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l }).ToList();

        var expected = memory.Select(m => $"{m.Id}:{m.l}").ToList();
        var actual   = server.Select(m => $"{m.Id}:{m.l}").ToList();
        CollectionAssert.AreEqual(expected, actual, $"memory {string.Join(" ", expected)}, database {string.Join(" ", actual)}");
    }

    [TestMethod]
    public async Task ADecimalBound()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new BoundContext(s_connectionString);
        var server = await db.Parents.OrderBy(p => p.Id)
                             .SelectMany(p => p.Subs.OrderBy(s => s.Id).Select(s => s.M.UpperBound()).DefaultIfEmpty(), (p, u) => new { p.Id, u }).ToListAsync();
        var loaded = await db.Parents.Include(p => p.Subs).AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        var memory = loaded.SelectMany(p => p.Subs.OrderBy(s => s.Id).Select(s => s.M.UpperBound()).DefaultIfEmpty(), (p, u) => new { p.Id, u }).ToList();

        var expected = memory.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Id}:{m.u:0.##}")).ToList();
        var actual   = server.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Id}:{m.u:0.##}")).ToList();
        CollectionAssert.AreEqual(expected, actual, $"memory {string.Join(" ", expected)}, database {string.Join(" ", actual)}");
    }

    public sealed class Parent
    {
        public int Id { get; set; }

        public List<Child> Subs { get; set; } = [];
    }

    public sealed class Child
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public Int32Range I { get; set; } = Int32Range.Empty;

        public DecimalRange M { get; set; } = DecimalRange.Empty;
    }

    private sealed class BoundContext(string connectionString) : DbContext
    {
        public DbSet<Parent> Parents => Set<Parent>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Parent>().Property(p => p.Id).ValueGeneratedNever();
            modelBuilder.Entity<Child>().Property(c => c.Id).ValueGeneratedNever();
        }
    }
}
