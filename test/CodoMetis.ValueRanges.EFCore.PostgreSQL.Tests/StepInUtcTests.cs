using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Which steps are written in UTC (#1056), in SQL. What they answer in a session whose clock changes is
/// <c>SessionZoneStepParityTests</c>'s, against PostgreSQL.
/// </summary>
[TestClass]
public sealed class StepInUtcTests
{
    [TestMethod]
    public void AStepFromABoundPlusASpan_IsMadeInUtc()
        => StringAssert.Contains(Sql(q => q.Select(r => r.Inst.LowerBound()!.Value + r.Step)),
                                 "((lower(r.\"Inst\") AT TIME ZONE 'UTC') + r.\"Step\") AT TIME ZONE 'UTC'");

    [TestMethod]
    public void AStepIntoARange_IsMadeInUtc()
        => StringAssert.Contains(Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddMonths(1)))),
                                 "r.\"Inst\" @> ((r.\"Dto\" AT TIME ZONE 'UTC') + INTERVAL '1 months') AT TIME ZONE 'UTC'");

    /// <summary>Steps that agree on one clock would not on two: a statement with a step of this library's makes all of them in UTC.</summary>
    [TestMethod]
    public void EveryStepOfTheStatement_IsMadeAlike()
    {
        var days = 1;
        var sql  = Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(days) == r.Other.AddDays(1)).Select(r => r.Other.AddMonths(1)));
        Assert.AreEqual(4, sql.Split(") AT TIME ZONE 'UTC'").Length - 1, sql);
        Assert.AreEqual(4, sql.Split("\" AT TIME ZONE 'UTC') + ").Length - 1, sql);
    }

    /// <summary>A step reaches a range or a set as a number or a span too.</summary>
    [TestMethod]
    public void APartOrADifferenceOfAStep_ReachesARange()
    {
        StringAssert.Contains(Sql(q => q.Where(r => r.Hours.Contains(r.Dto.AddDays(1).Hour))), "((r.\"Dto\" AT TIME ZONE 'UTC') + INTERVAL '1 days')");
        StringAssert.Contains(Sql(q => q.Where(r => r.Dto.AddDays(2) - r.Other == r.Inst.UpperBound()!.Value - r.Inst.LowerBound()!.Value)), "((r.\"Dto\" AT TIME ZONE 'UTC') + INTERVAL '2 days') AT TIME ZONE 'UTC'");
    }

    /// <summary>Hours are the same in every zone, and a plain column that meets nothing of this library's is Npgsql's.</summary>
    [TestMethod]
    [DataRow("constant hours")]
    [DataRow("hours from a parameter")]
    [DataRow("a constant span under a day")]
    [DataRow("a plain column beside a bound")]
    [DataRow("a clock time")]
    public void AnyOtherStep_IsLeftAsItIs(string which)
    {
        var hours = 5;
        Assert.IsFalse(which switch
        {
            "constant hours"                => Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddHours(30)))),
            "hours from a parameter"        => Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddHours(hours).AddMinutes(hours).AddSeconds(hours)))),
            "a constant span under a day"   => Sql(q => q.Where(r => r.Inst.Contains(r.Dto + new TimeSpan(5, 0, 0)))),
            "a plain column beside a bound" => Sql(q => q.Where(r => r.Inst.LowerBound() != null && r.Dto.AddDays(1) > r.Dto + r.Step).Select(r => r.Dto.AddMonths(1))),
            _                               => Sql(q => q.Select(r => r.Wall.LowerBound()!.Value + r.Step))
        } is var sql && sql.Contains("AT TIME ZONE", StringComparison.Ordinal), sql);
    }

    /// <summary>
    /// What means the session's clock keeps it (#1055): <c>LocalDateTime</c> and <c>ToLocalTime()</c>, which PostgreSQL is sent as the
    /// same cast EF Core writes for <c>(DateTime?)x.UtcDateTime</c>, and <c>ToUniversalTime()</c>, for each arm of a value of both kinds.
    /// </summary>
    [TestMethod]
    public void AConversionInTheSessionsTimeZone_StaysOne()
    {
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.LocalDateTime : null) ?? r.Wall.LowerBound()!.Value)), "THEN r.\"Dto\"::timestamp\n");
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.UtcDateTime.ToLocalTime() : null) ?? r.Wall.LowerBound()!.Value)), "THEN r.\"Dto\"::timestamp\n");
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value)), "THEN r.\"Dto\" AT TIME ZONE 'UTC'\n");
        StringAssert.Contains(Sql(q => q.Where(r => (r.Wall.LowerBound() ?? r.Utc).ToUniversalTime() == r.Utc)), "COALESCE(lower(r.\"Wall\")::timestamptz, r.\"Utc\")");
    }

    /// <summary>A range that is only selected asks nothing, so an entity's query has the SQL it has without this package.</summary>
    [TestMethod]
    public void ASelectedRange_ConvertsNothing()
    {
        Assert.DoesNotContain("AT TIME ZONE", Sql(q => q.Where(r => new[] { r.Clock, r.Utc }.Min() <= new DateTime(2026, 1, 1))));
        StringAssert.Contains(Sql(q => q.Where(r => r.Wall.Contains(r.Clock) && new[] { r.Clock, r.Utc }.Min() <= new DateTime(2026, 1, 1))), "LEAST(r.\"Clock\" AT TIME ZONE 'UTC', r.\"Utc\")");
    }

    private static string Sql<T>(Func<IQueryable<Stepped>, IQueryable<T>> query)
    {
        using var context = new StepContext();
        return query(context.Rows).ToQueryString();
    }

    private sealed class Stepped
    {
        public int Id { get; set; }

        public DateTimeOffsetRange Inst { get; set; } = DateTimeOffsetRange.Empty;

        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;

        public DateTimeOffset Dto { get; set; }

        public DateTimeOffset Other { get; set; }

        public DateTime Utc { get; set; }

        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "timestamp without time zone")]
        public DateTime Clock { get; set; }

        public Int32Set Hours { get; set; } = Int32Set.Empty;

        public TimeSpan Step { get; set; }
    }

    private sealed class StepContext : DbContext
    {
        public DbSet<Stepped> Rows => Set<Stepped>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges());
    }
}
