using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>ExecuteUpdate</c> that sets one property of a nullable JSON column to null keeps the rest of the document (#1067).
/// </summary>
/// <remarks>
/// Up to 10.0.2, Npgsql's EF Core provider wrote <c>jsonb_set(doc, path, NULL)</c>, which is NULL: the whole document was
/// gone, for a property of any type, with one row updated and no error. The minimum of the EF packages is 10.0.3, and
/// this class fails at the minimum if it is lowered. A context with no PostgreSQL version set and one with 16 get the
/// provider's two forms, the <c>COALESCE(…, 'null'::jsonb)</c> and <c>jsonb_set_lax</c>.
/// </remarks>
[TestClass]
public sealed class ExecuteUpdateNullPropertyTests
{
    private static readonly Int32Range Seats = Int32Range.CreateFinite(1, 5);

    [TestMethod]
    public async Task ANullIntoOneProperty_OfANullableJsonColumn_KeepsTheRestOfTheDocument()
    {
        ContainerLifecycle.RequireDatabase();
        await using (var create = new NullPropertyContext(null))
            await create.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS json_null_property; CREATE TABLE json_null_property (\"Id\" integer PRIMARY KEY, \"MaybeNumber\" integer NULL, \"MaybeText\" text NULL, \"MaybeSeats\" int4range NULL, \"Doc\" jsonb NULL)");

        var failures = new List<string>();
        var id = 0;
        foreach (var version in new int?[] { null, 16 })
        foreach (var (name, setter, expected) in new (string, Action<UpdateSettersBuilder<NullPropertyRow>>, NullPropertyDocument)[]
                 {
                     ("a range, r => null", s => s.SetProperty(r => r.Doc!.Seats, r => null), new() { Seats = null }),
                     ("an int?, r => null", s => s.SetProperty(r => r.Doc!.Number, r => null), new() { Number = null }),
                     ("a string, r => null", s => s.SetProperty(r => r.Doc!.Text, r => null), new() { Text = null }),
                     ("a range from a NULL column", s => s.SetProperty(r => r.Doc!.Seats, r => r.MaybeSeats), new() { Seats = null }),
                     ("an int? from a NULL column", s => s.SetProperty(r => r.Doc!.Number, r => r.MaybeNumber), new() { Number = null }),
                     ("a string from a NULL column", s => s.SetProperty(r => r.Doc!.Text, r => r.MaybeText), new() { Text = null })
                 })
        {
            await using var context = new NullPropertyContext(version);
            context.Add(new NullPropertyRow { Id = ++id, Doc = new() });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            var row = context.Rows.Where(r => r.Id == id);
            Assert.AreEqual(1, await row.ExecuteUpdateAsync(setter), $"{name}, version {version}");
            var doc = (await row.AsNoTracking().SingleAsync()).Doc;
            if (doc != expected) failures.Add($"{name}, version {version}: the document is {doc?.ToString() ?? "NULL"}, expected {expected}");
        }

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    public sealed class NullPropertyRow
    {
        public int Id { get; set; }
        public int? MaybeNumber { get; set; }
        public string? MaybeText { get; set; }
        public Int32Range? MaybeSeats { get; set; }
        public NullPropertyDocument? Doc { get; set; }
    }

    public sealed record NullPropertyDocument
    {
        public Int32Range? Seats { get; set; } = ExecuteUpdateNullPropertyTests.Seats;
        public int? Number { get; set; } = 7;
        public string? Text { get; set; } = "kept";
        public Int32Range Required { get; set; } = ExecuteUpdateNullPropertyTests.Seats;
    }

    private sealed class NullPropertyContext(int? version) : DbContext
    {
        public DbSet<NullPropertyRow> Rows => Set<NullPropertyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql =>
            {
                npgsql.UseValueRanges();
                if (version is { } major) npgsql.SetPostgresVersion(major, 0);
            });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<NullPropertyRow>(row =>
            {
                row.ToTable("json_null_property");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
    }
}
