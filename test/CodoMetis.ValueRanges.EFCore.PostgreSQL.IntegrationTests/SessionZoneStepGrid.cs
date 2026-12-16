using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The grid of #1013: a step of days, months or a span from an instant a query reads out of a type of this library, or
/// that goes into one, in sessions whose clock changes between the two ends of the step, compared with memory over the loaded rows.
/// Linked into the infinity-disabled project.
/// </summary>
/// <remarks>
/// <para>
/// <b>The steps</b> are every way to write one: <c>AddDays</c>, <c>AddMonths</c>, <c>AddYears</c> and <c>+</c> / <c>-</c>, with a
/// constant, a parameter, a column and a <c>Length</c>, forwards and back, one after another, from a bound, a range set's bound,
/// <c>Clamp</c>, an element, and from a column where the result goes into a factory, <c>Contains</c>, a set or a comparison
/// with a bound. <b>The shapes</b> are where a query uses one: a final <c>Select</c>, a filter with each comparison, alone and with a
/// second condition, an ordering, a setter, and the derived tables, groups and joins in which a value loses its origin.
/// </para>
/// <para>
/// <b>Pairs</b> are two steps of plain columns that agree with each other, of which one or none meets a range, in a statement
/// that has a step of this library's: both follow one clock, or rows that are equal in memory are lost.
/// </para>
/// <para>
/// <b>The control</b> is the same steps over plain columns in a query that also reads a range, and steps into none: their SQL is
/// what it is without that range, which is Npgsql's own.
/// </para>
/// </remarks>
internal static class SessionZoneStepGrid
{
    public static readonly string[] Zones = ["UTC", "Europe/Berlin", "America/New_York"];

    internal sealed class Outcome
    {
        public readonly List<string> Failures = [];
        public readonly List<string> Untranslated = [];
        public int Asked;
        public int ControlAsked;
    }

    private static DateTimeOffset At(int month, int day, int hour) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    /// <summary>Each pair spans a change of one of the zones' clocks, or none.</summary>
    private static List<ZoneRow> Rows()
    {
        (DateTimeOffset From, DateTimeOffset To)[] pairs =
        [
            (At(3, 28, 12), At(3, 30, 12)), (At(10, 24, 12), At(10, 26, 12)), (At(3, 7, 17), At(3, 9, 17)), (At(10, 31, 17), At(11, 2, 17)), (At(6, 10, 8), At(6, 12, 8)),
            // Bounds that occur twice, with another one on the other side, and a time inside the hour Berlin's clocks skip.
            (At(3, 28, 12), At(6, 12, 8)), (At(3, 7, 17), At(3, 30, 12)), (new DateTimeOffset(2026, 3, 28, 1, 30, 0, TimeSpan.Zero), At(4, 28, 1)),
        ];
        return
        [
            .. pairs.Select((pair, i) => new ZoneRow
            {
                Id    = i + 1,
                Inst  = DateTimeOffsetRange.CreateFinite(pair.From, pair.To, true, true),
                Insts = DateTimeOffsetRangeSet.From([DateTimeOffsetRange.CreateFinite(pair.From, pair.To, true, true)]),
                Times = DateTimeOffsetSet.From([pair.From, pair.To]),
                Call  = InstantRange.CreateFinite(Instant.FromDateTimeOffset(pair.From), Instant.FromDateTimeOffset(pair.To), true, true),
                Wall  = DateTimeRange.CreateFinite(pair.From.DateTime, pair.To.DateTime, true, true),
                Dto   = pair.From,
                Twin  = i % 2 == 0 ? pair.From : pair.To,
                Hours = Int32Set.From(pair.From.Hour, 3),
                Days  = DateTimeOffsetRange.CreateFinite(pair.From, pair.From.AddDays(2), true, true),
                Nights = [new ZoneNight { Id = 2 * i + 1, At = pair.From }, new ZoneNight { Id = 2 * i + 2, At = pair.To }],
                Utc   = pair.From.UtcDateTime,
                Local = pair.From.DateTime,
                Moment = Instant.FromDateTimeOffset(pair.From),
                Step  = TimeSpan.FromDays(2),
                Gap   = Duration.FromDays(2),
                N     = i % 2 + 1,
                Half  = 1.5
            })
        ];
    }

    // ---- steps ---------------------------------------------------------------------------------------------------

    private static IEnumerable<(string Name, Expression<Func<ZoneRow, DateTimeOffset>> Value)> Steps()
    {
        var (n, months, span, day) = (1, 1, TimeSpan.FromDays(2), At(3, 28, 12));
        return
        [
            ("bound.AddDays(1)", r => r.Inst.LowerBound()!.Value.AddDays(1)),
            ("bound.AddDays(-1)", r => r.Inst.UpperBound()!.Value.AddDays(-1)),
            ("bound.AddDays(1.5)", r => r.Inst.LowerBound()!.Value.AddDays(1.5)),
            ("bound.AddDays(@n)", r => r.Inst.LowerBound()!.Value.AddDays(n)),
            ("bound.AddDays(column)", r => r.Inst.LowerBound()!.Value.AddDays(r.N)),
            ("bound.AddDays(fraction column)", r => r.Inst.LowerBound()!.Value.AddDays(r.Half)),
            ("bound.AddMonths(1)", r => r.Inst.LowerBound()!.Value.AddMonths(1)),
            ("bound.AddMonths(@n)", r => r.Inst.LowerBound()!.Value.AddMonths(months)),
            ("bound.AddMonths(-1)", r => r.Inst.UpperBound()!.Value.AddMonths(-1)),
            ("bound.AddYears(1)", r => r.Inst.LowerBound()!.Value.AddYears(1)),
            ("bound.AddDays(1).AddMonths(1).AddHours(5)", r => r.Inst.LowerBound()!.Value.AddDays(1).AddMonths(1).AddHours(5)),
            ("bound.AddHours(24)", r => r.Inst.LowerBound()!.Value.AddHours(24)),
            ("bound + Length", r => r.Inst.LowerBound()!.Value + r.Inst.Length!.Value),
            ("bound - Length", r => r.Inst.UpperBound()!.Value - r.Inst.Length!.Value),
            ("bound + @span", r => r.Inst.LowerBound()!.Value + span),
            ("bound - @span", r => r.Inst.UpperBound()!.Value - span),
            ("bound + span column", r => r.Inst.LowerBound()!.Value + r.Step),
            ("bound - span column", r => r.Inst.UpperBound()!.Value - r.Step),
            ("bound + constant span", DatePartExtremeGrid.Const<Func<ZoneRow, DateTimeOffset>>(r => r.Inst.LowerBound()!.Value + span)),
            ("range set bound.AddDays(1)", r => r.Insts.LowerBound()!.Value.AddDays(1)),
            ("Clamp.AddDays(1)", r => r.Inst.Clamp(r.Dto)!.Value.AddDays(1)),
            ("Clamp(column + span)", r => r.Inst.Clamp(r.Dto + r.Step)!.Value),
            ("Clamp(column.AddDays(1))", r => r.Inst.Clamp(r.Dto.AddDays(1))!.Value),
            ("(bound ?? column).AddDays(1)", r => (r.Inst.LowerBound() ?? r.Dto).AddDays(1)),
            ("(test ? column : bound).AddDays(1)", r => (r.Id < 0 ? r.Dto : r.Inst.LowerBound()!.Value).AddDays(1)),
            ("test ? column.AddDays(1) : bound", r => r.Id > 0 ? r.Dto.AddDays(1) : r.Inst.LowerBound()!.Value),
            ("column + Length", r => r.Dto + r.Inst.Length!.Value),
            ("factory's bound", r => DateTimeOffsetRange.CreateFinite(r.Dto, r.Dto + r.Step, true, true).UpperBound()!.Value),
        ];
    }

    private static IEnumerable<(string Name, Expression<Func<ZoneRow, Instant>> Value)> NodaSteps()
    {
        var span = Duration.FromDays(2);
        return
        [
            ("Instant bound + @span", r => r.Call.LowerBound()!.Value + span),
            ("Instant bound - @span", r => r.Call.UpperBound()!.Value - span),
            ("Instant bound + span column", r => r.Call.LowerBound()!.Value + r.Gap),
            ("Instant bound + Length", r => r.Call.LowerBound()!.Value + r.Call.Length!.Value),
            ("Instant factory's bound", r => InstantRange.CreateFinite(r.Moment, r.Moment + r.Gap, true, true).UpperBound()!.Value),
        ];
    }

    /// <summary>Where a step, or a value less another, goes into a question of this library.</summary>
    private static IEnumerable<(string Name, Expression<Func<ZoneRow, bool>> Where)> Questions()
    {
        var (two, one, stays) = (TimeSpan.FromDays(2), 1, DateTimeOffsetRange.CreateFinite(At(3, 29, 12), At(3, 30, 12), true, true));
        return
        [
            ("factory == range", r => DateTimeOffsetRange.CreateFinite(r.Dto, r.Dto + r.Step, true, true) == r.Inst),
            ("factory, parameters", r => DateTimeOffsetRange.CreateFinite(r.Dto, r.Dto + two, true, true) == r.Inst),
            ("captured range Contains column.AddDays", r => stays.Contains(r.Dto.AddDays(1))),
            ("range Contains column.AddDays", r => r.Inst.Contains(r.Dto.AddDays(2))),
            ("range set Contains", r => r.Insts.Contains(r.Dto.AddDays(2))),
            ("set Contains", r => r.Times.Contains(r.Dto + r.Step)),
            ("set Add", r => r.Times.Add(r.Dto + r.Step) == r.Times),
            ("element == column.AddDays", r => r.Times.Values.Any(t => t == r.Dto.AddDays(2))),
            ("element.AddDays == column", r => r.Times.Values.Any(t => t.AddDays(-2) == r.Dto)),
            ("element.AddDays == element", r => r.Times.Values.Count(t => r.Times.Values.Any(u => u == t.AddDays(2))) == 1),
            ("wall range Contains utc.AddDays", r => r.Wall.Contains(r.Utc.AddDays(2))),
            ("wall bound == utc.AddDays", r => r.Wall.UpperBound()!.Value == r.Utc.AddDays(2)),
            ("column.AddDays == bound", r => r.Dto.AddDays(2) == r.Inst.UpperBound()!.Value),
            ("column.AddDays == bound, with the column", r => r.Dto.AddDays(2) == r.Inst.UpperBound()!.Value && r.Dto < r.Inst.UpperBound()!.Value),
            ("a list of both", r => new[] { r.Dto.AddDays(2), r.Inst.LowerBound()!.Value }.Contains(r.Inst.UpperBound()!.Value)),
            ("a list of both, through Any", r => new[] { r.Inst.LowerBound()!.Value, r.Dto.AddDays(2) }.Any(v => v == r.Inst.UpperBound()!.Value)),
            ("Instant factory", r => InstantRange.CreateFinite(r.Moment, r.Moment + r.Gap, true, true) == r.Call),
            ("Instant Contains", r => r.Call.Contains(r.Moment + r.Gap)),
            ("pieces of a day", r => r.Inst.Split(TimeSpan.FromDays(1)).Any(p => p.Contains(r.Dto.AddDays(one)))),
            ("bound - column == zero", r => r.Inst.LowerBound()!.Value - r.Dto == TimeSpan.Zero),
            ("bound - bound == span column", r => r.Inst.UpperBound()!.Value - r.Inst.LowerBound()!.Value == r.Step),
            ("bound - column == @span", r => r.Inst.UpperBound()!.Value - r.Dto == two),
            ("wall bound - wall bound", r => r.Wall.UpperBound()!.Value - r.Wall.LowerBound()!.Value == r.Step),
            ("wall bound + @span", r => r.Wall.LowerBound()!.Value + two == r.Wall.UpperBound()!.Value),
            ("Instant bound - column", r => r.Call.LowerBound()!.Value - r.Moment == Duration.Zero),
        ];
    }

    /// <summary>Steps over plain columns, which the plugin leaves alone beside a range.</summary>
    private static IEnumerable<(string Name, Func<IQueryable<ZoneRow>, IQueryable> Query)> PlainSteps()
    {
        var n = 1;
        return
        [
            ("filter", q => q.Where(r => r.Dto.AddDays(1) > r.Dto + r.Step).Select(r => r.Id)),
            ("projection", q => q.Select(r => new { A = r.Dto.AddDays(n), B = r.Dto.AddMonths(1).Hour, C = r.Utc.AddYears(1), D = r.Moment + r.Gap })),
            ("comparisons", q => q.Where(r => r.Dto.AddDays(1) != At(3, 29, 12) && !(r.Dto.AddMonths(1) <= r.Maybe) && r.Maybe!.Value.AddDays(1) != r.Dto).Select(r => r.Id)),
            ("projected bool", q => q.Select(r => new { A = r.Maybe!.Value.AddDays(1) != r.Dto, B = r.Dto.AddDays(1) == r.Dto + r.Step })),
            ("order", q => q.OrderBy(r => r.Dto.AddDays(r.N)).Select(r => r.Id)),
            ("Distinct", q => q.Select(r => r.Dto.AddDays(1)).Distinct().OrderBy(x => x).Take(3)),
            ("Concat", q => q.Select(r => r.Dto.AddDays(1)).Concat(q.Select(r => r.Dto.AddMonths(1))).Where(x => x != At(3, 29, 12))),
            ("carried, then stepped", q => q.Select(r => new { r.Id, U = r.Maybe ?? r.Dto }).Distinct().OrderBy(x => x.Id).Take(5).Select(x => x.U.AddDays(1))),
            ("final group", q => q.GroupBy(r => r.Dto.AddDays(1))),
            ("group", q => q.GroupBy(r => r.Dto.AddDays(1)).Select(g => new { g.Key, C = g.Count() })),
            ("?? and ?:", q => q.Select(r => r.Id > 2 ? r.Maybe ?? r.Dto.AddDays(1) : r.Dto - r.Step)),
            ("subquery", q => q.Where(r => q.Any(o => o.Dto.AddDays(1) == r.Dto)).Select(r => r.Id)),
        ];
    }

    // ---- the run -------------------------------------------------------------------------------------------------

    public static async Task<Outcome> Run(string connectionString)
    {
        var outcome = new Outcome();
        await using (var seed = new ZoneContext(In(connectionString, "UTC")))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.AddRange(Rows());
            seed.Add(new ZoneRow { Id = 20, Dto = At(3, 28, 12), Utc = At(3, 28, 12).UtcDateTime, Moment = Instant.FromDateTimeOffset(At(3, 28, 12)), Step = TimeSpan.FromDays(2), Gap = Duration.FromDays(2), N = 1, Half = 1.5 });
            await seed.SaveChangesAsync();
        }

        foreach (var zone in Zones)
        {
            List<ZoneRow> rows;
            await using (var read = new ZoneContext(In(connectionString, zone))) rows = await read.Rows.AsNoTracking().Include(r => r.Nights).Where(r => r.Id < 20).OrderBy(r => r.Id).ToListAsync();

            var asking = new Asking(In(connectionString, zone), zone, outcome);
            foreach (var (name, value) in Steps()) await asking.Shapes(name, value, rows, (r, v) => r.Out == v, (s, v) => s.SetProperty(r => r.Out, v));
            foreach (var (name, value) in NodaSteps()) await asking.Shapes(name, value, rows, (r, v) => r.OutInstant == v, (s, v) => s.SetProperty(r => r.OutInstant, v));

            foreach (var (name, where) in Questions())
            {
                await asking.Same($"{name}, filter", rows, q => q.Where(where).Select(r => (object?)r.Id));
                await asking.Same($"{name}, projected", rows, q => q.Select(where).Select(b => (object?)b));
                await asking.Same($"{name}, negated", rows, q => q.Where(Not(where)).Select(r => (object?)r.Id));
            }

            await asking.Parts(rows);
            await asking.StoredRange(rows);
            await asking.Pairs(rows);
            await asking.Control();
        }

        return outcome;
    }

    internal static string In(string connectionString, string zone) => new NpgsqlConnectionStringBuilder(connectionString) { Options = $"-c TimeZone={zone}" }.ConnectionString;

    private static Expression<Func<T, bool>> Not<T>(Expression<Func<T, bool>> test) => Expression.Lambda<Func<T, bool>>(Expression.Not(test.Body), test.Parameters);

    private sealed class Asking(string connectionString, string zone, Outcome outcome)
    {
        /// <summary>One step in every shape a query gives it.</summary>
        public async Task Shapes<T>(
            string name, Expression<Func<ZoneRow, T>> value, List<ZoneRow> rows, Expression<Func<ZoneRow, T, bool>> written,
            Func<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<ZoneRow>, Expression<Func<ZoneRow, T>>, Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<ZoneRow>> set)
            where T : struct, IComparable<T>
        {
            var probe = value.Compile()(rows[0]);
            Expression<Func<ZoneRow, bool>> Test(ExpressionType comparison, Expression<Func<ZoneRow, bool>>? and = null)
            {
                Expression body = Expression.MakeBinary(comparison, value.Body, Expression.Constant(probe, typeof(T)));
                if (and is not null) body = Expression.AndAlso(body, new DatePartExtremeGrid.Replacer(and.Parameters[0], value.Parameters[0]).Visit(and.Body)!);
                return Expression.Lambda<Func<ZoneRow, bool>>(body, value.Parameters);
            }

            await Same($"{name}, Select", rows, q => q.Select(value).Select(v => (object?)v));
            foreach (var comparison in new[] { ExpressionType.Equal, ExpressionType.NotEqual, ExpressionType.LessThanOrEqual })
            {
                await Same($"{name}, {comparison}", rows, q => q.Where(Test(comparison)).Select(r => (object?)r.Id));
                await Same($"{name}, not {comparison}", rows, q => q.Where(Not(Test(comparison))).Select(r => (object?)r.Id));
                await Same($"{name}, {comparison} projected", rows, q => q.Select(Test(comparison)).Select(b => (object?)b));
            }

            var limit = At(6, 1, 0);
            await Same($"{name}, with a plain condition", rows, q => q.Where(Test(ExpressionType.NotEqual, r => r.Dto.AddHours(1) < limit && r.Dto != At(3, 7, 17))).Select(r => (object?)r.Id));
            await Same($"{name}, with a bound's", rows, q => q.Where(Test(ExpressionType.LessThanOrEqual, r => r.Inst.LowerBound()!.Value == r.Dto)).Select(r => (object?)r.Id));
            await Same($"{name}, ordered", rows, q => q.OrderBy(value).ThenBy(r => r.Id).Select(r => (object?)r.Id), ordered: true);
            await Same($"{name}, Distinct", rows, q => q.Select(value).Distinct().Select(v => (object?)v));
            await Same($"{name}, Distinct, Take, filtered", rows, q => q.Select(value).Distinct().OrderBy(v => v).Take(50).Where(v => !v.Equals(probe)).Select(v => (object?)v));
            await Same($"{name}, group key, Take", rows, q => q.GroupBy(value).Select(g => new { g.Key, C = g.Count() }).OrderBy(x => x.Key).Take(50).Where(x => !x.Key.Equals(probe)).Select(x => (object?)x.C));
            await Same($"{name}, Concat", rows, q => q.Select(value).Concat(q.Where(r => r.Id < 3).Select(value)).Select(v => (object?)v));
            await Same($"{name}, Union", rows, q => q.Select(value).Union(q.Where(r => r.Id < 3).Select(value)).Select(v => (object?)v));
            await Same($"{name}, joined", rows, q => q.Join(q, value, value, (a, b) => new { A = a.Id, B = b.Id }).Select(x => (object?)(x.A * 100 + x.B)));
            await Same($"{name}, final group", rows, q => q.GroupBy(value), g => (object?)$"{Show(g.Key)}: {string.Join(',', g.Select(r => r.Id).Order())}");

            await Check($"{name}, setter", async db =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                await db.Rows.Where(r => r.Id < 20).ExecuteUpdateAsync(s => set(s, value));
                var stored = await db.Rows.AsNoTracking().Where(r => r.Id < 20).OrderBy(r => r.Id).ToListAsync();
                var test   = written.Compile();
                var wrong  = stored.Zip(rows).Where(p => !test(p.First, value.Compile()(p.Second))).Select(p => p.First.Id).ToList();
                return wrong.Count == 0 ? null : $"rows {string.Join(", ", wrong)} hold another value";
            });
        }

        /// <summary>A step through what hides where it came from, and parts of it, those EF Core computes in memory included.</summary>
        public async Task Parts(List<ZoneRow> rows)
        {
            var (offset, two) = (TimeSpan.FromHours(5), TimeSpan.FromDays(2));
            await Same("carried, then stepped", rows, q => q.Select(r => new { U = r.Inst.LowerBound()!.Value }).Distinct().OrderBy(x => x.U).Take(50).Select(x => (object?)x.U.AddDays(1)));
            await Same("carried beside a column, then stepped", rows, q => q.Select(r => new { r.Id, U = r.Maybe ?? r.Inst.LowerBound()!.Value }).Distinct().OrderBy(x => x.Id).Take(50).Select(x => (object?)x.U.AddDays(1)));
            await Same("column stepped, carried, then met", rows, q => q.Select(r => new { r.Inst, E = r.Dto.AddDays(2) }).OrderBy(x => x.E).Take(50).Where(x => x.Inst.Contains(x.E)).Select(x => (object?)x.E));
            await Same("column stepped, met and read", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(2))).Select(r => (object?)r.Dto.AddDays(2)));
            await Same("column stepped, grouped and met", rows, q => q.GroupBy(r => r.Dto.AddDays(2)).Select(g => new { g.Key, C = g.Count(r => r.Inst.Contains(r.Dto.AddDays(2))) }), x => Show(x.Key) + " " + x.C);
            await Same("column stepped, Distinct, compared with a carried bound", rows, q => q.Select(r => new { r.Id, r.Dto, U = r.Inst.UpperBound()!.Value }).Distinct().OrderBy(x => x.Id).Take(50).Where(x => x.Dto.AddDays(2) == x.U).Select(x => (object?)x.Id));
            await Same("Concat, column first, then stepped", rows, q => q.Select(r => r.Dto).Concat(q.Select(r => r.Inst.LowerBound()!.Value)).Select(v => (object?)v.AddDays(1)));
            await Same("correlated Any", rows, q => q.Where(r => q.Any(o => o.Id != r.Id && o.Inst.LowerBound()!.Value.AddDays(2) == r.Inst.UpperBound()!.Value)).Select(r => (object?)r.Id));
            await Same("subquery First()", rows, q => q.Select(r => (object?)q.Where(o => o.Id == r.Id).Select(o => o.Inst.LowerBound()!.Value).First().AddDays(1)));
            await Same("Max over steps", rows, q => q.GroupBy(r => 1).Select(g => (object?)g.Max(r => r.Inst.LowerBound()!.Value.AddDays(1))));
            await Same("Hour after a step", rows, q => q.Select(r => new { r.Id, H = r.Inst.LowerBound()!.Value.AddDays(1).Hour, M = r.Inst.LowerBound()!.Value.AddMonths(1).Hour }).Select(x => (object?)(x.H * 100 + x.M)));
            await Same("Date after a step", rows, q => q.Where(r => r.Inst.LowerBound()!.Value.AddDays(1).Date == At(3, 29, 0).DateTime).Select(r => (object?)r.Id));
            await Same("month end", rows, q => q.Select(r => (object?)r.Inst.LowerBound()!.Value.AddDays(1 - r.Inst.LowerBound()!.Value.Day).AddMonths(1).AddDays(-1)));
            // A bound less or with another value, whose types Npgsql once took for something else (#1027).
            await Same("spans", rows, q => q.Select(r => new { A = r.Inst.LowerBound()!.Value - r.Dto, B = r.Inst.UpperBound()!.Value - r.Inst.LowerBound()!.Value, C = r.Wall.UpperBound()!.Value - r.Local, D = r.Call.UpperBound()!.Value - r.Moment }), v => (object?)v);
            await Same("spans, filtered", rows, q => q.Where(r => r.Wall.UpperBound()!.Value - r.Local == two && r.Call.UpperBound()!.Value - r.Moment == r.Gap && r.Inst.UpperBound()!.Value - r.Dto == r.Step).Select(r => (object?)r.Id));
            await Same("wall steps", rows, q => q.Select(r => new { A = r.Wall.LowerBound()!.Value + two, B = r.Wall.UpperBound()!.Value - r.Step, C = r.Wall.LowerBound()!.Value.AddDays(1) }), v => (object?)v);
            await Same("in memory: ToOffset", rows, q => q.Select(r => r.Inst.LowerBound()!.Value.AddDays(1).ToOffset(offset)), v => (object?)v);
            await Same("in memory: Ticks", rows, q => q.Select(r => r.Inst.LowerBound()!.Value.AddDays(1).Ticks), v => (object?)v);
            await Same("in memory: text", rows, q => q.Select(r => r.Inst.LowerBound()!.Value.AddDays(1).ToString("O", CultureInfo.InvariantCulture)), v => (object?)v);
            await Check("no bound, no step", async db => await db.Rows.Where(r => r.Id == 20).Select(r => (DateTimeOffset?)r.Inst.LowerBound()!.Value.AddDays(1)).SingleAsync() is { } v ? Show(v) : null);
            await Check("final group with a null key", async db =>
            {
                var keys = (await db.Rows.AsNoTracking().GroupBy(r => (DateTimeOffset?)r.Inst.LowerBound()!.Value.AddDays(1)).ToListAsync()).Select(g => Show(g.Key)).Order(StringComparer.Ordinal);
                var memory = rows.Select(r => Show(r.Inst.LowerBound()!.Value.AddDays(1))).Append("NULL").Distinct().Order(StringComparer.Ordinal);
                return keys.SequenceEqual(memory) ? null : string.Join(", ", keys);
            });
        }

        /// <summary>Two steps of plain columns in one statement, beside a step that meets a range.</summary>
        public async Task Pairs(List<ZoneRow> rows)
        {
            var (n, span, noon) = (1, TimeSpan.FromDays(1), At(3, 29, 12));
            var captured = DateTimeOffsetRange.CreateFinite(At(3, 1, 0), At(12, 1, 0), true, true);

            await Same("pair, another column", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) == r.Twin.AddDays(1)).Select(r => (object?)r.Id));
            await Same("pair, <=", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) <= r.Twin.AddDays(1)).Select(r => (object?)r.Id));
            await Same("pair, constant and parameter", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) == r.Dto.AddDays(n)).Select(r => (object?)r.Id));
            await Same("pair, constant and span", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) == r.Dto + span).Select(r => (object?)r.Id));
            await Same("pair, there and back", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1).AddDays(-1) == r.Dto).Select(r => (object?)r.Id));
            await Same("pair, a captured range", rows, q => q.Where(r => captured.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) == r.Twin.AddDays(1)).Select(r => (object?)r.Id));
            await Same("pair, filter and Select", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => new { A = r.Dto.AddDays(1), B = r.Dto.AddDays(n), C = r.Twin.AddDays(1) }), v => (object?)v);
            await Same("pair, a difference", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && r.Dto.AddDays(1) - r.Twin.AddDays(1) == r.Dto - r.Twin).Select(r => (object?)r.Id));
            await Same("pair, joined", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Join(q, a => a.Dto.AddDays(1), b => b.Dto.AddDays(1), (a, b) => (object?)(a.Id * 100 + b.Id)));
            await Same("pair, joined on another column", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Join(q, a => a.Dto.AddDays(1), b => b.Twin.AddDays(n), (a, b) => (object?)(a.Id * 100 + b.Id)));
            await Same("pair, correlated Any", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && q.Any(o => o.Id != r.Id && o.Dto.AddDays(1) == r.Dto.AddDays(1))).Select(r => (object?)r.Id));
            await Same("pair, correlated Contains", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && q.Where(o => o.Id > 2).Select(o => o.Dto.AddDays(1)).Contains(r.Dto.AddDays(1))).Select(r => (object?)r.Id));
            await Same("pair, correlated Max", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1)) && q.Where(o => o.Dto == r.Dto).Max(o => o.Dto.AddDays(1)) == r.Dto.AddDays(1)).Select(r => (object?)r.Id));
            await Same("pair, Union", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => r.Dto.AddDays(1)).Union(q.Select(r => r.Twin.AddDays(1))).Select(v => (object?)v));
            await Same("pair, Intersect", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => r.Dto.AddDays(1)).Intersect(q.Select(r => r.Twin.AddDays(n))).Select(v => (object?)v));
            await Same("pair, Except", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => r.Dto.AddDays(1)).Except(q.Where(r => r.Id > 4).Select(r => r.Twin.AddDays(n))).Select(v => (object?)v));
            await Same("pair, Concat", rows, q => q.Where(r => r.Inst.Contains(r.Dto.AddDays(1))).Select(r => r.Dto.AddDays(1)).Concat(q.Select(r => r.Dto.AddDays(1))).Select(v => (object?)v));
            await Same("pair, through one Distinct", rows, q => q.Select(r => new { r.Id, r.Inst, A = r.Dto.AddDays(1), B = r.Twin.AddDays(1) }).Distinct().OrderBy(x => x.Id).Take(50).Where(x => x.Inst.Contains(x.A) && x.A == x.B).Select(x => (object?)x.Id));
            await Same("pair, group key", rows, q => q.GroupBy(r => r.Dto.AddDays(1)).Select(g => new { g.Key, A = g.Count(r => r.Inst.Contains(r.Dto.AddDays(1))), B = g.Max(r => r.Dto.AddDays(n)) }).Where(x => x.Key == x.B && x.A > 0).Select(x => (object?)x.Key));
            await Same("pair, with a child's", rows, q => q.Select(r => new { r.Id, Met = r.Inst.Contains(r.Dto.AddDays(1)), N = r.Nights.Count(k => k.At.AddDays(1) == r.Dto.AddDays(1)) }).Select(x => (object?)(x.Id * 10 + x.N)));

            // A step that reaches a range or a set as something else than a time.
            await Same("hour of a step in a set", rows, q => q.Where(r => r.Hours.Contains(r.Dto.AddDays(1).Hour)).Select(r => (object?)r.Id));
            await Same("a difference and a Length", rows, q => q.Where(r => r.Dto.AddDays(2) - r.Dto == r.Days.Length).Select(r => (object?)r.Id));

            await Check("pair, in one setter call", async db =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                await db.Rows.Where(r => r.Id < 20).ExecuteUpdateAsync(s => s.SetProperty(r => r.Inst, r => DateTimeOffsetRange.CreateFinite(r.Dto, r.Dto.AddDays(1), true, true))
                                                                            .SetProperty(r => r.Out, r => r.Dto.AddDays(n)));
                var stored = await db.Rows.AsNoTracking().Where(r => r.Id < 20).OrderBy(r => r.Id).ToListAsync();
                var wrong  = stored.Where(r => r.Inst.UpperBound() != r.Out || r.Out != r.Dto.AddDays(1)).Select(r => r.Id).ToList();
                return wrong.Count == 0 ? null : $"rows {string.Join(", ", wrong)}: the range and the column end apart";
            });

            // One statement per collection: the one that reads the nights has no step of this library's (docs/efcore.md).
            await Check("the collection of a split query is a statement of its own", async db =>
            {
                var query  = db.Rows.AsNoTracking().Where(r => r.Id < 20).OrderBy(r => r.Id).Select(r => new { Met = r.Inst.Contains(r.Dto.AddDays(1)), Nights = r.Nights.OrderBy(k => k.Id).Select(k => k.At.AddDays(1)).ToList() });
                var single = (await query.AsSingleQuery().ToListAsync()).SelectMany(x => x.Nights).Select(v => Show(v));
                var split  = (await query.AsSplitQuery().ToListAsync()).SelectMany(x => x.Nights).Select(v => Show(v)).ToList();
                var plain  = (await db.Set<ZoneNight>().OrderBy(k => k.Id).Select(k => k.At.AddDays(1)).ToListAsync()).Select(v => Show(v));
                var memory = rows.SelectMany(r => new[] { r.Dto, r.Inst.UpperBound()!.Value }).Select(v => Show(v.AddDays(1)));
                return !single.SequenceEqual(memory) ? "the single query is not memory's" : !split.SequenceEqual(plain) ? "the split query's collection is not Npgsql's own" : null;
            });
        }

        /// <summary>A range an <c>ExecuteUpdate</c> stores is the one memory makes.</summary>
        public Task StoredRange(List<ZoneRow> rows) => Check("a range stored by a setter", async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Rows.Where(r => r.Id < 20).ExecuteUpdateAsync(s => s.SetProperty(r => r.Inst, r => DateTimeOffsetRange.CreateFinite(r.Dto, r.Dto + r.Step, true, true))
                                                                        .SetProperty(r => r.Times, r => r.Times.Add(r.Dto.AddDays(1)))
                                                                        .SetProperty(r => r.Wall, r => DateTimeRange.CreateFinite(r.Utc, r.Utc.AddDays(2), true, true)));
            var stored = await db.Rows.AsNoTracking().Where(r => r.Id < 20).OrderBy(r => r.Id).ToListAsync();
            var wrong  = stored.Zip(rows).Where(p => p.First.Inst != DateTimeOffsetRange.CreateFinite(p.Second.Dto, p.Second.Dto + p.Second.Step, true, true)
                                                  || p.First.Times != p.Second.Times.Add(p.Second.Dto.AddDays(1))
                                                  || p.First.Wall != DateTimeRange.CreateFinite(p.Second.Utc, p.Second.Utc.AddDays(2), true, true)).Select(p => p.First.Id).ToList();
            return wrong.Count == 0 ? null : $"rows {string.Join(", ", wrong)} hold another range";
        });

        public async Task Control()
        {
            await using var db = new ZoneContext(connectionString);
            foreach (var (name, query) in PlainSteps())
            {
                var alone = query(db.Rows.Where(r => r.Id < 20)).ToQueryString();
                var with  = query(db.Rows.Where(r => r.Id < 20 && r.Seats.LowerBound() > 0)).ToQueryString();
                outcome.ControlAsked++;
                if (!System.Text.RegularExpressions.Regex.IsMatch(with, """ AND lower\(\w+\."Seats"\) > 0""")) outcome.Failures.Add($"[{zone}] the control {name} reads no range");
                if (System.Text.RegularExpressions.Regex.Replace(with, """ AND lower\(\w+\."Seats"\) > 0""", "") != alone || alone.Contains("AT TIME ZONE 'UTC') +", StringComparison.Ordinal))
                    outcome.Failures.Add($"[{zone}] plain {name}: beside a range the SQL is\n{with}\n-- without --\n{alone}");
            }
        }

        public Task Same(string label, List<ZoneRow> rows, Func<IQueryable<ZoneRow>, IQueryable<object?>> query, bool ordered = false) => Same(label, rows, query, v => v, ordered);

        public Task Same<TResult>(string label, List<ZoneRow> rows, Func<IQueryable<ZoneRow>, IQueryable<TResult>> query, Func<TResult, object?> show, bool ordered = false)
            => Check(label, async db =>
            {
                var memory   = query(rows.AsQueryable()).AsEnumerable().Select(v => Show(show(v))).ToList();
                var database = (await query(db.Rows.AsNoTracking().Where(r => r.Id < 20)).ToListAsync()).Select(v => Show(show(v))).ToList();
                if (!ordered) (memory, database) = ([.. memory.Order(StringComparer.Ordinal)], [.. database.Order(StringComparer.Ordinal)]);
                return memory.SequenceEqual(database) ? null : $"memory [{string.Join(", ", memory)}], database [{string.Join(", ", database)}]";
            });

        private async Task Check(string label, Func<ZoneContext, Task<string?>> question)
        {
            outcome.Asked++;
            try
            {
                await using var db = new ZoneContext(connectionString);
                if (await question(db) is { } difference) outcome.Failures.Add($"[{zone}] {label}: {difference}");
            }
            catch (Exception exception) when (DatePartExtremeGrid.Untranslated(exception))
            {
                outcome.Untranslated.Add(label);
            }
            catch (Exception exception)
            {
                outcome.Failures.Add($"[{zone}] {label}: {exception.GetType().Name}: {(exception.InnerException ?? exception).Message.Split('\n')[0]}");
            }
        }
    }

    private static string Show(object? value) => value switch
    {
        null             => "NULL",
        DateTimeOffset v => v.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture),
        Instant v        => v.ToString("uuuu-MM-ddTHH:mm:ss.FFFFFF'Z'", CultureInfo.InvariantCulture),
        IFormattable v   => v.ToString(null, CultureInfo.InvariantCulture),
        _                => value.ToString() ?? ""
    };
}

public sealed class ZoneRow
{
    public int Id { get; set; }

    public DateTimeOffsetRange Inst { get; set; } = DateTimeOffsetRange.Empty;

    public DateTimeOffsetRangeSet Insts { get; set; } = DateTimeOffsetRangeSet.Empty;

    public DateTimeOffsetSet Times { get; set; } = DateTimeOffsetSet.Empty;

    public InstantRange Call { get; set; } = InstantRange.Empty;

    public DateTimeRange Wall { get; set; } = DateTimeRange.Empty;

    public Int32Range Seats { get; set; } = Int32Range.CreateFinite(1, 5);

    public DateTimeOffset Dto { get; set; }

    /// <summary><see cref="Dto"/> in every other row.</summary>
    public DateTimeOffset Twin { get; set; }

    public Int32Set Hours { get; set; } = Int32Set.Empty;

    public DateTimeOffsetRange Days { get; set; } = DateTimeOffsetRange.Empty;

    public List<ZoneNight> Nights { get; set; } = [];

    public DateTimeOffset? Maybe { get; set; }

    public DateTime Utc { get; set; }

    public DateTime Local { get; set; }

    public Instant Moment { get; set; }

    public TimeSpan Step { get; set; }

    public Duration Gap { get; set; }

    public int N { get; set; }

    public double Half { get; set; }

    public DateTimeOffset Out { get; set; }

    public Instant OutInstant { get; set; }
}

public sealed class ZoneNight
{
    public int Id { get; set; }

    public DateTimeOffset At { get; set; }
}

internal sealed class ZoneContext(string connectionString) : DbContext
{
    public DbSet<ZoneRow> Rows => Set<ZoneRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

    protected override void OnModelCreating(ModelBuilder modelBuilder) 
    {
        modelBuilder.Entity<ZoneRow>().Property(r => r.Id).ValueGeneratedNever();
        modelBuilder.Entity<ZoneNight>().Property(k => k.Id).ValueGeneratedNever();
        modelBuilder.Entity<ZoneRow>().Property(r => r.Local).HasColumnType("timestamp without time zone");
    }
}
