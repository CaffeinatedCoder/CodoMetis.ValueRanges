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
    /// same cast EF Core writes for <c>(DateTime?)x.UtcDateTime</c>, and <c>ToUniversalTime()</c>, whose value of both kinds PostgreSQL brings together there.
    /// </summary>
    [TestMethod]
    public void AConversionInTheSessionsTimeZone_StaysOne()
    {
        // Beside a bound local time is UTC where the process's time zone is.
        var local = EntityFrameworkCore.PostgreSQL.Query.TimestampAtUtc.SessionClock.ProcessIsInUtc ? "THEN r.\"Dto\" AT TIME ZONE 'UTC'\n" : "THEN r.\"Dto\"::timestamp\n";
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.LocalDateTime : null) ?? r.Wall.LowerBound()!.Value)), local);
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.UtcDateTime.ToLocalTime() : null) ?? r.Wall.LowerBound()!.Value)), local);
        StringAssert.Contains(Sql(q => q.Select(r => (r.Id > 1 ? (DateTime?)r.Dto.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value)), "THEN r.\"Dto\" AT TIME ZONE 'UTC'\n");
        // Both in a condition too, where nothing says that a value may be missing.
        StringAssert.Contains(Sql(q => q.Where(r => (r.Id > 1 ? r.Dto.LocalDateTime : r.Wall.LowerBound()!.Value) == r.Clock)), local);
        StringAssert.Contains(Sql(q => q.Where(r => (r.Id > 2 ? (DateTime?)r.Dto.LocalDateTime : r.Id > 1 ? (DateTime?)r.Dto.UtcDateTime : r.Wall.LowerBound()) == r.Clock)), local + "    WHEN r.\"Id\" > 1 THEN r.\"Dto\" AT TIME ZONE 'UTC'\n");
        // Local time is UTC where the process's time zone is.
        var bound = EntityFrameworkCore.PostgreSQL.Query.TimestampAtUtc.SessionClock.ProcessIsInUtc ? "lower(r.\"Wall\") AT TIME ZONE 'UTC'" : "lower(r.\"Wall\")";
        StringAssert.Contains(Sql(q => q.Where(r => (r.Wall.LowerBound() ?? r.Utc).ToUniversalTime() == r.Utc)), $"COALESCE({bound}, r.\"Utc\")::timestamptz");
        // A step in it is made there as well: in UTC it no longer agreed with what the conversion reads.
        if (!EntityFrameworkCore.PostgreSQL.Query.TimestampAtUtc.SessionClock.ProcessIsInUtc) StringAssert.Contains(Sql(q => q.Where(r => r.Wall.LowerBound() != null && new[] { r.Clock, r.Utc }.Min().AddDays(1).ToUniversalTime() == r.Utc)), "CAST(LEAST(r.\"Clock\", r.\"Utc\") + INTERVAL '1 days' AS timestamp with time zone)");
    }

    /// <summary>
    /// A plain clause keeps its own SQL beside a range that is selected, or asked something without reading a bound: only the
    /// range's operand is converted (#1055).
    /// </summary>
    [TestMethod]
    public void APlainClauseBesideARange_KeepsItsSql()
    {
        const string plain = "LEAST(r.\"Clock\", r.\"Utc\") <= TIMESTAMP '2026-01-01T00:00:00'";
        StringAssert.Contains(Sql(q => q.Where(r => new[] { r.Clock, r.Utc }.Min() <= new DateTime(2026, 1, 1))), plain);
        StringAssert.Contains(Sql(q => q.Where(r => r.Wall.Contains(r.Clock) && new[] { r.Clock, r.Utc }.Min() <= new DateTime(2026, 1, 1))), plain);
        var both = Sql(q => q.Where(r => r.Wall.Contains(new[] { r.Clock, r.Utc }.Min()) && new[] { r.Clock, r.Utc }.Min() <= new DateTime(2026, 1, 1)));
        StringAssert.Contains(both, plain);
        StringAssert.Contains(both, "r.\"Wall\" @> LEAST(r.\"Clock\" AT TIME ZONE 'UTC', r.\"Utc\") AT TIME ZONE 'UTC'");
    }

    /// <summary>
    /// A query is this library's by the types it reads. This assembly's name begins with the library's, as a consumer's may, and a
    /// query over types of its own alone was taken for one of the library's by that (#1055).
    /// </summary>
    [TestMethod]
    public void AQueryWithoutARangeOrASet_IsNotTheLibrarys_WhateverItsAssemblyIsCalled()
    {
        StringAssert.StartsWith(typeof(Plain).Assembly.GetName().Name, "CodoMetis.ValueRanges.");
        var plain = Enumerable.Empty<Plain>().AsQueryable().Select(r => (r.Id > 1 ? r.Clock : r.Utc).ToFileTime()).Expression;
        Assert.AreSame(plain, EntityFrameworkCore.PostgreSQL.Query.LocalClockValue.Mark(plain));

        var ranged = Enumerable.Empty<Stepped>().AsQueryable().Where(r => r.Wall.Contains(r.Clock)).Select(r => (r.Id > 1 ? r.Clock : r.Utc).ToFileTime()).Expression;
        Assert.AreNotSame(ranged, EntityFrameworkCore.PostgreSQL.Query.LocalClockValue.Mark(ranged));
    }

    private sealed class Plain
    {
        public int Id { get; set; }

        public DateTime Clock { get; set; }

        public DateTime Utc { get; set; }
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
