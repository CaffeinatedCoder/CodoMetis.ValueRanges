using System.Collections;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.LegacyTimestamp.IntegrationTests;

/// <summary>
/// What 11.0.0 answered as memory does about a value of both kinds of timestamp under Npgsql's legacy timestamp behaviour (#1139), with the
/// process and the session in one time zone, and with the process in UTC beside a session that is not. Where 11.0.0 computed a part in SQL
/// the operators on top of it run over that part, and where it did in memory they run over the values it is computed from.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LegacyBothKindsReleaseParityTests
{
    /// <summary>By the setups each is right in, on 11.0.0 and here.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> Questions(string process, string session)
    {
        if (process == session)
        {
            yield return ("days, Distinct", q => q.Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).Date).Distinct().AsEnumerable().Order());
            yield return ("a day after the greatest of UtcDateTime and bound, in universal time", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Offset.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().AddDays(1).ToUniversalTime()));
        }


        if (process == "UTC" && session == "UTC")
        {
            yield return ("hours of the greatest, Distinct", q => q.Select(r => new[] { r.At, r.Wall.LowerBound()!.Value }.Max().Hour).Distinct().AsEnumerable().Order());
            yield return ("hours of value or bound, Distinct, in order", q => q.Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).Hour).Distinct().OrderBy(h => h));
            yield return ("hour of UtcDateTime or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset.UtcDateTime : r.Wall.LowerBound()!.Value).Hour));
            yield return ("hours of value ?? bound, Distinct", q => q.Select(r => (r.Maybe ?? r.Wall.LowerBound()!.Value).Hour).Distinct().AsEnumerable().Order());
            yield return ("hour of bound ?? a document's value", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Doc.At).Hour));
        }


        // The clock time of a chosen timestamptz(3), which Npgsql types as a moment: a step of it is Npgsql's own.
        yield return ("range Contains the day after the clock time of a chosen timestamptz(3)", q => q.Where(r => r.Wall.Contains((r.Id > 4 ? r.Offset3 : r.Moments.LowerBound()!.Value).DateTime.AddDays(1))).OrderBy(r => r.Id).Select(r => r.Id));
        // Two steps on one clock are equal where the values are, whichever clock it is.
        yield return ("a day after a converted offset == a day after a DateTimeOffset bound", q => q.Where(r => r.Stored.AddDays(1) == r.Moments.LowerBound()!.Value.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id));
        yield return ("minutes of the time of day of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().TimeOfDay.Minutes));
        yield return ("text of an offset beside the text of bound ?? value", q => q.Where(r => (r.Open.LowerBound() ?? r.At).ToString() != "" && r.Offset.ToString() != "").OrderBy(r => r.Id).Select(r => r.Id));
        yield return ("year of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().Year == 2026));
        if (process == session)
        {
            yield return ("day of the day after the clock time of a chosen timestamptz(3)", q => q.Where(r => r.Id != 2 && r.Id != 6).OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset3 : r.Moments.LowerBound()!.Value).DateTime.AddDays(1).Day));
            yield return ("day of the clock time of the offset of bound ?? a converted offset", q => q.Where(r => r.Id != 2 && r.Id != 8).OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).DateTime.Day));
            yield return ("hour of the clock time of the offset of a bound, chosen beside a converted offset", q => q.Where(r => r.Id % 2 == 1).OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).DateTime.Hour));
            yield return ("a clamped local time in New York", q => q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Wall.Clamp(r.At.ToLocalTime())!.Value, "America/New_York")));
            yield return ("universal time of a clamped local time", q => q.OrderBy(r => r.Id).Select(r => r.Wall.Clamp(r.At.ToLocalTime())!.Value.ToUniversalTime()));
        }
        if (process == "UTC" && session == "UTC") yield return ("day of the clock time of offset or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.Day));

        // Read in memory, on the process's clock, whatever the session's is.
        yield return ("day of three hours before bound ?? value", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).Subtract(TimeSpan.FromHours(3)).Day));
    }


    [TestMethod]
    [DataRow("Europe/Berlin", "Europe/Berlin")]
    [DataRow("UTC", "UTC")]
    [DataRow("UTC", "Europe/Berlin")]
    public async Task WhatTheLastReleaseAnsweredAsMemory_IsStillAnsweredSo(string process, string session)
    {
        ContainerLifecycle.RequireDatabase();
        BothKinds.RunIn(process);
        try
        {
            var setup            = $"process {process}, session {session}";
            var differences      = new List<string>();
            var connectionString = await BothKinds.Seeded(ContainerLifecycle.ConnectionString!, "legacy_both_kinds", BothKinds.Rows());
            await BothKinds.Ask(differences, setup, connectionString, session, Questions(process, session));
            if (process == session) await BothKinds.Set(differences, setup, connectionString, session, "set Add of SpecifyKind of an offset's clock time", r => r.Walls, r => r.Walls.Add(DateTime.SpecifyKind(r.Offset.DateTime, DateTimeKind.Utc)));

            // An operator with a predicate on top of a part runs in SQL, or is refused, but never asks SQL for one value and returns another.
            await using (var context = new BothContext(connectionString, session))
            {
                foreach (var hours in new[] { context.Rows.Select(r => (r.Maybe ?? r.Wall.LowerBound()!.Value).Hour), context.Rows.Select(r => (r.Open.LowerBound() ?? r.At).Hour) })
                foreach (var hour in new[] { 3, 12, 23 })
                    if (hours.FirstOrDefault(h => h == hour) is var found && found != 0 && found != hour) differences.Add($"[{setup}] the first hour that is {hour} is {found}");
            }

            // Beside the first and last clock times a step of both kinds is read as a DateTime holds it.
            var extremes = await BothKinds.Seeded(ContainerLifecycle.ConnectionString!, "legacy_both_kinds_extremes", BothKinds.Extremes());
            await BothKinds.Ask(differences, setup + ", extremes", extremes, session,
            [
                ("year of a minute after bound ?? value", q => q.Where(r => r.Id != 2 && r.Id != 3).OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).AddMinutes(1).Year))
            ]);

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }
        finally { BothKinds.RunIn(ContainerLifecycle.Zone); }
    }
}
