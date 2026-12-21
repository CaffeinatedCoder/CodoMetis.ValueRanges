using System.Globalization;
using System.Text.Json;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A row written under an older rule loads, saves and is found by <c>Contains</c> when its wrapper element
/// implements <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> (#488), while the array literal and JSON
/// still refuse the same element. A string, an integer and the month-aligned <c>YearMonthSet&lt;T&gt;</c>
/// family, whose store primitive (a date) is not the one its element wraps.
/// </summary>
/// <remarks>
/// The old elements are written with SQL, as a row written before the rule tightened is: the probe elements'
/// <c>Parse</c> refuses them now, and only <c>FromStored</c> builds them. The no-database counterpart, with the
/// seeds, is <c>StoredRebuildBridgeTests</c>.
/// </remarks>
[TestClass]
public sealed class StoredRebuildIntegrationTests
{
    private static readonly LegacyKey   OldKey   = LegacyKey.FromStored("old:key");
    private static readonly LegacyCode  OldCode  = LegacyCode.FromStored(-7);
    private static readonly LegacyMonth OldMonth = LegacyMonth.FromStored(new YearMonth(1999, 12));

    [TestMethod]
    public async Task ARowWrittenUnderAnOlderRule_Loads_Saves_AndIsFoundByContains()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("stored_rebuild");
        try
        {
            await Exercise(connectionString);
        }
        finally
        {
            // EF Core's own data source holds the pool, which ClearPool does not reach: dropping the database
            // ends its connections, so the class never adds to the shared server's limit.
            await using var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE {new NpgsqlConnectionStringBuilder(connectionString).Database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task Exercise(string connectionString)
    {
        await using (var setup = new RebuildContext(connectionString))
        {
            await setup.Database.EnsureCreatedAsync();
            // Braces doubled: ExecuteSqlRaw reads {…} as a format placeholder.
            await setup.Database.ExecuteSqlRawAsync(
                """INSERT INTO rebuild_rows ("Id", "Keys", "Codes", "Months", "Snapshot") VALUES (1, '{{old:key}}', '{{-7}}', '{{1999-12-01}}', '{{"Keys":"{{}}","Codes":"{{}}"}}')""");
        }

        // The read.
        await using (var context = new RebuildContext(connectionString))
        {
            var row = await context.Rows.SingleAsync(r => r.Id == 1);
            Assert.AreEqual(StringSet<LegacyKey>.From([OldKey]), row.Keys);
            Assert.AreEqual(Int32Set<LegacyCode>.From([OldCode]), row.Codes);
            Assert.AreEqual(YearMonthSet<LegacyMonth>.From([OldMonth]), row.Months);

            // The write, with the old elements in the arrays it writes.
            row.Keys   = row.Keys.Add(LegacyKey.Parse("new:key", null));
            row.Codes  = row.Codes.Add(LegacyCode.Parse("3", null));
            row.Months = row.Months.Add(LegacyMonth.Parse("2026-01", null));
            await context.SaveChangesAsync();
        }

        await using (var context = new RebuildContext(connectionString))
        {
            var row = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 1);
            // The text of a set holding an old element is written too (#1115): {old:key,new:key}.
            Assert.AreEqual("{new:key,old:key}", row.Keys.ToString());
            Assert.AreEqual(StringSet<LegacyKey>.From([OldKey, LegacyKey.Parse("new:key", null)]), row.Keys);
            Assert.AreEqual(Int32Set<LegacyCode>.From([OldCode, LegacyCode.Parse("3", null)]), row.Codes);
            Assert.AreEqual(YearMonthSet<LegacyMonth>.From([OldMonth, LegacyMonth.Parse("2026-01", null)]), row.Months);

            // A bound element: each Contains binds an old element as a parameter.
            var key   = OldKey;
            var code  = OldCode;
            var month = OldMonth;
            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Keys.Contains(key)));
            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Codes.Contains(code)));
            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Months.Contains(month)));
        }

        // A JSON document is read through Parse, so a set with an old element is not saved into one (#1115): it
        // would be a row that no longer loads. The save is refused, and the row stays as it was.
        await using (var context = new RebuildContext(connectionString))
        {
            var row = await context.Rows.SingleAsync(r => r.Id == 1);
            row.Snapshot = new RebuildSnapshot { Keys = row.Keys, Codes = row.Codes };
            var refused = await Assert.ThrowsAsync<Exception>(() => context.SaveChangesAsync());
            StringAssert.Contains(refused.Message + " " + refused.InnerException?.Message, "cannot be written into a JSON document");
        }

        await using (var context = new RebuildContext(connectionString))
        {
            var row = await context.Rows.SingleAsync(r => r.Id == 1);
            Assert.AreEqual(StringSet<LegacyKey>.Empty, row.Snapshot.Keys);

            // What the document's reader reads is saved, and loads.
            row.Snapshot = new RebuildSnapshot { Keys = StringSet<LegacyKey>.From([LegacyKey.Parse("new:key", null)]), Codes = Int32Set<LegacyCode>.From([LegacyCode.Parse("3", null)]) };
            await context.SaveChangesAsync();
        }

        await using (var context = new RebuildContext(connectionString))
        {
            var row = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 1);
            Assert.AreEqual(StringSet<LegacyKey>.From([LegacyKey.Parse("new:key", null)]), row.Snapshot.Keys);
            Assert.AreEqual(Int32Set<LegacyCode>.From([LegacyCode.Parse("3", null)]), row.Snapshot.Codes);
        }

        // Input still runs Parse.
        Assert.ThrowsExactly<LiteralFormatException>(() => StringSet<LegacyKey>.Parse("{old:key}", CultureInfo.InvariantCulture));
        Assert.ThrowsExactly<LiteralFormatException>(() => Int32Set<LegacyCode>.Parse("{-7}", CultureInfo.InvariantCulture));
        Assert.ThrowsExactly<LiteralFormatException>(() => YearMonthSet<LegacyMonth>.Parse("{1999-12}", CultureInfo.InvariantCulture));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<StringSet<LegacyKey>>("[\"old:key\"]"));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Int32Set<LegacyCode>>("[-7]"));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<YearMonthSet<LegacyMonth>>("[\"1999-12\"]"));
    }

    private sealed class RebuildRow
    {
        public int Id { get; set; }
        public StringSet<LegacyKey> Keys { get; set; } = StringSet<LegacyKey>.Empty;
        public Int32Set<LegacyCode> Codes { get; set; } = Int32Set<LegacyCode>.Empty;
        public YearMonthSet<LegacyMonth> Months { get; set; } = YearMonthSet<LegacyMonth>.Empty;
        public RebuildSnapshot Snapshot { get; set; } = new();
    }

    private sealed class RebuildSnapshot
    {
        public StringSet<LegacyKey> Keys { get; set; } = StringSet<LegacyKey>.Empty;
        public Int32Set<LegacyCode> Codes { get; set; } = Int32Set<LegacyCode>.Empty;
    }

    private sealed class RebuildContext(string connectionString) : DbContext
    {
        public DbSet<RebuildRow> Rows => Set<RebuildRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<RebuildRow>(row =>
            {
                row.ToTable("rebuild_rows");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Snapshot, snapshot => snapshot.ToJson());
            });
    }

    /// <summary>String-backed; <c>old:</c> keys are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyKey : IFormattable, IParsable<LegacyKey>, IStoredValueRebuild<LegacyKey, string>
    {
        private readonly string _value;

        private LegacyKey(string value) => _value = value;

        public static LegacyKey Parse(string s, IFormatProvider? provider)
            => s.StartsWith("old:", StringComparison.Ordinal)
                   ? throw new FormatException($"'{s}' is no longer a valid key.")
                   : new LegacyKey(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyKey result)
        {
            var valid = s is not null && !s.StartsWith("old:", StringComparison.Ordinal);
            result = valid ? new LegacyKey(s!) : default;
            return valid;
        }

        public static LegacyKey FromStored(string stored) => new(stored);

        public string ToString(string? format, IFormatProvider? formatProvider) => _value;

        public override string ToString() => _value;
    }

    /// <summary>Integer-backed; negative codes are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyCode
        : IFormattable, IParsable<LegacyCode>, IComparable<LegacyCode>, IStoredValueRebuild<LegacyCode, int>
    {
        private readonly int _value;

        private LegacyCode(int value) => _value = value;

        public static LegacyCode Parse(string s, IFormatProvider? provider)
            => int.Parse(s, CultureInfo.InvariantCulture) is var value and >= 0
                   ? new LegacyCode(value)
                   : throw new FormatException($"'{s}' is no longer a valid code.");

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyCode result)
        {
            var valid = int.TryParse(s, CultureInfo.InvariantCulture, out var value) && value >= 0;
            result = valid ? new LegacyCode(value) : default;
            return valid;
        }

        public static LegacyCode FromStored(int stored) => new(stored);

        public int CompareTo(LegacyCode other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider) => _value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Month-backed; months before 2000 are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyMonth
        : IFormattable, IParsable<LegacyMonth>, IComparable<LegacyMonth>, IStoredValueRebuild<LegacyMonth, YearMonth>
    {
        private readonly YearMonth _value;

        private LegacyMonth(YearMonth value) => _value = value;

        public static LegacyMonth Parse(string s, IFormatProvider? provider)
            => YearMonthPattern.Iso.Parse(s).GetValueOrThrow() is var value && value.Year >= 2000
                   ? new LegacyMonth(value)
                   : throw new FormatException($"'{s}' is no longer a valid month.");

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyMonth result)
        {
            try
            {
                result = Parse(s!, provider);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentNullException)
            {
                result = default;
                return false;
            }
        }

        public static LegacyMonth FromStored(YearMonth stored) => new(stored);

        public int CompareTo(LegacyMonth other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider)
            => _value.ToString(format, formatProvider ?? CultureInfo.InvariantCulture);

        public override string ToString() => YearMonthPattern.Iso.Format(_value);
    }
}
