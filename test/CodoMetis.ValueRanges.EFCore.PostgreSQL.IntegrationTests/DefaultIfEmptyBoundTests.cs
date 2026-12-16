using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A <c>DefaultIfEmpty</c> over a bound gives <c>null</c>, not <c>0</c>, for a parent without children and for a child whose
/// range has no such bound (#1047).
/// </summary>
/// <remarks>
/// EF Core 10.0.0 and 10.0.1 wrote <c>COALESCE(lower(x), 0)</c> over a projection typed as the type under the nullable
/// (dotnet/efcore#37178, fixed in 10.0.2), which the bound is since #1047. 10.8.0 requires EF Core 10.0.4.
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
            new Parent { Id = 3, Subs = [new Child { Id = 2, I = Int32Range.Empty, M = DecimalRange.Empty }, new Child { Id = 3, I = Int32Range.CreateUnboundedStart(4), M = DecimalRange.Parse("(,3)", null) }] },
            new Parent { Id = 4, Subs = [new Child { Id = 4, I = Int32Range.CreateFinite(0, 2), M = DecimalRange.Parse("[0,1]", null) }] });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public Task AnIntegerBound()
        => Agree("Select.DefaultIfEmpty", p => p.Subs.OrderBy(s => s.Id).Select(s => s.I.LowerBound()).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterWhere()
        => Agree("Select.Where.DefaultIfEmpty", p => p.Subs.Select(s => s.I.LowerBound()).Where(l => l != 100).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterDistinct()
        => Agree("Select.Distinct.DefaultIfEmpty", p => p.Subs.Select(s => s.I.LowerBound()).Distinct().DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterOrderBy()
        => Agree("Select.OrderBy.DefaultIfEmpty", p => p.Subs.Select(s => s.I.LowerBound()).OrderBy(l => l).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterTake()
        => Agree("Select.Take.DefaultIfEmpty", p => p.Subs.OrderBy(s => s.Id).Select(s => s.I.LowerBound()).Take(1).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterSkip()
        => Agree("Select.Skip.DefaultIfEmpty", p => p.Subs.OrderBy(s => s.Id).Select(s => s.I.LowerBound()).Skip(1).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterConcat()
        => Agree("Select.Concat.DefaultIfEmpty", p => p.Subs.Select(s => s.I.LowerBound()).Concat(p.Subs.Select(s => s.I.UpperBound())).DefaultIfEmpty());

    [TestMethod]
    public Task AnIntegerBoundAfterUnion()
        => Agree("Select.Union.DefaultIfEmpty", p => p.Subs.Select(s => s.I.LowerBound()).Union(p.Subs.Select(s => s.I.UpperBound())).DefaultIfEmpty());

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

    /// <summary>The rows without a bound are the rows whose result is <c>null</c>, not the ones whose result is zero.</summary>
    [TestMethod]
    public async Task TheResultIsComparedWithNull()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new BoundContext(s_connectionString);
        var server = await db.Parents.SelectMany(p => p.Subs.Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l })
                             .Where(x => x.l == null).Select(x => x.Id).OrderBy(i => i).ToListAsync();
        var loaded = await db.Parents.Include(p => p.Subs).AsNoTracking().ToListAsync();
        var memory = loaded.SelectMany(p => p.Subs.Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l })
                           .Where(x => x.l == null).Select(x => x.Id).Order().ToList();

        CollectionAssert.AreEqual(memory, server, $"memory {string.Join(" ", memory)}, database {string.Join(" ", server)}");
        Assert.IsNotEmpty(memory);
    }

    /// <summary>The result of a <c>DefaultIfEmpty</c> over a bound is a join key beside another bound.</summary>
    [TestMethod]
    public async Task TheResultIsJoinedToAnotherBound()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new BoundContext(s_connectionString);
        var server = await db.Parents.SelectMany(p => p.Subs.Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l })
                             .Join(db.Children, x => x.l, c => c.I.UpperBound(), (x, c) => new { x.Id, C = c.Id }).ToListAsync();
        var loaded = await db.Parents.Include(p => p.Subs).AsNoTracking().ToListAsync();
        var all    = loaded.SelectMany(p => p.Subs).ToList();
        var memory = loaded.SelectMany(p => p.Subs.Select(s => s.I.LowerBound()).DefaultIfEmpty(), (p, l) => new { p.Id, l })
                           .Join(all, x => x.l, c => c.I.UpperBound(), (x, c) => new { x.Id, C = c.Id }).ToList();

        var expected = memory.Select(m => $"{m.Id}:{m.C}").Order().ToList();
        var actual   = server.Select(m => $"{m.Id}:{m.C}").Order().ToList();
        CollectionAssert.AreEqual(expected, actual, $"memory {string.Join(" ", expected)}, database {string.Join(" ", actual)}");
        Assert.IsNotEmpty(expected);
    }

    private static async Task Agree(string label, Expression<Func<Parent, IEnumerable<int?>>> shape)
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new BoundContext(s_connectionString);
        var server = await db.Parents.SelectMany(shape, (p, l) => new { p.Id, l }).ToListAsync();
        var loaded = await db.Parents.Include(p => p.Subs).AsNoTracking().ToListAsync();
        var memory = loaded.SelectMany(shape.Compile(), (p, l) => new { p.Id, l }).ToList();

        var expected = memory.Select(m => $"{m.Id}:{m.l}").Order().ToList();
        var actual   = server.Select(m => $"{m.Id}:{m.l}").Order().ToList();
        CollectionAssert.AreEqual(expected, actual, $"{label}: memory {string.Join(" ", expected)}, database {string.Join(" ", actual)}");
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

        public DbSet<Child> Children => Set<Child>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Parent>().Property(p => p.Id).ValueGeneratedNever();
            modelBuilder.Entity<Child>().Property(c => c.Id).ValueGeneratedNever();
        }
    }
}
