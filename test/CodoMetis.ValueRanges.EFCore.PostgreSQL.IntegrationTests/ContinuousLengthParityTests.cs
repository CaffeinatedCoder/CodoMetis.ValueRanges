using System.Globalization;
using System.Linq.Expressions;
using System.Numerics;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>Length</c> on <see cref="TimeRange"/> and <see cref="DecimalRange"/> runs as SQL and answers what memory
/// answers over the loaded rows (#669), for every condition on the 10.3.0 parity list (#408).
/// </summary>
/// <remarks>
/// <para>
/// <b>Shapes and extremes</b> are the rows: empty, finite with each inclusiveness, a single point, unbounded on
/// either side, <c>(,)</c>, and the widest ranges each type can store. A <c>timerange</c> reaches from
/// <c>00:00</c> to <c>23:59:59.999999</c>, which is how <see cref="TimeOnly.MaxValue"/> loads. A
/// <c>numrange</c> over <see cref="decimal"/> reaches twice <see cref="decimal.MaxValue"/>, which is
/// <see langword="null"/> in memory and NULL on the server, and below that its span can need more digits than a
/// <see cref="decimal"/> holds: <c>[0.1, decimal.MaxValue]</c>, a half that rounds up to an even digit and one
/// that rounds down to it, and a span of 40 digits.
/// </para>
/// <para>
/// <b>Nullable operands and composition</b> go through <see cref="CompositionRunner.Judge"/>: a nullable
/// column and the child of an outer join (both NULL on some rows, so rule (c) answers), each value in
/// <c>Where(== null)</c>, <c>Where(!= null)</c> and a final <c>Select</c>, and each predicate built on it
/// (a comparison, a compound one, a coalesce) in <c>Where</c>, <c>Where(!)</c> and <c>Select</c>.
/// </para>
/// <para>
/// <b>Ordering</b> is checked on its own, with NULL placed where PostgreSQL puts it
/// (<c>docs/ranges.md#sort-ranges</c>, #359).
/// </para>
/// <para>
/// <b>The digits of a decimal span</b> are checked over 2,000 generated ranges biased to the extremes, bit for
/// bit, so with the scale: against <see cref="decimal"/> subtraction itself, and against <c>Length</c>
/// wherever the two agree.
/// </para>
/// <para>
/// <b>Where memory disagrees with its own rule</b> (#670): within half a unit of <see cref="decimal.MaxValue"/>
/// <c>Length</c> answers <see langword="null"/> for a span the subtraction has, or throws. The server follows
/// the subtraction. The rows of the first kind are registered in <c>test/oracles/candidates.json</c>, and a
/// row of the second kind has no reference to compare until memory answers.
/// </para>
/// </remarks>
[TestClass]
public sealed class ContinuousLengthParityTests
{
    private const string Oracle = nameof(ContinuousLengthParityTests);

    private static readonly TimeOnly Nine         = new(9, 0);
    private static readonly TimeOnly HalfPastFive = new(17, 30);

    private static readonly TimeRange[] Hours =
    [
        TimeRange.Empty,
        TimeRange.CreateFinite(Nine, HalfPastFive),
        TimeRange.Infinite,
        TimeRange.CreateUnboundedEnd(Nine),
        TimeRange.CreateUnboundedStart(HalfPastFive, endInclusive: true),
        TimeRange.CreateFinite(TimeOnly.MinValue, TimeOnly.MaxValue),
        TimeRange.CreateFinite(new TimeOnly(12, 0), new TimeOnly(12, 0), endInclusive: true),
        TimeRange.CreateFinite(Nine, HalfPastFive, startInclusive: false, endInclusive: false),
        TimeRange.CreateFinite(new TimeOnly(10), new TimeOnly(20), endInclusive: false),
        TimeRange.CreateFinite(Nine, HalfPastFive.Add(TimeSpan.FromTicks(10))),
        TimeRange.CreateFinite(TimeOnly.MinValue, new TimeOnly(0, 0, 1), endInclusive: false),
    ];

    private static readonly DecimalRange[] Prices =
    [
        DecimalRange.Empty,
        DecimalRange.CreateFinite(1.0m, 5.00m),
        DecimalRange.Infinite,
        DecimalRange.CreateUnboundedEnd(1m),
        DecimalRange.CreateUnboundedStart(10m, endInclusive: true),
        DecimalRange.CreateFinite(decimal.MinValue, decimal.MaxValue),
        DecimalRange.CreateFinite(0m, decimal.MaxValue),
        DecimalRange.CreateFinite(0.1m, decimal.MaxValue),
        DecimalRange.CreateFinite(0.5m, 79228162514264337593543950334m),
        DecimalRange.CreateFinite(1.5m, 79228162514264337593543950334m),
        DecimalRange.CreateFinite(0.0000000000000000000000000001m, 1000000000000m),
        DecimalRange.CreateFinite(-0.4m, decimal.MaxValue),
        DecimalRange.CreateFinite(-0.5m, decimal.MaxValue),
        DecimalRange.CreateFinite(decimal.MinValue, 0m),
        DecimalRange.CreateFinite(-7.9228162514264337593543950335m, 7.9228162514264337593543950335m),
        DecimalRange.CreateFinite(1.10m, 1.1m, endInclusive: true),
        DecimalRange.CreateFinite(1.5m, 4m, startInclusive: false, endInclusive: false),
    ];

    /// <summary>
    /// Ranges whose <c>Length</c> is not what <see cref="decimal"/> subtraction gives (#670). They are stored in
    /// <c>Price</c> alone, in rows of their own after the others, so a candidate names one column of one row.
    /// </summary>
    private static readonly DecimalRange[] Disputed =
    [
        // null in memory, where the subtraction gives decimal.MaxValue: the server's answer.
        DecimalRange.CreateFinite(decimal.MinValue, 0.00000000000181m),
        DecimalRange.CreateFinite(decimal.MinValue, 0.09999997m),
        // An OverflowException in memory, so no reference: the server answers NULL.
        DecimalRange.CreateFinite(-1.5m, 79228162514264337593543950334m),
    ];

    private static readonly int Agreed = Math.Max(Hours.Length, Prices.Length);

    [TestMethod]
    public async Task ContinuousLength_InEveryQueryForm_AnswersWhatMemoryAnswers()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var loaded = await context.Rows.Include(r => r.Child).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.IsTrue(loaded.Any(r => r.MaybeHours is null) && loaded.Any(r => r.MaybePrice is null) && loaded.Any(r => r.Child is null),
                      "Some rows must hold a NULL column and some no child, or rule (c) is never reached.");
        Assert.AreEqual(TimeRange.CreateFinite(TimeOnly.MinValue, new TimeOnly(23, 59, 59, 999, 999)), loaded[5].Hours,
                        "The widest timerange loads at the microsecond, which is the row memory measures.");

        var failures = new List<string>();
        foreach (var (name, lambda) in Calls())
        {
            var outcome = await CompositionRunner.Judge(
                "continuous length", new Call(name, lambda.Body), lambda.Parameters[0], context.Rows.AsNoTracking(), loaded,
                r => r.Id, id => $"{id} ({Describe(loaded.Single(r => r.Id == id))})", failures);

            if (outcome != Outcome.Compared) failures.Add($"{name}: {outcome}, where it must run as SQL and be compared");
        }

        Candidates.Verdict(Oracle, failures, "Length on TimeRange and DecimalRange in SQL against memory over the loaded rows",
                           method: nameof(ContinuousLength_InEveryQueryForm_AnswersWhatMemoryAnswers));
    }

    [TestMethod]
    public async Task ContinuousLength_InAnOrdering_SortsAsMemoryDoes_WithNullWherePostgresPutsIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var rows   = context.Rows.Where(r => r.Id <= Agreed);
        var loaded = await rows.AsNoTracking().ToListAsync();

        async Task Agree<TKey>(string label, Expression<Func<LengthRow, TKey?>> key, bool descending) where TKey : struct
        {
            var compiled = key.Compile();
            var server = descending
                ? await rows.OrderByDescending(key).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync()
                : await rows.OrderBy(key).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync();
            var memory = descending
                ? loaded.OrderBy(r => compiled(r) is not null).ThenByDescending(compiled).ThenBy(r => r.Id).Select(r => r.Id).ToList()
                : loaded.OrderBy(r => compiled(r) is null).ThenBy(compiled).ThenBy(r => r.Id).Select(r => r.Id).ToList();

            CollectionAssert.AreEqual(memory, server, $"{label}: server {string.Join(",", server)}, memory {string.Join(",", memory)}");
        }

        await Agree("OrderBy(Hours.Length)", r => r.Hours.Length, descending: false);
        await Agree("OrderByDescending(Hours.Length)", r => r.Hours.Length, descending: true);
        await Agree("OrderBy(Price.Length)", r => r.Price.Length, descending: false);
        await Agree("OrderByDescending(Price.Length)", r => r.Price.Length, descending: true);
    }

    /// <summary>
    /// The span of 2,000 generated ranges, with its scale, is what <see cref="decimal"/> subtraction gives, and
    /// NULL where that overflows: the rule <c>DecimalRange.Length</c> documents, and its answer wherever it
    /// follows the rule (#670 is where it does not). The empty range measures <c>0</c>, not <c>0.0</c>.
    /// </summary>
    [TestMethod]
    public async Task DecimalRangeLength_OverGeneratedExtremes_HasTheDigitsDecimalSubtractionGives()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("decimal_length");
        await using (var seed = new LengthContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            var random = new Random(669);
            for (var i = 1; i <= 2000; i++)
            {
                var (a, b) = (Generated(random), Generated(random));
                seed.Rows.Add(new LengthRow { Id = i, Price = DecimalRange.CreateFinite(Math.Min(a, b), Math.Max(a, b)) });
            }

            seed.Rows.Add(new LengthRow { Id = 0, Price = DecimalRange.Empty });
            await seed.SaveChangesAsync();
        }

        await using var context = new LengthContext(connectionString);
        var loaded = await context.Rows.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Price);
        var server = await context.Rows.Select(r => new { r.Id, r.Price.Length }).ToListAsync();
        Assert.IsTrue(Same(server.Single(r => r.Id == 0).Length, DecimalRange.Empty.Length),
                      $"The empty range measures 0 with no fraction digit, as in memory: server {Show(server.Single(r => r.Id == 0).Length)}.");
        var absent = (await context.Rows.Where(r => r.Price.Length == null).Select(r => r.Id).ToListAsync()).ToHashSet();

        var failures = new List<string>();
        var (rounded, overflowed, followed) = (0, 0, 0);
        foreach (var row in server.Where(r => r.Id > 0).OrderBy(r => r.Id))
        {
            var (start, end) = (loaded[row.Id].LowerBound()!.Value, loaded[row.Id].UpperBound()!.Value);
            var subtraction  = Subtract(end, start);

            if (subtraction is null) overflowed++;
            else if (Digits(subtraction.Value) != Digits(end) - Digits(start)) rounded++;

            if (!Same(row.Length, subtraction))
                failures.Add($"row {row.Id} {loaded[row.Id]}: server {Show(row.Length)}, decimal subtraction {Show(subtraction)}");
            if (absent.Contains(row.Id) != subtraction is null)
                failures.Add($"row {row.Id} {loaded[row.Id]}: Where(Length == null) {(absent.Contains(row.Id) ? "selects" : "skips")} it, decimal subtraction {Show(subtraction)}");

            decimal? memory;
            try { memory = loaded[row.Id].Length; }
            catch (OverflowException) { continue; }

            if (memory is null && subtraction is not null) continue;
            followed++;
            if (!Same(row.Length, memory))
                failures.Add($"row {row.Id} {loaded[row.Id]}: server {Show(row.Length)}, memory {Show(memory)}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Take(25)));
        Assert.IsTrue(rounded >= 200 && overflowed >= 20 && followed >= 1900,
                      $"The generator must reach the rounding and the overflow: {rounded} rounded, {overflowed} overflowed, {followed} compared with memory.");
    }

    /// <summary>
    /// A <see cref="TimeSpan"/> a query compares the length with is sent as an <c>interval</c>, which holds a
    /// microsecond: Npgsql drops a seventh fraction digit (measured on PostgreSQL 16 and 18, #661).
    /// </summary>
    [TestMethod]
    public async Task TimeRangeLength_ComparedWithASeventhFractionDigit_IsComparedAtTheMicrosecond()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString);
        var row    = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 10);
        var length = TimeSpan.FromTicks(306_000_000_010);
        Assert.AreEqual(length, row.Hours.Length, "The row measures 08:30:00.000001.");

        foreach (var ticks in new[] { 0L, 5L, 9L })
        {
            var finer = length + TimeSpan.FromTicks(ticks);
            Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 10 && r.Hours.Length == finer), $"== a TimeSpan {ticks} ticks longer");
            Assert.IsFalse(await context.Rows.AnyAsync(r => r.Id == 10 && r.Hours.Length < finer), $"< a TimeSpan {ticks} ticks longer");
        }

        var next = length + TimeSpan.FromTicks(10);
        Assert.IsTrue(await context.Rows.AnyAsync(r => r.Id == 10 && r.Hours.Length < next), "< the next microsecond");
        Assert.IsFalse(await context.Rows.AnyAsync(r => r.Id == 10 && r.Hours.Length == next), "== the next microsecond");
    }

    /// <summary>
    /// With the NodaTime package registered, Npgsql reads an <c>interval</c> as a <c>Period</c> unless a type is
    /// asked for (measured, #661). <c>TimeRange.Length</c> is a <see cref="TimeSpan"/> there too: in a
    /// projection, in a filter against a <see cref="TimeSpan"/> the query sends, and in an ordering.
    /// </summary>
    [TestMethod]
    public async Task ContinuousLength_WithTheNodaTimePackage_AnswersWhatMemoryAnswers()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new LengthContext(connectionString, nodaTime: true);
        var loaded = await context.Rows.AsNoTracking().Where(r => r.Id <= Agreed).OrderBy(r => r.Id).ToListAsync();

        var projected = await context.Rows.Where(r => r.Id <= Agreed).OrderBy(r => r.Id)
                                     .Select(r => new { r.Id, Hours = r.Hours.Length, Price = r.Price.Length }).ToListAsync();
        CollectionAssert.AreEqual(loaded.Select(r => (r.Id, r.Hours.Length, r.Price.Length)).ToList(),
                                  projected.Select(r => (r.Id, r.Hours, r.Price)).ToList(), "Select");

        var eightHours = TimeSpan.FromHours(8);
        var longer     = await context.Rows.Where(r => r.Id <= Agreed && r.Hours.Length > eightHours).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
        CollectionAssert.AreEqual(loaded.Where(r => r.Hours.Length > eightHours).Select(r => r.Id).ToList(), longer, "Where(Hours.Length > 8h)");

        var sorted = await context.Rows.Where(r => r.Id <= Agreed).OrderBy(r => r.Hours.Length).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync();
        CollectionAssert.AreEqual(loaded.OrderBy(r => r.Hours.Length is null).ThenBy(r => r.Hours.Length).ThenBy(r => r.Id).Select(r => r.Id).ToList(),
                                  sorted, "OrderBy(Hours.Length)");
    }

    private static IEnumerable<(string Name, LambdaExpression Lambda)> Calls()
    {
        (string, LambdaExpression) Span(string name, Expression<Func<LengthRow, TimeSpan?>> lambda) => (name, lambda);
        (string, LambdaExpression) Width(string name, Expression<Func<LengthRow, decimal?>> lambda) => (name, lambda);
        (string, LambdaExpression) Predicate(string name, Expression<Func<LengthRow, bool>> lambda) => (name, lambda);

        var eightHours = TimeSpan.FromHours(8);
        var noon       = new TimeOnly(12, 0);

        yield return Span("r.Hours.Length", r => r.Hours.Length);
        yield return Span("r.MaybeHours.Length", r => r.MaybeHours!.Length);
        yield return Span("r.Child.Hours.Length", r => r.Child!.Hours.Length);
        yield return Span("r.Hours.Intersect(r.MaybeHours).Length", r => r.Hours.Intersect(r.MaybeHours!).Length);
        yield return Width("r.Price.Length", r => r.Price.Length);
        yield return Width("r.MaybePrice.Length", r => r.MaybePrice!.Length);
        yield return Width("r.Child.Price.Length", r => r.Child!.Price.Length);
        yield return Width("r.Price.Intersect(r.MaybePrice).Length", r => r.Price.Intersect(r.MaybePrice!).Length);

        yield return Predicate("r.Hours.Length > 8h", r => r.Hours.Length > eightHours);
        yield return Predicate("r.Hours.Length == TimeSpan.Zero", r => r.Hours.Length == TimeSpan.Zero);
        yield return Predicate("r.Hours.Length >= 23:59:59.999999", r => r.Hours.Length >= new TimeSpan(0, 23, 59, 59, 999, 999));
        yield return Predicate("r.MaybeHours.Length == 8h30", r => r.MaybeHours!.Length == new TimeSpan(8, 30, 0));
        yield return Predicate("r.Child.Hours.Length > TimeSpan.Zero", r => r.Child!.Hours.Length > TimeSpan.Zero);
        yield return Predicate("r.Hours.Length > 8h && r.Hours.Contains(noon)", r => r.Hours.Length > eightHours && r.Hours.Contains(noon));
        yield return Predicate("r.Hours.Length == null || r.Hours.IsEmpty()", r => r.Hours.Length == null || r.Hours.IsEmpty());
        yield return Predicate("(r.MaybeHours.Length ?? -1h) > TimeSpan.Zero", r => (r.MaybeHours!.Length ?? TimeSpan.FromHours(-1)) > TimeSpan.Zero);
        yield return Predicate("r.Hours.Length < r.MaybeHours.Length", r => r.Hours.Length < r.MaybeHours!.Length);

        yield return Predicate("r.Price.Length > 3", r => r.Price.Length > 3m);
        yield return Predicate("r.Price.Length == 4", r => r.Price.Length == 4m);
        yield return Predicate("r.Price.Length == decimal.MaxValue", r => r.Price.Length == decimal.MaxValue);
        yield return Predicate("r.Price.Length >= 79228162514264337593543950332", r => r.Price.Length >= 79228162514264337593543950332m);
        yield return Predicate("r.MaybePrice.Length == 0", r => r.MaybePrice!.Length == 0m);
        yield return Predicate("r.Child.Price.Length > 0", r => r.Child!.Price.Length > 0m);
        yield return Predicate("r.Price.Length > 3 && r.Price.Contains(2)", r => r.Price.Length > 3m && r.Price.Contains(2m));
        yield return Predicate("r.Price.Length == null || r.Price.IsEmpty()", r => r.Price.Length == null || r.Price.IsEmpty());
        yield return Predicate("(r.MaybePrice.Length ?? -1) > 0", r => (r.MaybePrice!.Length ?? -1m) > 0m);
        yield return Predicate("r.Price.Length < r.MaybePrice.Length", r => r.Price.Length < r.MaybePrice!.Length);
    }

    /// <summary><c>end - start</c> as <see cref="decimal"/> computes it, or <see langword="null"/> where it overflows.</summary>
    private static decimal? Subtract(decimal end, decimal start)
    {
        try { return end - start; }
        catch (OverflowException) { return null; }
    }

    /// <summary>Equal with the scale: <c>4.00</c> is not <c>4</c> here, as it is not in a column.</summary>
    private static bool Same(decimal? left, decimal? right)
        => left is null ? right is null : right is not null && decimal.GetBits(left.Value).AsSpan().SequenceEqual(decimal.GetBits(right.Value));

    private static string Show(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "NULL";

    /// <summary>The value as an exact number, to tell a rounded subtraction from an exact one.</summary>
    private static (BigInteger Mantissa, int Scale) Parts(decimal value)
    {
        var bits     = decimal.GetBits(value);
        var mantissa = new BigInteger((uint)bits[0]) | (new BigInteger((uint)bits[1]) << 32) | (new BigInteger((uint)bits[2]) << 64);
        return (bits[3] < 0 ? -mantissa : mantissa, value.Scale);
    }

    /// <summary>The value times 10^28, an integer for every <see cref="decimal"/>.</summary>
    private static BigInteger Digits(decimal value)
    {
        var (mantissa, scale) = Parts(value);
        return mantissa * BigInteger.Pow(10, 28 - scale);
    }

    /// <summary>
    /// A <see cref="decimal"/> of either sign with any scale, its digits drawn towards the extremes: at
    /// <see cref="decimal.MaxValue"/>, at half of it, at a power of ten, small, and anywhere.
    /// </summary>
    private static decimal Generated(Random random)
    {
        var max   = (BigInteger)decimal.MaxValue;
        var bytes = new byte[12];
        random.NextBytes(bytes);
        var mantissa = random.Next(6) switch
        {
            0 => max - random.Next(0, 20),
            1 => random.Next(0, 1000),
            2 => BigInteger.Pow(10, random.Next(0, 29)) + random.Next(-5, 6),
            3 => new BigInteger(bytes, isUnsigned: true) >> random.Next(0, 96),
            4 => max / 2 + random.Next(-10, 10),
            _ => new BigInteger(bytes, isUnsigned: true)
        };
        mantissa = BigInteger.Clamp(mantissa, BigInteger.Zero, max);

        var scale = (byte)(random.Next(3) == 0 ? random.Next(0, 3) : random.Next(0, 29));
        var words = new byte[12];
        mantissa.ToByteArray(isUnsigned: true).AsSpan().CopyTo(words);
        return new decimal(BitConverter.ToInt32(words, 0), BitConverter.ToInt32(words, 4), BitConverter.ToInt32(words, 8), random.Next(2) == 0, scale);
    }

    private static string Describe(LengthRow row) =>
        $"Price {row.Price}, MaybePrice {row.MaybePrice?.ToString() ?? "NULL"}, Hours {row.Hours}, MaybeHours {row.MaybeHours?.ToString() ?? "NULL"}, "
      + (row.Child is { } child ? $"child {child.Hours} / {child.Price}" : "no child");

    /// <summary>
    /// A database of its own: one row per extreme, a NULL column every third row, a child every other row, and
    /// then one row per <see cref="Disputed"/> range, with no other value to measure.
    /// </summary>
    private static async Task<string> Seed()
    {
        var connectionString = await CompositionDatabase.Create("continuous_length");
        await using var seed = new LengthContext(connectionString);
        await seed.Database.EnsureCreatedAsync();

        for (var i = 0; i < Agreed; i++)
        {
            seed.Rows.Add(new LengthRow
            {
                Id         = i + 1,
                Hours      = Hours[i % Hours.Length],
                MaybeHours = i % 3 == 0 ? null : Hours[(i + 1) % Hours.Length],
                Price      = Prices[i % Prices.Length],
                MaybePrice = i % 3 == 1 ? null : Prices[(i + 2) % Prices.Length],
                Child      = i % 2 == 0 ? new LengthChild { Id = 100 + i, Hours = Hours[(i + 3) % Hours.Length], Price = Prices[(i + 4) % Prices.Length] } : null
            });
        }

        for (var i = 0; i < Disputed.Length; i++)
            seed.Rows.Add(new LengthRow { Id = Agreed + 1 + i, Price = Disputed[i] });

        await seed.SaveChangesAsync();
        return connectionString;
    }

    public sealed class LengthRow
    {
        public int Id { get; set; }

        public TimeRange Hours { get; set; } = TimeRange.Empty;

        public TimeRange? MaybeHours { get; set; }

        public DecimalRange Price { get; set; } = DecimalRange.Empty;

        public DecimalRange? MaybePrice { get; set; }

        public LengthChild? Child { get; set; }
    }

    public sealed class LengthChild
    {
        public int Id { get; set; }

        public int ParentId { get; set; }

        public TimeRange Hours { get; set; } = TimeRange.Empty;

        public DecimalRange Price { get; set; } = DecimalRange.Empty;
    }

    private sealed class LengthContext(string connectionString, bool nodaTime = false) : DbContext
    {
        public DbSet<LengthRow> Rows => Set<LengthRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => (nodaTime ? npgsql.UseValueRangesNodaTime() : npgsql.UseValueRanges())
                   .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.Entity<LengthRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthChild>().Property(c => c.Id).ValueGeneratedNever();
            modelBuilder.Entity<LengthRow>().HasOne(r => r.Child).WithOne().HasForeignKey<LengthChild>(c => c.ParentId);
        }
    }
}
