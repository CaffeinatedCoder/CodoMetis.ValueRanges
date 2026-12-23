using System.Data.Common;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using static CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests.ConditionOrderCases;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Which statement keeps the SQL 10.8.0 sent, byte for byte: one that holds a converted value and something that can raise in places
/// PostgreSQL can move (#1074). Every statement is written twice, with the conversion and with the step switched off.
/// </summary>
[TestClass]
public sealed class ConditionOrderSqlTests
{
    [TestMethod]
    public void AStatementThatCanRaise_KeepsItsSqlByteForByte_AndAnyOtherIsConverted()
    {
        using var context = Create();
        using var plain   = Create();
        var (found, kept, converted) = (new List<string>(), 0, 0);

        foreach (var (guarded, guard) in Guards)
            foreach (var (what, second, raises) in Raising.Select(one => (one.Name, one.Value, true)).Concat(ConditionOrderCases.Harmless.Select(one => (one.Name, one.Value, false))))
            {
                var both = Both(guard, second);
                foreach (var (place, movable, query) in Places)
                    Held($"{guarded}, {what}, {place}", raises && (movable || what == Queried), c => query(c.Items, c.Parts, guard, second, both).ToQueryString());
                Held($"{guarded}, {what}, ExecuteDelete", raises, c => Sent(() => c.Items.Where(both).ExecuteDelete()));
                Held($"{guarded}, {what}, ExecuteUpdate", raises, c => Sent(() => c.Items.Where(both).ExecuteUpdate(s => s.SetProperty(i => i.Marked, true))));
                Held($"{guarded}, {what}, a setter", what == Queried, c => Sent(() => c.Items.Where(guard).ExecuteUpdate(s => s.SetProperty(i => i.Marked, second))));
                // PostgreSQL runs no UPDATE in parallel, so what a setter costs changes no plan.
                Held($"{guarded}, {what}, beside a setter", false, c => Sent(() => c.Items.Where(second).ExecuteUpdate(s => s.SetProperty(i => i.Marked, guard))));
            }

        Assert.IsEmpty(found, $"{found.Count} of {kept + converted}:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(30))}");
        Assert.IsGreaterThan(2_600, kept);
        Assert.IsGreaterThan(2_000, converted);

        void Held(string what, bool keeps, Func<ConditionContext, string> write)
        {
            var (now, before) = Twice(context, plain, write);
            // .NET 10 converts a double as PostgreSQL does.
            keeps |= !DecimalSql.IsExact && what.StartsWith(OfADouble + ",", StringComparison.Ordinal);
            _ = keeps ? kept++ : converted++;
            if (keeps != (now == before)) found.Add($"{what}: {(keeps ? "converted" : "kept")}");
        }
    }

    /// <summary>A question, a comparison, a sum, an UPDATE and a union with nothing to convert in them are the statements they were.</summary>
    [TestMethod]
    public void AStatementWithNothingToConvert_IsUntouched()
    {
        using var context = Create();
        using var plain   = Create();

        foreach (var (what, second) in Raising.Concat(ConditionOrderCases.Harmless))
            foreach (var (place, _, query) in Places)
            {
                System.Linq.Expressions.Expression<Func<Item, bool>> asked = i => i.Prices.Contains(i.Stored);
                var (now, before) = Twice(context, plain, c => query(c.Items, c.Parts, asked, second, Both(asked, second)).ToQueryString());
                Assert.AreEqual(before, now, $"{what}, {place}");
            }
    }

    [TestMethod]
    public void AQueryNobodyHasRead_AndAVirtualColumn_KeepPostgreSqlsCast()
    {
        foreach (var (source, keeps) in new[] { (Source.Table, false), (Source.View, true), (Source.Query, true), (Source.Function, true), (Source.VirtualColumn, false), (Source.TableNamingAView, false) })
        {
            using var context = Create(source);
            using var plain   = Create(source);

            var (now, before) = Twice(context, plain, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small)).Select(i => i.Id).ToQueryString());
            Assert.AreEqual(keeps, now == before, $"{source}: {now}");

            // The column is computed where a condition reads it. The model says so for a declared one, and nothing does for a view's.
            (now, before) = Twice(context, plain, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small) && i.Ratio > 1m).Select(i => i.Id).ToQueryString());
            Assert.AreEqual(keeps || source is Source.VirtualColumn, now == before, $"{source}, its quotient: {now}");
        }

        using var raw      = Create();
        using var rawPlain = Create();
        var (sent, was) = Twice(raw, rawPlain, c => c.Items.FromSqlRaw("SELECT * FROM divided").Where(i => i.Prices.Contains((decimal)i.Small)).Select(i => i.Id).ToQueryString());
        Assert.AreEqual(was, sent, "FromSql");
    }

    /// <summary>The largest <c>double</c> cast to <c>numeric</c> has no room in a <c>double precision</c>, which PostgreSQL compares it in beside one.</summary>
    [TestMethod]
    public void ACastComparedInDoublePrecision_KeepsPostgreSqlsCast()
    {
        using var context = Create();
        using var plain   = Create();

        foreach (var (what, keeps, query) in new (string, bool, Func<ConditionContext, IQueryable<int>>)[]
                 {
                     ("a cast to double", true, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small) && (double)(decimal)i.Small < 9).Select(i => i.Id)),
                     ("a column of a derived table", true, c => c.Items.Select(i => new { i.Id, i.Prices, i.Huge, X = (decimal)i.Small }).Distinct().OrderBy(x => x.Id).Take(50).Where(x => x.Prices.Contains(x.X) && (double)x.X < 9).Select(x => x.Id)),
                     // EF Core gives the cast the column's type, so the published SQL casts a double to real, which has no room for it.
                     ("a double beside a real", true, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small) && (decimal)i.Weight != i.Lesser).Select(i => i.Id)),
                     ("both brought to numeric", false, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small) && (decimal)i.Small != i.Lesser).Select(i => i.Id)),
                     ("a stored decimal beside a double", false, c => c.Items.Where(i => i.Prices.Contains((decimal)i.Small) && (double)i.Stored < i.Weight && i.Lesser < i.Stored).Select(i => i.Id))
                 })
        {
            var (now, before) = Twice(context, plain, c => query(c).ToQueryString());
            Assert.AreEqual(keeps, now == before, $"{what}: {now}");
        }
    }

    /// <summary>What the list tells by a form and not by a name: a document's number, an index, a pattern, a cast, a sum of doubles.</summary>
    [TestMethod]
    public void AFormThatCanRaise_KeepsPostgreSqlsCast_AndItsHarmlessSiblingDoesNot()
    {
        using var context = Odd();
        using var plain   = Odd();
        var found = new List<string>();

        foreach (var (what, raises, second) in Forms.Concat(Named))
        {
            var now = Written(context);
            DecimalConversion.IsOff.Value = true;
            var before = Written(plain);
            DecimalConversion.IsOff.Value = false;
            if (raises != (now == before)) found.Add($"{what}: {(raises ? "converted" : "kept")}: {before}");

            string Written(OddContext from) => from.Odds.Where(o => o.Prices.Contains((decimal)o.Small)).Where(second).Select(o => o.Id).ToQueryString();
        }

        // A column of a set operation has one type for both of its queries.
        foreach (var (what, keeps, other) in new (string, bool, System.Linq.Expressions.Expression<Func<Odd, Priced>>)[] { ("a product", true, o => new Priced { Id = o.Id, Prices = o.Prices, Small = o.Small, Fee = o.Vast * o.Vast }), ("a stored one", false, o => new Priced { Id = o.Id, Prices = o.Prices, Small = o.Small, Fee = o.A }) })
            foreach (var (name, both) in new (string, Func<IQueryable<Priced>, IQueryable<Priced>, IQueryable<Priced>>)[] { ("UNION", Queryable.Union), ("UNION ALL", Queryable.Concat), ("EXCEPT", Queryable.Except), ("INTERSECT", Queryable.Intersect) })
            {
                var now = Written(context);
                DecimalConversion.IsOff.Value = true;
                var before = Written(plain);
                DecimalConversion.IsOff.Value = false;
                if (keeps != (now == before)) found.Add($"{name} of a real and {what}: {(keeps ? "converted" : "kept")}: {before}");

                string Written(OddContext from) => both(from.Odds.Select(o => new Priced { Id = o.Id, Prices = o.Prices, Small = o.Small, Fee = o.Lesser }), from.Odds.Select(other)).Where(o => o.Prices.Contains((decimal)o.Small)).Select(o => new { o.Id, o.Fee }).ToQueryString();
            }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));

        static OddContext Odd() => new(new DbContextOptionsBuilder().UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges()).EnableServiceProviderCaching(false).Options);
    }

    /// <summary>What PostgreSQL computes in a type of the consumer's is not known, whatever the property is.</summary>
    [TestMethod]
    public void AComputationInAnUnknownType_KeepsPostgreSqlsCast()
    {
        using var context = new PricedContext();
        using var plain   = new PricedContext();

        foreach (var (what, query) in new (string, Func<PricedContext, IQueryable<Priced>>)[]
                 {
                     ("a sum", c => c.Rows.Where(r => r.Prices.Contains((decimal)r.Weight) && r.Fee + r.Fee > 1m)), ("a comparison", c => c.Rows.Where(r => r.Prices.Contains((decimal)r.Weight) && r.Fee > r.Other)),
                     ("a pick", c => c.Rows.Where(r => r.Prices.Contains((decimal)r.Weight) && Math.Max(r.Fee, r.Other) > 1m)), ("its absolute value", c => c.Rows.Where(r => r.Prices.Contains((decimal)r.Weight) && Math.Abs(r.Fee) > 1m))
                 })
        {
            var now = query(context).ToQueryString();
            DecimalConversion.IsOff.Value = true;
            var before = query(plain).ToQueryString();
            DecimalConversion.IsOff.Value = false;
            Assert.AreEqual(before, now, what);
        }
    }

    private sealed class Priced
    {
        public int Id { get; set; }

        public float Weight { get; set; }

        public float Small { get; set; }

        /// <summary><c>price</c>, a domain.</summary>
        public decimal Fee { get; set; }

        public decimal Other { get; set; }

        public DecimalRange Prices { get; set; } = DecimalRange.Empty;
    }

    private sealed class PricedContext : DbContext
    {
        public DbSet<Priced> Rows => Set<Priced>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges()).EnableServiceProviderCaching(false);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Priced>().Property(p => p.Fee).HasColumnType("price");
            modelBuilder.Entity<Priced>().Property(p => p.Other).HasColumnType("price");
        }
    }

    /// <summary>A type the list was not shown for is not taken for one it was: a domain has checks, <c>money</c> overflows.</summary>
    [TestMethod]
    public void AStoreType_IsReadFromItsName()
    {
        foreach (var (name, kind) in new[]
                 {
                     ("numeric", StoreKind.Numeric), ("numeric(10,2)", StoreKind.Numeric), ("double precision", StoreKind.Double), ("real", StoreKind.Real), ("bigint", StoreKind.Integer), ("character varying(50)", StoreKind.Text), ("timestamp(3) with time zone", StoreKind.Plain),
                     ("numrange", StoreKind.Range), ("nummultirange", StoreKind.Multirange), ("numeric(10,2)[]", StoreKind.Array), ("money", StoreKind.Other), ("price", StoreKind.Other), ("price[]", StoreKind.Other), ("jsonb", StoreKind.Other), ("numeric[][]", StoreKind.Other), ("", StoreKind.Other)
                 })
            Assert.AreEqual(kind, StoreKinds.Of(name), name);
    }

    /// <summary>Of all the nodes EF Core and Npgsql have, those listed. A new one is not.</summary>
    [TestMethod]
    public void OnlyTheseNodes_AreListedWhateverTheyHold()
    {
        var nodes = new[] { typeof(SqlExpression).Assembly, typeof(NpgsqlDbContextOptionsBuilderExtensions).Assembly, typeof(ConditionOrder).Assembly }
                   .SelectMany(assembly => assembly.GetTypes()).Where(type => type.IsAssignableTo(typeof(SqlExpression)) && !type.IsAbstract).ToList();
        Assert.IsGreaterThan(28, nodes.Count);
        CollectionAssert.AreEquivalent(
            new[] { "CaseExpression", "DistinctExpression", "ExistsExpression", "InExpression", "PgArrayIndexExpression", "PgNewArrayExpression", "RowNumberExpression", "RowValueExpression", "SqlConstantExpression", "SqlParameterExpression" },
            nodes.Where(EntityFrameworkCore.PostgreSQL.Query.Harmless.Nodes.Contains).Select(type => type.Name).ToList());
    }

    private static (string Now, string Before) Twice(ConditionContext context, ConditionContext plain, Func<ConditionContext, string> write)
    {
        var now = write(context);
        DecimalConversion.IsOff.Value = true;
        try { return (now, write(plain)); }
        finally { DecimalConversion.IsOff.Value = false; }
    }

    private static string Sent(Action command) => Assert.ThrowsExactly<InvalidOperationException>(command).Message;

    /// <summary>Services of its own, because EF Core keeps the SQL of a query it has seen.</summary>
    private static ConditionContext Create(Source source = Source.Table)
        => new(new DbContextOptionsBuilder().UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges().SetPostgresVersion(18, 0)).EnableServiceProviderCaching(false).ReplaceService<IModelCacheKeyFactory, BySource>()
              .AddInterceptors(new StopBeforeTheCommand()).Options, source);

    private sealed class StopBeforeTheCommand : DbCommandInterceptor
    {
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
            => eventData.CommandSource is CommandSource.ExecuteDelete or CommandSource.ExecuteUpdate ? throw new InvalidOperationException(result.CommandText) : result;
    }
}
