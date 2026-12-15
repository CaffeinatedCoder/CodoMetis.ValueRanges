using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A required range or range set inside a JSON column set from a nullable property of the document: on a row where
/// the source is JSON null, `ExecuteUpdate` wrote that null into the required property, and the row no longer
/// loaded. A date range (behind the last-day test since #939) and a float range are copied behind a test of their own, a `CASE` that writes the copy
/// where it does not raise, which hid them from the refusal of #787; they are refused now, as an `Int32Range` is,
/// and the row still loads (#939).
/// </summary>
[TestClass]
public sealed class JsonCopyOfANullablePropertyTests
{
    [TestMethod]
    public async Task ANullablePropertyCopiedIntoARequiredOne_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        var connection = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = "json_copy_of_a_nullable_property" }.ConnectionString;
        await using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand("DROP DATABASE IF EXISTS json_copy_of_a_nullable_property WITH (FORCE); CREATE DATABASE json_copy_of_a_nullable_property", admin);
            await create.ExecuteNonQueryAsync();
        }

        var day  = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 5));
        var days = RangeSet<DateRange, DateOnly>.From([day]);
        var ratio  = Float64Range.CreateFinite(1, 2);
        var ratios = RangeSet<Float64Range, double>.From([ratio]);
        await using (var seed = new CopyContext(connection))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.Add(new CopyRow { Id = 1, Doc = new CopyBody { Day = day, Days = days, Ratio = ratio, Ratios = ratios } });
            await seed.SaveChangesAsync();
        }

        await using var context = new CopyContext(connection);
        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Doc.Day = Doc.MaybeDay", () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Day, r => r.Doc.MaybeDay!))),
                     ("Doc.Days = Doc.MaybeDays", () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Days, r => r.Doc.MaybeDays!))),
                     ("Doc.Ratio = Doc.MaybeRatio", () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Ratio, r => r.Doc.MaybeRatio!))),
                     ("Doc.Ratios = Doc.MaybeRatios", () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Ratios, r => r.Doc.MaybeRatios!))),
                 })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(update, name);
            StringAssert.Contains(refusal.Message, "inside a JSON column to null", name);
        }

        await using var read = new CopyContext(connection);
        var loaded = await read.Rows.AsNoTracking().SingleAsync();
        Assert.AreEqual(day, loaded.Doc.Day);
        Assert.AreEqual(days, loaded.Doc.Days);
        Assert.AreEqual(ratio, loaded.Doc.Ratio);
        Assert.AreEqual(ratios, loaded.Doc.Ratios);
    }

    public sealed class CopyRow
    {
        public int Id { get; set; }
        public CopyBody Doc { get; set; } = new();
    }

    public sealed class CopyBody
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRange? MaybeDay { get; set; }
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<DateRange, DateOnly>? MaybeDays { get; set; }
        public Float64Range Ratio { get; set; } = Float64Range.Empty;
        public Float64Range? MaybeRatio { get; set; }
        public RangeSet<Float64Range, double> Ratios { get; set; } = RangeSet<Float64Range, double>.Empty;
        public RangeSet<Float64Range, double>? MaybeRatios { get; set; }
    }

    private sealed class CopyContext(string connectionString) : DbContext
    {
        public DbSet<CopyRow> Rows => Set<CopyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<CopyRow>(row =>
            {
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
        }
    }
}
