using System.Collections;
using System.Linq.Expressions;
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

        // The clock time of a chosen timestamptz(3), which Npgsql types as a moment: a step of it is Npgsql's own.
        yield return ("range Contains the day after the clock time of a chosen timestamptz(3)", q => q.Where(r => r.Wall.Contains((r.Id > 4 ? r.Offset3 : r.Moments.LowerBound()!.Value).DateTime.AddDays(1))).OrderBy(r => r.Id).Select(r => r.Id));
        // Two steps on one clock are equal where the values are, whichever clock it is.
        yield return ("a day after a converted offset == a day after a DateTimeOffset bound", q => q.Where(r => r.Stored.AddDays(1) == r.Moments.LowerBound()!.Value.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id));
        yield return ("two texts of one clock time, selected", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.ToString() == r.Ts.ToString()));
        yield return ("year of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().Year == 2026));
        if (process == session)
        {
            yield return ("day of the day after the clock time of a chosen timestamptz(3)", q => q.Where(r => r.Id != 2 && r.Id != 6).OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset3 : r.Moments.LowerBound()!.Value).DateTime.AddDays(1).Day));
            yield return ("a clamped local time in New York", q => q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Wall.Clamp(r.At.ToLocalTime())!.Value, "America/New_York")));
            yield return ("universal time of a clamped local time", q => q.OrderBy(r => r.Id).Select(r => r.Wall.Clamp(r.At.ToLocalTime())!.Value.ToUniversalTime()));
        }
        // Two parts in a comparison of the final Select were both PostgreSQL's.
        yield return ("time of day of offset or bound == time of day of the offset, selected", q => q.Where(r => r.Id > 4).OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).TimeOfDay == r.Offset.TimeOfDay));
        yield return ("hour of the universal time of a bound == that of a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.ToUniversalTime().Hour == r.Ts.ToUniversalTime().Hour));
        yield return ("universal time of the day after a bound == that of the day after a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.AddDays(1).ToUniversalTime() == r.Ts.AddDays(1).ToUniversalTime()));
        yield return ("time of day of a DateTimeOffset bound in UTC == that of an offset, selected", q => q.OrderBy(r => r.Id).Select(r => r.Moments.LowerBound()!.Value.UtcDateTime.TimeOfDay == r.Offset.UtcDateTime.TimeOfDay));
        yield return ("hour of the value of value or bound == hour of the value, selected", q => q.Where(r => r.Id > 4 && r.Maybe != null).OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Maybe : r.Wall.LowerBound())!.Value.Hour == r.Maybe!.Value.Hour));

        // A part of a derived table's column was PostgreSQL's too, where Npgsql has one.
        yield return ("range Contains three hours after a timestamptz(3)'s clock time, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, V = r.Offset3.DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, V = r.Offset3.DateTime })).Where(x => x.Wall.Contains(x.V + TimeSpan.FromHours(3))).OrderBy(x => x.Id).Select(x => x.Id));
        if (process == "UTC") yield return ("hours after a DateTimeOffset bound's UtcDateTime == hours after a value, Distinct", q => q.Select(r => new { r.Id, r.At, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().Where(x => x.V.AddHours(30) == x.At.AddHours(30)).OrderBy(x => x.Id).Select(x => x.Id));
        if (process == session)
        {
            yield return ("universal time of a DateTimeOffset bound's clock time, Distinct", q => q.Select(r => new { r.Id, V = r.Moments.LowerBound()!.Value.DateTime }).Distinct().OrderBy(x => x.Id).Select(x => x.V.ToUniversalTime()));
            yield return ("hour of the greatest of UtcDateTime and a bound, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, V = new[] { r.Offset.UtcDateTime, r.Wall.LowerBound()!.Value }.Max() }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, V = new[] { r.Offset.UtcDateTime, r.Wall.LowerBound()!.Value }.Max() })).Where(x => x.Id != 5 && x.Id != 8).OrderBy(x => x.Id).Select(x => x.V.Hour));
        }

        if (process == "UTC" && session == "UTC") yield return ("day of the clock time of offset or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.Day));

        // A date of a converted clock time is a day of the session's clock, and so is the value it is compared with.
        if (process == session)
        {
            var day = DateTime.SpecifyKind(((DateTimeOffset)BothKinds.Rows()[0].Wall.LowerBound()!.Value).DateTime, DateTimeKind.Utc).Date;
            yield return ("date of the clock time of a bound's offset, taken for UTC", q => q.Where(r => DateTime.SpecifyKind(((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime, DateTimeKind.Utc).Date == day).OrderBy(r => r.Id).Select(r => r.Id));
        }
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

    /// <summary><paramref name="ask"/> with <paramref name="operation"/> on top, where it is a query to its end.</summary>
    private static Func<IQueryable<BothRow>, IEnumerable> Under(Func<IQueryable<BothRow>, IEnumerable> ask, Func<IQueryable, IEnumerable> operation) => rows => ask(rows) is IQueryable query ? operation(query) : Array.Empty<object>();

    private static IQueryable Reversed(IQueryable query) => query.Provider.CreateQuery(Expression.Call(typeof(Queryable), nameof(Queryable.Reverse), [query.ElementType], query.Expression));

    /// <summary>By two keys that are one value for every row, so the answers are compared as a set.</summary>
    private static IEnumerable Ordered(IQueryable query)
    {
        var key     = Expression.Lambda(Expression.Constant(0), Expression.Parameter(query.ElementType));
        var ordered = Expression.Call(typeof(Queryable), nameof(Queryable.OrderBy), [query.ElementType, typeof(int)], query.Expression, Expression.Quote(key));
        var twice   = Expression.Call(typeof(Queryable), nameof(Queryable.ThenBy), [query.ElementType, typeof(int)], ordered, Expression.Quote(key));
        return ((IEnumerable)query.Provider.CreateQuery(twice)).Cast<object>().Select(answer => (answer as IFormattable)?.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? answer.ToString()).Order(StringComparer.Ordinal);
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
            // Where a part is computed doesn't depend on an operator that only orders the rows.
            await BothKinds.Ask(differences, setup, connectionString, session, Questions(process, session).Select(question => (question.Name + ", reversed", Under(question.Ask, Reversed))));
            await BothKinds.Ask(differences, setup, connectionString, session, Questions(process, session).Select(question => (question.Name + ", ordered by two keys", Under(question.Ask, Ordered))));
            if (process == session) await BothKinds.Set(differences, setup, connectionString, session, "set Add of SpecifyKind of an offset's clock time", r => r.Walls, r => r.Walls.Add(DateTime.SpecifyKind(r.Offset.DateTime, DateTimeKind.Utc)));

            // An operator with a predicate on top of a part runs in SQL, or is refused, but never asks SQL for one value and returns another.
            await using (var context = new BothContext(connectionString, session))
            {
                foreach (var hours in new[] { context.Rows.Select(r => (r.Maybe ?? r.Wall.LowerBound()!.Value).Hour), context.Rows.Select(r => (r.Open.LowerBound() ?? r.At).Hour) })
                foreach (var hour in new[] { 3, 12, 23 })
                    if (hours.FirstOrDefault(h => h == hour) is var found && found != 0 && found != hour) differences.Add($"[{setup}] the first hour that is {hour} is {found}");
            }

            // The text is PostgreSQL's, which no other is compared with here: the query runs.
            await using (var context = new BothContext(connectionString, session))
                if (context.Rows.Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().ToString()).ToList().Count != 8) differences.Add($"[{setup}] text of the greatest of a converted offset and a bound");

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
