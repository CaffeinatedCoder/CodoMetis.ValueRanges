using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Statements in which no value brings a <c>timestamp</c> and a <c>timestamptz</c> together, no step of days is made in UTC, and no text is asked of such a value. Nor is a bound or an element converted to local
/// time or from it: where the process's time zone is UTC that is written in UTC.
/// </summary>
internal static class ReleaseSqlQueries
{
    public static IReadOnlyList<(string Name, Func<IQueryable<ReleaseSqlRow>, IQueryable> Ask)> All { get; } =
    [
        ("a range of clock times, a clock time", q => q.Where(r => r.Wall.Contains(r.Clock)).Select(r => r.Id)),
        ("a range of moments, a moment", q => q.Where(r => r.Moments.Contains(r.Offset)).Select(r => r.Id)),
        ("a bound and a moment", q => q.Where(r => r.Moments.LowerBound() == r.Offset).Select(r => r.Id)),
        ("a moment or a bound", q => q.Where(r => (r.Id > 1 ? r.Offset : r.Moments.LowerBound()!.Value) == r.Offset).Select(r => r.Id)),
        ("a moment or a bound in a range", q => q.Where(r => r.Moments.Contains(r.Id > 1 ? r.Offset : r.Moments.LowerBound()!.Value)).Select(r => r.Id)),
        ("the greatest of a moment and a bound", q => q.Select(r => new[] { r.Offset, r.Moments.LowerBound()!.Value }.Max())),
        ("a clock time or a bound", q => q.Where(r => (r.Wall.LowerBound() ?? r.Clock) == r.Clock).Select(r => r.Id)),
        ("a set and a clock time", q => q.Where(r => r.Walls.Contains(r.Clock)).Select(r => r.Id)),
        ("a set without a bound", q => q.Select(r => r.Walls.Remove(r.Wall.LowerBound()!.Value))),
        ("a range clamps a clock time", q => q.Select(r => r.Wall.Clamp(r.Clock))),
        ("a range clamps a moment", q => q.Select(r => r.Moments.Clamp(r.Offset))),
        ("a moment's local time beside a bound", q => q.Where(r => r.Wall.LowerBound() != null).Select(r => r.At.ToLocalTime())),
        ("an offset's local time beside a bound", q => q.Where(r => r.Wall.LowerBound() != null && r.Offset.LocalDateTime == r.Clock).Select(r => r.Id)),
        ("a moment's hour beside a range", q => q.Where(r => r.Wall.Contains(r.Clock) && r.At.Hour == 3).Select(r => r.Id)),
        ("a condition of two plain columns beside a range", q => q.Where(r => r.Wall.Contains(r.Clock)).Select(r => (r.Id > 1 ? r.At : r.Other).Year)),
        ("a plain condition's year beside a bound", q => q.Where(r => r.Wall.LowerBound() != null).Select(r => (r.Id > 1 ? r.At : r.Other).Year)),
        ("the days of a moment's time of day beside a range", q => q.Where(r => r.Wall.Contains(r.Clock)).Select(r => r.At.TimeOfDay.Days)),
        ("the text of a moment beside a bound", q => q.Where(r => r.Wall.LowerBound() != null && r.At.ToString() == r.Other.ToString()).Select(r => r.Id)),
        ("the texts of a bound and a clock time", q => q.Where(r => r.Wall.LowerBound()!.Value.ToString() == r.Clock.ToString()).Select(r => r.Id)),
        ("hours after a moment, into a range", q => q.Where(r => r.Moments.Contains(r.Offset.AddHours(5))).Select(r => r.Id)),
        ("a day after a moment beside a range of clock times", q => q.Where(r => r.Wall.Contains(r.Clock) && r.At.AddDays(1) == r.Other).Select(r => r.Id)),
        ("a moment in a list beside a bound", q => q.Where(r => r.Wall.LowerBound() != null && new[] { r.At, r.Other }.Contains(r.At)).Select(r => r.Id)),
        ("a converted column beside a bound", q => q.Where(r => r.Moments.LowerBound() == r.Stored).Select(r => r.Id)),
        ("moments behind Distinct", q => q.Select(r => new { r.Id, r.Moments, V = r.Offset }).Distinct().Where(x => x.Moments.Contains(x.V)).Select(x => x.Id)),
        ("offsets and bounds in one column", q => q.Select(r => r.Offset).Union(q.Where(r => r.Moments.LowerBound() != null).Select(r => r.Moments.LowerBound()!.Value)))
    ];

    /// <summary>The statements, each under its name.</summary>
    public static string Written()
    {
        using var context = new ReleaseSqlContext();
        return string.Join("\n", All.Select(query =>
        {
            string sql;
            try { sql = query.Ask(context.Rows).ToQueryString(); }
            catch (InvalidOperationException) { sql = "is not translated"; }
            return $"-- {query.Name}\n{sql}\n";
        }));
    }
}

internal sealed class ReleaseSqlRow
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public DateTime Other { get; set; }
    public DateTime Clock { get; set; }
    public DateTimeOffset Offset { get; set; }
    public DateTimeOffset Stored { get; set; }
    public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
    public DateTimeSet Walls { get; set; } = DateTimeSet.Empty;
    public DateTimeOffsetRange Moments { get; set; } = DateTimeOffsetRange.Empty;
}

internal sealed class ReleaseSqlContext : DbContext
{
    public DbSet<ReleaseSqlRow> Rows => Set<ReleaseSqlRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var rows = modelBuilder.Entity<ReleaseSqlRow>();
        rows.Property(r => r.Clock).HasColumnType("timestamp without time zone");
        rows.Property(r => r.Stored).HasConversion(value => value.UtcDateTime, value => new DateTimeOffset(value));
    }
}
