using System.Linq.Expressions;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A <see cref="DateTime"/> stored as <c>timestamp with time zone</c>, Npgsql's default, meets a
/// <see cref="DateTimeRange"/> or <see cref="DateTimeSet"/>, which hold <c>timestamp</c>, as its UTC clock time, in every
/// session (#1026). PostgreSQL converts the pair in the session's time zone, so <c>Walls.Contains(r.Utc)</c> answered by
/// the connection and <c>Walls.Add(r.Utc)</c> stored another time, without an error.
/// </summary>
/// <remarks>Memory compares ticks and ignores <see cref="DateTime.Kind"/>; only a session outside UTC shows a missing conversion.</remarks>
[TestClass]
public sealed class TimestamptzOperandParityTests
{
    private static readonly string[] Zones = ["UTC", "America/New_York", "Asia/Kolkata"];

    private static readonly DateTime Noon = new(2026, 1, 15, 12, 30, 0);

    private static readonly List<DateTime> Clocks = [Noon.AddMinutes(15), new DateTime(2026, 3, 8, 2, 30, 0)];

    private static IEnumerable<(string Name, Expression<Func<ClockRow, bool>> Where)> Questions(List<DateTime> captured) =>
    [
        ("an element of a parameter in the range and <= greatest of value and bound", r => captured.Any(c => c <= new[] { r.Utc, r.Wall.LowerBound()!.Value }.Max() && r.Wall.Contains(c))),
        ("set Contains", r => r.Walls.Contains(r.Utc)),
        ("set Contains, nullable", r => r.Walls.Contains(r.MaybeUtc!.Value)),
        ("set Contains, timestamptz(3)", r => r.Walls.Contains(r.Milli)),
        ("set Contains, computed", r => r.Walls.Contains(r.Utc.AddMinutes(30))),
        ("set Contains, UtcDateTime", r => r.Walls.Contains(r.Moment.UtcDateTime)),
        ("set Add", r => r.Walls.Add(r.Utc).Count == r.Walls.Count),
        ("set Add of a timestamptz(3) clock time, half an hour on", r => r.Id != 6 && r.Walls.Add(r.Moment3.DateTime.AddMinutes(30)) == r.Walls),
        ("set Add of a timestamptz(3) clock time", r => r.Id != 6 && r.Walls.Add(r.Moment3.DateTime) == r.Walls),
        // The operand converted for the set makes the statement one that reads a clock time in UTC, plain columns brought together too (#1055).
        ("hour of the least of two plain columns, beside set Contains", r => r.Walls.Contains(r.Utc) && new[] { r.Ts, r.Utc }.Min().Hour == 12),
        ("least of two plain columns in a list, beside a bound", r => r.Id != 6 && new[] { r.Ts, r.Wall.UpperBound()!.Value }.Contains(new[] { r.Ts, r.Utc }.Min())),
        ("set Add, compared", r => r.Walls.Add(r.Utc) == r.Walls),
        ("set Remove", r => r.Walls.Remove(r.Utc).Count == r.Walls.Count),
        ("set Remove, compared", r => r.Walls.Remove(r.Utc) == r.Walls),
        ("wrapper set Contains", r => r.Stamps.Contains(r.Stamp)),
        // A set's elements, the pieces of Split and the ranges of a range set as a sequence (Walls.Values.Any(…),
        // Split(…).Count(…), Shifts.Any(…)) are not translated on the 10.x line, which has no element subquery: EF Core
        // refuses them, as 10.8.0 does, so the rows of main's copy that ask them are left out here (#1055).
        ("range Contains", r => r.Wall.Contains(r.Utc)),
        ("range set Contains", r => r.Shifts.Contains(r.Utc)),
        ("factory", r => DateTimeRange.CreateFinite(r.Utc, r.Utc.AddHours(1), true, false) == r.Wall),
        ("lower ==", r => r.Wall.LowerBound() == r.Utc),
        ("lower ==, the other way round", r => r.Utc == r.Wall.LowerBound()),
        ("lower == timestamptz(3)", r => r.Wall.LowerBound() == r.Milli),
        ("greatest of timestamptz(3) and bound == timestamptz(3)", r => new[] { r.Milli, r.Wall.LowerBound()!.Value }.Max() == r.Milli),
        ("lower !=", r => r.Wall.LowerBound() != r.Utc),
        ("lower.Value <=", r => r.Wall.LowerBound()!.Value <= r.Utc),
        ("upper >", r => r.Wall.UpperBound() > r.Utc),
        ("upper < UtcNow", r => r.Wall.UpperBound() < DateTime.UtcNow),
        ("range set lower ==", r => r.Shifts.LowerBound() == r.Utc),
        ("lower == nullable", r => r.Wall.LowerBound() == r.MaybeUtc),
        ("bound ?? value", r => (r.Open.LowerBound() ?? r.Utc) == r.Ts),
        ("value ?? bound", r => (r.MaybeUtc ?? r.Wall.LowerBound()) == r.Utc),
        ("condition over both", r => (r.Id > 0 ? r.Wall.LowerBound()!.Value : r.Utc) == r.Ts),
        ("condition over both, value first", r => (r.Id < 0 ? r.Wall.LowerBound()!.Value : r.Utc) == r.Ts),
        ("in a list with the bound", r => new[] { r.Utc, r.Utc.AddHours(3) }.Contains(r.Wall.LowerBound()!.Value)),
        ("in a list, value first, through Any", r => new[] { r.Utc, r.Wall.LowerBound()!.Value }.Any(v => v == r.Wall.LowerBound())),
        ("in a list, bound first, through Any", r => new[] { r.Wall.LowerBound()!.Value, r.Utc.AddHours(3) }.Any(v => v == r.Utc)),
        ("distinct values of a list", r => new[] { r.Utc, r.Wall.LowerBound()!.Value }.Distinct().Count() == 1),
        ("set Contains over a list of both", r => new[] { r.Utc.AddDays(-400), r.Wall.LowerBound()!.Value }.Any(v => r.Walls.Contains(v))),
        ("array column Contains a bound", r => r.Utcs.Contains(r.Wall.LowerBound()!.Value)),
        ("position of a bound in an array column", r => Array.IndexOf(r.Utcs, r.Wall.LowerBound()!.Value) == 0),
        ("value less a span of bounds", r => r.Utc - (r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value) == r.Utc.AddHours(-1)),
        ("span of bounds == span of both", r => r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value == r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value),
        ("value less bound == bound less value", r => r.Utc - r.Slot.LowerBound()!.Value == r.Slot.LowerBound()!.Value - r.Utc),
        ("condition over spans", r => (r.Id > 1 ? r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value : r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value) == r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value),
        ("list of spans", r => new[] { r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value, r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value }.Distinct().Count() == 1),
        ("bound less a span of both", r => (r.Id == 6 ? r.Slot.LowerBound()!.Value : r.Slot.UpperBound()!.Value - (r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value)) == r.Ts),
        ("value less a span and a column", r => r.Utc - (r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value + r.Len) == r.Utc.AddHours(-3)),
        ("value less a span less a column", r => r.Utc - (r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value - r.Len) == r.Utc.AddHours(1)),
        // A chain this long never ends if each subtraction asks its left side twice.
        ("span less forty columns", r => r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value
              - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len
              - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len
              - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len
              - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len - r.Len == r.Ts - r.Ts.AddHours(79)),
        ("value less the longest span", r => r.Utc - new[] { r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value, r.Utc - r.Utc }.Max() == r.Utc.AddHours(-1)),
        ("value less a span from a list", r => new[] { r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value, r.Len }.Any(v => r.Utc - v == r.Utc.AddHours(-1))),
        ("bound less a span from a list", r => r.Id < 6 && new[] { r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value, r.Len }.Any(v => r.Slot.UpperBound()!.Value - v == r.Ts)),
        ("bound less a span of both and a column", r => r.Id < 6 && r.Slot.UpperBound()!.Value - (r.Utc.AddHours(1) - r.Slot.LowerBound()!.Value + r.Len) == r.Ts - r.Len),
        ("list of two plain columns against a bound", r => new[] { r.Utc, r.Ts }.Any(v => v == r.Slot.LowerBound())),
        ("list of value, bound and plain column", r => new[] { r.Utc, r.Slot.UpperBound()!.Value, r.Ts }.Any(v => v == r.Slot.LowerBound())),
        ("JSON property == bound", r => r.Doc.At == r.Wall.LowerBound()),
        // A step of a bound beside a value with a time zone, which Npgsql refused while it translated (#1091).
        ("bound a day on == value a day on", r => r.Id != 6 && r.Wall.LowerBound()!.Value.AddDays(1) == r.Utc.AddDays(1)),
        ("bound an hour on > value", r => r.Wall.LowerBound()!.Value.AddHours(1) > r.Utc),
        ("value a month on == bound a month on", r => r.Id != 6 && r.Utc.AddMonths(1) == r.Wall.LowerBound()!.Value.AddMonths(1)),
        ("bound a day on < UtcNow", r => r.Wall.LowerBound()!.Value.AddDays(1) < DateTime.UtcNow),
        ("bound a day on == timestamptz(3) a day on", r => r.Wall.LowerBound()!.Value.AddDays(1) == r.Milli.AddDays(1)),
        // A step of a node of both kinds holds a timestamptz, which its first arm does not say (#1092).
        ("bound ?? value, a day on == value a day on", r => r.Id != 6 && (r.Open.LowerBound() ?? r.Utc).AddDays(1) == r.Utc.AddDays(1)),
        ("bound or value, an hour on == value an hour on", r => (r.Id < 0 ? r.Wall.LowerBound()!.Value : r.Utc).AddHours(1) == r.Utc.AddHours(1)),
        ("greatest of bound and value, a day on == value a day on", r => r.Id != 6 && new[] { r.Wall.LowerBound()!.Value, r.Utc }.Max().AddDays(1) == r.Utc.AddDays(1)),
        ("date of bound ?? value == date of value", r => (r.Open.LowerBound() ?? r.Utc).Date == r.Utc.Date),
        // A value of both kinds as the operand of a Contains, beside a constant and beside a timestamptz(3) (#1105).
        ("set Contains a step of bound ?? value", r => r.Id != 6 && r.Walls.Contains((r.Open.LowerBound() ?? r.Utc).AddMinutes(30))),
        ("set Add of a step of bound ?? value", r => r.Id != 6 && r.Walls.Add((r.Open.LowerBound() ?? r.Utc).AddMinutes(30)) == r.Walls),
        ("range Contains a step of bound ?? value", r => r.Id != 6 && r.Wall.Contains((r.Open.LowerBound() ?? r.Utc).AddMinutes(30))),
        ("bound or value == a constant", r => (r.Id > 0 ? r.Wall.LowerBound()!.Value : r.Utc) == new DateTime(2026, 3, 8, 2, 30, 0)),
        ("values of both kinds all in an array column", r => new[] { r.Open.LowerBound() ?? r.Utc }.All(x => r.Utcs.Contains(x))),
        ("timestamptz(3) or bound, a day on == value a day on", r => r.Id != 6 && (r.Id > 0 ? r.Milli : r.Wall.LowerBound()!.Value).AddDays(1) == r.Utc.AddDays(1)),
        // GREATEST and LEAST of two plain columns beside a bound: the column without a zone is read in UTC too (#1055).
        ("least of two plain columns <= bound", r => new[] { r.Utc, r.Ts }.Min() <= r.Wall.LowerBound()),
        ("greatest of two plain columns == bound", r => new[] { r.Utc, r.Ts }.Max() == r.Wall.LowerBound()),
        // Two plain columns brought together beside a bound are read in UTC, and so is what stands around them (#1055).
        ("least of two plain columns <= a constant, beside a bound", r => r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min() <= new DateTime(2026, 1, 15, 12, 30, 0)),
        ("least of two plain columns, a day on == a constant, beside a bound", r => r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min().AddDays(1) == new DateTime(2026, 3, 9, 2, 30, 0)),
        // The date of a value of both kinds in a range's constructor, which has no timestamptz form (42883).
        ("range from the date of bound ?? value", r => r.Id != 6 && DateTimeRange.CreateFinite((r.Open.LowerBound() ?? r.Utc).Date, r.Utc.Date.AddDays(1), true, false).Contains(r.Ts)),
        // A part is written for the kind a value is declared as, and gets the clock time in UTC where it holds a timestamptz (#1055).
        ("hour of bound ?? value", r => (r.Open.LowerBound() ?? r.Utc).Hour == 12),
        ("day of bound ?? value", r => r.Id != 6 && (r.Open.LowerBound() ?? r.Utc).AddHours(9).Day == 15),
        ("day of the year of value ?? bound", r => (r.MaybeUtc ?? r.Wall.LowerBound()!.Value).DayOfYear == 15),
        ("DateOnly of bound ?? value", r => r.Id != 6 && DateOnly.FromDateTime(r.Open.LowerBound() ?? r.Utc.AddHours(10)) == new DateOnly(2026, 1, 15)),
        ("time of day of a timestamptz(3) clock time, beside a step into a range", r => r.Id != 6 && r.Span.Contains(r.Moment.AddDays(1)) && r.Moment3.DateTime.TimeOfDay == new TimeSpan(12, 30, 0)),
        ("TimeOnly of a timestamptz(3) clock time, beside a step into a range", r => r.Id != 6 && r.Span.Contains(r.Moment.AddDays(1)) && TimeOnly.FromDateTime(r.Moment3.DateTime) == new TimeOnly(12, 30)),
        ("time of day of bound ?? value", r => (r.Open.LowerBound() ?? r.Utc).TimeOfDay == new TimeSpan(12, 30, 0)),
        ("TimeOnly of the least of two plain columns, beside a bound", r => r.Wall.LowerBound() != null && TimeOnly.FromDateTime(new[] { r.Ts, r.Utc }.Min()) == new TimeOnly(12, 30)),
        ("hour of the least of two plain columns, beside a bound", r => r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min().Hour == 12),
        ("text of the least of two plain columns, beside a bound", r => r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min().ToString().Contains("12:30")),
        ("text of the least of two plain columns, put together", r => r.Wall.LowerBound() != null && ("at " + new[] { r.Ts, r.Utc }.Min()).Contains("12:30")),
        ("text of bound ?? value, joined", r => r.Id != 6 && string.Join("|", new[] { "at", (r.Open.LowerBound() ?? r.Utc).ToString() }).Contains("12:30")),
        // A part of a part: the inner one says what the outer one is asked of.
        ("hour of the date of bound ?? value", r => (r.Open.LowerBound() ?? r.Utc).Date.Hour == 0),
        ("day of the date of the least of two plain columns, beside a bound", r => r.Id != 6 && r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min().AddHours(9).Date.Day == 15),
        ("day of a day after bound ?? value", r => r.Id != 6 && (r.Open.LowerBound() ?? r.Utc).AddDays(1).Day == 16),
        ("hour of a day after the least of two plain columns, beside a bound", r => r.Id != 6 && r.Wall.LowerBound() != null && new[] { r.Ts, r.Utc }.Min().AddDays(1).Hour == 2),
        ("hour of SpecifyKind of bound ?? value", r => DateTime.SpecifyKind(r.Open.LowerBound() ?? r.Utc, DateTimeKind.Utc).Hour == 12),
        ("a function of the consumer's over bound ?? value", r => ClockContext.HourText(r.Open.LowerBound() ?? r.Utc, "HH24") == "12"),
        ("SpecifyKind of bound ?? value == value", r => DateTime.SpecifyKind(r.Open.LowerBound() ?? r.Utc, DateTimeKind.Utc) == r.Utc),
        // Npgsql declares AT TIME ZONE over a column with a precision as the kind it is converted from (#1055).
        ("range Contains the clock time of timestamptz(3)", r => r.Wall.Contains(r.Moment3.DateTime)),
        ("set Contains the clock time of timestamptz(3)", r => r.Walls.Contains(r.Moment3.DateTime)),
        ("bound == the clock time of timestamptz(3)", r => r.Wall.LowerBound() == r.Moment3.DateTime),
        ("date of timestamptz(3), beside a bound", r => r.Wall.LowerBound() != null && r.Moment3.Date == new DateTime(2026, 3, 8)),
        ("hour of the clock time of timestamptz(3), beside a bound", r => r.Wall.LowerBound() != null && r.Moment3.DateTime.Hour == 12),
        ("day of the date of the clock time of timestamptz(3), beside a bound", r => r.Wall.LowerBound() != null && r.Moment3.DateTime.AddHours(9).Date.Day == 15),
        ("SpecifyKind of timestamptz(3) or bound == bound", r => DateTime.SpecifyKind(r.Id > 0 ? r.Milli : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified) == r.Wall.LowerBound()),
        // EF Core writes the conversion of UtcDateTime to DateTime? as a cast to what stands beside it (#1055).
        ("UtcDateTime ?? bound == value", r => ((r.Id > 0 ? (DateTime?)r.Moment.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value) == r.Utc),
        ("hour of bound ?? UtcDateTime == hour of value", r => (r.Open.LowerBound() ?? r.Moment.UtcDateTime).Hour == r.Utc.Hour),
        ("UtcDateTime ?? bound, a day on == value a day on", r => r.Id != 6 && ((r.Id > 0 ? (DateTime?)r.Moment.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value).AddDays(1) == r.Utc.AddDays(1)),
        // EF Core reads UtcDateTime of a condition over an owned JSON property arm by arm, and types the condition as an offset (#1055).
        ("date of UtcDateTime of an owned JSON property or bound == date of value", r => r.Id != 6 && (r.Id > 1 ? r.Note.Off : r.Span.LowerBound()!.Value).UtcDateTime.Date == r.Utc.Date),
        ("date of UtcDateTime or bound == date of a clock time", r => r.Id != 6 && (r.Id > 1 ? r.Moment.UtcDateTime : r.Wall.LowerBound()!.Value).Date == r.Ts.Date),
        // The elements of a list are typed by the first question about them, and compared with the other kind after it (#1055).
        ("an element of a list in the range and <= greatest of value and bound", r => Clocks.Any(c => c <= new[] { r.Utc, r.Wall.LowerBound()!.Value }.Max() && r.Wall.Contains(c))),
        // The operand of a range or a set is converted by itself, where the statement reads no bound (#1055).
        ("range Contains the least of two plain columns", r => r.Wall.Contains(new[] { r.Ts, r.Utc }.Min())),
        ("range Contains the least of two plain columns, an hour on", r => r.Id != 6 && r.Wall.Contains(new[] { r.Ts, r.Utc }.Min().AddMinutes(30))),
        ("set Contains the least of two plain columns", r => r.Walls.Contains(new[] { r.Ts, r.Utc }.Min())),
        ("set Contains UtcDateTime or a clock time", r => r.Walls.Contains((r.Id > 3 ? (DateTime?)r.Moment.UtcDateTime : null) ?? r.Ts)),
        ("set Add of the least of two plain columns", r => r.Walls.Add(new[] { r.Ts, r.Utc }.Min()) == r.Walls),
        ("range from the least of two plain columns", r => r.Id != 6 && DateTimeRange.CreateFinite(new[] { r.Ts, r.Utc }.Min(), r.Ts.AddHours(1), true, false) == r.Wall),
        // A step into a range is made in UTC, and so is what the statement brings together, though it reads no bound (#1055).
        ("least of two plain columns, a day on == a constant, beside a step into a range", r => r.Span.Contains(r.Moment.AddDays(1)) && new[] { r.Ts, r.Utc }.Min().AddDays(1) == new DateTime(2026, 3, 9, 2, 30, 0)),
        ("least of two plain columns, a day on == a constant, beside a step into a set of hours", r => r.Hours.Contains(r.Moment.AddDays(1).Hour) && new[] { r.Ts, r.Utc }.Min().AddDays(1) == new DateTime(2026, 3, 9, 2, 30, 0)),
        ("Clamp of bound ?? value == value", r => r.Wall.Clamp(r.Open.LowerBound() ?? r.Utc) == r.Utc),
        ("greatest of value and bound == value", r => new[] { r.Utc, r.Wall.LowerBound()!.Value }.Max() == r.Utc),
        ("coalesce of bound and value == value", r => (r.Open.LowerBound() ?? r.Utc) == r.Utc),
        ("bounds all in an array column", r => new[] { r.Wall.LowerBound()!.Value }.All(x => r.Utcs.Contains(x))),
        ("control: timestamp column", r => r.Walls.Contains(r.Ts) && r.Wall.LowerBound() == r.Ts)
    ];

    [TestMethod]
    public async Task ATimestamptzValue_IsComparedAsItsUtcClockTime_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_operands");
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            foreach (var (name, where) in Questions(Clocks))
            {
                var compiled = where.Compile();
                var expected = string.Join(",", rows.Where(r => Memory(compiled, r)).Select(r => r.Id));
                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
                if (answered != expected) differences.Add($"[{zone}] {name}: memory [{expected}], the query [{answered}]");
            }

            // ToUniversalTime() reads a clock time in the session's time zone, as memory does in the process's, and with it the step in
            // the value it converts: 60 days on are that on this clock, across a change of it too (#1055).
            var clock = LocalTime(zone);
            foreach (var row in rows.Where(r => r.Wall.LowerBound() is { } from && from.Year == 2026))
            {
                var next = row.Wall.LowerBound()!.Value.AddDays(60);
                if (clock.IsInvalidTime(next.AddDays(-60)) || clock.IsInvalidTime(next) || clock.IsAmbiguousTime(next)) continue;
                var moment = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(next, DateTimeKind.Unspecified), clock);
                var found  = await context.Rows.Where(r => (r.Wall.LowerBound() ?? r.Utc).AddDays(60).ToUniversalTime() == moment).Select(r => r.Id).ToListAsync();
                if (!found.Contains(row.Id)) differences.Add($"[{zone}] bound ?? value, 60 days on, to universal time: row {row.Id} is not found at {moment:O}");
            }

            // So do the members EF Core computes in memory that take a clock time for local time. The value comes back as a UTC
            // moment, which no longer says that it was one, so they are given it as 10.8.0 selected it. Selected itself, it keeps its ticks (#1055).
            var members = await context.Rows.OrderBy(r => r.Id).Select(r => new
            {
                r.Id,
                Value     = r.Wall.LowerBound() ?? r.Utc,
                File      = (r.Wall.LowerBound() ?? r.Utc).ToFileTime(),
                Cast      = (DateTimeOffset)(r.Wall.LowerBound() ?? r.Utc),
                Made      = new DateTimeOffset(r.Wall.LowerBound() ?? r.Utc),
                Converted = TimeZoneInfo.ConvertTimeToUtc(r.Wall.LowerBound() ?? r.Utc),
                Least     = new[] { r.Ts, r.Utc }.Min().ToFileTime()
            }).ToListAsync();
            foreach (var (row, read) in rows.Zip(members))
            {
                DateTime Moment(DateTime? local) => local is { } from ? TimeZoneInfo.ConvertTimeToUtc(from, clock) : row.Utc;
                if (row.Wall.LowerBound() is { } start && (start.Year != 2026 || clock.IsInvalidTime(start) || clock.IsAmbiguousTime(start)) || clock.IsInvalidTime(row.Ts) || clock.IsAmbiguousTime(row.Ts)) continue;
                var moment = Moment(row.Wall.LowerBound());
                var least  = new[] { Moment(row.Ts), row.Utc }.Min();
                if (read.Value.Ticks != (row.Wall.LowerBound() ?? row.Utc).Ticks) differences.Add($"[{zone}] row {row.Id}: bound ?? value is {read.Value:O}");
                if (read.File != moment.ToFileTimeUtc()) differences.Add($"[{zone}] row {row.Id}: ToFileTime() of bound ?? value is that of {DateTime.FromFileTimeUtc(read.File):O}, not of {moment:O}");
                if (read.Cast != moment) differences.Add($"[{zone}] row {row.Id}: (DateTimeOffset)(bound ?? value) is {read.Cast:O}, not {moment:O}");
                if (read.Made != moment) differences.Add($"[{zone}] row {row.Id}: new DateTimeOffset(bound ?? value) is {read.Made:O}, not {moment:O}");
                if (read.Converted != moment) differences.Add($"[{zone}] row {row.Id}: ConvertTimeToUtc(bound ?? value) is {read.Converted:O}, not {moment:O}");
                if (read.Least != least.ToFileTimeUtc()) differences.Add($"[{zone}] row {row.Id}: ToFileTime() of the least of two columns is that of {DateTime.FromFileTimeUtc(read.Least):O}, not of {least:O}");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// What takes a clock time for local time, <c>ToFileTime()</c> or the conversion to <see cref="DateTimeOffset"/>, is given the value 10.8.0
    /// selected: read in UTC, it would no longer agree with memory where the session and the process share a time zone (#1055).
    /// </summary>
    [TestMethod]
    public async Task AMemberThatTakesAClockTimeForLocalTime_GetsTheLastReleasesValue_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_local_clock");
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var rows  = await context.Rows.AsNoTracking().ToDictionaryAsync(r => r.Id);
            var clock = LocalTime(zone);

            // A query that reads no bound, whose step goes into a range: the pair is the session's.
            foreach (var read in await context.Rows.Where(r => r.Id != 6 && r.Span.Contains(r.Moment.AddDays(1))).Select(r => new { r.Id, File = new[] { r.Ts, r.Utc }.Min().ToFileTime() }).ToListAsync())
            {
                var row = rows[read.Id];
                if (clock.IsInvalidTime(row.Ts) || clock.IsAmbiguousTime(row.Ts)) continue;
                var least = new[] { TimeZoneInfo.ConvertTimeToUtc(row.Ts, clock), row.Utc }.Min();
                if (read.File != least.ToFileTimeUtc()) differences.Add($"[{zone}] row {row.Id}: ToFileTime() of the least of two columns is that of {DateTime.FromFileTimeUtc(read.File):O}, not of {least:O}");
            }

            // UtcDateTime beside a bound is the session's clock time.
            foreach (var read in await context.Rows.Where(r => r.Id != 6).Select(r => new { r.Id, File = ((r.Id > 0 ? (DateTime?)r.Moment.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value).ToFileTime() }).ToListAsync())
            {
                var local = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(rows[read.Id].Moment.UtcDateTime, clock), DateTimeKind.Unspecified);
                if (read.File != local.ToFileTime()) differences.Add($"[{zone}] row {read.Id}: ToFileTime() of UtcDateTime ?? bound is that of {DateTime.FromFileTime(read.File):O}, not of {local:O}");
            }

            // A step of it is converted back on the same clock, by the query: the day after 12:30 UTC.
            foreach (var read in await context.Rows.Where(r => r.Id == 1 || r.Id == 4 || r.Id == 5).Select(r => new { r.Id, Next = ((r.Id > 0 ? (DateTime?)r.Moment.UtcDateTime : null) ?? r.Wall.LowerBound()!.Value).AddDays(1).ToUniversalTime() }).ToListAsync())
                if (read.Next != rows[read.Id].Moment.UtcDateTime.AddDays(1)) differences.Add($"[{zone}] row {read.Id}: ToUniversalTime() of UtcDateTime ?? bound, a day on, is {read.Next:O}, not {rows[read.Id].Moment.UtcDateTime.AddDays(1):O}");

            foreach (var row in rows.Values.Where(r => r.Id is 1 or 4 or 5))
            {
                // Npgsql drops the conversion of a timestamp(3) with time zone's clock time, which PostgreSQL then makes.
                var moment = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(row.Moment3.DateTime, DateTimeKind.Unspecified), clock);
                if (!await context.Rows.AnyAsync(r => r.Id == row.Id && r.Wall.LowerBound() != null && ((DateTimeOffset)r.Moment3.DateTime).UtcDateTime == moment))
                    differences.Add($"[{zone}] row {row.Id}: (DateTimeOffset)Moment3.DateTime is not {moment:O}");

                // Npgsql refuses a Utc parameter beside a value declared as a timestamp: its ticks are sent.
                var mixed = Utc(row.Wall.LowerBound()!.Value);
                if (!await context.Rows.AnyAsync(r => r.Id == row.Id && ((DateTimeOffset)(r.Wall.LowerBound() ?? r.Moment.UtcDateTime)).UtcDateTime == mixed))
                    differences.Add($"[{zone}] row {row.Id}: (DateTimeOffset)(bound ?? UtcDateTime) is not {mixed:O}");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>Questions over more than one row, whose memory is the same LINQ over the loaded rows.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<ClockRow>, IQueryable<int>> Ids)> Queries() =>
    [
        ("value in bounds", q => q.Where(r => q.Select(x => x.Wall.LowerBound()!.Value).Contains(r.Utc)).Select(r => r.Id)),
        ("bound in values", q => q.Where(r => q.Select(x => x.Utc).Contains(r.Wall.LowerBound()!.Value)).Select(r => r.Id)),
        ("value not in bounds", q => q.Where(r => !q.Where(x => x.Id < 3).Select(x => x.Wall.LowerBound()!.Value).Contains(r.Utc)).Select(r => r.Id)),
        ("value in distinct bounds", q => q.Where(r => q.Select(x => x.Wall.LowerBound()!.Value).Distinct().Contains(r.Utc)).Select(r => r.Id)),
        ("bound in Concat, value first", q => q.Where(r => q.Where(x => x.Id == 4).Select(x => x.Utc).Concat(q.Select(x => x.Wall.LowerBound()!.Value)).Contains(r.Utc)).Select(r => r.Id)),
        ("bound in Concat, bound first", q => q.Where(r => q.Where(x => x.Id == 4).Select(x => x.Wall.LowerBound()!.Value).Concat(q.Select(x => x.Utc)).Contains(r.Utc)).Select(r => r.Id)),
        ("bound in Concat of value, bound and plain column", q => q.Where(r => q.Where(x => x.Id == 4).Select(x => x.Utc).Concat(q.Where(x => x.Id == 4).Select(x => x.Wall.LowerBound()!.Value)).Concat(q.Select(x => x.Ts)).Contains(r.Wall.LowerBound()!.Value)).Select(r => r.Id)),
        ("value less a span from a Concat", q => q.Where(r => q.Where(x => x.Id == 1).Select(x => x.Slot.UpperBound()!.Value - x.Slot.LowerBound()!.Value).Concat(q.Where(x => x.Id == 1).Select(x => x.Len)).Any(v => r.Utc - v == r.Utc.AddHours(-1))).Select(r => r.Id)),
        ("latest value less longest span", q => q.GroupBy(r => r.Id).Where(g => g.Max(r => r.Utc) - g.Max(r => r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value) == g.Max(r => r.Utc.AddHours(-1))).Select(g => g.Key)),
        ("span in spans", q => q.Where(r => q.Where(x => x.Id < 4).Select(x => x.Utc.AddHours(1) - x.Slot.LowerBound()!.Value).Contains(r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value)).Select(r => r.Id)),
        ("count of Union", q => q.Where(r => q.Select(x => x.Utc).Union(q.Select(x => x.Wall.LowerBound()!.Value)).Count() == r.Id).Select(r => r.Id)),
        ("count of Union, bound first", q => q.Where(r => q.Select(x => x.Wall.LowerBound()!.Value).Union(q.Select(x => x.Utc)).Count() == r.Id).Select(r => r.Id)),
        ("count of Intersect", q => q.Where(r => q.Select(x => x.Utc).Intersect(q.Select(x => x.Wall.LowerBound()!.Value)).Count() == r.Id).Select(r => r.Id)),
        ("count of Except", q => q.Where(r => q.Select(x => x.Wall.LowerBound()!.Value).Except(q.Select(x => x.Utc)).Count() == r.Id).Select(r => r.Id)),
        // A derived column that projects a value of both kinds holds a timestamptz, which its first arm does not say (#1084).
        ("two plain columns in one, a day on == a constant, beside a bound", q => q.Where(r => q.Where(x => x.Wall.LowerBound() != null).Select(x => x.Ts).Concat(q.Select(x => x.Utc)).Any(v => v.AddDays(1) == new DateTime(2026, 3, 9, 2, 30, 0)) && r.Id < 3).Select(r => r.Id)),
        ("derived bound ?? value == bound", q => q.Select(r => new { r.Id, Either = r.Open.LowerBound() ?? r.Utc, Bound = r.Wall.LowerBound() }).Distinct().Where(x => x.Either == x.Bound).Select(x => x.Id))
    ];

    [TestMethod]
    public async Task ATimestamptzValue_MeetsBoundsOfOtherRows_InUtc_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_rows");
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var rows = await context.Rows.AsNoTracking().ToListAsync();
            foreach (var (name, ids) in Queries())
            {
                var expected = string.Join(",", ids(rows.AsQueryable()).Order());
                string answered;
                try { answered = string.Join(",", (await ids(context.Rows).ToListAsync()).Order()); }
                catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
                if (answered != expected) differences.Add($"[{zone}] {name}: memory [{expected}], the query [{answered}]");
            }

            // Memory cannot run a row comparison; in UTC it is the comparison of its first members.
            var ordered = string.Join(",", rows.Where(r => r.Wall.LowerBound()!.Value <= r.Utc).Select(r => r.Id).Order());
            var compared = string.Join(",", (await context.Rows.Where(r => EF.Functions.LessThanOrEqual(ValueTuple.Create(r.Wall.LowerBound()!.Value, 1), ValueTuple.Create(r.Utc, 1))).Select(r => r.Id).ToListAsync()).Order());
            if (compared != ordered) differences.Add($"[{zone}] row value: memory [{ordered}], the query [{compared}]");

            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Rows.Where(r => context.Rows.Where(x => x.Id < 4).Select(x => x.Wall.LowerBound()!.Value).Contains(r.Utc)).ExecuteDeleteAsync();
            var left = string.Join(",", (await context.Rows.Select(r => r.Id).ToListAsync()).Order());
            if (left != "4,5,6") differences.Add($"[{zone}] ExecuteDelete left [{left}], memory [4,5,6]");
            await transaction.RollbackAsync();
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// Values a query returns that bring a bound and a <c>timestamptz</c> value together, as memory has them by ticks. PostgreSQL
    /// makes such a pair a <c>timestamptz</c>, so 10.7.0 returned it with <see cref="DateTimeKind.Utc"/>, and it can be saved
    /// back into a <c>timestamptz</c> column, which refuses an unspecified <see cref="DateTimeKind"/> (#1055).
    /// </summary>
    private static IEnumerable<(string Name, Func<IQueryable<ClockRow>, IQueryable<DateTime>> Values)> Projections() =>
    [
        ("bound ?? value", q => q.OrderBy(r => r.Id).Select(r => r.Open.LowerBound() ?? r.Utc)),
        ("condition, bound first", q => q.OrderBy(r => r.Id).Select(r => r.Id > 1 ? r.Wall.LowerBound()!.Value : r.Utc)),
        ("condition, value first", q => q.OrderBy(r => r.Id).Select(r => r.Id > 1 ? r.Utc : r.Wall.LowerBound()!.Value)),
        ("greatest of value and bound", q => q.OrderBy(r => r.Id).Select(r => new[] { r.Wall.LowerBound()!.Value, r.Utc }.Max())),
        ("SpecifyKind of the least of two plain columns, beside a bound", q => q.Where(r => r.Id != 6 && r.Wall.LowerBound() != null).OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(new[] { r.Ts, r.Utc }.Min(), DateTimeKind.Utc))),
        ("SpecifyKind of bound ?? value", q => q.OrderBy(r => r.Id).Select(r => DateTime.SpecifyKind(r.Open.LowerBound() ?? r.Utc, DateTimeKind.Utc))),
        ("Clamp of bound ?? value", q => q.OrderBy(r => r.Id).Select(r => r.Wall.Clamp(r.Open.LowerBound() ?? r.Utc)!.Value)),
        ("Concat, bound first", q => q.Select(r => r.Wall.LowerBound()!.Value).Concat(q.Select(r => r.Utc)).OrderBy(v => v)),
        ("Union, bound first", q => q.Select(r => r.Wall.LowerBound()!.Value).Union(q.Select(r => r.Utc)).OrderBy(v => v)),
        ("Except, bound first", q => q.Select(r => r.Wall.LowerBound()!.Value).Except(q.Where(r => r.Id < 3).Select(r => r.Utc)).OrderBy(v => v)),
        ("Max of a condition", q => q.Where(r => r.Id < 6).GroupBy(r => r.Id % 2).OrderBy(g => g.Key).Select(g => g.Max(r => r.Id > 1 ? r.Wall.LowerBound()!.Value : r.Utc))),
        ("GroupBy key", q => q.GroupBy(r => r.Id > 1 ? r.Wall.LowerBound()!.Value : r.Utc).Select(g => g.Key).OrderBy(v => v))
    ];

    [TestMethod]
    public async Task AValueOfBothKinds_IsReturnedAsATimestamptz_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_projections");
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var rows = await context.Rows.AsNoTracking().ToListAsync();
            foreach (var (name, values) in Projections())
            {
                var expected = string.Join(",", values(rows.AsQueryable()).Select(v => v.Ticks));
                List<DateTime> returned;
                try { returned = await values(context.Rows).ToListAsync(); }
                catch (Exception error)
                {
                    differences.Add($"[{zone}] {name}: {error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}");
                    continue;
                }

                if (string.Join(",", returned.Select(v => v.Ticks)) != expected)
                    differences.Add($"[{zone}] {name}: memory [{string.Join(", ", values(rows.AsQueryable()).Select(v => v.ToString("O")))}], the query [{string.Join(", ", returned.Select(v => v.ToString("O")))}]");
                if (returned.Any(v => v.Kind != DateTimeKind.Utc))
                    differences.Add($"[{zone}] {name}: returned Kind {string.Join(", ", returned.Select(v => v.Kind).Distinct())}, where PostgreSQL returns a timestamptz");
            }

            // A part EF Core computes in memory from a value it can read, and in SQL from the greatest of an array of UtcDateTime (#1055).
            var times = await context.Rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => new[] { r.Moment.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().TimeOfDay).ToListAsync();
            if (!times.SequenceEqual(rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => new[] { r.Moment.UtcDateTime, r.Wall.LowerBound()!.Value }.Max().TimeOfDay)))
                differences.Add($"[{zone}] time of day of the greatest of UtcDateTime and bound: the query [{string.Join(", ", times)}]");

            // A text is computed in memory too. EF Core reads its value through a cast of its own, which is none on the session's clock (#1055).
            var texts = await context.Rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => string.Join("|", new[] { "at", ((r.Id > 1 ? r.Wall.LowerBound() : null) ?? r.Moment.UtcDateTime).ToString() })).ToListAsync();
            var wanted = rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => string.Join("|", "at", ((r.Id > 1 ? r.Wall.LowerBound() : null) ?? r.Moment.UtcDateTime).ToString())).ToList();
            if (!texts.SequenceEqual(wanted)) differences.Add($"[{zone}] text of bound ?? UtcDateTime: memory [{string.Join(", ", wanted)}], the query [{string.Join(", ", texts)}]");

            // So is the text of the least of an array whose first value EF Core can read (#1055).
            var least = await context.Rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => new[] { r.Wall.LowerBound()!.Value, r.Moment.UtcDateTime }.Min().ToString()).ToListAsync();
            var smallest = rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => new[] { r.Wall.LowerBound()!.Value, r.Moment.UtcDateTime }.Min().ToString()).ToList();
            if (!least.SequenceEqual(smallest)) differences.Add($"[{zone}] text of the least of bound and UtcDateTime: memory [{string.Join(", ", smallest)}], the query [{string.Join(", ", least)}]");

            // A clock time converted from a zone the query names is read with the Kind it has: a Utc one is refused by TimeZoneInfo (#1055).
            var kolkata = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
            var moments = await context.Rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(r.Id > 1 ? r.Moment.UtcDateTime : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified), kolkata)).ToListAsync();
            if (!moments.SequenceEqual(rows.Where(r => r.Id < 6).OrderBy(r => r.Id).Select(r => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(r.Id > 1 ? r.Moment.UtcDateTime : r.Wall.LowerBound()!.Value, DateTimeKind.Unspecified), kolkata))))
                differences.Add($"[{zone}] UtcDateTime or bound as a time in Kolkata: the query [{string.Join(", ", moments)}]");

            // What comes back is saved into a timestamptz column as it is.
            await using var transaction = await context.Database.BeginTransactionAsync();
            var row = await context.Rows.SingleAsync(r => r.Id == 1);
            row.Moved = await context.Rows.Where(r => r.Id == 1).Select(r => r.Open.LowerBound() ?? r.Utc).SingleAsync();
            try { await context.SaveChangesAsync(); }
            catch (Exception error) { differences.Add($"[{zone}] saving the value back: {error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"); }
            await transaction.RollbackAsync();
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>The clock time of an <see cref="NodaTime.Instant"/> in a column with a precision, against NodaTime's ranges and sets (#1055).</summary>
    [TestMethod]
    public async Task TheClockTimeOfAnInstantWithAPrecision_MeetsNodaTimesTypes_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_noda_precision");
        await using (var seed = new NodaClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            NodaTime.LocalDateTime[] clocks = [new(2026, 1, 15, 12, 30), new(2026, 3, 8, 2, 30), new(2026, 7, 1, 23, 30)];
            seed.AddRange(clocks.Select((clock, i) => new NodaClockRow
            {
                Id = i + 1, At3 = clock.InUtc().ToInstant(), Wall = LocalDateTimeRange.CreateFinite(clock, clock.PlusHours(1), true, false), Walls = LocalDateTimeSet.From([clock])
            }));
            await seed.SaveChangesAsync();
        }

        (string Name, Expression<Func<NodaClockRow, bool>> Where)[] questions =
        [
            ("range Contains", r => r.Wall.Contains(r.At3.InUtc().LocalDateTime)),
            ("set Contains", r => r.Walls.Contains(r.At3.InUtc().LocalDateTime)),
            ("bound ==", r => r.Wall.LowerBound() == r.At3.InUtc().LocalDateTime),
            ("hour, beside a bound", r => r.Wall.LowerBound() != null && r.At3.InUtc().Hour == 12)
        ];
        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new NodaClockContext(In(connectionString, zone));
            var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            foreach (var (name, where) in questions)
            {
                var expected = string.Join(",", rows.Where(where.Compile()).Select(r => r.Id));
                string answered;
                try { answered = string.Join(",", await context.Rows.Where(where).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync()); }
                catch (Exception error) { answered = $"{error.GetBaseException().GetType().Name} {error.GetBaseException().Message.Split('\n')[0]}"; }
                if (answered != expected) differences.Add($"[{zone}] {name}: memory [{expected}], the query [{answered}]");
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    public sealed class NodaClockRow
    {
        public int Id { get; set; }
        public NodaTime.Instant At3 { get; set; }
        public LocalDateTimeRange Wall { get; set; } = LocalDateTimeRange.Empty;
        public LocalDateTimeSet Walls { get; set; } = LocalDateTimeSet.Empty;
    }

    private sealed class NodaClockContext(string connectionString) : DbContext
    {
        public DbSet<NodaClockRow> Rows => Set<NodaClockRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NodaClockRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<NodaClockRow>().Property(r => r.At3).HasColumnType("timestamp(3) with time zone");
        }
    }

    [TestMethod]
    public async Task ABoundComparedWithTheCurrentTime_KeepsAnIndexOnTheBound()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ClockContext(await CompositionDatabase.Create("timestamptz_index"));
        await context.Database.EnsureCreatedAsync();
        var sql = context.Rows.Where(r => r.Wall.UpperBound() < DateTime.UtcNow).Select(r => r.Id).ToQueryString();
        StringAssert.Contains(sql, "upper(r.\"Wall\") < now() AT TIME ZONE 'UTC'");

        // The column looked up in a subquery of bounds stays bare too.
        var lookup = context.Rows.Where(r => context.Rows.Select(x => x.Wall.LowerBound()!.Value).Contains(r.Utc)).Select(r => r.Id).ToQueryString();
        StringAssert.Contains(lookup, "r.\"Utc\" IN (");
        StringAssert.Contains(lookup, "AT TIME ZONE 'UTC'");
    }

    [TestMethod]
    public async Task ExecuteUpdate_StoresTheUtcClockTime_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_operands_write");
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(Rows());
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var zone in Zones)
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var before = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Rows.Where(r => r.Id < 4).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Walls, r => r.Walls.Add(r.Utc))
                .SetProperty(r => r.Open, r => DateTimeRange.CreateUnboundedEnd(r.Utc, true))
                .SetProperty(r => r.Utcs, r => new[] { r.Wall.LowerBound()!.Value })
                .SetProperty(r => r.Doc.At, r => r.Wall.LowerBound()!.Value)
                .SetProperty(r => r.Doc.Maybe, r => r.Id > 1 ? r.Wall.LowerBound() : r.Utc)
                .SetProperty(r => r.Doc.Plain, r => r.Open.LowerBound() ?? r.Utc)
                .SetProperty(r => r.MaybeUtc, r => r.Utc - (r.Slot.UpperBound()!.Value - r.Slot.LowerBound()!.Value))
                .SetProperty(r => r.Moved, r => r.Wall.LowerBound()!.Value)
                .SetProperty(r => r.Milli, r => r.Wall.LowerBound()!.Value));
            var same = await context.Rows.CountAsync(r => r.Id < 4 && r.Doc.At == r.Wall.LowerBound() && r.Doc.At == r.Utc && r.Doc.Maybe == r.Utc);
            if (same != 3) differences.Add($"[{zone}] the JSON property equals its bound and the column in {same} of 3 rows");
            var after = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            await transaction.RollbackAsync();

            foreach (var (old, row) in before.Zip(after).Where(pair => pair.First.Id < 4))
            {
                if (row.Walls != old.Walls.Add(old.Utc)) differences.Add($"[{zone}] row {row.Id}: Walls holds {row.Walls}, memory {old.Walls.Add(old.Utc)}");
                if (row.Open != DateTimeRange.CreateUnboundedEnd(old.Utc, true)) differences.Add($"[{zone}] row {row.Id}: Open holds {row.Open}");
                if (!row.Utcs.SequenceEqual([old.Wall.LowerBound()!.Value])) differences.Add($"[{zone}] row {row.Id}: Utcs holds {string.Join(" ", row.Utcs)}");
                if (row.Doc.Plain != old.Utc) differences.Add($"[{zone}] row {row.Id}: Doc.Plain holds {row.Doc.Plain:O}, memory {old.Utc:O}");
                if (row.Doc.At != old.Wall.LowerBound() || row.Doc.Maybe != old.Utc) differences.Add($"[{zone}] row {row.Id}: Doc holds {row.Doc.At:O}, {row.Doc.Maybe:O}");
                if (row.MaybeUtc != old.Utc.AddHours(-1)) differences.Add($"[{zone}] row {row.Id}: MaybeUtc holds {row.MaybeUtc:O}, memory {old.Utc.AddHours(-1):O}");
                if (row.Moved != old.Wall.LowerBound()) differences.Add($"[{zone}] row {row.Id}: Moved holds {row.Moved:O}, the bound is {old.Wall.LowerBound():O}");
                if (row.Milli != old.Wall.LowerBound()) differences.Add($"[{zone}] row {row.Id}: Milli holds {row.Milli:O}, the bound is {old.Wall.LowerBound():O}");
            }

            // A clock time Npgsql declares as a moment, a step of it too, is added as the clock time it is (#1055).
            await using (var added = await context.Database.BeginTransactionAsync())
            {
                await context.Rows.Where(r => r.Id < 4).ExecuteUpdateAsync(s => s.SetProperty(r => r.Walls, r => r.Walls.Add(r.Moment3.DateTime.AddDays(1))));
                var grown = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
                await added.RollbackAsync();
                foreach (var (old, row) in before.Zip(grown).Where(pair => pair.First.Id < 4))
                    if (row.Walls != old.Walls.Add(old.Moment3.DateTime.AddDays(1))) differences.Add($"[{zone}] row {row.Id}: Walls.Add(Moment3.DateTime, a day on) holds {row.Walls}, memory {old.Walls.Add(old.Moment3.DateTime.AddDays(1))}");
            }

            // A step of a node of both kinds, written and matched (#1092).
            await using var stepped = await context.Database.BeginTransactionAsync();
            await context.Rows.Where(r => r.Id < 4).ExecuteUpdateAsync(s => s.SetProperty(r => r.Moved, r => (r.Open.LowerBound() ?? r.Utc).AddHours(1)));
            var moved = await context.Rows.AsNoTracking().Where(r => r.Id < 4).OrderBy(r => r.Id).Select(r => r.Moved).ToListAsync();
            var wanted = before.Where(r => r.Id < 4).Select(r => r.Open.LowerBound() ?? r.Utc).Select(v => v.AddHours(1)).ToList();
            if (!moved.SequenceEqual(wanted)) differences.Add($"[{zone}] Moved = (Open.Lower ?? Utc).AddHours(1) holds {string.Join(" ", moved.Select(v => v.ToString("O")))}, memory {string.Join(" ", wanted.Select(v => v.ToString("O")))}");
            var deleted = await context.Rows.Where(r => r.Id != 6 && (r.Open.LowerBound() ?? r.Utc).AddDays(1) == r.Utc.AddDays(1)).ExecuteDeleteAsync();
            if (deleted != 5) differences.Add($"[{zone}] ExecuteDelete of (Open.Lower ?? Utc).AddDays(1) == Utc.AddDays(1) removed {deleted} rows, memory 5");
            await stepped.RollbackAsync();
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// A bound written into a <c>timestamptz</c> property of a JSON document is the text a UTC session writes, in every
    /// session (#1114). As a <c>timestamptz</c> it was printed in the session's time zone, whose offset has seconds before
    /// the zone took a standard time (<c>1850-06-01T12:53:28+00:53:28</c> in Berlin): .NET reads no such offset, so the
    /// statement succeeded and the row no longer loaded.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_WritesAJsonTimestamp_AsAUtcSessionDoes_InEverySession()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("timestamptz_operands_json_text");
        // Local mean time: Berlin until 1893 (+00:53:28), New York until 1883 (-04:56:02), Kolkata until 1906 (+05:53:28 and others).
        DateTime[] clocks = [new(1850, 6, 1, 12, 0, 0), new DateTime(1880, 12, 31, 23, 59, 59, 999).AddTicks(9990), new(1950, 6, 1, 12, 0, 0), Noon];
        await using (var seed = new ClockContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rows.AddRange(clocks.Select((clock, index) => new ClockRow
            {
                Id = index + 1, Utc = Utc(clock), Milli = Utc(clock), Moved = Utc(clock), Moment = new DateTimeOffset(clock, TimeSpan.Zero), Ts = clock, Stamp = Stamp(clock),
                Wall = DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false), Slot = DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false)
            }));
            // The first value, which the range stores as -infinity.
            seed.Rows.Add(new ClockRow
            {
                Id = 9, Utc = Utc(Noon), Milli = Utc(Noon), Moved = Utc(Noon), Moment = new DateTimeOffset(Noon, TimeSpan.Zero), Ts = Noon, Stamp = Stamp(Noon),
                Wall = DateTimeRange.CreateFinite(DateTime.MinValue, Noon, true, false), Slot = DateTimeRange.CreateFinite(Noon, Noon.AddHours(1), true, false)
            });
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        var written = new Dictionary<string, List<string>>();
        foreach (var zone in (string[])[.. Zones, "Europe/Berlin", "Europe/Amsterdam"])
        {
            await using var context = new ClockContext(In(connectionString, zone));
            var before = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Rows.ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Doc.At, r => r.Wall.LowerBound()!.Value)
                .SetProperty(r => r.Doc.Maybe, r => r.Wall.LowerBound())
                .SetProperty(r => r.Doc.Plain, r => r.Wall.LowerBound()!.Value));
            written[zone] = await context.Database.SqlQueryRaw<string>("""SELECT "Doc"::text AS "Value" FROM "Rows" ORDER BY "Id" """).ToListAsync();

            // A timestamp property of the document holds a clock time: an offset there would be read as a moment and
            // moved by the process's time zone, which a process in UTC does not show.
            var plain = await context.Database.SqlQueryRaw<string>("""SELECT "Doc" ->> 'Plain' AS "Value" FROM "Rows" ORDER BY "Id" """).ToListAsync();
            foreach (var text in plain.Where(text => text.Contains('+') || text.EndsWith('Z') || text.LastIndexOf('-') > 9))
                differences.Add($"[{zone}] the timestamp property holds '{text}', with an offset");

            try
            {
                var after = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
                foreach (var (old, row) in before.Zip(after))
                    if (row.Doc.At != old.Wall.LowerBound() || row.Doc.Maybe != old.Wall.LowerBound() || row.Doc.Plain != old.Wall.LowerBound())
                        differences.Add($"[{zone}] row {row.Id}: Doc holds {row.Doc.At:O}, {row.Doc.Maybe:O}, {row.Doc.Plain:O}, the bound is {old.Wall.LowerBound():O}");
            }
            catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException or InvalidOperationException)
            {
                differences.Add($"[{zone}] the rows no longer load ({exception.GetType().Name}: {exception.Message}); the documents are {string.Join(" ", written[zone])}");
            }

            await transaction.RollbackAsync();

            // A bound before year 1, which only another tool writes: PostgreSQL puts BC last, after the offset.
            await using var era = await context.Database.BeginTransactionAsync();
            await context.Database.ExecuteSqlRawAsync("""UPDATE "Rows" SET "Wall" = '["0044-03-15 12:00:00 BC","2026-01-01 00:00:00")' WHERE "Id" = 1""");
            await context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.At, r => r.Wall.LowerBound()!.Value));
            var before1 = await context.Database.SqlQueryRaw<string>("""SELECT "Doc" ->> 'At' AS "Value" FROM "Rows" WHERE "Id" = 1""").SingleAsync();
            if (before1 != "0044-03-15T12:00:00+00:00 BC") differences.Add($"[{zone}] a bound before year 1 is written as '{before1}'");
            await era.RollbackAsync();
        }

        foreach (var (zone, documents) in written)
            if (!documents.SequenceEqual(written["UTC"]))
                differences.Add($"[{zone}] the documents are {string.Join(" ", documents)}, a UTC session writes {string.Join(" ", written["UTC"])}");

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>A comparison with a missing value is false in SQL, where <c>.Value</c> throws in memory.</summary>
    private static bool Memory(Func<ClockRow, bool> where, ClockRow row)
    {
        try { return where(row); }
        catch (InvalidOperationException) { return false; }
    }

    private static string In(string connectionString, string zone)
        => new NpgsqlConnectionStringBuilder(connectionString) { Options = $"-c TimeZone={zone}" }.ConnectionString;

    /// <summary>The time zone a clock time is local time in: the session's, or UTC where the tests run in UTC, as CI does. SQL knows that one.</summary>
    private static TimeZoneInfo LocalTime(string zone)
        => TimeZoneInfo.Local is { SupportsDaylightSavingTime: false } local && local.BaseUtcOffset == TimeSpan.Zero ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zone);

    private static DateTime Utc(DateTime clock) => DateTime.SpecifyKind(clock, DateTimeKind.Utc);

    private static AuditStamp Stamp(DateTime clock) => AuditStamp.Parse(clock.ToString("O", System.Globalization.CultureInfo.InvariantCulture), null);

    private static ClockRow[] Rows()
    {
        ClockRow Row(int id, DateTime clock, DateTime utc) => new()
        {
            Id = id, Walls = DateTimeSet.From([clock, clock.AddMinutes(30), clock.AddHours(-9)]), Utc = Utc(utc), Milli = Utc(utc), MaybeUtc = id % 2 == 0 ? null : Utc(utc), Moved = Utc(utc),
            Moment = new DateTimeOffset(utc, TimeSpan.Zero), Moment3 = new DateTimeOffset(utc, TimeSpan.Zero), Ts = clock,
            Hours = Int32Set.From([utc.Hour]), Note = new ClockNote { Off = new DateTimeOffset(utc, TimeSpan.Zero) },
            Span = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(utc, TimeSpan.Zero), new DateTimeOffset(utc, TimeSpan.Zero).AddDays(2), true, true), Wall = DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false),
            Slot = DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false),
            Shifts = RangeSet<DateTimeRange, DateTime>.From([DateTimeRange.CreateFinite(clock, clock.AddHours(1), true, false)]),
            Stamps = DateTimeSet<AuditStamp>.From([Stamp(clock)]), Stamp = Stamp(utc), Utcs = [Utc(utc)], Doc = new ClockDocument { At = Utc(utc) }
        };

        return
        [
            Row(1, Noon, Noon),
            // Inside New York's 2026-03-08 gap and 2026-11-01 fold, read as clock times.
            Row(2, new DateTime(2026, 3, 8, 2, 30, 0), new DateTime(2026, 3, 8, 2, 30, 0)),
            Row(3, new DateTime(2026, 11, 1, 1, 30, 0), new DateTime(2026, 11, 1, 1, 30, 0)),
            // Five hours apart: equal in no zone but New York's.
            Row(4, Noon, Noon.AddHours(5)),
            Row(5, Noon, Noon.AddMinutes(-330)),
            // The last value, which both types store as infinity.
            new ClockRow
            {
                Id = 6, Walls = DateTimeSet.From([DateTime.MaxValue]), Utc = Utc(DateTime.MaxValue.AddHours(-3)), Milli = Utc(Noon), Moved = Utc(Noon), Moment = new DateTimeOffset(Noon, TimeSpan.Zero), Ts = Noon,
                Wall = DateTimeRange.CreateFinite(Noon, DateTime.MaxValue, true, true), Slot = DateTimeRange.CreateFinite(Noon, Noon.AddHours(1), true, false), Stamps = DateTimeSet<AuditStamp>.Empty, Stamp = Stamp(Noon)
            }
        ];
    }

    public sealed class ClockRow
    {
        public int Id { get; set; }
        public DateTimeSet Walls { get; set; } = DateTimeSet.Empty;
        public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;
        public DateTimeRange Slot { get; set; } = DateTimeRange.Empty;
        public DateTimeRange Open { get; set; } = DateTimeRange.Infinite;
        public RangeSet<DateTimeRange, DateTime> Shifts { get; set; } = RangeSet<DateTimeRange, DateTime>.Empty;
        public DateTimeSet<AuditStamp> Stamps { get; set; } = DateTimeSet<AuditStamp>.Empty;

        /// <summary><c>timestamp with time zone</c>, Npgsql's default for a <see cref="DateTime"/>.</summary>
        public DateTime Utc { get; set; }

        public DateTime? MaybeUtc { get; set; }

        /// <summary><c>timestamp(3) with time zone</c>: a store type with a precision.</summary>
        public DateTime Milli { get; set; }

        public DateTime Moved { get; set; }
        public TimeSpan Len { get; set; } = TimeSpan.FromHours(2);
        public DateTime[] Utcs { get; set; } = [];
        public ClockDocument Doc { get; set; } = new();
        public DateTimeOffset Moment { get; set; }

        /// <summary><c>timestamp(3) with time zone</c>.</summary>
        public DateTimeOffset Moment3 { get; set; }

        public DateTimeOffsetRange Span { get; set; } = DateTimeOffsetRange.Empty;
        public Int32Set Hours { get; set; } = Int32Set.Empty;

        /// <summary>An owned type stored as JSON, which EF Core reads member by member.</summary>
        public ClockNote Note { get; set; } = new();

        /// <summary>A wrapper whose converter stores a UTC <see cref="DateTime"/>.</summary>
        public AuditStamp Stamp { get; set; }

        /// <summary><c>timestamp without time zone</c>.</summary>
        public DateTime Ts { get; set; }
    }

    public sealed class ClockNote
    {
        public DateTimeOffset Off { get; set; }
    }

    public sealed class ClockDocument
    {
        public DateTime At { get; set; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public DateTime? Maybe { get; set; }

        /// <summary><c>timestamp without time zone</c> inside the document: a clock time, written with no offset.</summary>
        public DateTime Plain { get; set; } = new(2020, 1, 1, 0, 0, 0);
    }

    private sealed class ClockContext(string connectionString) : DbContext
    {
        /// <summary><c>to_char(timestamp, text)</c>, mapped by the consumer for a <c>timestamp</c>.</summary>
        public static string HourText(DateTime value, string format) => value.ToString("HH", System.Globalization.CultureInfo.InvariantCulture);

        public DbSet<ClockRow> Rows => Set<ClockRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var rows = modelBuilder.Entity<ClockRow>();
            modelBuilder.HasDbFunction(typeof(ClockContext).GetMethod(nameof(HourText))!, function =>
            {
                function.HasName("to_char").IsBuiltIn();
                function.HasParameter("value").HasStoreType("timestamp without time zone");
            });
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.Property(r => r.Ts).HasColumnType("timestamp without time zone");
            rows.Property(r => r.Milli).HasPrecision(3);
            rows.Property(r => r.Moment3).HasPrecision(3);
            rows.OwnsOne(r => r.Note, note => note.ToJson());
            rows.ComplexProperty(r => r.Doc, doc =>
            {
                doc.ToJson();
                doc.Property(d => d.Plain).HasColumnType("timestamp without time zone");
            });
            rows.Property(r => r.Stamp).HasConversion(
                v => DateTime.SpecifyKind(DateTime.Parse(v.ToString("O", null), System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc),
                v => Stamp(DateTime.SpecifyKind(v, DateTimeKind.Unspecified)));
        }
    }
}
