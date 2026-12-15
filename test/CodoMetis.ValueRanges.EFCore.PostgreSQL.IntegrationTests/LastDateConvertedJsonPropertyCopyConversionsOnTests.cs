using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A date range or range set inside a JSON column that a value converter stores as text of its own holds no date range in
/// the document, so copying that property alone into another row runs, stores the source's text and loads, as in 10.7.0
/// (#1005, #1007). The converter's text here carries a five-digit number, which the last-day guard's text test looks for,
/// and the guard cast it to a date range and failed with <c>22P02</c>. A property without a converter is still tested.
/// The same class runs with Npgsql's infinity conversions off, in the InfinityDisabled project.
/// </summary>
[TestClass]
public sealed class LastDateConvertedJsonPropertyCopyConversionsOnTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    [TestMethod]
    public async Task ACopyOfOneConvertedProperty_Runs_StoresTheSourcesText_AndLoads_WhileAPlainOneIsTested()
    {
        ContainerLifecycle.RequireDatabase();
        await using (var seed = new CopyContext())
        {
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_converted_json_on (\"Id\" integer PRIMARY KEY, \"Doc\" jsonb NOT NULL); DELETE FROM last_date_converted_json_on");
            for (var id = 1; id <= 2; id++)
                seed.Rows.Add(new CopyRow
                {
                    Id  = id,
                    Doc = new CopyDoc
                    {
                        Plain   = DateRange.CreateFinite(Start, Start.AddDays(id)),
                        Conv    = DateRange.CreateFinite(Start, Start.AddDays(id + 7)),
                        ConvSet = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(id)), DateRange.CreateFinite(Start.AddDays(10), Start.AddDays(20))])
                    }
                });
            await seed.SaveChangesAsync();
        }

        await using var context = new CopyContext();
        var first = context.Rows.Join(context.Rows, r => r.Id + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 1);
        var failures = new List<string>();

        foreach (var (name, key, update) in new (string, string, Func<Task<int>>)[]
                 {
                     ("Doc.Conv = other.Doc.Conv, a DateRange converted to text", "Conv", () => first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv))),
                     ("Doc.ConvSet = other.Doc.ConvSet, a range set converted to text", "ConvSet", () => first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvSet, x => x.O.Doc.ConvSet)))
                 })
        {
            try
            {
                Assert.AreEqual(1, await update(), name);
                var (source, written) = (await Text(context, 2, key), await Text(context, 1, key));
                await using var read = new CopyContext();
                await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 1);
                if (source != written) failures.Add($"{name}: stored {written}, the source holds {source}");
            }
            catch (Exception raised)
            {
                failures.Add($"{name}: {raised.GetType().Name} {raised.Message.Split('\n')[0]}");
            }
        }

        // The control: a date range without a converter that another tool stored past the last day is refused.
        await context.Database.ExecuteSqlRawAsync(
            "UPDATE last_date_converted_json_on SET \"Doc\" = jsonb_set(\"Doc\", '{{Plain}}', '\"[2026-01-01,10000-01-01)\"') WHERE \"Id\" = 2");
        try
        {
            await first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Plain, x => x.O.Doc.Plain));
            failures.Add("Doc.Plain = other.Doc.Plain, past the last day: ran");
        }
        catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation && raised.MessageText.Contains("cannot reach past the last day", StringComparison.Ordinal))
        {
        }

        Assert.IsEmpty(failures, string.Join("\n", failures));
    }

    private static Task<string> Text(CopyContext context, int id, string key)
        => context.Database.SqlQueryRaw<string>(string.Concat("SELECT (\"Doc\" -> '", key, "')::text AS \"Value\" FROM last_date_converted_json_on WHERE \"Id\" = ", id.ToString(System.Globalization.CultureInfo.InvariantCulture))).SingleAsync();

    public sealed class CopyRow
    {
        public int Id { get; set; }
        public CopyDoc Doc { get; set; } = new();
    }

    public sealed class CopyDoc
    {
        public DateRange Plain { get; set; } = DateRange.Empty;

        /// <summary>A date range a value converter stores as its literal and a sequence number.</summary>
        public DateRange Conv { get; set; } = DateRange.Empty;

        /// <summary>A date range set a value converter stores as its literal and a sequence number.</summary>
        public RangeSet<DateRange, DateOnly> ConvSet { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
    }

    public sealed class CopyPair
    {
        public CopyRow R { get; set; } = null!;
        public CopyRow O { get; set; } = null!;
    }

    private sealed class CopyContext : DbContext
    {
        public DbSet<CopyRow> Rows => Set<CopyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<CopyRow>(row =>
            {
                row.ToTable("last_date_converted_json_on");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Conv).HasConversion(v => v.ToString() + " #10001", v => DateRange.Parse(v.Substring(0, v.IndexOf(" #", StringComparison.Ordinal)), null));
                    doc.Property(d => d.ConvSet).HasConversion(v => v.ToString() + " #10001", v => RangeSet<DateRange, DateOnly>.Parse(v.Substring(0, v.IndexOf(" #", StringComparison.Ordinal)), null));
                });
            });
    }
}
