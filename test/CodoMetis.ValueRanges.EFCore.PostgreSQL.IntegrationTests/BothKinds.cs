using System.Collections;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Rows that hold a <c>timestamp</c> bound beside <c>timestamptz</c> columns, and the process time zones and sessions they are asked in
/// (#1055). Linked into the projects whose configuration is per process, so each asks the same rows.
/// </summary>
public static class BothKinds
{
    /// <summary>Clock times around Berlin's and New York's changes of the clock, and the minutes the moment lies apart from each.</summary>
    private static readonly (DateTime Clock, int Minutes)[] Values =
    [
        (new(2026, 1, 15, 12, 30, 0), 0), (new(2026, 7, 1, 23, 30, 0), 0), (new(2026, 3, 28, 12, 0, 0), 0), (new(2026, 10, 24, 12, 0, 0), 0),
        (new(2026, 1, 15, 12, 30, 0), -60), (new(2026, 7, 1, 23, 30, 0), 120), (new(2026, 1, 15, 22, 30, 0), 300), (new(2026, 7, 1, 1, 30, 0), -120)
    ];

    public static IReadOnlyList<BothRow> Rows() => [.. Values.Select((value, index) => Row(index + 1, value.Clock, value.Clock.AddMinutes(value.Minutes)))];

    /// <summary>The first and the last value, in a column and in a bound, a time whose offset had seconds in most zones, and the day after the first value.</summary>
    public static IReadOnlyList<BothRow> Extremes()
        => [Row(1, DateTime.MinValue, DateTime.MinValue), Row(2, DateTime.MaxValue, DateTime.MaxValue), Row(3, Values[0].Clock, DateTime.MaxValue), Row(4, DateTime.MaxValue, Values[0].Clock),
            Row(5, new(1850, 6, 1, 12, 0, 0), new(1850, 6, 1, 12, 0, 0)), Row(6, new(1, 1, 2), new(1, 1, 2))];

    private static BothRow Row(int id, DateTime clock, DateTime moment) => new()
    {
        Id = id, At = Utc(moment), At3 = Utc(Whole(moment)), Ts = clock, Offset = new DateTimeOffset(moment, TimeSpan.Zero), Offset3 = new DateTimeOffset(Whole(moment), TimeSpan.Zero),
        Maybe = id % 3 == 0 ? null : Utc(moment), Moved = Utc(Values[0].Clock), Clock = Values[0].Clock,
        Wall = clock == DateTime.MaxValue ? DateTimeRange.CreateFinite(clock, clock, true, true) : DateTimeRange.CreateUnboundedEnd(clock, true),
        Open = id % 2 == 0 ? DateTimeRange.Infinite : DateTimeRange.CreateUnboundedEnd(clock, true),
        Walls = DateTimeSet.From([clock]), Shifts = RangeSet<DateTimeRange, DateTime>.From([DateTimeRange.CreateFinite(clock.Date == DateTime.MaxValue.Date ? clock.Date.AddDays(-1) : clock.Date, clock.Date == DateTime.MaxValue.Date ? clock.Date : clock.Date.AddDays(1), true, false)]), Doc = new BothDocument { At = Utc(Values[0].Clock), Clock = Values[0].Clock, Offset = new DateTimeOffset(Values[0].Clock, TimeSpan.Zero) },
        // No local time is before the first value, so no converter reads that back.
        Stored = new DateTimeOffset(moment.Year is 1 or 9999 ? Values[0].Clock : moment, TimeSpan.Zero), StoredClock = new DateTimeOffset(Values[0].Clock, TimeSpan.Zero), Added = DateTimeSet.Empty, Converted = Utc(moment),
        Moments = DateTimeOffsetRange.CreateUnboundedEnd(new DateTimeOffset(clock == DateTime.MaxValue ? new DateTime(9999, 12, 30) : clock, TimeSpan.Zero), true), Note = new BothNote { At = Utc(moment) }
    };

    private static DateTime Utc(DateTime clock) => DateTime.SpecifyKind(clock, DateTimeKind.Utc);

    /// <summary>A value a column with three fraction digits holds: one of its own at the last value.</summary>
    private static DateTime Whole(DateTime value) => value == DateTime.MaxValue ? new DateTime(9999, 12, 30) : value;

    /// <summary>Sets the time zone of the process. .NET reads <c>TZ</c> when it first needs the local zone; clearing its cache makes it read it again.</summary>
    public static void RunIn(string? zone)
    {
        Environment.SetEnvironmentVariable("TZ", zone);
        TimeZoneInfo.ClearCachedData();
    }

    public static async Task<string> Seeded(string server, string database, IReadOnlyList<BothRow> rows)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(server) { Database = database }.ConnectionString;
        await using var context = new BothContext(connectionString, "UTC");
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        context.Rows.AddRange(rows);
        await context.SaveChangesAsync();
        return connectionString;
    }

    /// <summary>What a query answers and what the same LINQ gives over the loaded rows, where they differ. A <see cref="DateTime"/> is compared by its ticks.</summary>
    public static async Task Ask(List<string> differences, string setup, string connectionString, string session, IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> questions)
    {
        await using var context = new BothContext(connectionString, session);
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        foreach (var (name, ask) in questions)
        {
            var expected = Text(ask(rows.AsQueryable()));
            string answered;
            try { answered = Text(ask(context.Rows)); }
            catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
            if (answered != expected) differences.Add($"[{setup}] {name}: memory [{expected}], the query [{answered}]");
        }
    }

    /// <summary>What an <c>ExecuteUpdate</c> of <paramref name="value"/> into <paramref name="property"/> leaves, against memory.</summary>
    public static async Task Set<T>(
        List<string> differences, string setup, string connectionString, string session, string name, Expression<Func<BothRow, T>> property, Expression<Func<BothRow, T>> value,
        Expression<Func<BothRow, bool>>? where = null)
    {
        await using var context = new BothContext(connectionString, session);
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        where ??= r => true;
        var expected = Text(rows.Where(where.Compile()).Select(value.Compile()));
        await using var transaction = await context.Database.BeginTransactionAsync();
        string answered;
        try
        {
            await context.Rows.Where(where).ExecuteUpdateAsync(s => s.SetProperty(property, value));
            answered = Text((await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Where(where.Compile()).Select(property.Compile()));
        }
        catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
        await transaction.RollbackAsync();
        if (answered != expected) differences.Add($"[{setup}] {name}: memory [{expected}], the rows hold [{answered}]");
    }

    private static string Text(IEnumerable answers) => string.Join("|", answers.Cast<object?>().Select(answer => answer switch
    {
        DateTime value       => value.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset value => value.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeSet set      => string.Join("+", set.Values.Select(value => value.Ticks)),
        IFormattable value   => value.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _                    => answer?.ToString() ?? "null"
    }));
}

public sealed class BothRow
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public DateTime At3 { get; set; }
    public DateTime? Maybe { get; set; }
    public DateTime Moved { get; set; }
    public DateTime Ts { get; set; }
    public DateTime Clock { get; set; }
    public DateTimeOffset Offset { get; set; }
    public DateTimeOffset Offset3 { get; set; }

    /// <summary>Stored as a <see cref="DateTime"/> by a converter: a moment, and a clock time in UTC.</summary>
    public DateTimeOffset Stored { get; set; }
    public DateTimeOffset StoredClock { get; set; }

    /// <summary>A moment a converter gives its <see cref="DateTime.Kind"/>.</summary>
    public DateTime Converted { get; set; }
    public DateTimeOffsetRange Moments { get; set; } = DateTimeOffsetRange.Empty;
    public DateTimeSet Added { get; set; } = DateTimeSet.Empty;
    public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
    public DateTimeRange Open { get; set; } = DateTimeRange.Empty;
    public DateTimeSet Walls { get; set; } = DateTimeSet.Empty;
    public RangeSet<DateTimeRange, DateTime> Shifts { get; set; } = RangeSet<DateTimeRange, DateTime>.Empty;
    public BothDocument Doc { get; set; } = new();

    /// <summary>An owned type stored as JSON, which EF Core reads member by member.</summary>
    public BothNote Note { get; set; } = new();
}

public sealed class BothNote
{
    public DateTime At { get; set; }
}

public sealed class BothDocument
{
    public DateTime At { get; set; }
    public DateTime Clock { get; set; }
    public DateTimeOffset Offset { get; set; }
}

public sealed class BothContext(string connectionString, string session) : DbContext
{
    public DbSet<BothRow> Rows => Set<BothRow>();

    // A query is translated once for each provider, and what it is translated to depends on the process's time zone.
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(new NpgsqlConnectionStringBuilder(connectionString) { Options = $"-c TimeZone={session}" }.ConnectionString, npgsql => npgsql.UseValueRanges())
                         .EnableServiceProviderCaching(false);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        const string clock = "timestamp without time zone", moment = "timestamp with time zone";
        var rows = modelBuilder.Entity<BothRow>();
        rows.Property(r => r.Id).ValueGeneratedNever();
        rows.Property(r => r.At).HasColumnType(moment);
        rows.Property(r => r.Maybe).HasColumnType(moment);
        rows.Property(r => r.Moved).HasColumnType(moment);
        rows.Property(r => r.At3).HasColumnType("timestamp(3) with time zone");
        rows.Property(r => r.Offset3).HasColumnType("timestamp(3) with time zone");
        rows.Property(r => r.Ts).HasColumnType(clock);
        rows.Property(r => r.Stored).HasColumnType(moment).HasConversion(value => value.UtcDateTime, value => new DateTimeOffset(value));
        rows.Property(r => r.StoredClock).HasColumnType(clock).HasConversion(value => DateTime.SpecifyKind(value.UtcDateTime, DateTimeKind.Unspecified), value => new DateTimeOffset(value, TimeSpan.Zero));
        rows.Property(r => r.Clock).HasColumnType(clock);
        rows.Property(r => r.Converted).HasColumnType(moment).HasConversion(value => DateTime.SpecifyKind(value, DateTimeKind.Utc), value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        rows.OwnsOne(r => r.Note, note => { note.ToJson(); note.Property(n => n.At).HasColumnType(moment); });
        rows.ComplexProperty(r => r.Doc, doc =>
        {
            doc.ToJson();
            doc.Property(d => d.At).HasColumnType(moment);
            doc.Property(d => d.Clock).HasColumnType(clock);
            doc.Property(d => d.Offset).HasColumnType(moment);
        });
    }
}
