using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>
/// The model whose snapshot <see cref="StoredFormTests"/> keeps from an earlier SchemaKit pin: a column of
/// every range and range set type, each under its own constraint, and one constraint for each other way
/// <c>Overlaps</c> is written. It compiles against SchemaKit preview.5 as it stands, which is how the
/// snapshot was made. A change here needs the snapshot made again with the pin it names.
/// </summary>
public sealed class StoredSpan
{
    public int Id { get; set; }

    public int RoomId { get; set; }

    public DateOnly? CancelledOn { get; set; }

    public Int32Range? Int32Range { get; set; }
    public Int32RangeSet? Int32RangeSet { get; set; }
    public Int64Range? Int64Range { get; set; }
    public Int64RangeSet? Int64RangeSet { get; set; }
    public DecimalRange? DecimalRange { get; set; }
    public DecimalRangeSet? DecimalRangeSet { get; set; }
    public DateRange? DateRange { get; set; }
    public DateRangeSet? DateRangeSet { get; set; }
    public DateTimeRange? DateTimeRange { get; set; }
    public DateTimeRangeSet? DateTimeRangeSet { get; set; }
    public DateTimeOffsetRange? DateTimeOffsetRange { get; set; }
    public DateTimeOffsetRangeSet? DateTimeOffsetRangeSet { get; set; }
    public TimeRange? TimeRange { get; set; }
    public TimeRangeSet? TimeRangeSet { get; set; }
    public Float64Range? Float64Range { get; set; }
    public Float64RangeSet? Float64RangeSet { get; set; }
    public Float32Range? Float32Range { get; set; }
    public Float32RangeSet? Float32RangeSet { get; set; }
    public LocalDateRange? LocalDateRange { get; set; }
    public LocalDateRangeSet? LocalDateRangeSet { get; set; }
    public LocalDateTimeRange? LocalDateTimeRange { get; set; }
    public LocalDateTimeRangeSet? LocalDateTimeRangeSet { get; set; }
    public InstantRange? InstantRange { get; set; }
    public InstantRangeSet? InstantRangeSet { get; set; }
    public YearMonthRange? YearMonthRange { get; set; }
    public YearMonthRangeSet? YearMonthRangeSet { get; set; }
}

public sealed class StoredContext : DbContext
{
    public static string Name(string column) => $"ex_{column.ToLowerInvariant()}";

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql("Host=unused", npgsql =>
        {
            npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
            npgsql.UseSchemaKit();
        });

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresRange("timerange", "time");
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.HasPostgresRange("float4range", "real");

        modelBuilder.Entity<StoredSpan>(span =>
        {
            span.ToTable("spans");
            span.DeclarePostgres(pg =>
            [
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int32Range), name: Name(nameof(StoredSpan.Int32Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int32RangeSet), name: Name(nameof(StoredSpan.Int32RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int64Range), name: Name(nameof(StoredSpan.Int64Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int64RangeSet), name: Name(nameof(StoredSpan.Int64RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DecimalRange), name: Name(nameof(StoredSpan.DecimalRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DecimalRangeSet), name: Name(nameof(StoredSpan.DecimalRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateRange), name: Name(nameof(StoredSpan.DateRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateRangeSet), name: Name(nameof(StoredSpan.DateRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeRange), name: Name(nameof(StoredSpan.DateTimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeRangeSet), name: Name(nameof(StoredSpan.DateTimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeOffsetRange), name: Name(nameof(StoredSpan.DateTimeOffsetRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeOffsetRangeSet), name: Name(nameof(StoredSpan.DateTimeOffsetRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.TimeRange), name: Name(nameof(StoredSpan.TimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.TimeRangeSet), name: Name(nameof(StoredSpan.TimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float64Range), name: Name(nameof(StoredSpan.Float64Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float64RangeSet), name: Name(nameof(StoredSpan.Float64RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float32Range), name: Name(nameof(StoredSpan.Float32Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float32RangeSet), name: Name(nameof(StoredSpan.Float32RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateRange), name: Name(nameof(StoredSpan.LocalDateRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateRangeSet), name: Name(nameof(StoredSpan.LocalDateRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateTimeRange), name: Name(nameof(StoredSpan.LocalDateTimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateTimeRangeSet), name: Name(nameof(StoredSpan.LocalDateTimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.InstantRange), name: Name(nameof(StoredSpan.InstantRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.InstantRangeSet), name: Name(nameof(StoredSpan.InstantRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.YearMonthRange), name: Name(nameof(StoredSpan.YearMonthRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.YearMonthRangeSet), name: Name(nameof(StoredSpan.YearMonthRangeSet))),
                // The range alone, unnamed; two ranges in a row; a condition and a deferral; a condition
                // written as a value and added to the declaration.
                pg.Exclusion(pg.Overlaps(s => s.DateRange)),
                pg.Exclusion(pg.Overlaps(s => s.DateRange).Overlaps(s => s.TimeRange), name: "ex_day_and_hours"),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateRange), where: s => s.CancelledOn == null, deferral: Deferral.InitiallyDeferred, name: "ex_active"),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.InstantRangeSet), name: "ex_active_too").AndWhere(PgSchema.Where<StoredSpan>(s => s.CancelledOn == null))
            ]);
        });
    }
}
