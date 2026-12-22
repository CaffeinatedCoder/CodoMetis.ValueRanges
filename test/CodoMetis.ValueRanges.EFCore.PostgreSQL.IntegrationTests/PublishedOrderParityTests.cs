using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The conditions of a filter run in the order they ran before a <c>double</c> or <c>float</c> in one was converted as .NET converts
/// it (#1074). PostgreSQL runs them by cost, and the exact conversion is dear, so a division ran first and raised for the rows the
/// condition before it excluded. Every third row is excluded by that condition alone, and raises in every second one.
/// </summary>
[TestClass]
public class PublishedOrderParityTests
{
    private static readonly (string Name, Expression<Func<Item, bool>> Value)[] Guards =
    [
        ("a cast", i => i.Prices.Contains((decimal)i.Weight)), ("a cast of a float", i => i.Prices.Contains((decimal)i.Small)), ("a kept one in a set", i => i.Set.Contains(i.Lesser)),
("a kept one, unequal", i => i.Prices.Contains(i.Divisor) && i.Lesser != i.Same),
        // Dearer than a quotient as the published cast was, too: beside the dear conditions only.
        ("a product", i => i.Prices.Contains((decimal)i.Small * 1.1m)), ("a rounded one", i => i.Prices.Contains(Math.Round((decimal)i.Small))), ("a cast or a function of the consumer's own", i => i.Prices.Contains((decimal)i.Small) || ItemContext.Root(i.Small) > 1e300)
    ];

    private static readonly (string Name, Expression<Func<Item, bool>> Value)[] Seconds =
    [
        ("a quotient", i => i.Stored / i.Divisor > 1m), ("a remainder of integers", i => i.Id % i.Whole < 5), ("a quotient in a range", i => i.Prices.Contains(i.Stored / i.Divisor)),
        ("a square root", i => Math.Sqrt(i.Negative) > 1), ("a logarithm", i => Math.Log(i.Negative) > 1), ("an integer sum", i => i.Big + 1 > 0), ("a cast to int", i => (int)i.Huge > 0), ("a number read from text", i => Convert.ToInt32(i.Text) > 1),
        ("a date", i => new DateOnly(2020, 2, i.Day).Day > 1), ("a range of bounds", i => DecimalRange.CreateFinite(i.Low, i.High, true, true).Contains(i.Stored)),
        ("a function of the consumer's own", i => ItemContext.Own(i.Divisor) > 0m), ("a condition's branch", i => (i.Divisor == 7m ? 1m : i.Stored / i.Divisor) > 1m)
    ];

    private static readonly (string Name, Expression<Func<Item, bool>> Value)[] Dear =
    [
        ("a dear quotient", i => (i.Stored / i.Divisor * 2m + 1m) * 2m > 1m), ("a dear remainder", i => ((i.Id % i.Whole + 1) * 2 + 1) * 2 > 0),
        // Not a number in memory, where PostgreSQL raises.
        ("an arc cosine", i => Math.Acos(((i.Negative / 4 - 1) * 2 + 1) * 1.0) * 2 > -1)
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
        ("after a UNION", (i, _, guard, second, _) => i.Where(x => x.Id > 0).Union(i.Where(x => x.Id > 6)).Where(guard).Where(second).Select(x => x.Id)),
        ("after a UNION ALL", (i, _, guard, second, _) => i.Where(x => x.Id > 0).Concat(i.Where(x => x.Id > 6)).Where(guard).Where(second).Select(x => x.Id)),
        ("inside Any", (i, p, _, _, both) => p.Where(part => i.Where(x => x.Id == part.ItemId).Any(both)).Select(part => part.Id))
    ];

    [TestMethod]
    [DataRow(0), DataRow(1), DataRow(2)]
    public async Task AConvertedCondition_KeepsItsPlace_InEveryPosition(int part)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("guarded_conditions");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        var (items, parts, found, compared) = (await context.Items.AsNoTracking().ToListAsync(), await context.Parts.AsNoTracking().ToListAsync(), new List<string>(), 0);

        foreach (var (guarded, guard, at) in Guards.Select((one, index) => (one.Name, one.Value, index)).Where(one => one.index % 3 == part))
            foreach (var (raising, second) in at < 4 ? Seconds.Concat(Dear) : Dear)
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
        Assert.IsGreaterThan(250, compared);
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
    public async Task AQueryInsideAndAGroup_KeepTheirPlace()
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
        Assert.AreEqual(good, string.Join(' ', await context.Items.GroupBy(i => new { i.Id, i.Small, i.Stored, i.Divisor }).Where(g => DecimalRange.CreateFinite(0m, 100m, true, true).Contains((decimal)g.Key.Small) && g.Key.Stored / g.Key.Divisor > 1m)
            .Select(g => g.Key.Id).OrderBy(id => id).ToListAsync()), "a HAVING over keys");

        // PostgreSQL computes a value beside a table as it reads the table, before a join and before a LIMIT.
        Assert.AreEqual(good, string.Join(' ', await guarded.Join(context.Parts, i => i.Id, p => p.ItemId, (i, p) => new { i, p }).Where(x => x.i.Prices.Contains((decimal)x.p.Factor / x.p.Divisor)).Select(x => x.i.Id).OrderBy(id => id).ToListAsync()), "a quotient of a joined table");
        Assert.AreEqual(good, string.Join(' ', await context.Items.Union(context.Items.Where(i => i.Id > 6)).OrderBy(i => i.Id).Take(50).Where(i => i.Prices.Contains((decimal)i.Small) && i.Prices.Contains((decimal)i.Small / i.Divisor)).Select(i => i.Id).OrderBy(id => id).ToListAsync()), "a quotient after a LIMIT");

        // Nobody can look into raw SQL, and into what gathers or locks its rows PostgreSQL moves the one condition and not the other.
        foreach (var sql in new[] { "SELECT DISTINCT * FROM \"Items\"", "SELECT * FROM \"Items\" FOR UPDATE", "SELECT * FROM \"Items\" WHERE \"Id\" > 0" })
            Assert.AreEqual(good, string.Join(' ', await context.Items.FromSqlRaw(sql).Where(i => i.Prices.Contains((decimal)i.Small) && i.Stored / i.Divisor > 1m).Select(i => i.Id).OrderBy(id => id).ToListAsync()), sql);
        await Closed(connectionString);
    }

    /// <summary>
    /// Where the conditions of a row run as one, each converted one runs before what it excludes: of three rows that raise, one is excluded
    /// by the first condition alone, one by the second alone, and one by both. The second is a product, dearer than the first and what it
    /// excludes together, so it would run last if it stood beside them.
    /// </summary>
    [TestMethod]
    public async Task TwoConvertedConditions_BothRunBeforeWhatTheyExclude()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("published_two");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        await context.Items.Where(i => i.Id == 3).ExecuteUpdateAsync(s => s.SetProperty(i => i.Small, 2.5f));
        await context.Items.Where(i => i.Id == 6).ExecuteUpdateAsync(s => s.SetProperty(i => i.Other, 2.5f));
        var all = DecimalRange.CreateFinite(0m, 100m, true, true);

        Assert.AreEqual(8, await context.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Prices.Contains((decimal)i.Other * 1.1m) && (i.Stored / i.Divisor * 2m + 1m) * 2m > 1m).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marked, true)), "ExecuteUpdate");
        Assert.AreEqual(8, await context.Items.GroupBy(i => i.Id).Where(g => all.Contains((decimal)g.Max(i => i.Small)) && all.Contains((decimal)g.Max(i => i.Other) * 1.1m) && (g.Sum(i => i.Stored) / g.Sum(i => i.Divisor) * 2m + 1m) * 2m > 1m).CountAsync(), "a HAVING");
        Assert.AreEqual(8, await context.Items.Where(i => i.Prices.Contains((decimal)i.Other * 1.1m) && i.Prices.Contains((decimal)i.Small) && (i.Stored / i.Divisor * 2m + 1m) * 2m > 1m).ExecuteDeleteAsync(), "ExecuteDelete");
        await Closed(connectionString);
    }

    /// <summary>
    /// What the order rests on: with the conversion a statement costs what it cost with the cast, to the last digit of EXPLAIN. The
    /// server decides how it counts a value of the join beside the row, so this is asked of every version CI runs on.
    /// </summary>
    [TestMethod]
    public async Task AConvertedFilter_CostsWhatItDidWithTheCast()
    {
        ContainerLifecycle.RequireServer();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await CompositionDatabase.Create("published_cost");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        await context.Database.ExecuteSqlRawAsync("ANALYZE");
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var (found, unchanged) = (new List<string>(), 0);

        foreach (var (query, casts) in new (IQueryable<Item>, string[])[]
                 {
                     (context.Items.Where(i => i.Prices.Contains((decimal)i.Weight) && i.Stored / i.Divisor > 1m), ["i.\"Weight\"::numeric"]),
                     (context.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Stored / i.Divisor > 1m), ["i.\"Small\"::numeric"]),
                     (context.Items.Where(i => i.Set.Contains(i.Lesser) && i.Stored / i.Divisor > 1m), ["i.\"Lesser\"::numeric"]),
                     (context.Items.Where(i => i.Prices.Contains((decimal)i.Small * 1.1m) && i.Stored / i.Divisor > 1m), ["(i.\"Small\"::numeric * 1.1)"]),
                     (context.Items.Where(i => i.Prices.Contains(1m / (decimal)i.Weight) && i.Stored / i.Divisor > 1m), ["(1.0 / i.\"Weight\"::numeric)"]),
                     (context.Items.Where(i => i.Prices.Contains(Math.Round((decimal)i.Weight, 1)) && i.Stored / i.Divisor > 1m), ["round(i.\"Weight\"::numeric, 1)"]),
                     (context.Items.Where(i => i.Prices.Contains(i.Stored) && (int)(decimal)i.Weight > i.Id), ["i.\"Weight\"::numeric::integer"]),
                     (context.Items.Where(i => i.Prices.Contains(i.Stored) && (decimal)i.Weight > i.Scaled), ["i.\"Weight\"::numeric(10,2)"]),
                     (context.Items.Where(i => i.Prices.Contains((decimal)i.Weight - 1m) && i.Prices.Contains((decimal)i.Small)), ["(i.\"Weight\"::numeric - 1.0)", "i.\"Small\"::numeric"])
                 })
        {
            var (now, before) = (query.ToQueryString(), "");
            // On .NET 10 the float alone is converted, the last of them.
            before = Published(now, now.Contains("AS vc1", StringComparison.Ordinal) ? casts : [casts[^1]]);
            if (before == now) unchanged++;
            else if (await Cost(now) != await Cost(before)) found.Add($"{await Cost(before)} / {await Cost(now)}: {before}");
        }

        // .NET 10 converts a double as PostgreSQL does, so those stay EF Core's.
        Assert.AreEqual((decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A) != 0.1m ? 0 : 5, unchanged, "statements without a converted value");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(connectionString);

        async Task<string> Cost(string sql)
        {
            await using var plan = new NpgsqlCommand("EXPLAIN " + sql, connection);
            return Regex.Match((string)(await plan.ExecuteScalarAsync())!, @"cost=\S+").Value;
        }
    }

    /// <summary>The statement with each cast where its value stands, and without the joins that compute them.</summary>
    private static string Published(string sql, string[] casts)
    {
        for (int at; (at = sql.IndexOf("LEFT JOIN LATERAL (", StringComparison.Ordinal)) >= 0;)
        {
            var (end, depth) = (sql.IndexOf('(', at), 0);
            do depth += sql[end++] switch { '(' => 1, ')' => -1, _ => 0 };
            while (depth > 0);
            var name = Regex.Match(sql[end..], @"^ AS (vc\d+) ON TRUE\s*");
            var cast = casts[int.Parse(name.Groups[1].Value[2..], CultureInfo.InvariantCulture)];
            sql = Regex.Replace(sql[..at] + sql[(end + name.Length)..], $@"(?:\w+\()+{name.Groups[1].Value}\.x\)+", match => cast + new string(')', Math.Max(0, match.Value.Count(c => c == ')') - match.Value.Count(c => c == '('))));
        }

        return sql;
    }

    /// <summary>The indexes the published statement used are used, of the converted condition and of the one beside it, and Any stays a join.</summary>
    [TestMethod]
    public async Task TheIndexesOfBothConditions_AreUsed()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("published_index");
        await using var context = new ItemContext(connectionString);
        await Seed(context);
        await context.Database.ExecuteSqlRawAsync("CREATE INDEX by_prices ON \"Items\" USING gist (\"Prices\"); CREATE INDEX by_big ON \"Items\" (\"Big\"); ANALYZE");

        await Plan("by_prices", from i in context.Items from o in context.Items where i.Prices.Contains((decimal)o.Small) && i.Stored / o.Divisor > 1m select i.Id);
        await Plan("by_big", context.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Big == 77).Select(i => i.Id));
        await Plan("by_big", context.Items.Where(i => i.Id > 0).Union(context.Items.Where(i => i.Id > 6)).Where(i => i.Prices.Contains((decimal)i.Small) && i.Big == 77).Select(i => i.Id));
        await Plan("PK_Items", context.Parts.Join(context.Items.Where(i => i.Prices.Contains((decimal)i.Small)), p => p.ItemId, i => i.Id, (p, i) => i).Where(i => i.Stored / i.Divisor > 1m).Select(i => i.Id));
        await Plan("Semi Join", context.Items.Where(i => context.Parts.Any(p => p.ItemId == i.Id && i.Prices.Contains((decimal)i.Small))).Select(i => i.Id));
        await Plan("Semi Join", context.Items.Where(i => context.Parts.Any(p => p.ItemId == i.Id && i.Prices.Contains((decimal)(i.Small * p.Factor)) && p.Value / i.Divisor > 1m)).Select(i => i.Id));
        await Closed(connectionString);

        async Task Plan(string part, IQueryable<int> query)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var plan = new NpgsqlCommand("SET enable_seqscan = off; EXPLAIN " + query.ToQueryString(), connection);
            var lines = new List<string>();
            await using (var reader = await plan.ExecuteReaderAsync())
                while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
            StringAssert.Contains(string.Join(Environment.NewLine, lines), part);
        }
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
                Id = id, Weight = bad ? 500.5 : 2.5, Small = bad ? 500.5f : 2.5f, Other = bad ? 500.5f : 2.5f, Lesser = bad ? 500.5m : 2.5m, Same = bad ? 500.5m : 1m, Stored = id % 2 == 0 ? 2.5m : 3m, Divisor = bad ? 0m : 2m, Whole = bad ? 0 : 2,
                Negative = bad ? -4 : 4, Big = bad ? int.MaxValue : 5, Huge = bad ? 1e300 : 5, Text = bad ? "x" : "5", Day = bad ? 40 : 4, Low = bad ? 9m : 1m, High = bad ? 1m : 9m
            });
            context.Parts.Add(new Part { Id = id, ItemId = id, Value = 9m, Divisor = bad ? 0m : 1m });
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

        public float Factor { get; set; } = 1;

        /// <summary>Zero for an item every condition excludes.</summary>
        public decimal Divisor { get; set; }
    }

    public sealed class Item
    {
        public int Id { get; set; }

        public bool Marked { get; set; }

        public double Weight { get; set; }

        public float Small { get; set; }

        public float Other { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Lesser { get; set; }

        public decimal Same { get; set; }

        public decimal Stored { get; set; }

        /// <summary><c>numeric(10,2)</c>.</summary>
        public decimal Scaled { get; set; }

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
            modelBuilder.Entity<Item>().Property(i => i.Scaled).HasPrecision(10, 2);
            modelBuilder.Entity<Part>().Property(p => p.Id).ValueGeneratedNever();
        }
    }
}
