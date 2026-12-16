using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A converter composed with <see cref="ValueConverter.ComposeWith"/> that passes through a type of the library and ends in
/// text of the consumer's own, <c>Stay -&gt; DateRange -&gt; string</c>: the document holds that text, not a literal the
/// guards could read, so every <c>ExecuteUpdate</c> runs and the row loads as memory has it.
/// </summary>
/// <remarks>
/// EF Core composes a property's converter with its mapping's own into the same type, so the middle of the two says which
/// type a value passes through and not what it is stored as. The mapping says that (found by the review of #1040).
/// </remarks>
[TestClass]
public sealed class JsonTextThroughALibraryTypeTests
{
    private static readonly Through<DateRange>    Stay   = new(DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7)));
    private static readonly Through<DateRange>    Later  = new(DateRange.CreateFinite(new DateOnly(2026, 5, 1), DateOnly.MaxValue, true, true));
    private static readonly Through<Float64Range> Span   = new(Float64Range.CreateFinite(1.5, 2));
    private static readonly Through<Float64Range> Wider  = new(Float64Range.CreateFinite(-1, 1e300));
    private static readonly Through<StringSet>    Tags   = new(StringSet.From("a"));
    private static readonly Through<StringSet>    Others = new(StringSet.From("b", "c,d"));

    [TestMethod]
    public async Task AConverterThroughALibraryTypeToText_IsUpdatedInAJsonColumn_AsItsText()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new ThroughContext();
#pragma warning disable EF1002 // A literal, never input.
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS json_through; CREATE TABLE json_through (\"Id\" integer PRIMARY KEY, \"Doc\" jsonb NOT NULL)");
#pragma warning restore EF1002
        context.AddRange(new ThroughRow { Id = 1 }, new ThroughRow { Id = 2, Doc = new() { Stay = Later, Span = Wider, Tags = Others } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var rows  = context.Rows.Where(r => r.Id == 1);
        var pairs = rows.Join(context.Rows.Where(o => o.Id == 2), r => 1, o => 1, (r, o) => new ThroughPair { R = r, O = o });
        foreach (var (name, run) in new (string, Func<Task<int>>)[]
                 {
                     ("a property of the same document", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Stay, r => r.Doc.Stay2).SetProperty(r => r.Doc.Span, r => r.Doc.Span2).SetProperty(r => r.Doc.Tags, r => r.Doc.Tags2))),
                     ("a parameter", () => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Stay, Later).SetProperty(r => r.Doc.Span, Wider).SetProperty(r => r.Doc.Tags, Others))),
                     ("a property of another document", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Stay, x => x.O.Doc.Stay).SetProperty(x => x.R.Doc.Span, x => x.O.Doc.Span).SetProperty(x => x.R.Doc.Tags, x => x.O.Doc.Tags))),
                     ("another document", () => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)))
                 })
        {
            await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc, new ThroughDocument()));
            try
            {
                Assert.AreEqual(1, await run(), name);
            }
            catch (Exception error) when (error is not AssertFailedException)
            {
                Assert.Fail($"{name}: {error.GetType().Name}: {error.Message}");
            }

            var doc = (await rows.AsNoTracking().SingleAsync()).Doc;
            Assert.AreEqual((Later, Wider, Others), (doc.Stay, doc.Span, doc.Tags), name);
        }
    }

    /// <summary>The consumer's own type over one of the library's.</summary>
    public sealed record Through<T>(T Value);

    public sealed class ThroughPair
    {
        public required ThroughRow R { get; set; }
        public required ThroughRow O { get; set; }
    }

    public sealed class ThroughRow
    {
        public int Id { get; set; }
        public ThroughDocument Doc { get; set; } = new();
    }

    public sealed class ThroughDocument
    {
        public Through<DateRange> Stay { get; set; } = JsonTextThroughALibraryTypeTests.Stay;
        public Through<DateRange> Stay2 { get; set; } = Later;
        public Through<Float64Range> Span { get; set; } = JsonTextThroughALibraryTypeTests.Span;
        public Through<Float64Range> Span2 { get; set; } = Wider;
        public Through<StringSet> Tags { get; set; } = JsonTextThroughALibraryTypeTests.Tags;
        public Through<StringSet> Tags2 { get; set; } = Others;
    }

    private sealed class ThroughContext : DbContext
    {
        public DbSet<ThroughRow> Rows => Set<ThroughRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        private static T Read<T>(string text)
            where T : IParsable<T>
            => T.Parse(text[1..], CultureInfo.InvariantCulture);

        // A letter before the literal: text of the consumer's own, which is no literal of the library.
        private static ValueConverter ToText<T>()
            where T : IParsable<T>, IFormattable
            => new ValueConverter<Through<T>, T>(v => v.Value, v => new Through<T>(v))
               .ComposeWith(new ValueConverter<T, string>(v => "R" + v.ToString(null, CultureInfo.InvariantCulture), t => Read<T>(t)));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<ThroughRow>(row =>
            {
                row.ToTable("json_through");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Stay).HasConversion(ToText<DateRange>());
                    doc.Property(d => d.Stay2).HasConversion(ToText<DateRange>());
                    doc.Property(d => d.Span).HasConversion(ToText<Float64Range>());
                    doc.Property(d => d.Span2).HasConversion(ToText<Float64Range>());
                    doc.Property(d => d.Tags).HasConversion(ToText<StringSet>());
                    doc.Property(d => d.Tags2).HasConversion(ToText<StringSet>());
                });
            });
    }
}
