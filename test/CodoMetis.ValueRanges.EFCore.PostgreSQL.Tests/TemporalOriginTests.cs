using System.Linq.Expressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// How a part of a temporal value finds out that the value is this library's (#1056, #1011 on <c>main</c>): over the query as EF Core translates
/// it, query filters included, and in the finished statement for a derived table's column. What the parts answer is
/// <c>DatePartExtremeParityTests</c>'s, against PostgreSQL.
/// </summary>
[TestClass]
public sealed class TemporalOriginTests
{
    [TestMethod]
    public void APartInAQueryFilter_IsAnsweredAsInAQuery()
    {
        using var context = new StayContext(filtered: true);
        StringAssert.Contains(context.Stays.Select(s => s.Id).ToQueryString(), "isfinite(");
    }

    [TestMethod]
    public void APlainColumn_IsLeftToNpgsql_BesideABound()
    {
        using var context = new StayContext();
        var sql = context.Stays.Select(s => new { s.Day, End = s.Stay.UpperBound() }).Distinct().Where(x => x.Day.Month == 12).Select(x => x.End).ToQueryString();
        Assert.IsFalse(sql.Contains("isfinite(", StringComparison.Ordinal), sql);
        Assert.IsFalse(sql.Contains(TemporalOrigin.Placeholder, StringComparison.Ordinal), sql);
    }

    /// <summary>Without the processor nothing decides a derived table's column, and PostgreSQL refuses the placeholder.</summary>
    [TestMethod]
    public void AReplacedProcessorFactory_SendsThePlaceholder()
    {
        using var context = new StayContext(replace: typeof(IRelationalParameterBasedSqlProcessorFactory));
        StringAssert.Contains(OfADerivedColumn(context), TemporalOrigin.Placeholder + "(");
    }

    /// <summary>What is made of a bound, but is none: a span, and a date made of its numbers.</summary>
    [TestMethod]
    public void ASpanOrADateMadeOfNumbers_IsNoBound()
    {
        using var context = new StayContext();
        var made = context.Stays.Select(s => new DateOnly(s.Stay.UpperBound()!.Value.Year, 1, 1).Month).ToQueryString();
        StringAssert.Contains(made, "date_part('month', make_date(");
        var span = context.Stays.Select(s => (s.Wall.UpperBound()!.Value - s.Wall.LowerBound()!.Value).TotalDays).ToQueryString();
        Assert.IsFalse(span.Contains("isfinite(", StringComparison.Ordinal), span);
    }

    /// <summary>A query an application's interceptor compiles during ours, on the same thread, does not change how ours is read.</summary>
    [TestMethod]
    [DataRow(false, DisplayName = "one that runs")]
    [DataRow(true, DisplayName = "one that fails to translate")]
    public void AQueryCompiledInBetween_LeavesTheOuterOneAsItIs(bool fails)
    {
        var inner = 0;
        using var context = new StayContext(nested: () =>
        {
            if (inner++ > 0) return;
            using var other = new StayContext();
            if (fails) Assert.ThrowsExactly<InvalidOperationException>(() => other.Stays.Where(s => s.Day.ToString("zz") == "q").ToQueryString());
            else other.Stays.Select(s => s.Day.Month).ToQueryString();
        });
        StringAssert.Contains(OfADerivedColumn(context), "isfinite(");
        Assert.AreEqual(1, inner);
    }

    /// <summary>
    /// A step computed from the value itself reads it several times, and each step within a step all of that again. Past a
    /// size the part is the SQL 10.7.0 wrote, and so is every later one.
    /// </summary>
    [TestMethod]
    public void AStepOfAPlainColumn_KeepsItsOwnNullTest()
    {
        // Npgsql 10.0.4 writes the hours as an operator node of its own, @n || ' hours' (the newest-patch leg of CI).
        using var context = new StayContext();
        var n     = -1;
        var both  = context.Stays.Where(s => s.Id > 4).Concat(context.Stays.Where(s => s.Id < 2));
        var alone = both.Where(s => s.Day.ToDateTime(TimeOnly.MinValue).AddHours(n).Month != 3).ToQueryString();
        var test  = alone[(alone.LastIndexOf("WHERE ", StringComparison.Ordinal) + "WHERE ".Length)..].Trim();
        StringAssert.Contains(both.Where(s => s.Day.ToDateTime(TimeOnly.MinValue).AddHours(n).Month != 3 && s.Stay.LowerBound()!.Value.Month > 0).ToQueryString(), "WHERE " + test + " AND ");
    }

    [TestMethod]
    public void APlainPart_KeepsItsOwnNullTest()
    {
        using var context = new StayContext();
        var sql = context.Stays.Where(s => s.Id > 4).Concat(context.Stays.Where(s => s.Id < 2))
                         .Where(s => s.Day.Month != 3 && s.Stay.LowerBound()!.Value.Month > 0).ToQueryString();
        // What EF Core writes for the column with no bound in the query, which 10.7.0 wrote beside one too.
        var alone = context.Stays.Where(s => s.Id > 4).Concat(context.Stays.Where(s => s.Id < 2)).Where(s => s.Day.Month != 3).ToQueryString();
        var test  = alone[(alone.LastIndexOf("WHERE ", StringComparison.Ordinal) + "WHERE ".Length)..].Trim();
        StringAssert.StartsWith(test, "date_part('month', u.\"Day\")::int <> 3");
        StringAssert.Contains(sql, "WHERE " + test + " AND ");
    }

    /// <summary>
    /// A step computed from the value itself reads it several times, and each step within a step all of that again. Past a
    /// size the part is the SQL 10.7.0 wrote, and so is every later one: 10.7.0 answers such a query, so it is not refused (#1082).
    /// </summary>
    [TestMethod]
    public void StepsWithinSteps_AreWrittenAsNpgsqlWritesThem_BeforeTheirSqlGrowsTooLarge()
    {
        using var context = new StayContext();
        var days = context.Stays.Select(s => s.Stay.LowerBound()!.Value);
        for (var i = 1; i <= 6; i++)
        {
            days = days.Select(d => d.AddDays(1 - d.Day));
            var sql = days.ToQueryString();
            Assert.AreEqual(i <= 4, sql.Contains("isfinite(", StringComparison.Ordinal), $"{i} steps");
            Assert.IsLessThan(250_000, sql.Length, $"{i} steps");
        }

        // A plain column is Npgsql's, however deep, where its own table is seen. After a set operation it is counted as a
        // bound would be, because only the finished statement tells the two apart.
        days = context.Stays.Where(s => s.Stay.LowerBound() != null).Select(s => s.Day);
        for (var i = 0; i < 5; i++) days = days.Select(d => d.AddDays(1 - d.Day));
        Assert.IsFalse(days.ToQueryString().Contains("isfinite(", StringComparison.Ordinal));
    }

    /// <summary>The provider's own plugins are asked after this package's, whichever way round the two were added.</summary>
    [TestMethod]
    public void ThePartTranslator_IsTheFirstPlugin()
    {
        using var context = new StayContext();
        Assert.AreEqual("MemberPlugin", context.GetService<IEnumerable<IMemberTranslatorPlugin>>().First().GetType().Name);
        Assert.AreEqual("MethodPlugin", context.GetService<IEnumerable<IMethodCallTranslatorPlugin>>().First().GetType().Name);
    }

    /// <summary>The column is typed by the plain date of the first side, so only what the derived table projects tells.</summary>
    private static string OfADerivedColumn(StayContext context)
        => context.Stays.Select(s => (DateOnly?)s.Day).Concat(context.Stays.Select(s => s.Stay.UpperBound())).Where(u => u!.Value.Month == 12).ToQueryString();

    private sealed class Stayed
    {
        public int Id { get; set; }

        public DateRange Stay { get; set; } = DateRange.Empty;

        public DateOnly Day { get; set; }

        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
    }

    private sealed class StayContext(bool filtered = false, Type? replace = null, Action? nested = null) : DbContext
    {
        public DbSet<Stayed> Stays => Set<Stayed>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges())
                          .ReplaceService<IModelCacheKeyFactory, PerFilterModel>();
            if (nested is not null) optionsBuilder.AddInterceptors(new Compiles(nested));
            if (replace == typeof(IRelationalParameterBasedSqlProcessorFactory))
                optionsBuilder.ReplaceService<IRelationalParameterBasedSqlProcessorFactory, PlainProcessorFactory>();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            if (filtered) modelBuilder.Entity<Stayed>().HasQueryFilter(s => s.Stay.UpperBound()!.Value.Month == 12);
        }

        public bool Filtered => filtered;
    }

    private sealed class Compiles(Action nested) : IQueryExpressionInterceptor
    {
        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        {
            nested();
            return queryExpression;
        }
    }

    private sealed class PerFilterModel : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), (context as StayContext)?.Filtered, designTime);
    }

    private sealed class PlainProcessorFactory(RelationalParameterBasedSqlProcessorDependencies dependencies) : IRelationalParameterBasedSqlProcessorFactory
    {
        public RelationalParameterBasedSqlProcessor Create(RelationalParameterBasedSqlProcessorParameters parameters)
            => new PlainProcessor(dependencies, parameters);

        private sealed class PlainProcessor(RelationalParameterBasedSqlProcessorDependencies dependencies, RelationalParameterBasedSqlProcessorParameters parameters)
            : RelationalParameterBasedSqlProcessor(dependencies, parameters);
    }
}
