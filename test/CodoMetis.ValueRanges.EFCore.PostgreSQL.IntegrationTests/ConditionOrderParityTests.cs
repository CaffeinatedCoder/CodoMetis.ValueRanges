using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using static CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests.ConditionOrderCases;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// No query 11.0.0 answered rightly raises or answers otherwise because a <c>double</c> or <c>float</c> in one of its conditions is
/// converted as .NET converts it (#1078). PostgreSQL runs conditions by cost, and the exact conversion is dear, so a division would run
/// before the condition that excludes a zero. <c>ConditionOrderSqlTests</c> holds which statements keep the published SQL.
/// </summary>
[TestClass]
public class ConditionOrderParityTests
{
    [TestMethod]
    [DataRow(0), DataRow(1), DataRow(2)]
    public async Task EveryPlaceOfAStatement_AnswersAsBefore_AndAsMemoryWhereItIsConverted(int part)
    {
        ContainerLifecycle.RequireServer();
        await using var context = await Seeded("condition_order");
        await using var plain   = Create(context.Database.GetConnectionString()!, isOwn: true);
        var (items, parts, found, compared) = (await context.Items.AsNoTracking().ToListAsync(), await context.Parts.AsNoTracking().ToListAsync(), new List<string>(), 0);

        foreach (var (guarded, guard, at) in Guards.Select((one, index) => (one.Name, one.Value, index)).Where(one => one.index % 3 == part))
            foreach (var (what, second) in Raising.Concat(Tests.ConditionOrderCases.Harmless))
            {
                var both = Both(guard, second);
                foreach (var (place, movable, query) in Places)
                    await Agree($"{guarded}, {what}, {place}", movable, () => Joined(query(items.AsQueryable(), parts.AsQueryable(), guard, second, both)),
                        async c => string.Join(' ', (await query(c.Items.AsNoTracking(), c.Parts, guard, second, both).ToListAsync()).Order()));

                await Agree($"{guarded}, {what}, ExecuteDelete", true, () => items.Count(both.Compile()).ToString(), c => Undone(c, () => c.Items.Where(both).ExecuteDeleteAsync()));
                await Agree($"{guarded}, {what}, ExecuteUpdate", true, () => items.Count(both.Compile()).ToString(), c => Undone(c, () => c.Items.Where(both).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marked, true))));
                await Agree($"{guarded}, {what}, a setter", false, () => items.Where(guard.Compile()).Count(second.Compile()).ToString(), c => Undone(c, async () =>
                {
                    await c.Items.Where(guard).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marked, second));
                    return await c.Items.CountAsync(i => i.Marked);
                }));
            }

        Assert.IsEmpty(found, $"{found.Count} of {compared}:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(30))}");
        Assert.IsGreaterThan(700, compared);
        await Closed(context);

        async Task Agree(string what, bool movable, Func<string> memory, Func<ConditionContext, Task<string>> database)
        {
            string expected;
            try { expected = memory(); }
            // Memory has no answer either.
            catch (Exception e) when (e is ArithmeticException or FormatException or ArgumentException or InvalidOperationException) { return; }

            compared++;
            var now = await Answer(() => database(context));
            if (now == expected) return;

            DecimalConversion.IsOff.Value = true;
            var before = await Answer(() => database(plain));
            DecimalConversion.IsOff.Value = false;
            // What is computed for the rows that are left can't raise for the others, whatever the published SQL did.
            if (before == expected || !movable) found.Add($"{what}: {expected} / {now}, before {before}");
        }
    }

    /// <summary>The blockers of the reviews of #1144. Published 11.0.0 answers each as memory does.</summary>
    [TestMethod]
    public async Task WhatTheReviewsFound_IsRight()
    {
        ContainerLifecycle.RequireServer();
        await using var context = await Seeded("condition_reviews");
        var (all, good) = (DecimalRange.CreateFinite(0m, 100m, true, true), string.Join(' ', Enumerable.Range(1, 12).Where(id => id % 3 != 0)));
        var (items, parts, guarded) = (context.Items, context.Parts, context.Items.Where(i => i.Prices.Contains((decimal)i.Small)));
        var found = new List<string>();

        // PostgreSQL moves the division into the view, or the table it names, and the condition beside it need not follow.
        await context.Database.ExecuteSqlRawAsync("""
            CREATE VIEW v_distinct AS SELECT DISTINCT * FROM "Items"; CREATE VIEW v_group AS SELECT * FROM "Items" GROUP BY "Id"; CREATE VIEW v_union AS SELECT * FROM "Items" UNION SELECT * FROM "Items" WHERE "Id" > 4;
            CREATE VIEW v_union_all AS SELECT * FROM "Items" WHERE "Id" <= 7 UNION ALL SELECT * FROM "Items" WHERE "Id" > 7; CREATE VIEW v_window AS SELECT *, row_number() OVER (PARTITION BY "Small", "Prices", "Stored", "Divisor" ORDER BY "Id") AS rn FROM "Items";
            CREATE VIEW v_join AS SELECT i.* FROM (SELECT DISTINCT * FROM "Items") i JOIN "Parts" p ON p."Id" = i."Id";
            """);
        foreach (var view in new[] { "v_distinct", "v_group", "v_union", "v_union_all", "v_window", "v_join" })
        {
            await using var viewed = Create(context.Database.GetConnectionString()!, table: view);
            await Right($"ToTable {view}", viewed.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Stored / i.Divisor > 1m).Select(i => i.Id));
        }

        foreach (var sql in new[] { "SELECT DISTINCT * FROM \"Items\"", "SELECT * FROM \"Items\" FOR UPDATE", "SELECT * FROM \"Items\" WHERE \"Id\" > 0", "WITH q AS (SELECT DISTINCT * FROM \"Items\") SELECT * FROM q" })
        {
            await Right(sql, items.FromSqlRaw(sql).Where(i => i.Prices.Contains((decimal)i.Small) && i.Stored / i.Divisor > 1m).Select(i => i.Id));
            await Right($"a UNION of {sql}", items.FromSqlRaw(sql).Where(i => i.Prices.Contains((decimal)i.Small)).Union(items.FromSqlRaw(sql).Where(i => i.Prices.Contains((decimal)i.Small))).Where(i => i.Stored / i.Divisor > 1m).Select(i => i.Id));
        }

        // A quotient of the outer row, asked of the inner rows of which none excludes it before.
        Equal("a quotient of the outer row", string.Join(' ', Enumerable.Range(1, 4).Select(id => id * 3)),
            await Answer(async () => Joined(await items.Where(i => !parts.Any(p => p.ItemId == i.Id && p.Divisor != 0m && all.Contains((decimal)i.Small / i.Divisor))).Select(i => i.Id).ToListAsync())));
        Equal("the same in a left join", string.Join(' ', Enumerable.Range(1, 12).Select(id => id % 3 == 0 ? -id : id).Order()),
            await Answer(async () => Joined(await items.SelectMany(i => parts.Where(p => p.ItemId == i.Id && p.Divisor != 0m && all.Contains((decimal)i.Small / i.Divisor)).DefaultIfEmpty(), (i, p) => p == null ? -i.Id : i.Id).ToListAsync())));

        var few = new List<int> { 0, 1, 2, 3, 4 };
        Equal("a list in an ExecuteDelete", "8", await Answer(() => Undone(context, () => items.Where(i => i.Prices.Contains((decimal)i.Small * 1.1m) && few.Contains(i.Id % i.Whole)).ExecuteDeleteAsync())));

        await Right("a Length", items.Union(items.Where(i => i.Id > 3)).Where(i => DecimalRange.CreateFinite(0m, (decimal)i.Small).Length < 100m && i.Numbers.Any(n => n / i.Divisor > 1m)).Select(i => i.Id));
        await Right("decimals kept as real", items.Join(parts, i => i.Id, p => p.ItemId, (i, p) => new { i, p }).Where(x => x.p.Divisor != 0m && x.i.Prices.Contains((decimal)x.i.Small * (x.i.Vast * x.i.Vast > 5m ? 9m : 1m) + 0m * x.p.Value)).Select(x => x.i.Id));

        // The largest int and one, which the type of a function's result once hid.
        await Right("a HAVING of integers", items.GroupBy(i => i.Id).Where(g => all.Contains((decimal)g.Max(i => i.Small)) && g.Max(i => i.Big) + 1 > 0).Select(g => g.Key));
        await Right("a HAVING of two integers", items.GroupBy(i => i.Id).Where(g => all.Contains((decimal)g.Max(i => i.Small)) && g.Max(i => i.Big) + g.Max(i => i.Big) > g.Min(i => i.Whole)).Select(g => g.Key));
        await Right("a HAVING", items.GroupBy(i => i.Id).Where(g => all.Contains((decimal)g.Max(i => i.Small)) && g.Sum(i => i.Stored) / g.Sum(i => i.Divisor) > 1m).Select(g => g.Key));
        await Right("a HAVING over keys", items.GroupBy(i => new { i.Id, i.Small, i.Stored, i.Divisor }).Where(g => all.Contains((decimal)g.Key.Small) && g.Key.Stored / g.Key.Divisor > 1m).Select(g => g.Key.Id));
        // PostgreSQL moves a HAVING over keys into WHERE, but not one that holds a subquery, as a rounded value does.
        await Right("an average beside a HAVING over keys", items.GroupBy(i => new { i.Id, i.Prices, i.Small }).Where(g => g.Key.Prices.Contains(Math.Round((decimal)g.Key.Small, 1))).Select(g => new { g.Key.Id, Is = g.Average(i => i.Stored / i.Divisor) > 0m }).Select(x => x.Is ? x.Id : 0));
        await Right("a quotient as the key", items.Where(i => i.Prices.Contains((decimal)i.Small)).GroupBy(i => new { i.Id, X = i.Stored / i.Divisor }).Where(g => g.Key.X > 1m).Select(g => g.Key.Id));

        await Right("Any", guarded.Where(i => parts.Any(p => i.Stored / i.Divisor > 1m)).Select(i => i.Id));
        await Right("Count", guarded.Where(i => parts.Count(p => p.Value > i.Stored / i.Divisor) > 0).Select(i => i.Id));
        await Right("NOT IN", guarded.Where(i => !parts.Select(p => p.Value).Contains(i.Stored / i.Divisor)).Select(i => i.Id));
        await Right("a table function", guarded.Where(i => context.PartsOver(i.Divisor).Any(p => p.Value > 0m)).Select(i => i.Id));
        await Right("a joined table's quotient", guarded.Join(parts, i => i.Id, p => p.ItemId, (i, p) => new { i, p }).Where(x => x.i.Prices.Contains((decimal)x.p.Factor / x.p.Divisor)).Select(x => x.i.Id));
        await Right("a quotient after a LIMIT", items.Union(items.Where(i => i.Id > 6)).OrderBy(i => i.Id).Take(50).Where(i => i.Prices.Contains((decimal)i.Small) && i.Prices.Contains((decimal)i.Small / i.Divisor)).Select(i => i.Id));

        // Two rows that differ in the digits of an equal number are one: nothing is added to a set operation.
        await context.Database.ExecuteSqlRawAsync("UPDATE \"Items\" SET \"Limit\" = 1.0 WHERE \"Id\" = 1; UPDATE \"Items\" SET \"Limit\" = 1.0000000000000000000000000 WHERE \"Id\" = 2");
        var (one, other) = (items.Where(i => i.Id == 1).Select(i => new { i.Limit, i.Prices, i.Small }), items.Where(i => i.Id == 2).Select(i => new { i.Limit, i.Prices, i.Small }));
        Equal("a UNION of equal numbers", "1", await Answer(async () => (await one.Union(other).Where(x => x.Prices.Contains((decimal)x.Small + x.Limit / 3m)).CountAsync()).ToString()));
        Equal("an EXCEPT of equal numbers", "0", await Answer(async () => (await one.Except(other).Where(x => x.Prices.Contains((decimal)x.Small + x.Limit / 3m)).CountAsync()).ToString()));

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(context);

        async Task Right(string what, IQueryable<int> query) => Equal(what, good, await Answer(async () => string.Join(' ', (await query.ToListAsync()).Order())));

        void Equal(string what, string expected, string answered)
        {
            if (answered != expected) found.Add($"{what}: {expected} / {answered}");
        }
    }

    /// <summary>What the list tells by a form: a document's number, an index, a pattern, a cast. Each raises for a row the filter excludes.</summary>
    [TestMethod]
    public async Task EveryForm_AnswersAsBefore()
    {
        ContainerLifecycle.RequireServer();
        await using var context = Odd(await CompositionDatabase.Create("condition_forms"));
        await context.Database.EnsureCreatedAsync();
        context.AddRange(Odds());
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var (found, good) = (new List<string>(), string.Join(' ', Enumerable.Range(1, 12).Where(id => id % 3 != 0)));

        foreach (var (what, raises, second) in Forms)
        {
            var guarded = context.Odds.Where(o => o.Prices.Contains((decimal)o.Small));
            var now     = await Answer(async () => string.Join(' ', (await guarded.Where(second).Select(o => o.Id).ToListAsync()).Order()));
            if (now != good) found.Add($"{what}: {now}");
            // Without the filter in front it does raise, or the row shows nothing. PostgreSQL 16 reads a LIKE only as far as it matches.
            if (raises && !(await Answer(async () => (await context.Odds.Where(second).CountAsync()).ToString())).Contains(':') && !what.Contains("pattern")) found.Add($"{what}: raises for no row");
        }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(context);

        static OddContext Odd(string connectionString)
        {
            var options = new DbContextOptionsBuilder();
            CompositionDatabase.Configure(options, connectionString);
            return new OddContext(options.Options);
        }
    }

    /// <summary>
    /// What is shown is computed for rows a <c>LIMIT</c> drops, and a subquery that reads no outer row before the first row, once the dearer
    /// condition brings PostgreSQL to another plan (the fourth review). The published SQL gets the plan that stops in time, and answers.
    /// </summary>
    [TestMethod]
    public async Task AnotherPlan_ComputesNothingThatRaises()
    {
        ContainerLifecycle.RequireServer();
        await using var context = await Seeded("condition_plans");
        // The divisors of the second half of the table are zero, as those of half the parts. A scan of 20,000 rows is worth a worker here.
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE one AS SELECT * FROM "Items" WHERE "Id" = 1; DELETE FROM "Items"; ALTER TABLE "Items" SET (autovacuum_enabled = off);
            DO $$ DECLARE names text := (SELECT string_agg(CASE column_name WHEN 'Id' THEN 'g' WHEN 'Day' THEN 'g % 20' WHEN 'Divisor' THEN 'CASE WHEN g <= 10000 THEN 2 ELSE 0 END' WHEN 'Small' THEN 'CASE WHEN g % 100 < 60 THEN 2.5 ELSE 500.5 END' ELSE quote_ident(column_name) END, ', ' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_name = 'Items');
            BEGIN EXECUTE 'INSERT INTO "Items" SELECT ' || names || ' FROM one, generate_series(1, 20000) g'; END $$;
            CREATE INDEX ON "Items" ("Day"); ANALYZE "Parts";
            """);
        await context.Database.ExecuteSqlRawAsync("VACUUM ANALYZE \"Items\"");
        var settings = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString()!) { Options = "-c min_parallel_table_scan_size=0 -c parallel_setup_cost=1000 -c jit=off" }.ConnectionString;
        await using var now    = Create(settings, isOwn: true);
        await using var before = Create(settings, isOwn: true);
        var (none, found) = (DecimalRange.CreateFinite(900m, 1000m, true, true), new List<string>());

        await Same("shown beside a LIMIT", "1.5", c => c.Items.Where(i => i.Day == 1 && i.Prices.Contains((decimal)i.Small)).OrderBy(i => i.Id).Take(1).Select(i => i.Stored / i.Divisor));
        await Same("shown beside a LIMIT, a product", "1.5", c => c.Items.Where(i => i.Day == 1 && i.Prices.Contains((decimal)i.Small * 1.1m)).OrderBy(i => i.Id).Take(1).Select(i => i.Stored / i.Divisor));
        await Same("shown by a subquery that stops", "1.5", c => c.Parts.Where(p => p.Id == 1).Select(p => c.Items.Where(i => i.Day == p.Id && i.Prices.Contains((decimal)i.Small * 1.1m)).OrderBy(i => i.Id).Select(i => i.Stored / i.Divisor).FirstOrDefault()));
        // No row is left, so memory never asks the part.
        await Same("shown by a subquery of its own", "", c => c.Items.Where(i => none.Contains((decimal)i.Small * 1.1m)).Select(i => i.Stored + c.Parts.Where(p => p.Id == 3).Select(p => p.Value / p.Divisor).FirstOrDefault()));
        await Same("the same beside a conversion that is shown", "", c => c.Items.Where(i => i.Stored + 0m > 5m && i.Limit + 0m > 5m && !i.Prices.IsEmpty()).Select(i => (decimal)i.Small * 1.1m + (decimal)i.Weight * 1.1m + c.Parts.Where(p => p.Id == 3).Select(p => p.Value / p.Divisor).FirstOrDefault()));

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(context);

        async Task Same(string what, string expected, Func<ConditionContext, IQueryable<decimal>> query)
        {
            var answered = await Asked(now);
            DecimalConversion.IsOff.Value = true;
            var published = await Asked(before);
            DecimalConversion.IsOff.Value = false;
            if (answered != expected || published != expected) found.Add($"{what}: {expected} / {answered}, published {published}");

            Task<string> Asked(ConditionContext from) => Answer(async () => string.Join(' ', (await query(from).ToListAsync()).Select(x => x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))));
        }
    }

    /// <summary>
    /// A view that divides raises for a row the query excludes, unless the statement keeps the published order. EF Core knows a view by
    /// <c>ToView</c>, and a virtual column by <c>HasComputedColumnSql</c>.
    /// </summary>
    [TestMethod]
    public async Task AViewThatDivides_IsRight_MappedAsAView_AndRaisesMappedAsATable()
    {
        ContainerLifecycle.RequireServer();
        await using var context = await Seeded("condition_views");
        var (connectionString, good) = (context.Database.GetConnectionString()!, string.Join(' ', Enumerable.Range(1, 12).Where(id => id % 3 != 0)));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var hasVirtual = connection.PostgreSqlVersion.Major >= 18;
        if (hasVirtual)
        {
            await using var create = new NpgsqlCommand("CREATE TABLE computed AS SELECT * FROM \"Items\"; ALTER TABLE computed DROP \"Ratio\"; ALTER TABLE computed ADD \"Ratio\" numeric GENERATED ALWAYS AS (\"Stored\" / \"Divisor\") VIRTUAL", connection);
            await create.ExecuteNonQueryAsync();
        }

        foreach (var source in new[] { Source.View, Source.Query, Source.Function, Source.VirtualColumn })
            if (source is not Source.VirtualColumn || hasVirtual) Assert.AreEqual(good, await Asked(Create(connectionString, source)), source.ToString());

        // The documented limit: "If you map a view with ToTable and the view itself can raise" (docs/efcore.md). A change here changes that sentence.
        foreach (var limit in hasVirtual ? new[] { "divided", "computed" } : ["divided"])
            StringAssert.StartsWith(await Asked(Create(connectionString, table: limit)), "22012", limit);
        await Closed(context);

        static async Task<string> Asked(ConditionContext viewed)
        {
            await using (viewed) return await Answer(async () => string.Join(' ', (await viewed.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Ratio > 1m).Select(i => i.Id).ToListAsync()).Order()));
        }
    }

    private static string Joined(IEnumerable<int> ids) => string.Join(' ', ids.ToList().Order());

    private static async Task<string> Answer(Func<Task<string>> database)
    {
        try { return await database(); }
        catch (Exception e) { return e.GetBaseException().Message.Split('\n')[0]; }
    }

    private static async Task<string> Undone(DbContext context, Func<Task<int>> command)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        return (await command()).ToString();
    }

    /// <param name="connectionString">The database.</param>
    /// <param name="source">What the items are read from.</param>
    /// <param name="table">What <c>ToTable</c> names.</param>
    /// <param name="isOwn">Services of its own, because EF Core keeps the SQL of a query it has seen.</param>
    private static ConditionContext Create(string connectionString, Source source = Source.Table, string? table = null, bool isOwn = false)
    {
        var options = new DbContextOptionsBuilder();
        CompositionDatabase.Configure(options, connectionString);
        return new ConditionContext(options.ReplaceService<IModelCacheKeyFactory, BySource>().EnableServiceProviderCaching(!isOwn).Options, source, table);
    }

    private static async Task<ConditionContext> Seeded(string name)
    {
        var context = Create(await CompositionDatabase.Create(name));
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync(Schema);
        context.AddRange(Rows());
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return context;
    }

    private static async Task Closed(DbContext context)
    {
        await using var connection = new NpgsqlConnection(context.Database.GetConnectionString());
        NpgsqlConnection.ClearPool(connection);
    }
}
