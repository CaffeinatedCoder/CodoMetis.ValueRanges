using System.Collections;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// What the last release answered as memory does about a value of both kinds of timestamp, and still has to (#1139): asked with the
/// process and the session in one time zone, in two, and with the process in UTC beside a session that is not. Each setup sets the
/// process's own time zone, which local time is, so the class runs alone; nothing in it depends on the switch this project sets.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BothKindsReleaseParityTests
{
    /// <summary>Right in every setup.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> Everywhere() =>
    [
        // Two texts of one value are equal: a clock time beside a text with an offset is not.
        ("text of bound ?? value == text of the value", q => q.Where(r => (r.Open.LowerBound() ?? r.At).ToString() == r.At.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a text put together of value or bound", q => q.Where(r => "at " + (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value) == "at " + r.At).OrderBy(r => r.Id).Select(r => r.Id)),
        ("text of the greatest of two columns, beside a bound", q => q.Where(r => r.Wall.LowerBound() != null && new[] { r.Ts, r.At }.Max().ToString() == r.At.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("text of bound ?? value == text of UtcDateTime", q => q.Where(r => (r.Open.LowerBound() ?? r.At).ToString() == r.Offset.UtcDateTime.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("two texts of a derived table", q => q.Select(r => new { r.Id, Either = (r.Open.LowerBound() ?? r.At).ToString(), Value = r.At.ToString() }).Distinct().Where(x => x.Either == x.Value).OrderBy(x => x.Id).Select(x => x.Id)),
        // A clock time and a moment are stepped on one clock where they meet.
        ("a day after a timestamptz(3)'s clock time <= a day after the value", q => q.Where(r => r.Wall.LowerBound() != null && r.Offset3.DateTime.AddDays(1) <= r.At.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a month after a timestamptz(3)'s clock time == a month after the value", q => q.Where(r => r.Wall.LowerBound() != null && r.Offset3.DateTime.AddMonths(1) == r.At.AddMonths(1)).OrderBy(r => r.Id).Select(r => r.Id)),
    ];



    /// <summary>What reads the process's clock: right where the session has the same, or the process is in UTC.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> OnTheLocalClock() =>
    [
        ("set Contains the local time of the value", q => q.Where(r => r.Walls.Contains(r.At.ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time of the greatest of value and bound", q => q.Where(r => r.Id != 5 && r.Id != 8 && r.Walls.Contains(new[] { r.At, r.Wall.LowerBound()!.Value }.Max().ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time of the greatest of bound and value", q => q.Where(r => r.Id != 5 && r.Id != 8 && r.Walls.Contains(new[] { r.Wall.LowerBound()!.Value, r.At }.Max().ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("the local time of the greatest of two columns == the bound's", q => q.Where(r => new[] { r.Ts, r.At }.Max().ToLocalTime() == r.Wall.LowerBound()!.Value.ToLocalTime()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("range Contains the local time of the value", q => q.Where(r => r.Wall.Contains(r.At.ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a timestamptz(3)'s clock time in New York == the value there", q => q.Where(r => r.Wall.LowerBound() != null && TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Offset3.DateTime, "America/New_York") == TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.At, "America/New_York")).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a timestamptz(3)'s clock time in New York", q => q.Where(r => r.Wall.LowerBound() != null).OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Offset3.DateTime, "America/New_York"))),
    ];

    /// <summary>What is right only where the process and the session share a time zone.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> InOneTimeZone() =>
    [
        ("date of the universal time of a timestamptz(3)'s clock time, beside a bound", q => q.Where(r => r.Wall.LowerBound() != null).OrderBy(r => r.Id).Select(r => r.Offset3.DateTime.ToUniversalTime().Date)),
        ("universal time of a clamped bound", q => q.Where(r => r.Id % 2 == 1).OrderBy(r => r.Id).Select(r => r.Wall.Clamp(r.Open.LowerBound() ?? r.At)!.Value.ToUniversalTime())),
        ("value ?? bound in New York", q => q.Where(r => r.Maybe != null).OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Maybe ?? r.Wall.LowerBound()!.Value, "America/New_York"))),
        ("day of the local time of bound ?? value", q => q.Where(r => DateOnly.FromDateTime((r.Open.LowerBound() ?? r.At).ToLocalTime()) == new DateOnly(2026, 7, 2)).OrderBy(r => r.Id).Select(r => r.Id)),
    ];

    /// <summary>EF Core sees two equal local times of a query as one value, and asks nothing of them.</summary>
    [TestMethod]
    public void TwoEqualLocalTimes_AreOneValue()
    {
        using var context = new BothContext("Host=localhost", "UTC");
        var sql = context.Rows.Where(r => r.At.ToLocalTime() == r.At.ToLocalTime()).ToQueryString();
        Assert.DoesNotContain("::timestamp", sql, sql);
    }

    [TestMethod]
    [DataRow("Europe/Berlin", "Europe/Berlin")]
    [DataRow("UTC", "UTC")]
    [DataRow("UTC", "Europe/Berlin")]
    [DataRow("America/Sao_Paulo", "America/New_York")]
    public async Task WhatTheLastReleaseAnsweredAsMemory_IsStillAnsweredSo(string process, string session)
    {
        ContainerLifecycle.RequireDatabase();
        var before = Environment.GetEnvironmentVariable("TZ");
        BothKinds.RunIn(process);
        try
        {
            var setup            = $"process {process}, session {session}";
            var differences      = new List<string>();
            var connectionString = await BothKinds.Seeded(ContainerLifecycle.ConnectionString!, "both_kinds_release", BothKinds.Rows());

            await BothKinds.Ask(differences, setup, connectionString, session, Everywhere());

            if (process == session || process == "UTC")
            {
                await BothKinds.Ask(differences, setup, connectionString, session, OnTheLocalClock());
                if (process == session) await BothKinds.Ask(differences, setup, connectionString, session, InOneTimeZone());
                await BothKinds.Set(differences, setup, connectionString, session, "set Add of the local time of the value", r => r.Walls, r => r.Walls.Add(r.At.ToLocalTime()));
                if (process == "UTC") await BothKinds.Set(differences, setup, connectionString, session, "set Add of the universal time of a timestamptz(3)'s clock time", r => r.Walls, r => r.Walls.Add(r.Offset3.DateTime.ToUniversalTime()));
                if (process == "UTC") await BothKinds.Ask(differences, setup, connectionString, session, [("set Contains the universal time of a timestamptz(3)'s clock time", q => q.Where(r => r.Walls.Contains(r.Offset3.DateTime.ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id))]);
                await BothKinds.Set(differences, setup, connectionString, session, "the local time of bound ?? value, in a document", r => r.Doc.Clock, r => (r.Open.LowerBound() ?? r.At).ToLocalTime());
            }

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }
        finally { BothKinds.RunIn(before); }
    }
}
