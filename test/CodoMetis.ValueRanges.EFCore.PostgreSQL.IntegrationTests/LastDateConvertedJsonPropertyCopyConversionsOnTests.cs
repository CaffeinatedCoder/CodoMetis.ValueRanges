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
        var rows  = context.Rows;
        var saved = await Text(context, 1, "Doc");
        var failures = new List<string>();

        // Row 1 copies from row 2, through each row source EF Core 10 translates for it: the other side of a join, which
        // EF Core copies as JSON, and a scalar subquery, which it reads as the converter's text. A derived table carries no
        // model on its columns, so the guard follows each to the table column it projects (#1005; #1007 on main). EF Core
        // 10 translates no ExecuteUpdate whose other side is a Concat or Union of rows, a GroupBy, a LeftJoin or a
        // SelectMany, so a set operation is reached through the property projected in a scalar subquery.
        var forms = new (string Form, Func<string, Task<int>> Copy)[]
        {
            ("over a join", key => Copy(rows, rows, key)),
            ("through a filtered subquery", key => Copy(rows, rows.Where(o => o.Id == 2), key)),
            ("through a subquery of a subquery", key => Copy(rows, rows.OrderBy(o => o.Id).Take(5).Where(o => o.Id > 1), key)),
            ("through Distinct", key => Copy(rows, rows.Where(o => o.Id == 2).Distinct(), key)),
            ("from a scalar subquery", key => Scalar(rows, rows.Where(o => o.Id == 2), key)),
            ("from a scalar subquery of a subquery", key => Scalar(rows, rows.OrderBy(o => o.Id).Take(5).Where(o => o.Id == 2), key)),
            ("from a Concat of the property, in a scalar subquery", key => Concatenated(rows, key))
        };

        foreach (var (form, copy) in forms)
        foreach (var key in new[] { "Conv", "ConvSet" })
        {
            var name = $"Doc.{key} = other.Doc.{key} {form}";
            try
            {
                await context.Database.ExecuteSqlRawAsync("UPDATE last_date_converted_json_on SET \"Doc\" = CAST({0} AS jsonb) WHERE \"Id\" = 1", saved);
                Assert.AreEqual(1, await copy(key), name);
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

        // The control: a date range without a converter that another tool stored past the last day is refused, through
        // every form.
        await context.Database.ExecuteSqlRawAsync(
            "UPDATE last_date_converted_json_on SET \"Doc\" = jsonb_set(\"Doc\", '{{Plain}}', '\"[2026-01-01,10000-01-01)\"') WHERE \"Id\" = 2");
        foreach (var (form, copy) in forms)
        {
            try
            {
                await copy("Plain");
                failures.Add($"Doc.Plain = other.Doc.Plain {form}, past the last day: ran");
            }
            catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation && raised.MessageText.Contains("cannot reach past the last day", StringComparison.Ordinal))
            {
            }
            catch (Exception raised)
            {
                failures.Add($"Doc.Plain = other.Doc.Plain {form}, past the last day: {raised.GetType().Name} {raised.Message.Split('\n')[0]}");
            }
        }

        Assert.IsEmpty(failures, string.Join("\n", failures));
    }

    /// <summary>Row 1 copies the property <paramref name="key"/> from row 2 among <paramref name="others"/>, over a join.</summary>
    private static Task<int> Copy(IQueryable<CopyRow> rows, IQueryable<CopyRow> others, string key)
    {
        var first = rows.Join(others, r => r.Id + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 1);
        return key switch
        {
            "Conv"    => first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv)),
            "ConvSet" => first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvSet, x => x.O.Doc.ConvSet)),
            _         => first.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Plain, x => x.O.Doc.Plain))
        };
    }

    /// <summary>
    /// Row 1 copies the property <paramref name="key"/> of the first row of <paramref name="others"/>, read in a scalar
    /// subquery, with a fallback the guard refuses a nullable value to a required property without.
    /// </summary>
    private static Task<int> Scalar(IQueryable<CopyRow> rows, IQueryable<CopyRow> others, string key)
    {
        var first = rows.Where(r => r.Id == 1);
        return key switch
        {
            "Conv"    => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Conv, r => others.Select(o => o.Doc.Conv).First() ?? DateRange.Empty)),
            "ConvSet" => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvSet, r => others.Select(o => o.Doc.ConvSet).First() ?? RangeSet<DateRange, DateOnly>.Empty)),
            _         => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Plain, r => others.Select(o => o.Doc.Plain).First() ?? DateRange.Empty))
        };
    }

    /// <summary>Row 1 copies the property <paramref name="key"/> of row 2, projected through a Concat in a scalar subquery.</summary>
    private static Task<int> Concatenated(IQueryable<CopyRow> rows, string key)
    {
        var first = rows.Where(r => r.Id == 1);
        var (two, rest) = (rows.Where(o => o.Id == 2), rows.Where(o => o.Id > 2));
        return key switch
        {
            "Conv"    => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Conv, r => two.Select(o => o.Doc.Conv).Concat(rest.Select(o => o.Doc.Conv)).First() ?? DateRange.Empty)),
            "ConvSet" => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvSet, r => two.Select(o => o.Doc.ConvSet).Concat(rest.Select(o => o.Doc.ConvSet)).First() ?? RangeSet<DateRange, DateOnly>.Empty)),
            _         => first.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Plain, r => two.Select(o => o.Doc.Plain).Concat(rest.Select(o => o.Doc.Plain)).First() ?? DateRange.Empty))
        };
    }

    private static Task<string> Text(CopyContext context, int id, string key)
        => context.Database.SqlQueryRaw<string>(string.Concat("SELECT (", key == "Doc" ? "\"Doc\"" : "\"Doc\" -> '" + key + "'", ")::text AS \"Value\" FROM last_date_converted_json_on WHERE \"Id\" = ", id.ToString(System.Globalization.CultureInfo.InvariantCulture))).SingleAsync();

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
