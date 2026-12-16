using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// How a part of a temporal value finds out that the value is this library's (#1011): over the query as EF Core translates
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

    private sealed class StayContext(bool filtered = false, Type? replace = null) : DbContext
    {
        public DbSet<Stayed> Stays => Set<Stayed>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges())
                          .ReplaceService<IModelCacheKeyFactory, PerFilterModel>();
            if (replace == typeof(IRelationalParameterBasedSqlProcessorFactory))
                optionsBuilder.ReplaceService<IRelationalParameterBasedSqlProcessorFactory, PlainProcessorFactory>();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            if (filtered) modelBuilder.Entity<Stayed>().HasQueryFilter(s => s.Stay.UpperBound()!.Value.Month == 12);
        }

        public bool Filtered => filtered;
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
