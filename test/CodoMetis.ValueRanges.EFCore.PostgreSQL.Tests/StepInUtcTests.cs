using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Which steps are written in UTC (#1013), in SQL. What they answer in a session whose clock changes is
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

    /// <summary>EF Core writes the value twice, in the filter and in the final Select: one value, one way to make it.</summary>
    [TestMethod]
    public void EveryEqualStep_IsMadeAlike()
    {
        var sql = Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => r.Dto.AddDays(1)));
        Assert.AreEqual(2, sql.Split("((r.\"Dto\" AT TIME ZONE 'UTC') + INTERVAL '1 days') AT TIME ZONE 'UTC'").Length - 1, sql);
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
            "hours from a parameter"        => Sql(q => q.Where(r => r.Inst.Contains(r.Dto.AddHours(hours).AddMinutes(hours).AddMilliseconds(hours)))),
            "a constant span under a day"   => Sql(q => q.Where(r => r.Inst.Contains(r.Dto + new TimeSpan(5, 0, 0)))),
            "a plain column beside a bound" => Sql(q => q.Where(r => r.Inst.LowerBound() != null && r.Dto.AddDays(1) > r.Dto + r.Step).Select(r => r.Dto.AddMonths(1))),
            _                               => Sql(q => q.Select(r => r.Wall.LowerBound()!.Value + r.Step))
        } is var sql && sql.Contains("AT TIME ZONE", StringComparison.Ordinal), sql);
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

        public TimeSpan Step { get; set; }
    }

    private sealed class StepContext : DbContext
    {
        public DbSet<Stepped> Rows => Set<Stepped>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges());
    }
}
