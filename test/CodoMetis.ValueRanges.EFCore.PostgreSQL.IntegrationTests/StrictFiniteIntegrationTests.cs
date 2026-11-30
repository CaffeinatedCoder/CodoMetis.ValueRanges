using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>CreateFiniteStrict</c> over columns (#429), on every range type a query can build in SQL: rows whose
/// start is not after the end load as <c>CreateFinite</c> builds them in memory, a NULL element gives NULL,
/// and a row whose start is after its end makes PostgreSQL raise <c>22000</c>, as memory throws.
/// </summary>
/// <remarks>
/// <c>YearMonthRange</c> is left out: its factories run in memory (<c>translation-support.json</c>). One
/// database for every type, one table per element type, dropped <c>WITH (FORCE)</c> at the end. The query is
/// built with the expression API, since an expression tree cannot call a static abstract member.
/// </remarks>
[TestClass]
public sealed class StrictFiniteIntegrationTests
{
    private static readonly MethodInfo RunDefinition =
        typeof(StrictFiniteIntegrationTests).GetMethod(nameof(Run), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static List<(Type Range, Type Element)> Types()
        => [.. RangeProbes.AllRangeTypes().Where(type => type.Range != typeof(YearMonthRange))];

    [TestMethod]
    public async Task EveryRangeType_LoadsAsInMemory_AndRaisesForAStartAfterItsEnd()
    {
        ContainerLifecycle.RequireServer();
        var types = Types();
        Assert.IsGreaterThanOrEqualTo(12, types.Count, $"Discovered only {types.Count} range types: the discovery is broken.");

        var connectionString = await CompositionDatabase.Create("strict_finite");
        try
        {
            await using (var setup = new PairContext(connectionString, types))
                await setup.Database.EnsureCreatedAsync();

            var failures = new List<string>();
            foreach (var (range, element) in types)
                failures.AddRange(await (Task<List<string>>)RangeProbes.Close(RunDefinition, range, element)
                                                                       .Invoke(null, [connectionString, types])!);

            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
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

    private static async Task<List<string>> Run<TRange, T>(string connectionString, List<(Type Range, Type Element)> types)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var name = typeof(TRange).Name;
        var (low, high) = (Store((T)RangeProbes.Bounds[typeof(T)].Low), Store((T)RangeProbes.Bounds[typeof(T)].High));
        var failures = new List<string>();

        await using (var seed = new PairContext(connectionString, types))
        {
            seed.Set<Pair<T>>().AddRange(
                new Pair<T> { Id = 1, Lo = low, Hi = high },
                new Pair<T> { Id = 2, Lo = low, Hi = low },
                new Pair<T> { Id = 3, Lo = low, Hi = null },
                new Pair<T> { Id = 4, Lo = high, Hi = low });
            await seed.SaveChangesAsync();
        }

        var strict = Strict<TRange, T>();
        await using var context = new PairContext(connectionString, types);

        var loaded = await context.Set<Pair<T>>().Where(p => p.Id < 4).OrderBy(p => p.Id).Select(strict).ToListAsync();
        TRange?[] expected = [TRange.CreateFinite(low, high, true, false), TRange.CreateFinite(low, low, true, false), null];
        if (!loaded.SequenceEqual(expected))
            failures.Add($"{name}: loaded {string.Join(" | ", loaded)}, memory {string.Join(" | ", expected)}");

        try
        {
            var inverted = await context.Set<Pair<T>>().Where(p => p.Id == 4).Select(strict).ToListAsync();
            failures.Add($"{name}: a start after the end loaded as {string.Join(" | ", inverted)}");
        }
        catch (PostgresException ex) when (ex.SqlState == "22000")
        {
        }
        catch (Exception ex)
        {
            failures.Add($"{name}: a start after the end threw {ex.GetType().Name} {ex.Message}");
        }

        return failures;
    }

    /// <summary><c>p =&gt; TRange.CreateFiniteStrict(p.Lo, p.Hi.Value, true, false)</c>, on the range type's own method.</summary>
    private static Expression<Func<Pair<T>, TRange?>> Strict<TRange, T>()
        where T : struct
    {
        var method = typeof(TRange).GetMethod("CreateFiniteStrict", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
                                              [typeof(T), typeof(T), typeof(bool), typeof(bool)])!;
        var pair = Expression.Parameter(typeof(Pair<T>), "p");
        var call = Expression.Call(
            method,
            Expression.Property(pair, nameof(Pair<T>.Lo)),
            Expression.Property(Expression.Property(pair, nameof(Pair<T>.Hi)), nameof(Nullable<T>.Value)),
            Expression.Constant(true),
            Expression.Constant(false));
        return Expression.Lambda<Func<Pair<T>, TRange?>>(call, pair);
    }

    // timestamptz takes an offset of zero only.
    private static T Store<T>(T value) => value is DateTimeOffset offset ? (T)(object)offset.ToUniversalTime() : value;

    public sealed class Pair<T> where T : struct
    {
        public int Id { get; set; }
        public T Lo { get; set; }
        public T? Hi { get; set; }
    }

    private sealed class PairContext(string connectionString, List<(Type Range, Type Element)> types) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");

            foreach (var (_, element) in types)
            {
                var entity = modelBuilder.Entity(typeof(Pair<>).MakeGenericType(element));
                entity.ToTable($"pairs_{element.Name.ToLowerInvariant()}");
                entity.Property(nameof(Pair<int>.Id)).ValueGeneratedNever();

                // DateTimeRange is a tsrange: its elements are wall clocks, not Npgsql's default timestamptz.
                if (element == typeof(DateTime))
                {
                    entity.Property(nameof(Pair<int>.Lo)).HasColumnType("timestamp without time zone");
                    entity.Property(nameof(Pair<int>.Hi)).HasColumnType("timestamp without time zone");
                }
            }
        }
    }
}
