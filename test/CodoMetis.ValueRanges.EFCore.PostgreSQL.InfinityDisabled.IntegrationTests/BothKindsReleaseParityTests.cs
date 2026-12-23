using System.Collections;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// What the last release answered as memory does about a value of both kinds of timestamp, and still has to (#1055): asked with the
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
        // PostgreSQL has no days of a time.
        ("days of a bound's time of day, Distinct", q => q.Select(r => new { r.Id, r.Wall.LowerBound()!.Value.TimeOfDay.Days }).Distinct().OrderBy(x => x.Id).Select(x => x.Days)),
        ("days of the time of day of value or bound, Distinct", q => q.Select(r => new { r.Id, (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).TimeOfDay.Days }).Distinct().OrderBy(x => x.Id).Select(x => x.Days)),
        // Npgsql declares the clock time of a timestamptz(3) as a moment, and compares it with one.
        ("SpecifyKind of timestamptz(3) or bound in a list of moments", q => q.Where(r => Moments.Contains(DateTime.SpecifyKind(new[] { r.At3, r.Wall.LowerBound()!.Value }.Max(), DateTimeKind.Unspecified))).OrderBy(r => r.Id).Select(r => r.Id)),
        ("SpecifyKind of timestamptz(3) or bound == a clock time column", q => q.Where(r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified) == r.Ts).OrderBy(r => r.Id).Select(r => r.Id)),
        ("SpecifyKind of timestamptz(3) or bound == a local time", q => q.Where(r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Local) == Local).OrderBy(r => r.Id).Select(r => r.Id)),
        // Its type is a DateTimeOffset's, which EF Core reads as no DateTime.
        ("time of day of SpecifyKind of UtcDateTime or bound", q => q.OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(r.Id > 4 ? r.Offset.UtcDateTime : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified).TimeOfDay))
    ];

    private static readonly List<DateTime> Moments = [new(2026, 7, 1, 23, 30, 0, DateTimeKind.Utc), new(2026, 1, 15, 12, 30, 0, DateTimeKind.Utc)];

    private static readonly DateTime Local = new(2026, 7, 1, 23, 30, 0, DateTimeKind.Local);

    /// <summary>What reads the process's clock: right where the session has the same, or the process is in UTC.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> OnTheLocalClock() =>
    [
        ("set Contains the local time of the value", q => q.Where(r => r.Walls.Contains(r.At.ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time of the greatest of value and bound", q => q.Where(r => r.Id != 5 && r.Id != 8 && r.Walls.Contains(new[] { r.At, r.Wall.LowerBound()!.Value }.Max().ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time of the greatest of bound and value", q => q.Where(r => r.Id != 5 && r.Id != 8 && r.Walls.Contains(new[] { r.Wall.LowerBound()!.Value, r.At }.Max().ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the universal time of a timestamptz(3)'s clock time", q => q.Where(r => r.Walls.Contains(r.Offset3.DateTime.ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("range Contains the local time of the value", q => q.Where(r => r.Wall.Contains(r.At.ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a timestamptz(3)'s clock time in New York == the value there", q => q.Where(r => r.Wall.LowerBound() != null && TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Offset3.DateTime, "America/New_York") == TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.At, "America/New_York")).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a timestamptz(3)'s clock time in New York", q => q.Where(r => r.Wall.LowerBound() != null).OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Offset3.DateTime, "America/New_York"))),
    ];

    /// <summary>What is right only where the process and the session share a time zone.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> InOneTimeZone() =>
    [
        ("date of the universal time of a timestamptz(3)'s clock time, beside a bound", q => q.Where(r => r.Wall.LowerBound() != null).OrderBy(r => r.Id).Select(r => r.Offset3.DateTime.ToUniversalTime().Date)),
        ("universal time of a clamped bound", q => q.Where(r => r.Id % 2 == 1).OrderBy(r => r.Id).Select(r => r.Wall.Clamp(r.Open.LowerBound() ?? r.At)!.Value.ToUniversalTime())),
("bound ?? value as 'U'", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).ToString("U", System.Globalization.CultureInfo.InvariantCulture))),
        ("value ?? bound in New York", q => q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Maybe ?? r.Wall.LowerBound()!.Value, "America/New_York"))),
        ("day of the local time of bound ?? value", q => q.Where(r => DateOnly.FromDateTime((r.Open.LowerBound() ?? r.At).ToLocalTime()) == new DateOnly(2026, 7, 2)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("range set Contains the universal time of the greatest of two columns", q => q.Where(r => r.Shifts.Contains(new[] { r.At3, r.Ts }.Max().ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id))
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
            await BothKinds.Set(differences, setup, connectionString, session, "SpecifyKind of timestamptz(3) or bound, written", r => r.Moved, r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified));

            if (process == session || process == "UTC")
            {
                await BothKinds.Ask(differences, setup, connectionString, session, OnTheLocalClock());
                if (process == session) await BothKinds.Ask(differences, setup, connectionString, session, InOneTimeZone());
                await BothKinds.Set(differences, setup, connectionString, session, "set Add of the local time of the value", r => r.Walls, r => r.Walls.Add(r.At.ToLocalTime()));
                await BothKinds.Set(differences, setup, connectionString, session, "set Add of the universal time of a timestamptz(3)'s clock time", r => r.Walls, r => r.Walls.Add(r.Offset3.DateTime.ToUniversalTime()));
            }

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }
        finally { BothKinds.RunIn(before); }
    }
}
