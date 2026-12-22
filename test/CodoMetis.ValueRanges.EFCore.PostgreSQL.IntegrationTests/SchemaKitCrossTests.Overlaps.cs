using System.Globalization;
using System.Reflection;
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The typed `Overlaps` of `CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit` (#540) over every range and
/// range set type of both libraries, on PostgreSQL 16 and 18: each column under its own
/// `pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Column))`, and a row that overlaps an existing
/// one in that column alone, for the same room, rejected by that constraint.
/// </summary>
public partial class SchemaKitCrossTests
{
    /// <summary>
    /// Per range type: the base row's value, one that overlaps it, and one far from both: an
    /// offered row holds the far value in every column but the one it overlaps in. A set column
    /// holds the one range, as `{…}`. Every literal is parsed by the type itself.
    /// </summary>
    private static readonly Dictionary<Type, (string Base, string Overlapping, string Far)> Literals = new()
    {
        [typeof(Int32Range)]          = ("[1,10)", "[9,20)", "[100,110)"),
        [typeof(Int64Range)]          = ("[1,10)", "[9,20)", "[100,110)"),
        [typeof(DecimalRange)]        = ("[1.5,10)", "[9.5,20)", "[100,110)"),
        [typeof(DateRange)]           = ("[2024-01-01,2024-01-10)", "[2024-01-09,2024-01-20)", "[2025-01-01,2025-01-10)"),
        [typeof(DateTimeRange)]       = ("[2024-01-01 09:00:00,2024-01-01 10:00:00)", "[2024-01-01 09:30:00,2024-01-01 10:30:00)", "[2025-01-01 09:00:00,2025-01-01 10:00:00)"),
        [typeof(DateTimeOffsetRange)] = ("[2024-01-01 09:00:00+00,2024-01-01 10:00:00+00)", "[2024-01-01 09:30:00+00,2024-01-01 10:30:00+00)", "[2025-01-01 09:00:00+00,2025-01-01 10:00:00+00)"),
        [typeof(TimeRange)]           = ("[09:00,10:00)", "[09:30,10:30)", "[15:00,16:00)"),
        [typeof(Float64Range)]        = ("[1.5,10)", "[9.5,20)", "[100,110)"),
        [typeof(Float32Range)]        = ("[1.5,10)", "[9.5,20)", "[100,110)"),
        [typeof(LocalDateRange)]      = ("[2024-01-01,2024-01-10)", "[2024-01-09,2024-01-20)", "[2025-01-01,2025-01-10)"),
        [typeof(LocalDateTimeRange)]  = ("[2024-01-01 09:00:00,2024-01-01 10:00:00)", "[2024-01-01 09:30:00,2024-01-01 10:30:00)", "[2025-01-01 09:00:00,2025-01-01 10:00:00)"),
        [typeof(InstantRange)]        = ("[2024-01-01 09:00:00+00,2024-01-01 10:00:00+00)", "[2024-01-01 09:30:00+00,2024-01-01 10:30:00+00)", "[2025-01-01 09:00:00+00,2025-01-01 10:00:00+00)"),
        [typeof(YearMonthRange)]      = ("[2024-01,2024-03)", "[2024-02,2024-05)", "[2025-01,2025-03)"),
    };

    private static readonly PropertyInfo[] SpanColumns =
        [.. typeof(Span).GetProperties().Where(p => p.Name is not (nameof(Span.Id) or nameof(Span.RoomId)))];

    [TestMethod]
    public void TheSweep_HasAColumn_ForEveryRangeAndRangeSetType()
    {
        Assembly[] libraries = [typeof(DateRange).Assembly, typeof(LocalDateRange).Assembly];
        var exported = libraries.SelectMany(assembly => assembly.GetExportedTypes()).ToList();

        var ranges = exported.Where(type => type.IsAbstract && type.IsClass && type.GetInterfaces().Any(
                                         i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRangeFactory<,>) && i.GenericTypeArguments[0] == type));
        var sets = exported.Where(type => !type.IsAbstract && type.IsClass && type.GetInterfaces().Any(
                                       i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRangeSetOperations<>) && i.GenericTypeArguments[0] == type));

        var expected = ranges.Concat(sets).Select(type => type.Name).Order(StringComparer.Ordinal).ToList();
        Assert.IsGreaterThanOrEqualTo(26, expected.Count);
        CollectionAssert.AreEqual(expected, SpanColumns.Select(p => p.PropertyType.Name).Order(StringComparer.Ordinal).ToList());
    }

    [TestMethod]
    [DataRow(Postgres16)]
    [DataRow(Postgres18)]
    public async Task TypedOverlaps_OverEveryRangeAndRangeSetType_RejectsAnOverlapInThatColumn(string image)
    {
        var connectionString = await FreshDatabase(image);

        await using (var setup = new OverlapsContext(connectionString))
        {
            var script = setup.Database.GenerateCreateScript();
            foreach (var column in SpanColumns)
                StringAssert.Contains(script, $"EXCLUDE USING gist (\"RoomId\" WITH =, \"{column.Name}\" WITH &&)",
                                      $"No exclusion constraint over {column.Name}:{Environment.NewLine}{script}");

            await setup.Database.EnsureCreatedAsync();
            // The base row, and the same values in another room: accepted, another key.
            setup.Spans.AddRange(SpanWith(1, 1, l => l.Base), SpanWith(2, 2, l => l.Base));
            await setup.SaveChangesAsync();
        }

        // What the catalog holds is the constraint the model declares, element for element, and no other.
        CollectionAssert.AreEqual(
            SpanColumns.Select(column => $"{OverlapsContext.Name(column.Name)}: EXCLUDE USING gist (\"RoomId\" WITH =, \"{column.Name}\" WITH &&)").Order(StringComparer.Ordinal).ToList(),
            await ExclusionConstraintsOf(connectionString, "Spans"));

        var saved = new List<string>();
        var wrong = new List<string>();
        foreach (var column in SpanColumns)
        {
            await using var context = new OverlapsContext(connectionString);
            var row = SpanWith(10, 1, l => l.Far);
            column.SetValue(row, Value(column.PropertyType, l => l.Overlapping));
            context.Spans.Add(row);

            try
            {
                await context.SaveChangesAsync();
                saved.Add(column.Name);
            }
            catch (DbUpdateException error) when (error.InnerException is PostgresException postgres)
            {
                if (postgres.SqlState != PostgresErrorCodes.ExclusionViolation || postgres.ConstraintName != OverlapsContext.Name(column.Name))
                    wrong.Add($"{column.Name}: {postgres.SqlState} {postgres.ConstraintName} {postgres.MessageText}");
            }
        }

        Assert.AreEqual(0, saved.Count, "An overlap was saved in: " + string.Join(", ", saved));
        Assert.AreEqual(0, wrong.Count, "Rejected by something else than the column's constraint:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));

        await using var read = new OverlapsContext(connectionString);
        CollectionAssert.AreEqual(new[] { 1, 2 }, await read.Spans.OrderBy(s => s.Id).Select(s => s.Id).ToListAsync());
    }

    /// <summary>Name and definition of every exclusion constraint of the table, as PostgreSQL prints them from its catalog.</summary>
    private static async Task<List<string>> ExclusionConstraintsOf(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'x' AND conrelid = quote_ident($1)::regclass",
            connection)
        {
            Parameters = { new NpgsqlParameter { Value = table } }
        };
        return [.. (await ReadAll(command)).Order(StringComparer.Ordinal)];
    }

    private static Span SpanWith(int id, int room, Func<(string Base, string Overlapping, string Far), string> pick)
    {
        var span = new Span { Id = id, RoomId = room };
        foreach (var column in SpanColumns) column.SetValue(span, Value(column.PropertyType, pick));
        return span;
    }

    /// <summary>The value of a range type, or of a range set type holding that range, parsed by the type.</summary>
    private static object Value(Type type, Func<(string Base, string Overlapping, string Far), string> pick)
    {
        var range   = Literals.Keys.SingleOrDefault(candidate => candidate == type || candidate.Name + "Set" == type.Name)
                   ?? throw new InvalidOperationException($"No literals for {type.Name}.");
        var literal = type == range ? pick(Literals[range]) : "{" + pick(Literals[range]) + "}";
        var parse   = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(IFormatProvider)])!;
        return parse.Invoke(null, [literal, CultureInfo.InvariantCulture])!;
    }

    private sealed class Span
    {
        public int Id { get; set; }

        public int RoomId { get; set; }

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

    private sealed class OverlapsContext(string connectionString) : DbContext
    {
        public static string Name(string column) => $"ex_spans_{column.ToLowerInvariant()}";

        public DbSet<Span> Spans => Set<Span>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                npgsql.UseSchemaKit();
            });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");

            // Written out, one call per type: what compiles here is the overload list a consumer gets.
            modelBuilder.Entity<Span>(span =>
            {
                span.Property(s => s.Id).ValueGeneratedNever();
                span.DeclarePostgres(pg =>
                [
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int32Range), name: Name(nameof(Span.Int32Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int32RangeSet), name: Name(nameof(Span.Int32RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int64Range), name: Name(nameof(Span.Int64Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Int64RangeSet), name: Name(nameof(Span.Int64RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DecimalRange), name: Name(nameof(Span.DecimalRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DecimalRangeSet), name: Name(nameof(Span.DecimalRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateRange), name: Name(nameof(Span.DateRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateRangeSet), name: Name(nameof(Span.DateRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeRange), name: Name(nameof(Span.DateTimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeRangeSet), name: Name(nameof(Span.DateTimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeOffsetRange), name: Name(nameof(Span.DateTimeOffsetRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.DateTimeOffsetRangeSet), name: Name(nameof(Span.DateTimeOffsetRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.TimeRange), name: Name(nameof(Span.TimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.TimeRangeSet), name: Name(nameof(Span.TimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float64Range), name: Name(nameof(Span.Float64Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float64RangeSet), name: Name(nameof(Span.Float64RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float32Range), name: Name(nameof(Span.Float32Range))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.Float32RangeSet), name: Name(nameof(Span.Float32RangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateRange), name: Name(nameof(Span.LocalDateRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateRangeSet), name: Name(nameof(Span.LocalDateRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateTimeRange), name: Name(nameof(Span.LocalDateTimeRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.LocalDateTimeRangeSet), name: Name(nameof(Span.LocalDateTimeRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.InstantRange), name: Name(nameof(Span.InstantRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.InstantRangeSet), name: Name(nameof(Span.InstantRangeSet))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.YearMonthRange), name: Name(nameof(Span.YearMonthRange))),
                pg.Exclusion(pg.Equal(s => s.RoomId).Overlaps(s => s.YearMonthRangeSet), name: Name(nameof(Span.YearMonthRangeSet))),
                ]);
            });
        }
    }
}
