using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A range operator or factory takes an element stored under another store type than the range's element type: a
/// domain over it, <c>numeric</c> through a converter to <c>decimal</c>, or text (#881).
/// </summary>
/// <remarks>
/// The range operators and constructors are polymorphic (<c>anyrange @&gt; anyelement</c>) and PostgreSQL resolves
/// them without implicit coercions, so <c>float8range @&gt; numeric</c>, <c>float8range @&gt; my_float8</c> and
/// <c>daterange(text, …)</c> do not exist: a query over finite data failed with <c>42883</c>, where memory answers.
/// The element is cast to the range's element type, as the float set operators already write
/// <c>ARRAY[x]::double precision[]</c>.
/// </remarks>
[TestClass]
public sealed class ElementStoreTypeParityTests
{
    [TestMethod]
    public async Task AnElementStoredUnderAnotherStoreType_AnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("element_store_types");
        ElementRow[] seeded = [Row(1, 0.5, new DateOnly(2026, 1, 10)), Row(2, 5, new DateOnly(2026, 3, 1)), Row(3, 20, new DateOnly(2027, 1, 1))];
        await using (var seed = new ElementContext(connectionString))
        {
            await seed.Database.ExecuteSqlRawAsync("CREATE DOMAIN el_float8 AS double precision; CREATE DOMAIN el_float4 AS real;");
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(seeded);
            await seed.SaveChangesAsync();
        }

        await using var context = new ElementContext(connectionString);
        var differences = new List<string>();

        foreach (var (name, where) in new (string, Expression<Func<ElementRow, bool>>)[]
                 {
                     ("Score.Contains(AsDomain)", r => r.Score.Contains(r.AsDomain)),
                     ("Score.Contains(AsNumeric)", r => r.Score.Contains(r.AsNumeric)),
                     ("Score.Contains(AsText)", r => r.Score.Contains(r.AsText)),
                     ("Bands.Contains(AsDomain)", r => r.Bands.Contains(r.AsDomain)),
                     ("Bands.Contains(AsNumeric)", r => r.Bands.Contains(r.AsNumeric)),
                     ("Bands.Contains(AsText)", r => r.Bands.Contains(r.AsText)),
                     ("Ratio.Contains(SmallDomain)", r => r.Ratio.Contains(r.SmallDomain)),
                     ("Ratio.Contains(SmallNumeric)", r => r.Ratio.Contains(r.SmallNumeric)),
                     ("Ratio.Contains(SmallText)", r => r.Ratio.Contains(r.SmallText)),
                     ("Ratios.Contains(SmallDomain)", r => r.Ratios.Contains(r.SmallDomain)),
                     ("Ratios.Contains(SmallNumeric)", r => r.Ratios.Contains(r.SmallNumeric)),
                     ("Ratios.Contains(SmallText)", r => r.Ratios.Contains(r.SmallText)),
                     ("Score.Overlaps(CreateUnboundedEnd(AsText))", r => r.Score.Overlaps(Float64Range.CreateUnboundedEnd(r.AsText))),
                     ("Days.Contains(LastText)", r => r.Days.Contains(r.LastText)),
                     ("Days.Overlaps(CreateFinite(From, LastText))", r => r.Days.Overlaps(DateRange.CreateFinite(r.From, r.LastText, true, true))),
                     ("NDays.Contains(NLastText)", r => r.NDays.Contains(r.NLastText)),
                     ("NDays.Overlaps(CreateFinite(NFrom, NLastText))", r => r.NDays.Overlaps(LocalDateRange.CreateFinite(r.NFrom, r.NLastText, true, true)))
                 })
        {
            var expected = string.Join(",", seeded.Where(where.Compile()).Select(r => r.Id));
            string answered;
            try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
            catch (Exception error) { answered = error.GetBaseException().Message.Split('\n')[0]; }
            if (answered != expected) differences.Add($"{name}: memory [{expected}], the query [{answered}]");
        }

        foreach (var (name, update, check) in new (string, Func<Task<int>>, Func<ElementRow, ElementRow, string?>)[]
                 {
                     ("Score = CreateUnboundedEnd(AsText)",
                      () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => Float64Range.CreateUnboundedEnd(r.AsText))),
                      (row, before) => row.Score == Float64Range.CreateUnboundedEnd(before.AsText) ? null : $"{row.Score}"),
                     ("Ratio = CreateUnboundedEnd(SmallNumeric)",
                      () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, r => Float32Range.CreateUnboundedEnd(r.SmallNumeric))),
                      (row, before) => row.Ratio == Float32Range.CreateUnboundedEnd(before.SmallNumeric) ? null : $"{row.Ratio}"),
                     ("Days = CreateFinite(From, LastText, inclusive)",
                      () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Days, r => DateRange.CreateFinite(r.From, r.LastText, true, true))),
                      (row, before) => row.Days == DateRange.CreateFinite(before.From, before.LastText, true, true) ? null : $"{row.Days}"),
                     ("Days = CreateUnboundedEnd(LastText, exclusive)",
                      () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Days, r => DateRange.CreateUnboundedEnd(r.LastText, false))),
                      (row, before) => row.Days == DateRange.CreateUnboundedEnd(before.LastText, false) ? null : $"{row.Days}"),
                     ("NDays = CreateFinite(NFrom, NLastText, inclusive)",
                      () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.NDays, r => LocalDateRange.CreateFinite(r.NFrom, r.NLastText, true, true))),
                      (row, before) => row.NDays == LocalDateRange.CreateFinite(before.NFrom, before.NLastText, true, true) ? null : $"{row.NDays}")
                 })
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            try
            {
                await update();
                foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
                    if (check(row, seeded.Single(r => r.Id == row.Id)) is { } wrong) differences.Add($"{name}: row {row.Id} holds {wrong}");
            }
            catch (Exception error) { differences.Add($"{name}: {error.GetBaseException().Message.Split('\n')[0]}"); }
            finally { await transaction.RollbackAsync(); }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    private static ElementRow Row(int id, double value, DateOnly last) => new()
    {
        Id           = id,
        Score        = Float64Range.CreateFinite(0, 10, true, true),
        Bands        = Float64RangeSet.From([Float64Range.CreateFinite(0, 1), Float64Range.CreateFinite(4, 6)]),
        Ratio        = Float32Range.CreateFinite(0, 10, true, true),
        Ratios       = Float32RangeSet.From([Float32Range.CreateFinite(0, 1), Float32Range.CreateFinite(4, 6)]),
        AsDomain     = value,
        AsNumeric    = value,
        AsText       = value,
        SmallDomain  = (float)value,
        SmallNumeric = (float)value,
        SmallText    = (float)value,
        From         = new DateOnly(2026, 1, 1),
        LastText     = last,
        Days         = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)),
        NFrom        = new LocalDate(2026, 1, 1),
        NLastText    = LocalDate.FromDateOnly(last),
        NDays        = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), new LocalDate(2026, 2, 1))
    };

    public sealed class ElementRow
    {
        public int Id { get; set; }
        public Float64Range Score { get; set; } = Float64Range.Empty;
        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;
        public Float32Range Ratio { get; set; } = Float32Range.Empty;
        public Float32RangeSet Ratios { get; set; } = Float32RangeSet.Empty;

        /// <summary>A domain over <c>double precision</c>.</summary>
        public double AsDomain { get; set; }

        /// <summary><c>numeric</c>, through a converter to <c>decimal</c>.</summary>
        public double AsNumeric { get; set; }

        /// <summary>Text.</summary>
        public double AsText { get; set; }

        public float SmallDomain { get; set; }
        public float SmallNumeric { get; set; }
        public float SmallText { get; set; }
        public DateOnly From { get; set; }

        /// <summary>Text.</summary>
        public DateOnly LastText { get; set; }

        public DateRange Days { get; set; } = DateRange.Empty;
        public LocalDate NFrom { get; set; }

        /// <summary>Text, in ISO form.</summary>
        public LocalDate NLastText { get; set; }

        public LocalDateRange NDays { get; set; } = LocalDateRange.Empty;
    }

    private sealed class ElementContext(string connectionString) : DbContext
    {
        public DbSet<ElementRow> Rows => Set<ElementRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            var rows = modelBuilder.Entity<ElementRow>();
            rows.ToTable("ElementRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.Property(r => r.AsDomain).HasColumnType("el_float8");
            rows.Property(r => r.AsNumeric).HasConversion<decimal>();
            rows.Property(r => r.AsText).HasConversion<string>();
            rows.Property(r => r.SmallDomain).HasColumnType("el_float4");
            rows.Property(r => r.SmallNumeric).HasConversion<decimal>();
            rows.Property(r => r.SmallText).HasConversion<string>();
            rows.Property(r => r.LastText).HasConversion<string>();
            rows.Property(r => r.NLastText).HasConversion(
                v => LocalDatePattern.Iso.Format(v),
                v => LocalDatePattern.Iso.Parse(v).Value);
        }
    }
}
