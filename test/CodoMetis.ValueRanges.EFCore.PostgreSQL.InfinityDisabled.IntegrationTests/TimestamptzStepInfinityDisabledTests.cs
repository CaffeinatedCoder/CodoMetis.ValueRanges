using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// A part or a step of a <see cref="DateTimeRange"/> bound beside a <see cref="DateTime"/> stored as <c>timestamptz</c>, with
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> set, in sessions outside UTC (#1092). With the conversions off a part has no
/// arms that read the bound as this library maps it, so the statement was not known to hold one: neither the UTC conversion
/// nor the UTC step ran, and <c>r.Id &gt; -1 ? r.Wall.LowerBound()!.Value.Date : r.Utc</c> came back an hour early in Berlin.
/// </summary>
[TestClass]
public sealed class TimestamptzStepInfinityDisabledTests
{
    private static readonly string[] Zones = ["Europe/Berlin", "America/New_York"];

    private static IEnumerable<(string Name, Expression<Func<StepRow, bool>> Where)> Questions() =>
    [
        ("bound a day on == value a day on", r => r.Wall.LowerBound()!.Value.AddDays(1) == r.Utc.AddDays(1)),
        ("bound an hour on > value", r => r.Wall.LowerBound()!.Value.AddHours(1) > r.Utc),
        ("date of the bound == date of the value", r => r.Wall.LowerBound()!.Value.Date == r.Utc.Date),
        ("bound ?? value, a day on == value a day on", r => (r.Open.LowerBound() ?? r.Utc).AddDays(1) == r.Utc.AddDays(1)),
        ("bound or value, a month on == value a month on", r => (r.Id < 0 ? r.Wall.LowerBound()!.Value : r.Utc).AddMonths(1) == r.Utc.AddMonths(1))
    ];

    /// <summary>A final projection of a part of a bound or the value; the ticks are compared, the <see cref="DateTime.Kind"/> is not.</summary>
    private static IEnumerable<(string Name, Expression<Func<StepRow, DateTime>> Select)> Projections() =>
    [
        ("date of the bound, or the value", r => r.Id > -1 ? r.Wall.LowerBound()!.Value.Date : r.Utc),
        ("the bound a millisecond on, or the value", r => r.Id > -1 ? r.Wall.LowerBound()!.Value.AddMilliseconds(1) : r.Utc),
        ("the bound a day on ?? the value", r => (r.Id > -1 ? (DateTime?)r.Wall.LowerBound()!.Value.AddDays(1) : null) ?? r.Utc)
    ];

    [TestMethod]
    public async Task APartOrStepOfABound_AnswersAsInMemory_InSessionsOutsideUtc()
    {
        ContainerLifecycle.RequireDatabase();
        var database = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString!) { Database = "valueranges_timestamptz_steps" }.ConnectionString;
        await using (var seed = new StepContext(database))
        {
            await seed.Database.EnsureDeletedAsync();
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new StepContext(new NpgsqlConnectionStringBuilder(database) { Options = $"-c TimeZone={zone}" }.ConnectionString);
            var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            foreach (var (name, where) in Questions())
            {
                var compiled = where.Compile();
                var expected = string.Join(",", rows.Where(compiled).Select(r => r.Id));
                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
                if (answered != expected) differences.Add($"[{zone}] {name}: memory [{expected}], the query [{answered}]");
            }

            foreach (var (name, select) in Projections())
            {
                var expected = string.Join(" ", rows.Select(select.Compile()).Select(v => v.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)));
                string answered;
                try { answered = string.Join(" ", (await context.Rows.OrderBy(r => r.Id).Select(select).ToListAsync()).Select(v => v.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture))); }
                catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
                if (answered != expected) differences.Add($"[{zone}] Select {name}: memory [{expected}], the query [{answered}]");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    private static StepRow[] Rows()
    {
        StepRow Row(int id, DateTime clock) => new()
        {
            Id = id, Utc = DateTime.SpecifyKind(clock, DateTimeKind.Utc), Wall = DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false)
        };

        return
        [
            // Late in the UTC day, which is the next day in Berlin; early, which is the day before in New York.
            Row(1, new DateTime(2026, 1, 14, 23, 30, 0)),
            Row(2, new DateTime(2026, 1, 15, 0, 30, 0)),
            // The days before Berlin's and New York's spring changes, and Berlin's autumn one.
            Row(3, new DateTime(2026, 3, 28, 12, 0, 0)),
            Row(4, new DateTime(2026, 3, 7, 12, 0, 0)),
            Row(5, new DateTime(2026, 10, 24, 12, 0, 0)),
            Row(6, new DateTime(2026, 7, 15, 23, 30, 0))
        ];
    }

    public sealed class StepRow
    {
        public int Id { get; set; }

        /// <summary><c>timestamp with time zone</c>, Npgsql's default for a <see cref="DateTime"/>.</summary>
        public DateTime Utc { get; set; }

        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
        public DateTimeRange Open { get; set; } = DateTimeRange.Infinite;
    }

    private sealed class StepContext(string connectionString) : DbContext
    {
        public DbSet<StepRow> Rows => Set<StepRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<StepRow>().Property(r => r.Id).ValueGeneratedNever();
    }
}
