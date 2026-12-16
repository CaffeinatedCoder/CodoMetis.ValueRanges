using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A statement that asks a computed value of a float range or set computes <c>float</c> as .NET does everywhere else in it
/// too (#1016): typing the constants beside the question only would have moved <c>x.V == x.Small + 0.1f</c> from every row
/// to none. Each statement runs over the table and over the loaded rows.
/// </summary>
[TestClass]
public sealed class FloatStatementParityTests
{
    private static readonly Float32Range Wide = Float32Range.CreateFinite(-50000f, 50000f);

    /// <summary>
    /// Every row source a value can come through, with every second condition on it, the question in the filter or only
    /// in what the query returns.
    /// </summary>
    [TestMethod]
    public async Task AFloatQuestion_LeavesEveryOtherConditionOnTheValue_AsMemoryAnswersIt()
    {
        ContainerLifecycle.RequireServer();
        var (connectionString, rows) = await Seeded("float_statement_conditions");
        await using var context = new StatementContext(connectionString);
        var held = new Mismatches(rows, context);
        var constant = 0.1f;

        (string Name, Expression<Func<Carried, bool>> Where)[] conditions =
        [
            ("V == Small + 0.1f", x => x.V == x.Small + 0.1f), ("V <= Small + 0.1f", x => x.V <= x.Small + 0.1f), ("V != Small + 0.1f", x => x.V != x.Small + 0.1f),
            ("V == Small + parameter", x => x.V == x.Small + constant), ("V + 1f == Small + 0.1f + 1f", x => x.V + 1f == x.Small + 0.1f + 1f), ("V - 0.1f == Small", x => x.V - 0.1f == x.Small),
            ("V == 0.6f", x => x.V == 0.6f), ("V <= 0.6f", x => x.V <= 0.6f), ("V >= 0.6f", x => x.V >= 0.6f), ("V != 0.6f", x => x.V != 0.6f), ("V in a list", x => new[] { 0.6f, 0.3f }.Contains(x.V)),
            ("V > 0.6f ? V : 0.6f", x => (x.V > 0.6f ? x.V : 0.6f) == 0.6f), ("Max(V, 0.6f)", x => Math.Max(x.V, 0.6f) == 0.6f), ("V * 3f", x => x.V * 3f == (x.Small + 0.1f) * 3f),
            ("V == Sum", x => x.V == x.Sum), ("Sum == Small + 0.1f", x => x.Sum == x.Small + 0.1f), ("Sum >= Small + 0.1f", x => x.Sum >= x.Small + 0.1f), ("Small == 0.2f", x => x.Small == 0.2f), ("Small <= 0.2f", x => x.Small <= 0.2f),
            ("Wider == V", x => x.Wider == x.V), ("Wider == Small + 0.1f", x => x.Wider == x.Small + 0.1f), ("Wider >= Small + 0.1f", x => x.Wider >= x.Small + 0.1f), ("Wider == 0.6f", x => x.Wider == 0.6f),
            ("Computed == Small + 0.1", x => x.Computed == x.Small + 0.1), ("Computed >= V", x => x.Computed >= x.V), ("Wider - V == 0", x => x.Wider - x.V == 0),
            ("(double)V", x => (double)x.V == (double)(x.Small + 0.1f)), ("(decimal)V", x => (decimal)x.V == (decimal)(x.Small + 0.1f)), ("V.ToString()", x => x.V.ToString() == (x.Small + 0.1f).ToString())
        ];

        foreach (var (source, carried) in Sources)
        {
            foreach (var (condition, where) in conditions)
            {
                await held.Agree($"{source}, {condition}", q => carried(q).Where(x => Wide.Contains(x.V)).Where(where).Select(x => x.Id));
                await held.Agree($"{source}, {condition}, the question returned", q => carried(q).Where(where).Select(x => new { x.Id, In = Wide.Contains(x.V) }));
            }

            await held.Agree($"{source}, a correlated Any", q => carried(q).Where(x => Wide.Contains(x.V) && q.Any(o => o.Small + 0.1f == x.V)).Select(x => x.Id));
            await held.Agree($"{source}, a correlated Any over double precision", q => carried(q).Where(x => Wide.Contains(x.V) && q.Any(o => o.Wider == x.V)).Select(x => x.Id));
            await held.Agree($"{source}, Contains of a subquery", q => carried(q).Where(x => Wide.Contains(x.V) && q.Select(o => o.Small + 0.1f).Contains(x.V)).Select(x => x.Id));
            await held.Agree($"{source}, a join on the sum", q => carried(q).Where(x => Wide.Contains(x.V)).Join(q, x => x.V, o => o.Small + 0.1f, (x, o) => new { x.Id, Other = o.Id }));
            await held.Agree($"{source}, a join on the stored sum", q => carried(q).Where(x => Wide.Contains(x.V)).Join(q, x => x.V, o => o.Sum, (x, o) => new { x.Id, Other = o.Id }));
            await held.Agree($"{source}, Intersect", q => carried(q).Where(x => Wide.Contains(x.V)).Select(x => new { x.Id, x.V }).Intersect(q.Select(r => new { r.Id, V = r.Small + 0.1f })).Select(x => x.Id));
            await held.Agree($"{source}, Except", q => carried(q).Where(x => Wide.Contains(x.V)).Select(x => new { x.Id, x.V }).Except(q.Where(r => r.Id > 100).Select(r => new { r.Id, V = r.Small + 0.1f })).Select(x => x.Id));
            await held.Agree($"{source}, GroupBy the value", q => carried(q).Where(x => Wide.Contains(x.V)).GroupBy(x => x.V).Select(g => new { g.Key, N = g.Count() }));
            await held.Agree($"{source}, Sum beside Max", q => carried(q).Where(x => Wide.Contains(x.V)).GroupBy(x => x.K).Select(g => new { g.Key, Sum = g.Sum(x => x.V), Max = g.Max(x => x.V), Average = g.Average(x => x.V) }));
            await held.Agree($"{source}, the value", q => carried(q).Where(x => Wide.Contains(x.V)).Select(x => new { x.Id, x.V, Next = x.V + 1f, Wider = (double)x.V }));
        }

        // Arms that mix real and double precision.
        var arms = new (string Name, Func<IQueryable<Row>, IQueryable<Widened>> Arm)[]
        {
            ("Small + 0.1f", q => q.Select(r => new Widened { Id = r.Id, Small = r.Small, Wider = r.Wider, Weights = r.Weights, V = r.Small + 0.1f })),
            ("Small", q => q.Select(r => new Widened { Id = r.Id, Small = r.Small, Wider = r.Wider, Weights = r.Weights, V = r.Small })),
            ("Wider", q => q.Select(r => new Widened { Id = r.Id, Small = r.Small, Wider = r.Wider, Weights = r.Weights, V = r.Wider })),
            ("Small + 0.1", q => q.Select(r => new Widened { Id = r.Id, Small = r.Small, Wider = r.Wider, Weights = r.Weights, V = r.Small + 0.1 }))
        };
        foreach (var (one, first) in arms)
        foreach (var (two, second) in arms)
        {
            await held.Agree($"Concat of {one} and {two}, asked", q => first(q).Concat(second(q)).Where(x => x.Weights.Contains(x.V)).Select(x => x.Id));
            await held.Agree($"Concat of {one} and {two}, == Small + 0.1f", q => first(q).Concat(second(q)).Where(x => x.Weights.Contains(x.V) && x.V == x.Small + 0.1f).Select(x => x.Id));
            await held.Agree($"Concat of {one} and {two}, == Wider", q => first(q).Concat(second(q)).Where(x => x.Weights.Contains(x.V) && x.V == x.Wider).Select(x => x.Id));
        }

        held.Judge(atLeast: 500);
    }

    /// <summary>
    /// A <c>sum</c> over <c>float</c> adds in <c>double precision</c> and is rounded once, as <c>Enumerable.Sum</c> does: over
    /// a column with nulls, over no rows, with a condition, <c>Distinct</c>, projected, compared and asked of a range.
    /// </summary>
    [TestMethod]
    public async Task ASumBesideAFloatQuestion_AddsAsMemoryDoes_AndIsAFloat()
    {
        ContainerLifecycle.RequireServer();
        var (connectionString, rows) = await Seeded("float_statement_sum");
        await using var context = new StatementContext(connectionString);
        var held = new Mismatches(rows, context);

        IQueryable<Row> Asked(IQueryable<Row> q) => q.Where(r => Wide.Contains(r.Small));
        await held.Agree("a column", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Small) }));
        await held.Agree("a product", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Small * 0.1f) }));
        await held.Agree("a nullable column", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Maybe) }));
        await held.Agree("a nullable product", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Maybe * 0.1f) }));
        await held.Agree("a nullable column of nulls only", q => Asked(q).Where(r => r.Maybe == null).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Maybe) }));
        await held.Agree("a conditional", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Id % 2 == 0 ? r.Small * 0.1f : 0f) }));
        await held.Agree("a filtered group", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Where(r => r.Id % 2 == 0).Sum(r => r.Small * 0.1f) }));
        await held.Agree("a group filtered to nothing", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Where(r => r.Id < 0).Sum(r => r.Small * 0.1f) }));
        await held.Agree("Distinct", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Select(r => r.Small * 0.1f).Distinct().Sum() }));
        await held.Agree("a constant", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => 0.1f) }));
        await held.Agree("as double", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = (double)g.Sum(r => r.Small * 0.1f), W = g.Sum(r => (double)(r.Small * 0.1f)) }));
        await held.Agree("computed on", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, V = g.Sum(r => r.Small) + 0.1f, W = g.Sum(r => r.Small) / g.Count() }));
        await held.Agree("a correlated subquery", q => Asked(q).Select(r => new { r.Id, V = q.Where(o => o.K == r.K).Sum(o => o.Small * 0.1f) }));
        await held.Agree("beside Average, Min and Max", q => Asked(q).GroupBy(r => r.K).Select(g => new { g.Key, A = g.Average(r => r.Small * 0.1f), B = g.Average(r => r.Maybe), C = g.Min(r => r.Small * 0.1f), D = g.Max(r => r.Small * 0.1f) }));
        await held.Agree("compared with a stored one", q => q.Where(r => r.Total.Contains(q.Where(o => o.K == r.K).Sum(o => o.Small * 0.1f)) && r.Summed == q.Where(o => o.K == r.K).Sum(o => o.Small * 0.1f)).Select(r => r.Id));
        await held.Agree("asked of a range", q => q.GroupBy(r => new { r.K, r.Total }).Select(g => new { g.Key.K, g.Key.Total, V = g.Sum(r => r.Small * 0.1f) }).Where(x => x.Total.Contains(x.V)).Select(x => x.K));
        await held.Agree("an arm of a Concat", q => q.GroupBy(r => new { r.K, r.Total }).Select(g => new { g.Key.K, g.Key.Total, V = g.Sum(r => r.Small * 0.1f) }).Concat(q.Select(r => new { r.K, r.Total, V = r.Summed })).Where(x => x.Total.Contains(x.V)).Select(x => x.K));
        await held.Agree("ordered by", q => Asked(q).GroupBy(r => r.K).OrderBy(g => g.Sum(r => r.Small)).Select(g => g.Key).Take(7));
        held.Judge(atLeast: 18);

        // The whole table, and no rows at all.
        Assert.AreEqual(Asked(rows.AsQueryable()).Sum(r => r.Small * 0.1f), await Asked(context.Rows).SumAsync(r => r.Small * 0.1f), "the table");
        Assert.AreEqual(Asked(rows.AsQueryable()).Sum(r => r.Maybe), await Asked(context.Rows).SumAsync(r => r.Maybe), "the table, nullable");
        Assert.AreEqual(0f, await Asked(context.Rows).Where(r => r.Id < 0).SumAsync(r => r.Small * 0.1f), "no rows");
        Assert.AreEqual(0f, await Asked(context.Rows).Where(r => r.Id < 0).SumAsync(r => r.Maybe), "no rows, nullable");

        // The column is real on the server, so it compares with a stored float and joins a set operation as one.
        Assert.AreEqual("real", await Read(
            connectionString, $"SELECT pg_typeof(x.\"V\")::text FROM ({Inlined(Asked(context.Rows).GroupBy(r => r.K).Select(g => new { V = g.Sum(r => r.Small * 0.1f) }))}) AS x LIMIT 1"));
    }

    /// <summary>
    /// What an <c>ExecuteUpdate</c> stores beside a float question: a <c>float</c> and a <c>double</c> as memory computes
    /// them, a <c>decimal</c> to the six digits PostgreSQL converts <c>real</c> to. An <c>ExecuteDelete</c> removes memory's rows.
    /// </summary>
    [TestMethod]
    public async Task AStatementThatWritesBesideAFloatQuestion_StoresWhatMemoryComputes()
    {
        ContainerLifecycle.RequireServer();
        var (connectionString, rows) = await Seeded("float_statement_setters");
        await using var context = new StatementContext(connectionString);

        await context.Rows.Where(r => Wide.Contains(r.Small)).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Sum, r => r.Small * 0.3f)
            .SetProperty(r => r.Maybe, r => r.Small + 0.7f)
            .SetProperty(r => r.Wider, r => r.Small * 0.3f)
            .SetProperty(r => r.Computed, r => r.Small * 0.3)
            .SetProperty(r => r.Dec, r => (decimal)(r.Small * 0.3f))
            .SetProperty(r => r.Plain, r => (decimal)r.Small)
            .SetProperty(r => r.Text, r => (r.Small * 0.3f).ToString())
            .SetProperty(r => r.Ratio, r => Float32Range.CreateFinite(r.Small * 0.3f, r.Small * 0.3f, true, true)));

        var stored = await context.Rows.AsNoTracking().ToDictionaryAsync(r => r.Id);
        foreach (var row in rows)
        {
            var (now, product) = (stored[row.Id], row.Small * 0.3f);
            Assert.AreEqual(product, now.Sum, $"row {row.Id}, a float");
            Assert.AreEqual(row.Small + 0.7f, now.Maybe, $"row {row.Id}, a nullable float");
            Assert.AreEqual((double)product, now.Wider, $"row {row.Id}, a float widened");
            Assert.AreEqual(row.Small * 0.3, now.Computed, $"row {row.Id}, a double");
            Assert.AreEqual(SixDigits(product), now.Dec, $"row {row.Id}, a computed decimal");
            Assert.AreEqual(SixDigits(row.Small), now.Plain, $"row {row.Id}, a stored float as decimal");
            Assert.AreEqual(product, float.Parse(now.Text, CultureInfo.InvariantCulture), $"row {row.Id}, text");
            Assert.AreEqual(Float32Range.CreateFinite(product, product, true, true), now.Ratio, $"row {row.Id}, a range");
        }

        // From a joined source, and over a value that comes through one.
        await context.Rows.Join(context.Rows.Select(o => new { o.Id, V = o.Small + 0.1f }).Distinct(), r => r.Id, o => o.Id, (r, o) => new { r, o.V })
                     .Where(x => Wide.Contains(x.V) && x.V == x.r.Small + 0.1f)
                     .ExecuteUpdateAsync(s => s.SetProperty(x => x.r.Sum, x => x.V).SetProperty(x => x.r.Wider, x => x.V).SetProperty(x => x.r.Dec, x => (decimal)x.V));
        stored = await context.Rows.AsNoTracking().ToDictionaryAsync(r => r.Id);
        foreach (var row in rows)
        {
            var sum = row.Small + 0.1f;
            Assert.AreEqual((sum, (double)sum, SixDigits(sum)), (stored[row.Id].Sum, stored[row.Id].Wider, stored[row.Id].Dec), $"row {row.Id}, joined");
        }

        await context.Rows.Where(r => Wide.Contains(r.Small) && r.Wider <= r.Small + 0.1f && r.Small <= 0.2f).ExecuteDeleteAsync();
        CollectionAssert.AreEqual(
            rows.Where(r => !(r.Small <= 0.2f)).Select(r => r.Id).Order().ToList(),
            await context.Rows.Select(r => r.Id).OrderBy(id => id).ToListAsync(), "ExecuteDelete");

        // On 10.x a float goes to decimal as EF Core converts it, real to numeric, which keeps six significant digits. .NET 10
        // keeps seven, and main's way through double precision fifteen, which changed answers 10.7.0 gets right (#1051).
        static decimal SixDigits(float value) => decimal.Parse(value.ToString("G6", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A typed constant leaves a comparison with a column its index: on <c>real</c>, on <c>double precision</c>, in an
    /// <c>IN</c>, under a partial index, and in a join, whose plan is asked with sequential scans made expensive.
    /// </summary>
    [TestMethod]
    public async Task AComparisonBesideAFloatQuestion_KeepsItsIndex()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("float_statement_index");
        await using var context = new StatementContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Rows" ("Id", "K", "Small", "Maybe", "Sum", "Summed", "Wider", "Computed", "Dec", "Plain", "Text", "Ratio", "Total", "Weights")
            SELECT i, i % 7, i / 1000.0, NULL, i / 1000.0, 0, i / 1000.0, 0, 0, 0, '', 'empty', 'empty', '{{}}' FROM generate_series(1, 20000) AS i;
            CREATE INDEX on_small ON "Rows" ("Small");
            CREATE INDEX on_wider ON "Rows" ("Wider");
            CREATE INDEX on_sum_partly ON "Rows" ("Sum") WHERE "Sum" > 19.5;
            ANALYZE "Rows";
            """);

        var inlined = 12.5f;
        foreach (var (what, index, query) in new (string, string, IQueryable)[]
                 {
                     ("real = constant", "on_small", context.Rows.Where(r => r.Small == 12.5f && Wide.Contains(r.Wider > 1 ? r.Small : r.Sum)).Select(r => r.Id)),
                     ("real range", "on_small", context.Rows.Where(r => r.Small > 12.5f && r.Small <= 12.6f && Wide.Contains(r.Sum)).Select(r => r.Id)),
                     ("real in a list", "on_small", context.Rows.Where(r => new[] { 12.5f, 0.6f }.Contains(r.Small) && Wide.Contains(r.Sum)).Select(r => r.Id)),
                     ("real = an inlined parameter", "on_small", context.Rows.Where(r => r.Small == EF.Constant(inlined) && Wide.Contains(r.Sum)).Select(r => r.Id)),
                     ("double precision = a float constant", "on_wider", context.Rows.Where(r => r.Wider == 12.5f && Wide.Contains(r.Sum)).Select(r => r.Id)),
                     ("double precision = an inlined float", "on_wider", context.Rows.Where(r => r.Wider == EF.Constant(inlined) && Wide.Contains(r.Sum)).Select(r => r.Id)),
                     ("a partial index", "on_sum_partly", context.Rows.Where(r => r.Sum > 19.9f && Wide.Contains(r.Small)).Select(r => r.Id)),
                     ("a join on a computed value", "on_small", context.Rows.Where(r => r.Id < 5 && Wide.Contains(r.Sum)).Select(r => new { r.Id, V = r.Sum + 0.5f }).Distinct().Join(context.Rows, x => x.V, o => o.Small, (x, o) => o.Id)),
                     ("a join on a computed value, double precision", "on_wider", context.Rows.Where(r => r.Id < 5 && Wide.Contains(r.Sum)).Select(r => new { r.Id, V = (double)(r.Sum + 0.5f) }).Distinct().Join(context.Rows, x => x.V, o => o.Wider, (x, o) => o.Id))
                 })
        {
            var plan = await Read(connectionString, $"EXPLAIN {Inlined(query)}");
            StringAssert.Contains(plan, index, $"{what}: {plan}");
            StringAssert.Contains(plan, "Index Cond", $"{what}: {plan}");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>The query's SQL with its one kind of parameter, the range <see cref="Wide"/>, written in, for a statement around it.</summary>
    private static string Inlined(IQueryable query)
    {
        var sql = string.Join('\n', query.ToQueryString().Split('\n').Where(line => !line.StartsWith("--", StringComparison.Ordinal)));
        return System.Text.RegularExpressions.Regex.Replace(sql, "@[A-Za-z_0-9]+", "'[-50000,50000)'::float4range");
    }

    private static async Task<string> Read(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return string.Join('\n', lines);
    }

    private static readonly (string Name, Func<IQueryable<Row>, IQueryable<Carried>> Carry)[] Sources =
    [
        ("a limited projection", q => Sum(q).OrderBy(x => x.Id).Take(1000)),
        ("a Distinct projection", q => Sum(q).Distinct()),
        ("Concat, the sum first", q => Sum(q).Concat(Plain(q.Where(r => r.Id % 3 == 0)))),
        ("Concat, the sum last", q => Plain(q.Where(r => r.Id % 3 == 0)).Concat(Sum(q))),
        ("Union of a limited arm", q => Sum(q).OrderBy(x => x.Id).Take(1000).Union(Plain(q.Where(r => r.Id < 0)))),
        ("a GroupBy key", q => q.GroupBy(r => new { r.Id, r.K, r.Small, r.Sum, r.Wider, r.Computed, V = r.Small + 0.1f }).Select(g => new Carried { Id = g.Key.Id, K = g.Key.K, Small = g.Key.Small, Sum = g.Key.Sum, Wider = g.Key.Wider, Computed = g.Key.Computed, V = g.Key.V })),
        ("an array element", q => q.Select(r => new { r.Id, r.K, r.Small, r.Sum, r.Wider, r.Computed, Vs = new[] { r.Small, r.Small + 0.1f } }).Distinct().OrderBy(x => x.Id).Take(1000)
                                   .Select(x => new Carried { Id = x.Id, K = x.K, Small = x.Small, Sum = x.Sum, Wider = x.Wider, Computed = x.Computed, V = x.Vs[1] })),
        ("a joined source", q => q.Join(q.Select(o => new { o.Id, V = o.Small + 0.1f }).Distinct(), r => r.Id, o => o.Id, (r, o) => new Carried { Id = r.Id, K = r.K, Small = r.Small, Sum = r.Sum, Wider = r.Wider, Computed = r.Computed, V = o.V })),
        ("a stored column", Plain)
    ];

    private static IQueryable<Carried> Sum(IQueryable<Row> rows)
        => rows.Select(r => new Carried { Id = r.Id, K = r.K, Small = r.Small, Sum = r.Sum, Wider = r.Wider, Computed = r.Computed, V = r.Small + 0.1f });

    private static IQueryable<Carried> Plain(IQueryable<Row> rows)
        => rows.Select(r => new Carried { Id = r.Id, K = r.K, Small = r.Small, Sum = r.Sum, Wider = r.Wider, Computed = r.Computed, V = r.Small });

    private static async Task<(string ConnectionString, List<Row> Rows)> Seeded(string database)
    {
        var connectionString = await CompositionDatabase.Create(database);
        var random = new Random(1016);
        var rows = new List<Row>();
        for (var i = 1; i <= 300; i++)
        {
            // Round values first, whose sums meet the constants the conditions ask for; then the values that differ by one ulp.
            var small = i switch { 1 => -0.1f, 2 => 0.5f, 3 => 0.2f, < 40 => i / 10f, < 60 => (i - 50) / 4f, _ => (float)(random.NextDouble() * 2 - 1) };
            rows.Add(new Row
            {
                Id = i, K = i % 7, Small = small, Maybe = i % 7 == 6 || i % 5 == 0 ? null : small, Sum = small + 0.1f, Wider = small + 0.1f, Computed = small + 0.1,
                Weights = Float64Set.From([small + 0.1f, small, small + 0.1])
            });
        }

        foreach (var group in rows.GroupBy(r => r.K))
        {
            var sum = group.Sum(r => r.Small * 0.1f);
            foreach (var row in group) (row.Summed, row.Total) = (sum, Float32Range.CreateFinite(sum, sum, true, true));
        }

        await using var context = new StatementContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        context.Rows.AddRange(rows);
        await context.SaveChangesAsync();
        return (connectionString, rows);
    }

    /// <summary>The queries whose rows differ from memory's, compared as multisets of their text.</summary>
    private sealed class Mismatches(List<Row> rows, StatementContext context)
    {
        private readonly List<string> _found = [];
        private int _compared;

        public async Task Agree<T>(string what, Func<IQueryable<Row>, IQueryable<T>> query)
        {
            var expected = query(rows.AsQueryable()).AsEnumerable().Select(Text).Order(StringComparer.Ordinal).ToList();
            List<string> answered;
            try { answered = [.. (await query(context.Rows.AsNoTracking()).ToListAsync()).Select(Text).Order(StringComparer.Ordinal)]; }
            catch (Exception e) when (e is PostgresException or InvalidOperationException) { _found.Add($"{what}: {e.Message.Split('\n')[0]}"); return; }

            _compared++;
            var missing = new List<string>(answered);
            if (expected.SequenceEqual(answered)) return;
            var first = expected.FirstOrDefault(row => !missing.Remove(row)) ?? "only extra rows";
            _found.Add($"{what}: {expected.Count} rows in memory, {answered.Count} in the database, {first}");
        }

        public void Judge(int atLeast)
        {
            Assert.IsEmpty(_found, $"{_found.Count} queries differ from memory:{Environment.NewLine}{string.Join(Environment.NewLine, _found.Take(60))}");
            Assert.IsGreaterThanOrEqualTo(atLeast, _compared, "Too few queries ran.");
        }

        private static string Text<T>(T row) => string.Create(CultureInfo.InvariantCulture, $"{row}");
    }

    public sealed class Carried
    {
        public int Id { get; set; }

        public int K { get; set; }

        public float Small { get; set; }

        public float Sum { get; set; }

        public double Wider { get; set; }

        public double Computed { get; set; }

        public float V { get; set; }
    }

    public sealed class Widened
    {
        public int Id { get; set; }

        public float Small { get; set; }

        public double Wider { get; set; }

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double V { get; set; }
    }

    public sealed class Row
    {
        public int Id { get; set; }

        public int K { get; set; }

        public float Small { get; set; }

        public float? Maybe { get; set; }

        /// <summary><c>Small + 0.1f</c>.</summary>
        public float Sum { get; set; }

        /// <summary>The group's sum of <c>Small * 0.1f</c>.</summary>
        public float Summed { get; set; }

        /// <summary><c>Small + 0.1f</c>, widened.</summary>
        public double Wider { get; set; }

        /// <summary><c>Small + 0.1</c>.</summary>
        public double Computed { get; set; }

        public decimal Dec { get; set; }

        public decimal Plain { get; set; }

        public string Text { get; set; } = "";

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        /// <summary>Holds <see cref="Summed"/> alone.</summary>
        public Float32Range Total { get; set; } = Float32Range.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;
    }

    private sealed class StatementContext(string connectionString) : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float4range", "real");
            modelBuilder.Entity<Row>().Property(r => r.Id).ValueGeneratedNever();
        }
    }
}
