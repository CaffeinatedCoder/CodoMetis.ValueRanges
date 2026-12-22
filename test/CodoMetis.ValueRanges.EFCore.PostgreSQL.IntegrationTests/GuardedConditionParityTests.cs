using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A condition over a converted <c>double</c> or <c>float</c> still runs before the one it guards (#1078). PostgreSQL runs the
/// conditions of a filter by cost, and the exact conversion is dear, so a division ran first and raised for the rows the guard
/// excluded. Every third row is excluded by the guard alone, and raises in every second condition.
/// </summary>
[TestClass]
public class GuardedConditionParityTests
{
    private static readonly (string Name, Expression<Func<Item, bool>> Value)[] Guards =
    [
        ("a cast", i => i.Prices.Contains((decimal)i.Weight)), ("a cast of a float", i => i.Prices.Contains((decimal)i.Small)), ("a kept one in a set", i => i.Set.Contains(i.Lesser)),
        ("two", i => i.Prices.Contains((decimal)i.Small) && i.Prices.Contains((decimal)i.Small / i.Divisor)), ("a rounded one", i => i.Prices.Contains(Math.Round((decimal)i.Small))),
        // Written once, in the CASE alone: a function of the consumer's own may answer anew.
        ("a cast or a function of the consumer's own", i => i.Prices.Contains((decimal)i.Small) || ItemContext.Root(i.Small) > 1e300),
        // 11.0.0 compared both as one number, so only the exact comparison excludes the row.
        ("a kept one, unequal", i => i.Prices.Contains(i.Divisor) && i.Lesser != i.Same)
    ];

    private static readonly (string Name, Expression<Func<Item, bool>> Value)[] Seconds =
    [
        ("a quotient", i => i.Stored / i.Divisor > 1m), ("a remainder of integers", i => i.Id % i.Whole < 5), ("a quotient in a range", i => i.Prices.Contains(i.Stored / i.Divisor)),
        ("a square root", i => Math.Sqrt(i.Negative) > 1), ("a logarithm", i => Math.Log(i.Negative) > 1), ("an integer sum", i => i.Big + 1 > 0), ("a cast to int", i => (int)i.Huge > 0), ("a number read from text", i => Convert.ToInt32(i.Text) > 1),
        ("a date", i => new DateOnly(2020, 2, i.Day).Day > 1), ("a range of bounds", i => DecimalRange.CreateFinite(i.Low, i.High, true, true).Contains(i.Stored)), ("a pieces' step", i => i.Prices.Split(i.Divisor * 10m).Count() > 1),
        ("a function of the consumer's own", i => ItemContext.Own(i.Divisor) > 0m), ("a condition's branch", i => (i.Divisor == 7m ? 1m : i.Stored / i.Divisor) > 1m)
    ];

    private delegate IQueryable<int> Asked(IQueryable<Item> items, IQueryable<Part> parts, Expression<Func<Item, bool>> guard, Expression<Func<Item, bool>> second, Expression<Func<Item, bool>> both);

    private static readonly (string Name, Asked Query)[] Positions =
    [
        ("a filter", (i, _, _, _, both) => i.Where(both).Select(x => x.Id)), ("two filters", (i, _, guard, second, _) => i.Where(guard).Where(x => x.Id > 0).Where(second).Select(x => x.Id)),
        ("a denied one", (i, _, _, _, both) => i.Where(Expression.Lambda<Func<Item, bool>>(Expression.Not(both.Body), both.Parameters)).Select(x => x.Id)), ("selected", (i, _, _, _, both) => i.Select(both).Select(x => x ? 1 : 0)),
        ("an inner join", (i, p, guard, second, _) => p.Join(i.Where(guard), x => x.ItemId, x => x.Id, (_, x) => x).Where(second).Select(x => x.Id)),
        ("a left join", (i, p, _, _, both) => from part in p join item in i.Where(both) on part.ItemId equals item.Id into found from item in found.DefaultIfEmpty() select item == null ? -part.Id : part.Id),
        ("a DISTINCT", (i, _, guard, second, _) => i.Where(guard).Distinct().Where(second).Select(x => x.Id)), ("a UNION", (i, _, guard, second, _) => i.Where(guard).Union(i.Where(guard).Where(x => x.Id > 6)).Where(second).Select(x => x.Id)),
        ("a UNION ALL", (i, _, guard, second, _) => i.Where(guard).Concat(i.Where(guard).Where(x => x.Id > 6)).Where(second).Select(x => x.Id)),
        ("inside Any", (i, p, _, _, both) => p.Where(part => i.Where(x => x.Id == part.ItemId).Any(both)).Select(part => part.Id))
    ];

    [TestMethod]
    [DataRow(0), DataRow(1), DataRow(2)]
    public async Task AConvertedGuard_RunsBeforeWhatItGuards_InEveryPosition(int part)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("guarded_conditions");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        var (items, parts, found, compared) = (await context.Items.AsNoTracking().ToListAsync(), await context.Parts.AsNoTracking().ToListAsync(), new List<string>(), 0);

        foreach (var (guarded, guard) in Guards.Where((_, index) => index % 3 == part))
            foreach (var (raising, second) in Seconds)
            {
                var both = Expression.Lambda<Func<Item, bool>>(Expression.AndAlso(guard.Body, new Swap(second.Parameters[0], guard.Parameters[0]).Visit(second.Body)!), guard.Parameters);
                foreach (var (position, query) in Positions)
                    await Agree($"{guarded}, {raising}, {position}", async () => string.Join(' ', (await query(context.Items.AsNoTracking(), context.Parts, guard, second, both).ToListAsync()).Order()),
                        string.Join(' ', query(items.AsQueryable(), parts.AsQueryable(), guard, second, both).ToList().Order()));

                var matching = items.Count(both.Compile()).ToString();
                await using var transaction = await context.Database.BeginTransactionAsync();
                await transaction.CreateSavepointAsync("before");
                await Agree($"{guarded}, {raising}, ExecuteUpdate", async () => (await context.Items.Where(both).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marked, true))).ToString(), matching);
                await transaction.RollbackToSavepointAsync("before");
                await Agree($"{guarded}, {raising}, ExecuteDelete", async () => (await context.Items.Where(both).ExecuteDeleteAsync()).ToString(), matching);
            }

        Assert.IsEmpty(found, $"{found.Count} of {compared} differ from memory:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(30))}");
        Assert.IsGreaterThan(300, compared);
        await Closed(connectionString);

        async Task Agree(string what, Func<Task<string>> database, string memory)
        {
            compared++;
            try
            {
                var answered = await database();
                if (answered != memory) found.Add($"{what}: {memory} / {answered}");
            }
            catch (Exception e) { found.Add($"{what}: {e.GetBaseException().Message.Split('\n')[0]}"); }
        }
    }

    [TestMethod]
    public async Task WhatAQueryInsideOrAGroupGuards_RunsAfterIt()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("guarded_queries");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        var good = string.Join(' ', Enumerable.Range(1, 12).Where(id => id % 3 != 0));

        // Any becomes a join, and what reads only the outer row moves beside the guard; Count and a HAVING keep the query in place.
        var guarded = context.Items.Where(i => i.Prices.Contains((decimal)i.Small));
        Assert.AreEqual(good, string.Join(' ', await guarded.Where(i => context.Parts.Any(p => i.Stored / i.Divisor > 1m)).Select(i => i.Id).OrderBy(id => id).ToListAsync()), "Any");
        Assert.AreEqual(good, string.Join(' ', await guarded.Where(i => context.Parts.Count(p => p.Value > i.Stored / i.Divisor) > 0).Select(i => i.Id).OrderBy(id => id).ToListAsync()), "Count");
        Assert.AreEqual(good, string.Join(' ', await context.Items.GroupBy(i => i.Id).Where(g => g.First().Id > 0 && DecimalRange.CreateFinite(0m, 100m, true, true).Contains((decimal)g.Max(i => i.Small)) && g.Sum(i => i.Stored) / g.Sum(i => i.Divisor) > 1m)
            .Select(g => g.Key).OrderBy(id => id).ToListAsync()), "a HAVING");
        await Closed(connectionString);
    }

    /// <summary>The guard stays in front of the CASE as well, so its index still finds the rows.</summary>
    [TestMethod]
    public async Task AGuardedCondition_StillLeavesTheGuardItsIndex()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("guarded_index");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        await context.Database.ExecuteSqlRawAsync("CREATE INDEX by_prices ON \"Items\" USING gist (\"Prices\"); ANALYZE \"Items\"");

        var sql = (from i in context.Items from o in context.Items where i.Prices.Contains((decimal)o.Small) && i.Stored / o.Divisor > 1m select i.Id).ToQueryString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var plan = new NpgsqlCommand("SET enable_seqscan = off; EXPLAIN " + sql, connection);
        var lines = new List<string>();
        await using (var reader = await plan.ExecuteReaderAsync())
            while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        StringAssert.Contains(string.Join(Environment.NewLine, lines), "by_prices");
        await Closed(connectionString);
    }

    private static async Task Seed(ItemContext context)
    {
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync("CREATE FUNCTION own(x numeric) RETURNS numeric LANGUAGE sql VOLATILE AS 'SELECT 1 / x'");
        for (var id = 1; id <= 12; id++)
        {
            var bad = id % 3 == 0;
            context.Items.Add(new Item
            {
                Id = id, Weight = bad ? 500.5 : 2.5, Small = bad ? 500.5f : 2.5f, Lesser = bad ? 500.5m : 2.5m, Same = bad ? 500.5m : 1m, Stored = id % 2 == 0 ? 2.5m : 3m, Divisor = bad ? 0m : 2m, Whole = bad ? 0 : 2,
                Negative = bad ? -4 : 4, Big = bad ? int.MaxValue : 5, Huge = bad ? 1e300 : 5, Text = bad ? "x" : "5", Day = bad ? 40 : 4, Low = bad ? 9m : 1m, High = bad ? 1m : 9m
            });
            context.Parts.Add(new Part { Id = id, ItemId = id, Value = 9m });
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
    }

    private static async Task Closed(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private sealed class Swap(Expression from, Expression to) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == from ? to : base.Visit(node);
    }

    public sealed class Part
    {
        public int Id { get; set; }

        public int ItemId { get; set; }

        public decimal Value { get; set; }
    }

    public sealed class Item
    {
        public int Id { get; set; }

        public bool Marked { get; set; }

        public double Weight { get; set; }

        public float Small { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Lesser { get; set; }

        public decimal Same { get; set; }

        public decimal Stored { get; set; }

        public decimal Divisor { get; set; }

        public int Whole { get; set; }

        public double Negative { get; set; }

        public int Big { get; set; }

        public double Huge { get; set; }

        public string Text { get; set; } = "";

        public int Day { get; set; }

        public decimal Low { get; set; }

        public decimal High { get; set; }

        public DecimalRange Prices { get; set; } = DecimalRange.CreateFinite(0m, 100m, true, true);

        public DecimalSet Set { get; set; } = DecimalSet.From([2.5m, 3m]);
    }

    private sealed class ItemContext(string connectionString) : DbContext
    {
        public DbSet<Item> Items => Set<Item>();

        public DbSet<Part> Parts => Set<Part>();

        public static decimal Own(decimal value) => 1m / value;

        public static double Root(double value) => Math.Cbrt(value);

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(() => Own(default)).HasName("own");
            modelBuilder.HasDbFunction(() => Root(default)).HasName("cbrt");
            modelBuilder.Entity<Item>().Property(i => i.Id).ValueGeneratedNever();
            modelBuilder.Entity<Item>().Property(i => i.Lesser).HasConversion<float>();
            modelBuilder.Entity<Part>().Property(p => p.Id).ValueGeneratedNever();
        }
    }
}
