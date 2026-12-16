using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The groups of a <c>GroupBy</c> that ends the query, keyed on a bound beside a column of another type, are the groups memory
/// makes (#1047).
/// </summary>
/// <remarks>
/// EF Core 10 gives <c>Rate * lower(x)</c> the mapping of <c>Rate</c>, <c>numeric(10,2)</c>, and writes a conversion that
/// declares the key as nullable as a <c>CAST</c> to it: <c>0.00075</c> became <c>0.00</c> and <c>3.375</c> became
/// <c>3.38</c>. The same went for a <c>date</c> column beside a timestamp bound and a <c>timestamp(0)</c> column. The rows
/// hold values that a narrower type rounds or merges.
/// </remarks>
[TestClass]
public sealed class FinalGroupingKeyMixedTypeTests
{
    private static string s_connectionString = "";

    private static readonly DateTime Noon = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        s_connectionString = await CompositionDatabase.Create("final_group_mixed");
        await using var context = new KeyContext(s_connectionString);
        await context.Database.EnsureCreatedAsync();
        context.Rows.AddRange(
            Row(1, 1.50m, "[2.25,3]", null, null, Noon.AddHours(-11), null, Noon.AddHours(-11)),
            Row(2, 0.15m, "[0.005,1]", null, null, Noon.AddHours(-10), null, Noon.AddMilliseconds(400)),
            Row(3, 0.15m, "[0.005,2]", 0.01m, null, Noon.AddHours(1), null, Noon.AddMilliseconds(600)),
            Row(4, 0.15m, "[0.006,2]", null, null, Noon.AddDays(1), null, Noon.AddMilliseconds(1400)),
            Row(5, 0.15m, "[0.0049,2]", null, null, Noon.AddDays(1).AddHours(1), null, Noon.AddMilliseconds(1600)),
            Row(6, 0.15m, "empty", null, Noon.Date, Noon.AddDays(2), Noon, Noon),
            Row(7, 0.15m, "(,1]", null, null, Noon.AddDays(2), null, null));
        await context.SaveChangesAsync();

        static KeyRow Row(int id, decimal rate, string p, decimal? price, DateTime? day, DateTime lower, DateTime? stamp, DateTime? stampLower) => new()
        {
            Id = id, Rate = rate, P = DecimalRange.Parse(p, CultureInfo.InvariantCulture), Price = price, DayN = day,
            W = DateTimeRange.CreateFinite(lower, lower.AddDays(30), true, true), Stamp0 = stamp, StampSource = stampLower ?? lower
        };
    }

    [TestMethod]
    public async Task Rate_TimesABound() => await Agree("Rate * LowerBound()", x => x.Rate * x.P.LowerBound());

    [TestMethod]
    public async Task APriceOrABound() => await Agree("Price ?? LowerBound()", x => x.Price ?? x.P.LowerBound());

    [TestMethod]
    public async Task ADateColumnOrATimestampBound() => await Agree("DayN ?? LowerBound()", x => x.DayN ?? x.W.LowerBound());

    [TestMethod]
    public async Task ATimestamp0ColumnOrATimestampBound() => await Agree("Stamp0 ?? LowerBound()", x => x.Stamp0 ?? x.W.LowerBound());

    [TestMethod]
    public async Task ACaseOverTwoColumns() => await Agree("IsEmpty() ? null : Rate * Rate", x => x.P.IsEmpty() ? (decimal?)null : x.Rate * x.Rate);

    [TestMethod]
    public async Task ACompositeKey()
        => await Agree("composite", x => new { A = x.Rate * x.P.LowerBound(), B = x.DayN ?? x.W.LowerBound(), C = x.Stamp0 ?? x.W.LowerBound() });

    [TestMethod]
    public async Task ABoxedKey() => await Agree("boxed", x => (object?)(x.Rate * x.P.LowerBound()));

    [TestMethod]
    public async Task AKeyAfterADistinct()
    {
        await using var db = new KeyContext(s_connectionString);
        var server = await db.Rows.Select(x => new { x.Id, K = x.Rate * x.P.LowerBound() }).Distinct().GroupBy(a => a.K, a => a.Id).ToListAsync();
        var loaded = await db.Rows.AsNoTracking().ToListAsync();
        var memory = loaded.Select(x => new { x.Id, K = (decimal?)(x.Rate * x.P.LowerBound()) }).Distinct().GroupBy(a => a.K, a => a.Id);

        CollectionAssert.AreEquivalent(Text(memory), Text(server), "after Distinct");
    }

    [TestMethod]
    public async Task TheSqlOfAKeyHasNoCast()
    {
        await using var db = new KeyContext(s_connectionString);
        var sql = db.Rows.GroupBy(x => x.Rate * x.P.LowerBound(), x => x.Id).ToQueryString();

        Assert.DoesNotContain("CAST(", sql, sql);
        Assert.DoesNotContain("::numeric(", sql, sql);
    }

    private static async Task Agree<TKey>(string label, Expression<Func<KeyRow, TKey>> key)
    {
        ContainerLifecycle.RequireDatabase();

        await using var db = new KeyContext(s_connectionString);
        var server = await db.Rows.GroupBy(key, x => x.Id).ToListAsync();
        var memory = (await db.Rows.AsNoTracking().ToListAsync()).GroupBy(key.Compile(), x => x.Id);

        var expected = Text(memory);
        var actual   = Text(server);
        CollectionAssert.AreEquivalent(expected, actual, $"{label}: memory {string.Join(" | ", expected)}, database {string.Join(" | ", actual)}");
        Assert.IsGreaterThan(1, actual.Count, label);
    }

    private static List<string> Text<TKey>(IEnumerable<IGrouping<TKey, int>> groups)
        => [.. groups.Select(g => $"{Text(g.Key)}:{string.Join(',', g.Order())}")];

    private static string Text(object? key) => key switch
    {
        null           => "null",
        decimal number => number.ToString("0.############################", CultureInfo.InvariantCulture),
        DateTime time  => time.ToString("O", CultureInfo.InvariantCulture),
        _ when key.GetType().Name.StartsWith("<>", StringComparison.Ordinal)
                       => string.Join('/', key.GetType().GetProperties().Select(p => Text(p.GetValue(key)))),
        _              => Convert.ToString(key, CultureInfo.InvariantCulture)!
    };

    public sealed class KeyRow
    {
        public int Id { get; set; }

        public decimal Rate { get; set; }

        public decimal? Price { get; set; }

        public DateTime? DayN { get; set; }

        public DateTime? Stamp0 { get; set; }

        public DateTime StampSource { get; set; }

        public DecimalRange P { get; set; } = DecimalRange.Empty;

        public DateTimeRange W { get; set; } = DateTimeRange.Empty;
    }

    private sealed class KeyContext(string connectionString) : DbContext
    {
        public DbSet<KeyRow> Rows => Set<KeyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var row = modelBuilder.Entity<KeyRow>();
            row.Property(r => r.Id).ValueGeneratedNever();
            row.Property(r => r.Rate).HasColumnType("numeric(10,2)");
            row.Property(r => r.Price).HasColumnType("numeric(10,2)");
            row.Property(r => r.DayN).HasColumnType("date");
            row.Property(r => r.Stamp0).HasColumnType("timestamp(0) without time zone");
            row.Property(r => r.StampSource).HasColumnType("timestamp without time zone");
            row.Property(r => r.W).HasColumnType("tsrange");
        }
    }
}
