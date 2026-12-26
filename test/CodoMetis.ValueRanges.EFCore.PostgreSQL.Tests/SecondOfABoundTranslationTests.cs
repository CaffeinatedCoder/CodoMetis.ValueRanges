using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.ExpressionTranslators.Internal;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The SQL of <c>Second</c> of a date or time read out of a range or a set (#1156, #989). Npgsql writes
/// <c>date_part('second', x)::int</c>, whose cast rounds, so 30.75 seconds are 31. Of a value of this library the seconds
/// are floored first, in every clause; a plain column's stay Npgsql's. What the SQL answers is
/// <c>SecondOfABoundParityTests</c>'s, against PostgreSQL.
/// </summary>
[TestClass]
public sealed class SecondOfABoundTranslationTests
{
    private const string Rounded = "date_part('second', ";
    private const string Whole   = "floor(date_part('second', ";

    public static IEnumerable<object[]> OfTheLibrary()
    {
        yield return Case("a bound, selected", c => c.Calls.Select(r => r.Wall.UpperBound()!.Value.Second));
        yield return Case("a bound, as a nullable", c => c.Calls.Select(r => (int?)r.Wall.UpperBound()!.Value.Second));
        yield return Case("a bound, filtered by", c => c.Calls.Where(r => r.Wall.UpperBound()!.Value.Second == 30));
        yield return Case("a bound, ordered by", c => c.Calls.OrderBy(r => r.Wall.LowerBound()!.Value.Second));
        yield return Case("a bound, grouped by", c => c.Calls.GroupBy(r => r.Wall.UpperBound()!.Value.Second).Select(g => new { g.Key, N = g.Count() }));
        yield return Case("a bound, joined on", c => c.Calls.Join(c.Calls, r => r.Wall.UpperBound()!.Value.Second, r => r.Id, (a, b) => a.Id));
        yield return Case("a bound a day on", c => c.Calls.Select(r => r.Wall.UpperBound()!.Value.AddDays(1).Second));
        yield return Case("a bound's date and a fraction on", c => c.Calls.Select(r => r.Wall.UpperBound()!.Value.Date.AddSeconds(0.75).Second));
        yield return Case("Clamp", c => c.Calls.Select(r => r.Wall.Clamp(r.Created)!.Value.Second));
        yield return Case("an offset bound", c => c.Calls.Select(r => r.Moment.UpperBound()!.Value.Second));
        yield return Case("an offset bound as a DateTime", c => c.Calls.Where(r => r.Moment.UpperBound()!.Value.UtcDateTime.Second == 30));
        yield return Case("the time of a bound", c => c.Calls.Select(r => TimeOnly.FromDateTime(r.Wall.UpperBound()!.Value).Second));
        yield return Case("a bound of a time range", c => c.Calls.Select(r => r.Hours.UpperBound()!.Value.Second));
        yield return Case("a bound of a time range, filtered by", c => c.Calls.Where(r => r.Hours.LowerBound()!.Value.Second < 30));
        yield return Case("a bound of a range set", c => c.Calls.Select(r => r.Walls.UpperBound()!.Value.Second));
        yield return Case("an element of a set", c => c.Calls.Where(r => r.Times.Values.Any(t => t.Second == 30)));
        yield return Case("an element of a time set", c => c.Calls.Where(r => r.Clocks.Values.Count(t => t.Second == 30) > 0));
        yield return Case("a bound through Distinct()", c => c.Calls.Select(r => new { r.Created, End = r.Wall.UpperBound() }).Distinct().Select(x => x.End!.Value.Second));
        yield return Case("a bound of a Concat with a column", c => c.Calls.Select(r => (DateTime?)r.Created).Concat(c.Calls.Select(r => r.Wall.UpperBound())).Select(d => d!.Value.Second));
    }

    public static IEnumerable<object[]> Plain()
    {
        yield return Case("a timestamp column", c => c.Calls.Select(r => r.Created.Second));
        yield return Case("a timestamp column, filtered by", c => c.Calls.Where(r => r.Created.Second == 30));
        yield return Case("a time column", c => c.Calls.Select(r => r.Clock.Second));
        yield return Case("a timestamptz column", c => c.Calls.Select(r => r.At.Second));
        yield return Case("a column beside a bound, through Distinct()", c => c.Calls.Select(r => new { r.Created, End = r.Wall.UpperBound() }).Distinct().Select(x => x.Created.Second));
        // After a set operation only the finished statement tells a plain column from a bound: both readings are kept until then.
        yield return Case("a column of a Concat, in a query that reads a bound elsewhere",
            c => c.Calls.Where(r => r.Wall.UpperBound() != null).Select(r => r.Created).Concat(c.Calls.Select(r => r.Created)).Select(d => d.Second));
    }

    private static object[] Case(string name, Func<CallContext, IQueryable> query) => [name, query];

    [TestMethod]
    [DynamicData(nameof(OfTheLibrary))]
    public void SecondOfAValueOfThisLibrary_IsFlooredBeforeTheCast(string name, Func<CallContext, IQueryable> query)
    {
        using var context = new CallContext();
        var sql = query(context).ToQueryString();

        Assert.IsGreaterThan(0, Count(sql, Whole), $"{name}: no floored second in\n{sql}");
        Assert.AreEqual(0, CastWithoutFloor(sql), $"{name}: a second that is cast without floor in\n{sql}");
    }

    /// <summary>The whole part, with the conversions on: the floor stands inside Npgsql's cast, in the finite arm, and the extremes are memory's constants.</summary>
    [TestMethod]
    public void SecondOfABound_IsNpgsqlsSqlWithAFloorInsideTheCast()
    {
        using var context = new CallContext();
        var sql = context.Calls.Select(r => r.Wall.UpperBound()!.Value.Second).ToQueryString();
        StringAssert.Contains(sql, "floor(date_part('second', upper(c.\"Wall\")))::int");
    }

    [TestMethod]
    [DynamicData(nameof(Plain))]
    public void SecondOfAPlainColumn_IsNpgsqls(string name, Func<CallContext, IQueryable> query)
    {
        using var context = new CallContext();
        var sql = query(context).ToQueryString();

        Assert.IsGreaterThan(0, CastWithoutFloor(sql), $"{name}: no second as Npgsql writes it in\n{sql}");
        Assert.AreEqual(0, Count(sql, Whole), $"{name}: a plain column's second is floored in\n{sql}");
    }

    /// <summary>
    /// Steps within steps grow too large to write with their arms, and are then the SQL Npgsql writes of a plain value (#1082).
    /// The seconds of a bound are floored in that SQL too.
    /// </summary>
    [TestMethod]
    public void SecondOfABound_IsFloored_WhereItsStepsAreWrittenAsNpgsqlWritesThem()
    {
        using var context = new CallContext();
        var steps = context.Calls.Select(r => r.Wall.LowerBound()!.Value);
        for (var i = 0; i < 6; i++) steps = steps.Select(d => d.AddDays(1 - d.Day));
        var sql = steps.Select(d => d.Second).ToQueryString();

        Assert.IsFalse(sql.Contains("isfinite(", StringComparison.Ordinal), "the steps are written with their arms, so this is not the case the test is for");
        Assert.IsGreaterThan(0, Count(sql, Whole), sql);
        Assert.AreEqual(0, CastWithoutFloor(sql), sql);
    }

    /// <summary>The other parts are whole numbers already, and stay as Npgsql writes them.</summary>
    [TestMethod]
    public void MinuteOfABound_IsNotFloored()
    {
        using var context = new CallContext();
        var sql = context.Calls.Select(r => r.Wall.UpperBound()!.Value.Minute).ToQueryString();
        StringAssert.Contains(sql, "date_part('minute', ");
        Assert.IsFalse(sql.Contains("floor(", StringComparison.Ordinal), sql);
    }

    /// <summary>
    /// An answer of the provider that is neither its cast over <c>date_part('second', …)</c> nor floored is not passed on: nobody
    /// has shown that it cuts the fraction off. The query names it.
    /// </summary>
    [TestMethod]
    public void AFormOfSecondTheLibraryDoesNotKnow_IsRefused()
    {
        using var context = new CallContext(otherSeconds: true);

        var bound = Assert.ThrowsExactly<InvalidOperationException>(() => context.Calls.Select(r => r.Wall.UpperBound()!.Value.Second).ToQueryString());
        StringAssert.Contains(bound.Message, "Cannot read Second of a value of a range or set in the database");
        StringAssert.Contains(bound.Message, "seconds_of(");

        var time = Assert.ThrowsExactly<InvalidOperationException>(() => context.Calls.Where(r => r.Hours.UpperBound()!.Value.Second == 1).ToQueryString());
        StringAssert.Contains(time.Message, "seconds_of(");

        // A plain column's is the provider's own, which this package never sees.
        StringAssert.Contains(context.Calls.Select(r => r.Created.Second).ToQueryString(), Rounded);
    }

    /// <summary>How often <paramref name="sql"/> casts <c>date_part('second', …)</c> itself to <c>integer</c>. A test for NULL reads it without a cast.</summary>
    private static int CastWithoutFloor(string sql)
    {
        var count = 0;
        for (var at = sql.IndexOf(Rounded, StringComparison.Ordinal); at >= 0; at = sql.IndexOf(Rounded, at + Rounded.Length, StringComparison.Ordinal))
        {
            var depth = 1;
            var end   = at + Rounded.Length;
            for (; end < sql.Length && depth > 0; end++) depth += sql[end] == '(' ? 1 : sql[end] == ')' ? -1 : 0;
            if (sql.AsSpan(end).StartsWith("::int", StringComparison.Ordinal)) count++;
        }

        return count;
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    public sealed class Call
    {
        public int Id { get; set; }

        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;

        public DateTimeOffsetRange Moment { get; set; } = DateTimeOffsetRange.Empty;

        public TimeRange Hours { get; set; } = TimeRange.Empty;

        public DateTimeRangeSet Walls { get; set; } = DateTimeRangeSet.Empty;

        public DateTimeSet Times { get; set; } = DateTimeSet.Empty;

        public TimeSet Clocks { get; set; } = TimeSet.Empty;

        public DateTime Created { get; set; }

        public DateTimeOffset At { get; set; }

        public TimeOnly Clock { get; set; }
    }

    public sealed class CallContext(bool otherSeconds = false) : DbContext
    {
        public DbSet<Call> Calls => Set<Call>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges().ConfigureDataSource(source => source.EnableUnmappedTypes()));
            if (otherSeconds) optionsBuilder.ReplaceService<IMemberTranslatorProvider, OtherSeconds>();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.Entity<Call>().Property(r => r.Created).HasColumnType("timestamp without time zone");
        }
    }

    /// <summary>
    /// Npgsql's provider, but one that writes <c>Second</c> another way where this package's plugin asks it. It is Npgsql's own
    /// type because Npgsql's translating visitor casts the service to it.
    /// </summary>
#pragma warning disable EF1001 // Npgsql's member translator provider is the only one its visitor accepts; a test has no other way to change its answer.
    private sealed class OtherSeconds(
        RelationalMemberTranslatorProviderDependencies dependencies, IModel model, IRelationalTypeMappingSource typeMappingSource, IDbContextOptions contextOptions, ISqlExpressionFactory sql)
        : NpgsqlMemberTranslatorProvider(dependencies, model, typeMappingSource, contextOptions)
#pragma warning restore EF1001
    {
        private int _asked;

        public override SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
        {
            if (member.Name != nameof(DateTime.Second) || instance is null) return base.Translate(instance, member, returnType, logger);
            // The second call is the plugin's, which asks the provider for the part of the value.
            if (_asked > 0) return sql.Function("seconds_of", [instance], nullable: true, argumentsPropagateNullability: [true], typeof(int));

            _asked++;
            try { return base.Translate(instance, member, returnType, logger); }
            finally { _asked--; }
        }
    }
}
