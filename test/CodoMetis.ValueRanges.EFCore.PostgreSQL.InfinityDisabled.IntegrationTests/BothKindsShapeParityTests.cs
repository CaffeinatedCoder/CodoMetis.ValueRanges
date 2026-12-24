using System.Collections;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The shapes a value of both kinds of timestamp is asked in beyond a member of it (#1055): a <see cref="DateTimeOffset"/> chosen from a column and a bound, a column a
/// converter stores as a <see cref="DateTime"/>, <c>Clamp</c> of a local time, a value behind <c>Distinct()</c>, and two texts outside <c>==</c> and in the final <c>Select</c>.
/// Each was right in the last release or is asked like one that was, in the setups it is listed for. The process's time zone is set, so the class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BothKindsShapeParityTests
{
    private static readonly TimeSpan Span = TimeSpan.FromHours(49);

    private static readonly DateTime Day = new(2026, 1, 17);

    private static readonly DateTime Noon = new(2026, 1, 15, 12, 30, 0);

    private static readonly List<DateTime> Moments = [new(2026, 7, 1, 23, 30, 0, DateTimeKind.Utc), new(2026, 1, 15, 12, 30, 0, DateTimeKind.Utc)];

    /// <summary>Right in every setup: nothing reads the process's clock.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> Everywhere() =>
    [
        // The clock time of a timestamptz(3), which Npgsql declares as a moment, through a derived table.
        ("range Contains a timestamptz(3)'s clock time, Distinct", q => q.Select(r => new { r.Id, r.Wall, V = r.Offset3.DateTime }).Distinct().Where(x => x.Wall.Contains(x.V)).OrderBy(x => x.Id).Select(x => x.Id)),
        ("range Contains the day after a timestamptz(3)'s clock time, Distinct", q => q.Select(r => new { r.Id, r.Wall, V = r.Offset3.DateTime }).Distinct().Where(x => x.Wall.Contains(x.V.AddDays(1))).OrderBy(x => x.Id).Select(x => x.Id)),
        ("set Contains a timestamptz(3)'s clock time, Distinct", q => q.Select(r => new { r.Id, r.Walls, V = r.Offset3.DateTime }).Distinct().Where(x => x.Walls.Contains(x.V)).OrderBy(x => x.Id).Select(x => x.Id)),
        ("text of the clock time of bound ?? timestamptz(3) == text of the value", q => q.Where(r => (r.Open.LowerBound() ?? r.Offset3.DateTime).ToString() == r.At.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("bound ?? timestamptz(3)'s clock time as a nullable", q => q.OrderBy(r => r.Id).Select(r => r.Id > 2 ? (DateTime?)(r.Open.LowerBound() ?? r.Offset3.DateTime) : null)),

        // Two texts, wherever they meet.
        ("text of bound ?? value contains the text of UtcDateTime", q => q.Where(r => (r.Open.LowerBound() ?? r.At).ToString().Contains(r.Offset.UtcDateTime.ToString())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a list of texts Contains the text of bound ?? value", q => q.Where(r => new[] { r.Offset.UtcDateTime.ToString(), "x" }.Contains((r.Open.LowerBound() ?? r.At).ToString())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("two comparisons of texts", q => q.Where(r => r.At.ToString() == r.Offset.UtcDateTime.ToString() && (r.Open.LowerBound() ?? r.At).ToString() == r.At.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("text of a bound == text of a column, selected", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.ToString() == r.Ts.ToString())),
        ("text of bound ?? value == text of the value, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).ToString() == r.At.ToString())),
        ("text of bound ?? value contains the text of the value, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).ToString().Contains(r.At.ToString()))),
        ("text of bound ?? an offset's clock time, with a format", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Offset.DateTime).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))),
        ("text of a DateTimeOffset bound's clock time, with a format", q => q.OrderBy(r => r.Id).Select(r => r.Moments.LowerBound()!.Value.DateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture))),

        // Only values of type DateTimeOffset.
        ("day of the clock time of offset or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.Day)),
        ("hour of the clock time of offset or bound, asked", q => q.Where(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.Hour == 12).OrderBy(r => r.Id).Select(r => r.Id)),
        ("date of the clock time of offset or bound", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.Date)),
        ("day of a DateTimeOffset bound's clock time and a span", q => q.OrderBy(r => r.Id).Select(r => (r.Moments.LowerBound()!.Value.DateTime + TimeSpan.FromHours(49)).Day)),
        ("the day after an offset or a bound, in New York, in universal time", q =>
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
            return q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind((r.Id > 4 ? r.Offset.UtcDateTime : r.Wall.LowerBound()!.Value).AddDays(1), DateTimeKind.Unspecified), zone));
        }),
        ("a time in one zone in another", q => q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Moments.LowerBound()!.Value.DateTime, "Europe/Berlin", "America/New_York"))),

        // A step of UtcDateTime, and a date of both kinds, beside a clock time.
        ("a day after a DateTimeOffset bound == a day after a clock time", q => q.Where(r => r.Moments.LowerBound()!.Value.UtcDateTime.AddDays(1) == r.Ts.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("date of value or bound == date of a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value).Date == r.Ts.Date)),

        // A DateTimeOffset a converter stores as a DateTime.
        ("year of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().Year == 2026)),
        ("day after the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().AddDays(1).Day)),
        ("time of day of SpecifyKind of the greatest of a converted offset and a bound", q => q.OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(new[] { r.Stored.UtcDateTime, r.Wall.LowerBound()!.Value }.Max(), DateTimeKind.Local).TimeOfDay)),
        ("Kind of the clock time of the offset of bound ?? a converted offset", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).DateTime.Kind)),
        ("a list of moments Contains bound ?? a converted offset", q => q.Where(r => Moments.Contains(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a list of moments Contains SpecifyKind of timestamptz(3) or bound", q =>
        {
            // A parameter: Npgsql has no literal of a Utc value among clock times.
            var moments = Moments.ToList();
            return q.Where(r => moments.Contains(DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified))).OrderBy(r => r.Id).Select(r => r.Id);
        }),
        ("a day after a converted offset == a day after a DateTimeOffset bound", q => q.Where(r => r.Stored.AddDays(1) == r.Moments.LowerBound()!.Value.AddDays(1)).OrderBy(r => r.Id).Select(r => r.Id)),

        // Behind a derived table, where a column has no type that says what it holds.
        ("hours after a DateTimeOffset bound's UtcDateTime == hours after a value, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().Where(x => x.V.AddHours(30) == x.At.AddHours(30)).OrderBy(x => x.Id).Select(x => x.Id)),
        ("date of a DateTimeOffset bound's UtcDateTime == date of a clock time, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().Where(x => x.V.Date == x.Ts.Date).OrderBy(x => x.Id).Select(x => x.Id)),
        ("a month after a DateTimeOffset bound's UtcDateTime, clamped, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Moments.LowerBound()!.Value.UtcDateTime }).Distinct().Where(x => x.Wall.Clamp(x.V.AddMonths(1)) == (DateTime?)x.Ts.AddMonths(1)).OrderBy(x => x.Id).Select(x => x.Id)),
        ("range Contains a month after a timestamptz(3)'s clock time, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Offset3.DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Offset3.DateTime })).Where(x => x.Wall.Contains(x.V.AddMonths(1))).OrderBy(x => x.Id).Select(x => x.Id)),
        ("a timestamptz(3)'s clock time, clamped, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Offset3.DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Offset3.DateTime })).Where(x => x.Wall.Clamp(x.V) == (DateTime?)x.Ts).OrderBy(x => x.Id).Select(x => x.Id)),
        ("text of bound ?? value == text of a clock time, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Ts, V = r.Open.LowerBound() ?? r.At }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Ts, V = r.Open.LowerBound() ?? r.At })).Where(x => x.V.ToString() == x.Ts.ToString()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("text of bound ?? timestamptz(3)'s clock time == text of a value, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.At, V = r.Open.LowerBound() ?? r.Offset3.DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.At, V = r.Open.LowerBound() ?? r.Offset3.DateTime })).Where(x => x.V.ToString() == x.At.ToString()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("hours after bound ?? UtcDateTime == hours after a value, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Open.LowerBound() ?? r.Offset.UtcDateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Open.LowerBound() ?? r.Offset.UtcDateTime })).Where(x => x.V.AddHours(30) == x.At.AddHours(30)).OrderBy(x => x.Id).Select(x => x.Id)),
        ("time of day of the greatest of UtcDateTime and a bound, Distinct", q => q.Select(r => new { r.Id, V = new[] { r.Offset.UtcDateTime, r.Wall.LowerBound()!.Value }.Max() }).Distinct().OrderBy(x => x.Id).Select(x => x.V.TimeOfDay)),
        ("date of a converted value or a bound == date of a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Id > 4 ? r.Converted : r.Wall.LowerBound()!.Value).Date == r.Ts.Date)),
        ("text of offset or bound contains the text of bound or value", q => q.Where(r => (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).ToString().Contains((r.Id > 4 ? r.Wall.LowerBound()!.Value : r.At).ToString())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("a list of texts Contains the text of a bound, selected", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Ts.ToString(), "x" }.Contains(r.Wall.LowerBound()!.Value.ToString()))),
        ("a list with the text of a bound Contains that of a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Wall.LowerBound()!.Value.ToString(), "x" }.Contains(r.Ts.ToString()))),
        ("lengths of two texts, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.At).ToString().Length == r.At.ToString().Length)),
        ("SpecifyKind of timestamptz(3) or bound == a clock time", q => q.Where(r => DateTime.SpecifyKind(r.Id > 4 ? r.At3 : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified) == Noon).OrderBy(r => r.Id).Select(r => r.Id)),
        ("clock time of a chosen timestamptz(3) == a value", q => q.Where(r => (r.Id > 4 ? r.Offset3 : r.Moments.LowerBound()!.Value).DateTime == r.At).OrderBy(r => r.Id).Select(r => r.Id))
    ];

    /// <summary>What reads the process's clock: right where the session has the same, or the process is in UTC.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> OnTheLocalClock() =>
    [
        ("text of the offset of the greatest == text of the offset", q => q.Where(r => r.Id < 5 && ((DateTimeOffset)new[] { r.Offset.UtcDateTime, r.Wall.LowerBound()!.Value }.Max()).ToString() == r.Offset.ToString()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("date of the clock time of the offset of bound ?? value and a span, asked", q => q.Where(r => (((DateTimeOffset)(r.Open.LowerBound() ?? r.At)).DateTime + Span).Date == Day).OrderBy(r => r.Id).Select(r => r.Id)),
        ("local time of the greatest of two columns in a list of clock times", q => q.Where(r => r.Wall.LowerBound() != null && new[] { r.Ts, r.Clock }.Contains(new[] { r.Ts, r.At }.Max().ToLocalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("range Contains the local time in universal time", q => q.Where(r => r.Wall.Contains(r.At.ToLocalTime().ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time in universal time", q => q.Where(r => r.Walls.Contains(r.At.ToLocalTime().ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the universal time of a bound", q => q.Where(r => r.Walls.Contains(r.Wall.LowerBound()!.Value.ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the day after the universal time of a bound", q => q.Where(r => r.Walls.Contains(r.Wall.LowerBound()!.Value.ToUniversalTime().AddDays(1))).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the local time of a bound, taken for UTC", q => q.Where(r => r.Walls.Contains(DateTime.SpecifyKind(r.Wall.LowerBound()!.Value.ToLocalTime(), DateTimeKind.Utc))).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the clock time of a bound's offset, taken for UTC", q => q.Where(r => r.Walls.Contains(DateTime.SpecifyKind(((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime, DateTimeKind.Utc))).OrderBy(r => r.Id).Select(r => r.Id)),
        ("set Contains the clock time of a bound's offset in universal time", q => q.Where(r => r.Walls.Contains(((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime.ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("range set Contains the universal time of the greatest of two columns", q => q.Where(r => r.Shifts.Contains(new[] { r.At3, r.Ts }.Max().ToUniversalTime())).OrderBy(r => r.Id).Select(r => r.Id)),
        ("local time of a month after a bound's offset", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)r.Wall.LowerBound()!.Value).AddMonths(1).LocalDateTime)),
        ("local time of value taken for UTC == local time of a clock time", q => q.Where(r => DateTime.SpecifyKind(r.Open.LowerBound() ?? r.At, DateTimeKind.Utc).ToLocalTime() == r.Ts.ToLocalTime()).OrderBy(r => r.Id).Select(r => r.Id)),
        ("offset of a timestamptz(3)'s clock time == offset of a bound", q => q.Where(r => (DateTimeOffset)r.Offset3.DateTime == (DateTimeOffset)r.Wall.LowerBound()!.Value).OrderBy(r => r.Id).Select(r => r.Id)),
        ("offset of a timestamptz(3)'s clock time == offset of a clock time, beside a bound", q => q.Where(r => r.Wall.LowerBound() != null && (DateTimeOffset)r.Offset3.DateTime == (DateTimeOffset)r.Ts).OrderBy(r => r.Id).Select(r => r.Id)),
        ("local time of bound ?? timestamptz(3)'s clock time", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Offset3.DateTime).ToLocalTime())),

        // Two local times in the final Select: both are PostgreSQL's, or neither is.
        ("local time of a DateTimeOffset bound's clock time == local time of a clock time, selected", q => q.OrderBy(r => r.Id).Select(r => r.Moments.LowerBound()!.Value.DateTime.ToLocalTime() == r.Ts.ToLocalTime())),
        ("local time of a bound's local time == local time of a bound, selected", q => q.OrderBy(r => r.Id).Select(r => r.Wall.LowerBound()!.Value.ToLocalTime().ToLocalTime() == r.Wall.LowerBound()!.Value.ToLocalTime())),
        ("local time of the clock time of the offset of value or bound == local time of a bound, selected", q => q.OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value)).DateTime.ToLocalTime() == r.Wall.LowerBound()!.Value.ToLocalTime())),

        // Behind a derived table.
        ("set Contains the universal time of a DateTimeOffset bound's clock time, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Moments.LowerBound()!.Value.DateTime }).Distinct().Where(x => x.Walls.Contains(x.V.ToUniversalTime())).OrderBy(x => x.Id).Select(x => x.Id)),
        ("set Contains the universal time of a bound's local time, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Wall.LowerBound()!.Value.ToLocalTime() }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Wall.LowerBound()!.Value.ToLocalTime() })).Where(x => x.Walls.Contains(x.V.ToUniversalTime())).OrderBy(x => x.Id).Select(x => x.Id)),
        ("local time of a bound's local time == that of a clock time's, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Wall.LowerBound()!.Value.ToLocalTime() }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Wall.LowerBound()!.Value.ToLocalTime() })).Where(x => x.V.ToLocalTime() == x.Ts.ToLocalTime()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("local time of bound ?? a local time == that of a value, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.At, V = r.Open.LowerBound() ?? r.Offset.LocalDateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.At, V = r.Open.LowerBound() ?? r.Offset.LocalDateTime })).Where(x => x.Id % 2 == 0 && x.V.ToLocalTime() == x.At.ToLocalTime()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("set Contains the local time of the clock time of a bound's offset, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = ((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime }).Distinct().Where(x => x.Walls.Contains(x.V.ToLocalTime())).OrderBy(x => x.Id).Select(x => x.Id)),
        ("a bound's universal time in local time, clamped, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Wall.LowerBound()!.Value.ToUniversalTime() }).Distinct().Where(x => x.Wall.Clamp(x.V.ToLocalTime()) == (DateTime?)x.Ts).OrderBy(x => x.Id).Select(x => x.Id)),
        ("the moment of a bound's offset, clamped, Take", q => q.Select(r => new { r.Id, r.Wall, r.Ts, V = ((DateTimeOffset)r.Wall.LowerBound()!.Value).UtcDateTime }).OrderBy(x => x.Id).Take(40).Where(x => x.Wall.Clamp(x.V) == (DateTime?)x.Ts).OrderBy(x => x.Id).Select(x => x.Id)),
        ("universal time of bound ?? an offset's clock time, Distinct", q => q.Select(r => new { r.Id, V = r.Open.LowerBound() ?? r.Offset.DateTime }).Distinct().OrderBy(x => x.Id).Select(x => x.V.ToUniversalTime())),
        ("text of the offset of bound ?? a converted offset == text of an offset", q => q.Where(r => r.Id != 5).OrderBy(r => r.Id).Select(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).ToString() == r.Offset.ToString())),
        ("rows joined on the offset of bound ?? an offset's clock time", q => q.Join(q, r => (object)(DateTimeOffset)(r.Open.LowerBound() ?? r.Offset.DateTime), s => (object)(DateTimeOffset)s.Ts, (r, s) => new { A = r.Id, B = s.Id }).OrderBy(x => x.A).ThenBy(x => x.B).Select(x => x.A * 100 + x.B))
    ];

    /// <summary>What is right only where the process and the session share a time zone.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> InOneTimeZone() =>
    [
        ("a clamped local time in New York", q => q.OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(r.Wall.Clamp(r.At.ToLocalTime())!.Value, "America/New_York"))),
        ("the moment of the offset of the clock time of a bound's offset == a moment", q =>
        {
            var moment = ((DateTimeOffset)((DateTimeOffset)BothKinds.Rows()[0].Wall.LowerBound()!.Value).DateTime).UtcDateTime;
            return q.Where(r => ((DateTimeOffset)((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime).UtcDateTime == moment).OrderBy(r => r.Id).Select(r => r.Id);
        }),
        ("seconds from a clock time to the clock time of a bound's offset", q => q.OrderBy(r => r.Id).Select(r => (((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime - Moments[0]).Seconds)),
        ("offset of a clamped local time", q => q.OrderBy(r => r.Id).Select(r => (DateTimeOffset)r.Wall.Clamp(r.At.ToLocalTime())!.Value)),
        ("universal time of bound ?? value, Distinct", q => q.Select(r => new { r.Id, V = r.Open.LowerBound() ?? r.At }).Distinct().OrderBy(x => x.Id).Select(x => x.V.ToUniversalTime())),
        ("file time of bound ?? value, through two derived tables", q => q.Select(r => new { r.Id, V = r.Open.LowerBound() ?? r.At }).Distinct().OrderBy(x => x.Id).Take(40).Select(x => new { x.Id, W = x.V }).Distinct().OrderBy(x => x.Id).Select(x => x.W.ToFileTime())),
        ("file time of bound ?? UtcDateTime, Distinct", q => q.Select(r => new { r.Id, V = r.Open.LowerBound() ?? r.Offset.UtcDateTime }).Distinct().OrderBy(x => x.Id).Select(x => x.V.ToFileTime())),
        ("universal time of a month after bound ?? value, Distinct", q => q.Where(r => r.Id % 2 == 1).Select(r => new { r.Id, V = (r.Open.LowerBound() ?? r.At).AddMonths(1) }).Distinct().OrderBy(x => x.Id).Select(x => x.V.ToUniversalTime())),
        ("a local time in universal time, clamped, Distinct", q => q.Select(r => new { r.Id, r.Wall, r.Walls, r.Ts, r.At, V = r.Offset.LocalDateTime }).Distinct().Where(x => x.Wall.Clamp(x.V.ToUniversalTime()) == (DateTime?)x.Ts).OrderBy(x => x.Id).Select(x => x.Id)),
        ("hour of bound ?? value, Distinct", q => q.Select(r => new { r.Id, V = r.Open.LowerBound() ?? r.At }).Distinct().OrderBy(x => x.Id).Select(x => x.V.Hour)),
        ("time of day of the offset of bound ?? value in UTC", q => q.OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(((DateTimeOffset)(r.Open.LowerBound() ?? r.At)).UtcDateTime, DateTimeKind.Local).TimeOfDay))
    ];

    /// <summary>What is right only where the process is in UTC: local time is UTC then, whichever time zone the session is in.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> WithTheProcessInUtc() =>
    [
        ("three hours before bound ?? a local time == three hours before a value", q => q.Where(r => (r.Open.LowerBound() ?? r.Offset.LocalDateTime) - TimeSpan.FromHours(3) == r.At - TimeSpan.FromHours(3)).OrderBy(r => r.Id).Select(r => r.Id)),
        ("bound ?? a local time is no later than a value, selected", q => q.OrderBy(r => r.Id).Select(r => (r.Open.LowerBound() ?? r.Offset.LocalDateTime) <= r.At)),
        ("local time of the greatest of a value and a bound == local time of a value, Distinct", q => q.Select(r => new { r.Id, r.At, V = new[] { r.At, r.Wall.LowerBound()!.Value }.Max() }).Distinct().Where(x => x.V.ToLocalTime() == x.At.ToLocalTime()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("a month after bound ?? value == a month after a value, Distinct", q => q.Select(r => new { r.Id, r.At, V = r.Open.LowerBound() ?? r.At }).Distinct().Where(x => x.V.AddMonths(1) == x.At.AddMonths(1)).OrderBy(x => x.Id).Select(x => x.Id))
    ];

    /// <summary>What is right only where the process and the session are in UTC: PostgreSQL writes the text of a moment on the session's clock.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<BothRow>, IEnumerable> Ask)> InUtc() =>
    [
        ("days after the offset of bound ?? a converted offset, grouped", q => q.GroupBy(r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).AddDays(1)).Select(g => g.Key).AsEnumerable().Order()),
        ("text of the clock time of a bound's offset == text of a value, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.At, V = ((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.At, V = ((DateTimeOffset)r.Wall.LowerBound()!.Value).DateTime })).Where(x => x.V.ToString() == x.At.ToString()).OrderBy(x => x.Id).Select(x => x.Id)),
        ("text of the clock time of the offset of bound ?? value == text of a value, Concat", q => q.Where(r => r.Id < 5).Select(r => new { r.Id, r.At, V = ((DateTimeOffset)(r.Open.LowerBound() ?? r.At)).DateTime }).Concat(q.Where(r => r.Id > 4).Select(r => new { r.Id, r.At, V = ((DateTimeOffset)(r.Open.LowerBound() ?? r.At)).DateTime })).Where(x => x.V.ToString() == x.At.ToString()).OrderBy(x => x.Id).Select(x => x.Id))
    ];

    [TestMethod]
    [DataRow("Europe/Berlin", "Europe/Berlin")]
    [DataRow("UTC", "UTC")]
    [DataRow("UTC", "Europe/Berlin")]
    [DataRow("America/Sao_Paulo", "America/New_York")]
    public async Task EveryShape_AnswersAsMemory(string process, string session)
    {
        ContainerLifecycle.RequireDatabase();
        var before = Environment.GetEnvironmentVariable("TZ");
        BothKinds.RunIn(process);
        try
        {
            var setup            = $"process {process}, session {session}";
            var differences      = new List<string>();
            var connectionString = await BothKinds.Seeded(ContainerLifecycle.ConnectionString!, "both_kinds_shapes", BothKinds.Rows());

            await BothKinds.Ask(differences, setup, connectionString, session, Everywhere());
            await BothKinds.Set(differences, setup, connectionString, session, "a day after a DateTimeOffset bound, into a clock time", r => r.Clock, r => r.Moments.LowerBound()!.Value.UtcDateTime.AddDays(1));
            await BothKinds.Set(differences, setup, connectionString, session, "a range from the clock time of offset or bound", r => r.Wall,
                r => DateTimeRange.CreateFinite((r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime, (r.Id > 4 ? r.Offset : r.Moments.LowerBound()!.Value).DateTime.AddDays(1), true, false));

            if (process == session || process == "UTC")
            {
                await BothKinds.Ask(differences, setup, connectionString, session, OnTheLocalClock());
                await BothKinds.Set(differences, setup, connectionString, session, "the moment of a bound, into a clock time", r => r.Clock, r => ((DateTimeOffset)r.Wall.LowerBound()!.Value).UtcDateTime);
                await BothKinds.Set(differences, setup, connectionString, session, "local time of the greatest of two columns, into a clock time", r => r.Clock, r => new[] { r.Ts, r.At }.Max().ToLocalTime(), r => r.Wall.LowerBound() != null);
                await BothKinds.Set(differences, setup, connectionString, session, "the offset of bound ?? an offset's clock time, into a document", r => r.Doc.Offset, r => (DateTimeOffset)(r.Open.LowerBound() ?? r.Offset.DateTime));
                await BothKinds.Set(differences, setup, connectionString, session, "the moment of value or bound, into a document's clock time", r => r.Doc.Clock, r => ((DateTimeOffset)(r.Id > 4 ? r.At : r.Wall.LowerBound()!.Value)).UtcDateTime);
                await BothKinds.Set(differences, setup, connectionString, session, "the moment of bound ?? a converted offset, into a document's clock time", r => r.Doc.Clock, r => ((DateTimeOffset)(r.Open.LowerBound() ?? r.Stored.UtcDateTime)).UtcDateTime);
                await BothKinds.Set(differences, setup, connectionString, session, "local time of bound ?? timestamptz(3)'s clock time, into a document", r => r.Doc.Clock, r => (r.Open.LowerBound() ?? r.Offset3.DateTime).ToLocalTime());
                await BothKinds.Set(differences, setup, connectionString, session, "five hours after a bound's offset, into a converted clock time", r => r.StoredClock, r => ((DateTimeOffset)r.Wall.LowerBound()!.Value).AddHours(5));
                await BothKinds.Set(differences, setup, connectionString, session, "set Add of the universal time of a bound", r => r.Added, r => r.Added.Add(r.Wall.LowerBound()!.Value.ToUniversalTime()));
            }

            if (process == session) await BothKinds.Ask(differences, setup, connectionString, session, InOneTimeZone());
            if (process == "UTC") await BothKinds.Ask(differences, setup, connectionString, session, WithTheProcessInUtc());
            if (process == "UTC" && session == "UTC") await BothKinds.Ask(differences, setup, connectionString, session, InUtc());

            Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
        }
        finally { BothKinds.RunIn(before); }
    }
}
