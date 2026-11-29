using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The mapping this package gives the provider's own type with a custom store type
/// (<c>NpgsqlRange&lt;TimeOnly&gt;</c> with <c>timerange</c>, its array with <c>timemultirange</c>) is a
/// working one, on a live server (#561).
/// </summary>
/// <remarks>
/// The pair exists for a migration snapshot, which records a range property under its provider type
/// (<c>CustomRangeSnapshotTests</c>). But a mapping is a mapping: a model can declare such a property
/// itself, and then it has to store, load and compare the value, not only satisfy the differ. So the
/// columns here are declared as the provider's type beside this package's own <c>TimeRange</c> column
/// over the same store type, and both read the same rows.
/// </remarks>
[TestClass]
public sealed class ProviderTypedCustomRangeTests
{
    [TestMethod]
    public async Task AColumnDeclaredAsTheProvidersType_StoresLoadsAndCompares()
    {
        ContainerLifecycle.RequireServer();

        var connectionString = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString)
        {
            Database = $"provider_typed_{Guid.NewGuid():N}"
        }.ConnectionString;

        var hours  = new NpgsqlRange<TimeOnly>(new TimeOnly(8, 0), true, new TimeOnly(16, 0), false);
        var breaks = new[]
        {
            new NpgsqlRange<TimeOnly>(new TimeOnly(10, 0), true, new TimeOnly(10, 15), false),
            new NpgsqlRange<TimeOnly>(new TimeOnly(12, 0), true, new TimeOnly(12, 30), false)
        };
        var score = new NpgsqlRange<double>(0.25, true, 0.75, true);

        try
        {
            await using (var seed = new ShiftContext(connectionString))
            {
                await seed.Database.EnsureCreatedAsync();
                seed.Shifts.Add(new Shift
                {
                    Id = 1, Hours = TimeRange.CreateFinite(new TimeOnly(8, 0), new TimeOnly(16, 0), true, false),
                    RawHours = hours, RawBreaks = breaks, RawScore = score
                });
                await seed.SaveChangesAsync();
            }

            await using var context = new ShiftContext(connectionString);
            var loaded = await context.Shifts.AsNoTracking().SingleAsync();

            Assert.AreEqual(hours, loaded.RawHours);
            CollectionAssert.AreEqual(breaks, loaded.RawBreaks);
            Assert.AreEqual(score, loaded.RawScore);

            // The two columns over timerange hold the same value, each read through its own mapping.
            Assert.AreEqual(TimeRange.CreateFinite(hours.LowerBound, hours.UpperBound, true, false), loaded.Hours);

            // As a parameter and as an inlined constant, which is this mapping's literal.
            Assert.AreEqual(1, await context.Shifts.CountAsync(s => s.RawHours == hours));
            Assert.AreEqual(1, await context.Shifts.CountAsync(s => s.RawHours == EF.Constant(hours)));
            Assert.AreEqual(1, await context.Shifts.CountAsync(s => s.RawScore == EF.Constant(score)));
            Assert.AreEqual(0, await context.Shifts.CountAsync(s => s.RawHours == new NpgsqlRange<TimeOnly>(new TimeOnly(9, 0), new TimeOnly(10, 0))));

            // A replaced array is a change; the same content is none.
            var tracked = await context.Shifts.SingleAsync();
            tracked.RawBreaks = [.. breaks];
            Assert.AreEqual(0, await context.SaveChangesAsync(), "An array with the same ranges was saved as a change.");
            tracked.RawBreaks = [breaks[0]];
            Assert.AreEqual(1, await context.SaveChangesAsync());
            CollectionAssert.AreEqual(new[] { breaks[0] }, (await context.Shifts.AsNoTracking().SingleAsync()).RawBreaks);
        }
        finally
        {
            await using var cleanup = new ShiftContext(connectionString);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    public sealed class Shift
    {
        public int Id { get; set; }

        public TimeRange Hours { get; set; } = null!;

        public NpgsqlRange<TimeOnly> RawHours { get; set; }

        public NpgsqlRange<TimeOnly>[] RawBreaks { get; set; } = [];

        public NpgsqlRange<double> RawScore { get; set; }
    }

    private sealed class ShiftContext(string connectionString) : DbContext
    {
        public DbSet<Shift> Shifts => Set<Shift>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql
                                                                    .UseValueRanges()
                                                                    .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");

            modelBuilder.Entity<Shift>(shift =>
            {
                shift.Property(s => s.Id).ValueGeneratedNever();
                shift.Property(s => s.RawHours).HasColumnType("timerange");
                shift.Property(s => s.RawBreaks).HasColumnType("timemultirange");
                shift.Property(s => s.RawScore).HasColumnType("float8range");
            });
        }
    }
}
