using System.Collections;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.LegacyTimestamp.IntegrationTests;

/// <summary>
/// What 10.8.0 answered as memory does about a value of both kinds of timestamp under Npgsql's legacy timestamp behaviour (#1055), with the
/// process and the session in one time zone, and with the process in UTC beside a session that is not. Where 10.8.0 computed a part in SQL
/// the operators on top of it run over that part, and where it did in memory they run over the values it is computed from.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LegacyBothKindsReleaseParityTests
{
    /// <summary>By the setups each is right in, on 10.8.0 and here.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> Questions(string process, string session)
    {
        if (process == session)
        {
            yield return ("days, Distinct", q => q.Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).Date).Distinct().AsEnumerable().Order());
            yield return ("time of day of a bound in universal time", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.ToUniversalTime().TimeOfDay));
            yield return ("time of day of value or bound in universal time", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).ToUniversalTime().TimeOfDay));
            yield return ("hour of SpecifyKind of timestamptz(3) or bound", q => q.OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified).Hour));
            yield return ("hour of SpecifyKind of timestamptz(3) or bound, asked", q => q.Where(r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified).Hour == 23).OrderBy(r => r.Id).Select(r => r.Id));
        }

        // A date of a converted clock time is a day of the session's clock, and so is the value it is compared with.
        yield return ("date of the offset of a bound, in UTC", q => q.Where(r => ((DateTimeOffset)r.Wall.LowerBound()!.Value).UtcDateTime.Date == Day).OrderBy(r => r.Id).Select(r => r.Id));
        yield return ("a day after the date of the offset of bound ?? value, in UTC", q => q.Where(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.At)).UtcDateTime.Date.AddDays(1) == Day.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id));

        if (process == "UTC" && session == "UTC")
        {
            yield return ("hours of the greatest, Distinct", q => q.Select(r => new[] { r.At, r.Wall.LowerBound()!.Value }.Max().Hour).Distinct().AsEnumerable().Order());
            yield return ("hours of value or bound, Distinct, in order", q => q.Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).Hour).Distinct().OrderBy(h => h));
            yield return ("hour of UtcDateTime or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset.UtcDateTime : r.Wall.LowerBound()!.Value).Hour));
            yield return ("hours of value ?? bound, Distinct", q => q.Select(r => (r.Maybe ?? r.Wall.LowerBound()!.Value).Hour).Distinct().AsEnumerable().Order());
            yield return ("hour of bound ?? a document's value", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Doc.At).Hour));
            yield return ("time of day of the date of UtcDateTime or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset.UtcDateTime : r.Wall.LowerBound()!.Value).Date.TimeOfDay));
        }

        if (process == "UTC") yield return ("text of bound ?? UtcDateTime", q => q.Where(r => r.Id % 2 == 0).OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Offset3.UtcDateTime).ToString("u")));

        // Read in memory, on the process's clock, whatever the session's is.
        yield return ("day of three hours before bound ?? value", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).Subtract(TimeSpan.FromHours(3)).Day));
        yield return ("hour of three hours after bound ?? value", q => q.Where(r => r.Id % 2 == 0).OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).AddHours(3).Hour));
    }

    private static readonly DateTime Day = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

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
