using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A range operator or factory takes a number element stored under another store type than the range's element type:
/// a domain over it, <c>numeric</c> through a converter to <c>decimal</c>, or text (#881). A temporal element held as
/// text, and a <c>numeric</c> held for an integer element, are left failing, because a cast would answer by the
/// session or round where memory truncates.
/// </summary>
/// <remarks>
/// <para>
/// The range operators and constructors are polymorphic (<c>anyrange @&gt; anyelement</c>) or take a fixed element
/// type, and PostgreSQL resolves them without implicit coercions, so <c>float8range @&gt; numeric</c> and
/// <c>float8range(character varying, …)</c> do not exist: a query over finite data failed with <c>42883</c>. A
/// number element is cast to the range's element type, as the float set operators write <c>ARRAY[x]::double
/// precision[]</c>. PostgreSQL reads a number the same in every session.
/// </para>
/// <para>
/// <b>The session is an axis.</b> Every row runs in a default session and in one with <c>DateStyle=German</c> and
/// <c>TimeZone=Europe/Berlin</c>. A cast of a date held as <c>MM/dd/yyyy</c> text answered in the first and returned
/// nothing in the second, and one of offset-less text into <c>tstzrange</c> the same by the time zone, so those stay
/// failing (<c>42883</c>) in both; so does <c>numeric</c> 1.5 into an <c>Int32Range</c>, which PostgreSQL rounds to 2
/// where EF Core's converter gives 1.
/// </para>
/// </remarks>
[TestClass]
public sealed class ElementStoreTypeParityTests
{
    private static readonly string[] Sessions = ["", "-c DateStyle=German -c TimeZone=Europe/Berlin"];

    [TestMethod]
    public async Task ANumberElementStoredUnderAnotherStoreType_AnswersAsMemoryDoes_InEverySession()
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
            // Another tool wrote a fraction into an integer held as numeric; memory reads it through EF Core's converter.
            await seed.Database.ExecuteSqlRawAsync("""UPDATE "ElementRows" SET "IntNumeric" = 1.5 WHERE "Id" = 1""");
        }

        await using (var read = new ElementContext(connectionString))
            seeded = [.. await read.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync()];
        Assert.AreEqual(1, seeded[0].IntNumeric, "EF Core's converter truncates numeric 1.5 into an int");

        var differences = new List<string>();
        foreach (var options in Sessions)
        {
            var session = new NpgsqlConnectionStringBuilder(connectionString) { Options = options }.ConnectionString;
            var label   = options.Length == 0 ? "default session" : options;
            await using var context = new ElementContext(session);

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
                         ("Ints.Contains(IntText)", r => r.Ints.Contains(r.IntText)),
                         ("Amounts.Contains(AmountText)", r => r.Amounts.Contains(r.AmountText))
                     })
            {
                var expected = string.Join(",", seeded.Where(where.Compile()).Select(r => r.Id));
                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = error.GetBaseException().Message.Split('\n')[0]; }
                if (answered != expected) differences.Add($"{label}: {name}: memory [{expected}], the query [{answered}]");
            }

            // Left as they are: a cast would answer by DateStyle or TimeZone, or round where memory truncates.
            foreach (var (name, where) in new (string, Expression<Func<ElementRow, bool>>)[]
                     {
                         ("Days.Contains(LastText)", r => r.Days.Contains(r.LastText)),
                         ("Days.Contains(DayUs), MM/dd/yyyy text", r => r.Days.Contains(r.DayUs)),
                         ("Days.Overlaps(CreateFinite(From, LastText))", r => r.Days.Overlaps(DateRange.CreateFinite(r.From, r.LastText, true, true))),
                         ("NDays.Overlaps(CreateFinite(NFrom, NLastText))", r => r.NDays.Overlaps(LocalDateRange.CreateFinite(r.NFrom, r.NLastText, true, true))),
                         ("Moments.Contains(MomentNoOffset), text without an offset", r => r.Moments.Contains(r.MomentNoOffset)),
                         ("Ints.Contains(IntNumeric), numeric 1.5", r => r.Ints.Contains(r.IntNumeric))
                     })
            {
                try
                {
                    var answered = await context.Rows.Where(where).Select(r => r.Id).ToListAsync();
                    differences.Add($"{label}: {name}: answered [{string.Join(",", answered)}], where it must fail as before");
                }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UndefinedFunction) { }
                // Text a converter of the consumer's own writes is refused before it reaches the server (#1012).
                catch (InvalidOperationException error) when (error.Message.Contains("is stored through a value converter", StringComparison.Ordinal)) { }
            }

            foreach (var (name, update, check) in new (string, Func<Task<int>>, Func<ElementRow, ElementRow, string?>)[]
                     {
                         ("Score = CreateUnboundedEnd(AsText)",
                          () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Score, r => Float64Range.CreateUnboundedEnd(r.AsText))),
                          (row, before) => row.Score == Float64Range.CreateUnboundedEnd(before.AsText) ? null : $"{row.Score}"),
                         ("Ratio = CreateUnboundedEnd(SmallNumeric)",
                          () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Ratio, r => Float32Range.CreateUnboundedEnd(r.SmallNumeric))),
                          (row, before) => row.Ratio == Float32Range.CreateUnboundedEnd(before.SmallNumeric) ? null : $"{row.Ratio}"),
                         ("Ints = CreateUnboundedEnd(IntText)",
                          () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Ints, r => Int32Range.CreateUnboundedEnd(r.IntText))),
                          (row, before) => row.Ints == Int32Range.CreateUnboundedEnd(before.IntText) ? null : $"{row.Ints}")
                     })
            {
                await using var transaction = await context.Database.BeginTransactionAsync();
                try
                {
                    await update();
                    foreach (var row in await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync())
                        if (check(row, seeded.Single(r => r.Id == row.Id)) is { } wrong) differences.Add($"{label}: {name}: row {row.Id} holds {wrong}");
                }
                catch (Exception error) { differences.Add($"{label}: {name}: {error.GetBaseException().Message.Split('\n')[0]}"); }
                finally { await transaction.RollbackAsync(); }
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    private static ElementRow Row(int id, double value, DateOnly last) => new()
    {
        Id             = id,
        Score          = Float64Range.CreateFinite(0, 10, true, true),
        Bands          = Float64RangeSet.From([Float64Range.CreateFinite(0, 1), Float64Range.CreateFinite(4, 6)]),
        Ratio          = Float32Range.CreateFinite(0, 10, true, true),
        Ratios         = Float32RangeSet.From([Float32Range.CreateFinite(0, 1), Float32Range.CreateFinite(4, 6)]),
        Ints           = Int32Range.CreateFinite(0, 2),
        Amounts        = DecimalRange.CreateFinite(0, 10m),
        AsDomain       = value,
        AsNumeric      = value,
        AsText         = value,
        SmallDomain    = (float)value,
        SmallNumeric   = (float)value,
        SmallText      = (float)value,
        IntText        = id - 1,
        IntNumeric     = id - 1,
        AmountText     = (decimal)value,
        From           = new DateOnly(2026, 1, 1),
        LastText       = last,
        DayUs          = new DateOnly(2026, 1, id + 3),
        Days           = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)),
        NFrom          = new LocalDate(2026, 1, 1),
        NLastText      = LocalDate.FromDateOnly(last),
        NDays          = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), new LocalDate(2026, 2, 1)),
        Moments        = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 1, 10, 30, 0, TimeSpan.Zero)),
        MomentNoOffset = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(id * 10)
    };

    public sealed class ElementRow
    {
        public int Id { get; set; }
        public Float64Range Score { get; set; } = Float64Range.Empty;
        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;
        public Float32Range Ratio { get; set; } = Float32Range.Empty;
        public Float32RangeSet Ratios { get; set; } = Float32RangeSet.Empty;
        public Int32Range Ints { get; set; } = Int32Range.Empty;
        public DecimalRange Amounts { get; set; } = DecimalRange.Empty;

        /// <summary>A domain over <c>double precision</c>.</summary>
        public double AsDomain { get; set; }

        /// <summary><c>numeric</c>, through a converter to <c>decimal</c>.</summary>
        public double AsNumeric { get; set; }

        /// <summary>Text.</summary>
        public double AsText { get; set; }

        public float SmallDomain { get; set; }
        public float SmallNumeric { get; set; }
        public float SmallText { get; set; }

        /// <summary>Text.</summary>
        public int IntText { get; set; }

        /// <summary><c>numeric</c>, through a converter to <c>decimal</c>.</summary>
        public int IntNumeric { get; set; }

        /// <summary>Text.</summary>
        public decimal AmountText { get; set; }

        public DateOnly From { get; set; }

        /// <summary>ISO text.</summary>
        public DateOnly LastText { get; set; }

        /// <summary><c>MM/dd/yyyy</c> text, which PostgreSQL reads by <c>DateStyle</c>.</summary>
        public DateOnly DayUs { get; set; }

        public DateRange Days { get; set; } = DateRange.Empty;
        public LocalDate NFrom { get; set; }

        /// <summary>ISO text.</summary>
        public LocalDate NLastText { get; set; }

        public LocalDateRange NDays { get; set; } = LocalDateRange.Empty;
        public DateTimeOffsetRange Moments { get; set; } = DateTimeOffsetRange.Empty;

        /// <summary>UTC as <c>yyyy-MM-dd HH:mm:ss</c> text, without an offset, which PostgreSQL reads by <c>TimeZone</c>.</summary>
        public DateTimeOffset MomentNoOffset { get; set; }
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
            rows.Property(r => r.IntText).HasConversion<string>();
            rows.Property(r => r.IntNumeric).HasConversion<decimal>().HasColumnType("numeric");
            rows.Property(r => r.AmountText).HasConversion<string>();
            rows.Property(r => r.LastText).HasConversion<string>();
            rows.Property(r => r.DayUs).HasConversion(
                v => v.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
                v => DateOnly.ParseExact(v, "MM/dd/yyyy", CultureInfo.InvariantCulture));
            rows.Property(r => r.NLastText).HasConversion(
                v => LocalDatePattern.Iso.Format(v),
                v => LocalDatePattern.Iso.Parse(v).Value);
            rows.Property(r => r.MomentNoOffset).HasConversion(
                v => v.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                v => new DateTimeOffset(DateTime.SpecifyKind(DateTime.ParseExact(v, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), DateTimeKind.Utc)));
        }
    }
}
