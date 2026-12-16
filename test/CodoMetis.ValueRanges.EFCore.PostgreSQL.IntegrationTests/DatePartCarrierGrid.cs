using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The carrier axis of <see cref="DatePartExtremeGrid"/> (#1011): the same parts of the same places, with something between
/// the place and the part. Linked into the infinity-disabled project with it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The carriers</b> are the ways a query hands a value on: a projection, an anonymous type, <c>??</c> and <c>?:</c> with
/// the bound on either side, a subquery's <c>First()</c> and <c>Max()</c>, a grouping's key, an inline array, and the derived tables
/// <c>Distinct</c>, <c>Take</c>, <c>Concat</c>, <c>Union</c>, <c>Intersect</c> and a lateral join give, again with the bound on either
/// side. Each is asked in a filter and in a final <c>Select</c>, and those that are an expression over the row in an
/// <c>ExecuteUpdate</c> setter too. Every carrier hands on the value itself, so memory's answer is the part of the place.
/// </para>
/// <para>
/// <b>The control</b> sends a plain column through every carrier, in a query that reads a bound of another column beside it:
/// its SQL is, text for text, the SQL of the query without that bound, which the plugin leaves alone. Where EF Core asks
/// whether the part is NULL, as for <c>!=</c>, the two are compared by what they answer, over a plain column at both extremes,
/// where Npgsql's part is NULL and its column is not. A part nobody
/// translates is computed in memory in a final <c>Select</c>, as it is written, of a plain column, of a place and behind an
/// optional navigation.
/// </para>
/// <para>
/// <b>Many rows.</b> The carriers read one row each, with its id. <c>Shared</c> asks over rows that share a bound and
/// projects no id, and compares every row: where EF Core did not find the value in a subquery again, it added the range's
/// column to <c>DISTINCT</c>, and the query gave duplicates.
/// </para>
/// </remarks>
internal static class DatePartCarrierGrid
{
    public static async Task<DatePartExtremeGrid.Outcome> Run(string connectionString, string database)
    {
        await CarrierDbContext.EnsureDatabase(connectionString, database);
        var outcome = new DatePartExtremeGrid.Outcome();
        await Parallel.ForEachAsync(DatePartExtremeGrid.Types, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var grid = Activator.CreateInstance(typeof(Grid<,,,>).MakeGenericType(type.Element, type.Range, type.RangeSet, type.Set), connectionString, database, type, outcome)!;
            await (Task)grid.GetType().GetMethod("Run")!.Invoke(grid, [])!;
        });
        return outcome;
    }

    private sealed class Grid<T, TRange, TRangeSet, TSet>(string connectionString, string database, DatePartExtremeGrid.Temporal type, DatePartExtremeGrid.Outcome outcome)
        where T : struct, IEquatable<T>
        where TSet : class, IValueSet<T>
    {
        private CarrierDbContext Open() => new(connectionString, database);

        private static IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>> Rows(CarrierDbContext db) => db.Set<CarrierRow<T, TRange, TRangeSet, TSet>>().AsNoTracking();

        /// <summary>A carrier that is an expression over the row: <c>value(place)</c>.</summary>
        private delegate Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T>> OfRow(
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place, CarrierDbContext db);

        /// <summary>A carrier that is a query: the rows with one id, as the values they hand on.</summary>
        private delegate IQueryable<T> OfQuery(
            IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>> rows, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place, CarrierDbContext db);

        private static readonly (string Name, OfRow Value)[] RowCarriers =
        [
            ("value", (place, _) => With(place, (r, u) => u!.Value)),
            ("value ?? column", (place, _) => With(place, (r, u) => u ?? r.Day)),
            ("missing ?? value", (place, _) => With(place, (r, u) => r.Missing ?? u!.Value)),
            ("test ? value : column", (place, _) => With(place, (r, u) => r.Id > 0 ? u!.Value : r.Day)),
            ("test ? column : value", (place, _) => With(place, (r, u) => r.Id < 0 ? r.Day : u!.Value)),
            ("subquery First()", (place, db) => Nested(place, db, (rows, of) => rows.Select(of).First()!.Value)),
            ("subquery Max()", (place, db) => Nested(place, db, (rows, of) => rows.Max(of)!.Value)),
            ("subquery of value ?? column", (place, db) => Nested(With(place, (r, u) => (T?)(u ?? r.Day)), db, (rows, of) => rows.Select(of).First()!.Value)),
        ];

        private static readonly (string Name, OfQuery Values)[] QueryCarriers =
        [
            ("Select", (rows, place, _) => rows.Select(place).Select(u => u!.Value)),
            ("anonymous type", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T?> { Id = r.Id, U = u })).Select(x => x.U!.Value)),
            ("anonymous type of value ?? column", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T> { Id = r.Id, U = u ?? r.Day })).Select(x => x.U)),
            ("Distinct", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T?> { Id = r.Id, U = u })).Distinct().Select(x => x.U!.Value)),
            ("Distinct of missing ?? value", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T> { Id = r.Id, U = r.Missing ?? u!.Value })).Distinct().Select(x => x.U)),
            ("Distinct of a test", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T> { Id = r.Id, U = r.Id < 0 ? r.Day : u!.Value })).Distinct().Select(x => x.U)),
            ("Distinct twice", (rows, place, _) => rows.Select(With(place, (r, u) => new Pair<T> { Id = r.Id, U = r.Missing ?? u!.Value })).Distinct()
                                                       .OrderBy(x => x.Id).Take(5).Select(x => new Pair<T> { Id = x.Id, U = x.U }).Distinct().Select(x => x.U)),
            ("Take", (rows, place, _) => rows.OrderBy(r => r.Id).Select(With(place, (r, u) => new Pair<T?> { Id = r.Id, U = u })).Take(1).Select(x => x.U!.Value)),
            ("Concat, column first", (rows, place, _) => rows.Where(r => r.Id < 0).Select(r => (T?)r.Day).Concat(rows.Select(place)).Select(u => u!.Value)),
            ("Concat, value first", (rows, place, _) => rows.Select(place).Concat(rows.Where(r => r.Id < 0).Select(r => (T?)r.Day)).Select(u => u!.Value)),
            ("Union, column first", (rows, place, _) => rows.Where(r => r.Id < 0).Select(r => (T?)r.Day).Union(rows.Select(place)).Select(u => u!.Value)),
            ("Intersect", (rows, place, _) => rows.Select(place).Intersect(rows.Select(place)).Select(u => u!.Value)),
            ("group key", (rows, place, _) => rows.GroupBy(place).Select(g => g.Key!.Value)),
            ("lateral join", (rows, place, db) => rows.SelectMany(LateralOf(place, db)).Select(u => u!.Value)),
            ("Max of a group", (rows, place, _) => rows.GroupBy(r => r.Id).Select(MaxOf(place)).Select(u => u!.Value)),
        ];

        // ---- building --------------------------------------------------------------------------------------------

        /// <summary><paramref name="body"/> with its second parameter replaced by <paramref name="place"/>.</summary>
        private static Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TResult>> With<TResult>(
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?, TResult>> body)
        {
            var row = body.Parameters[0];
            return Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TResult>>(
                Replace(body.Body, body.Parameters[1], Replace(place.Body, place.Parameters[0], row)), row);
        }

        /// <summary><paramref name="read"/> over the rows of the same id in a correlated subquery.</summary>
        private static Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T>> Nested(
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place, CarrierDbContext db,
            Expression<Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>>, T>> read)
            => (Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T>>)Correlated(read, place, db);

        private static LambdaExpression Correlated(LambdaExpression read, Expression place, CarrierDbContext db)
        {
            var row = Expression.Parameter(typeof(CarrierRow<T, TRange, TRangeSet, TSet>), "r");
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, CarrierRow<T, TRange, TRangeSet, TSet>, bool>> same = (r, o) => o.Id == r.Id;
            var filter = Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, bool>>(Replace(same.Body, same.Parameters[0], row), same.Parameters[1]);
            var rows   = Expression.Call(typeof(Queryable), nameof(Queryable.Where), [row.Type], Rows(db).Expression, Expression.Quote(filter));
            var body   = Replace(Replace(read.Body, read.Parameters[0], rows), read.Parameters[1], Expression.Quote(place));
            return Expression.Lambda(typeof(Func<,>).MakeGenericType(row.Type, read.ReturnType), body, row);
        }

        private static Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, IEnumerable<T?>>> LateralOf(
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place, CarrierDbContext db)
        {
            Expression<Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>>, IEnumerable<T?>>> read
                = (rows, of) => rows.OrderBy(o => o.Id).Select(of).Take(1);
            return (Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, IEnumerable<T?>>>)Correlated(read, place, db);
        }

        private static Expression<Func<IGrouping<int, CarrierRow<T, TRange, TRangeSet, TSet>>, T?>> MaxOf(Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place)
        {
            var group = Expression.Parameter(typeof(IGrouping<int, CarrierRow<T, TRange, TRangeSet, TSet>>), "g");
            return Expression.Lambda<Func<IGrouping<int, CarrierRow<T, TRange, TRangeSet, TSet>>, T?>>(
                Expression.Call(typeof(Enumerable), nameof(Enumerable.Max), [typeof(CarrierRow<T, TRange, TRangeSet, TSet>), typeof(T?)], group, place), group);
        }

        private static Expression Replace(Expression body, ParameterExpression parameter, Expression value) => new DatePartExtremeGrid.Replacer(parameter, value).Visit(body)!;

        // ---- places ----------------------------------------------------------------------------------------------

        private IEnumerable<(string Name, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> Place, bool Every)> Places()
        {
            var row   = Expression.Parameter(typeof(CarrierRow<T, TRange, TRangeSet, TSet>), "r");
            var range = Expression.Property(row, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Range));
            var set   = Expression.Property(row, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Ranges));
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> Of(Expression body) => Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>>(body, row);

            yield return ("LowerBound()", Of(Expression.Call(DatePartExtremeGrid.LowerBoundOfRange.MakeGenericMethod(typeof(T)), range)), true);
            yield return ("UpperBound()", Of(Expression.Call(DatePartExtremeGrid.UpperBoundOfRange.MakeGenericMethod(typeof(T)), range)), true);
            yield return ("Clamp(max)", Of(Expression.Call(DatePartExtremeGrid.ClampOfRange.MakeGenericMethod(typeof(T)), range, Expression.Constant(type.Max, typeof(T)))), false);
            yield return ("range set LowerBound()", Of(Expression.Call(set, typeof(TRangeSet).GetMethod("LowerBound", Type.EmptyTypes)!)), false);
            yield return ("range set UpperBound()", Of(Expression.Call(set, typeof(TRangeSet).GetMethod("UpperBound", Type.EmptyTypes)!)), false);
        }

        // ---- the run ---------------------------------------------------------------------------------------------

        public async Task Run()
        {
            foreach (var (id, from, to) in DatePartExtremeGrid.Pairs(type))
            {
                await using var write = Open();
                write.Add(new CarrierRow<T, TRange, TRangeSet, TSet>
                {
                    Id     = id,
                    Range  = (TRange)DatePartExtremeGrid.Range(type, from, to),
                    Ranges = (TRangeSet)DatePartExtremeGrid.From(type.RangeSet, type.Range, new[] { DatePartExtremeGrid.Range(type, from, to) }),
                    Set    = (TSet)DatePartExtremeGrid.From(type.Set, type.Element, new[] { from, to }),
                    Seats  = Int32Range.CreateFinite(1, 5),
                    Day    = (T)type.Mid
                });
                try { await write.SaveChangesAsync(); }
                catch (Exception exception) { outcome.NotWritten.Add($"{typeof(T).Name} row {id}: {(exception.InnerException ?? exception).Message.Split('\n')[0]}"); }
            }

            List<CarrierRow<T, TRange, TRangeSet, TSet>> rows;
            await using (var read = Open()) rows = await Rows(read).Where(r => r.Id < 10).OrderBy(r => r.Id).ToListAsync();

            // Every bound twice, with another one on the other side.
            var (a, b)  = (type.Mid, type.Next(type.Mid));
            var (t, u)  = (type.Next(b), type.Next(type.Next(b)));
            var sharing = new[] { (a, t), (b, t), (a, u), (b, u), (a, type.Max), (b, type.Max), (type.Min, t), (type.Min, u) };
            for (var i = 0; i < sharing.Length; i++)
            {
                await using var write = Open();
                write.Add(new CarrierRow<T, TRange, TRangeSet, TSet>
                {
                    Id      = 11 + i,
                    Range   = (TRange)DatePartExtremeGrid.Range(type, sharing[i].Item1, sharing[i].Item2),
                    Seats   = Int32Range.CreateFinite(1, 5),
                    Day     = (T)(i % 2 == 0 ? t : type.Mid),
                    OtherId = i % 3 == 0 ? 3 : null
                });
                try { await write.SaveChangesAsync(); }
                catch (Exception exception) { outcome.NotWritten.Add($"{typeof(T).Name} row {11 + i}: {(exception.InnerException ?? exception).Message.Split('\n')[0]}"); }
            }

            // A plain column at each extreme, beside an ordinary bound.
            foreach (var (id, day) in new[] { (31, type.Min), (32, type.Max), (33, type.Mid) })
            {
                await using var write = Open();
                write.Add(new CarrierRow<T, TRange, TRangeSet, TSet>
                {
                    Id = id, Range = (TRange)DatePartExtremeGrid.Range(type, a, t), Seats = Int32Range.CreateFinite(1, 5), Day = (T)day
                });
                try { await write.SaveChangesAsync(); }
                catch (Exception exception) { outcome.NotWritten.Add($"{typeof(T).Name} row {id}: {(exception.InnerException ?? exception).Message.Split('\n')[0]}"); }
            }

            // A range with no bound to read.
            await using (var write = Open())
            {
                write.Add(new CarrierRow<T, TRange, TRangeSet, TSet> { Id = 41, Range = (TRange)typeof(TRange).GetProperty("Empty", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!, Seats = Int32Range.CreateFinite(1, 5), Day = (T)type.Mid });
                await write.SaveChangesAsync();
            }

            List<CarrierRow<T, TRange, TRangeSet, TSet>> shared;
            await using (var read = Open()) shared = await Rows(read).Where(r => r.Id > 10 && r.Id < 30).OrderBy(r => r.Id).ToListAsync();
            foreach (var row in shared) row.Other = rows.FirstOrDefault(r => r.Id == row.OtherId);

            foreach (var part in Parts())
            {
                await (Task)typeof(Grid<T, TRange, TRangeSet, TSet>).GetMethod(nameof(Shared), BindingFlags.NonPublic | BindingFlags.Instance)!
                            .MakeGenericMethod(part.Body.ReturnType).Invoke(this, [part, shared])!;
                if (part.Body.ReturnType.IsValueType)
                    await (Task)typeof(Grid<T, TRange, TRangeSet, TSet>).GetMethod(nameof(FinalGroups), BindingFlags.NonPublic | BindingFlags.Instance)!
                                .MakeGenericMethod(part.Body.ReturnType).Invoke(this, [part, shared])!;
            }

            foreach (var part in InMemory())
                await (Task)typeof(Grid<T, TRange, TRangeSet, TSet>).GetMethod(nameof(Evaluated), BindingFlags.NonPublic | BindingFlags.Instance)!
                            .MakeGenericMethod(part.Body.ReturnType).Invoke(this, [part, shared])!;

            foreach (var part in Parts())
                await (Task)typeof(Grid<T, TRange, TRangeSet, TSet>).GetMethod(nameof(Asked), BindingFlags.NonPublic | BindingFlags.Instance)!
                            .MakeGenericMethod(part.Body.ReturnType).Invoke(this, [part, rows])!;
        }

        /// <summary>The grid's parts, and the steps that land on the opposite extreme, which a constant reaches exactly.</summary>
        private IEnumerable<DatePartExtremeGrid.Part> Parts()
        {
            foreach (var part in DatePartExtremeGrid.Parts(type)) yield return part;
            var zone = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
            if (typeof(T) == typeof(Instant))
            {
                yield return new DatePartExtremeGrid.Part("InZone(zone).Hour", (Expression<Func<Instant, int>>)(i => i.InZone(zone).Hour));
                yield return new DatePartExtremeGrid.Part("InZone(zone).LocalDateTime", (Expression<Func<Instant, LocalDateTime>>)(i => i.InZone(zone).LocalDateTime));
            }
            else if (typeof(T) == typeof(LocalDateTime))
                yield return new DatePartExtremeGrid.Part("InZoneLeniently(zone).ToInstant()", (Expression<Func<LocalDateTime, Instant>>)(l => l.InZoneLeniently(zone).ToInstant()));
            if (typeof(T) == typeof(DateOnly))
            {
                foreach (var days in new[] { DateOnly.MaxValue.DayNumber, -DateOnly.MaxValue.DayNumber })
                {
                    Expression<Func<DateOnly, DateOnly>> step = d => d.AddDays(days);
                    yield return new DatePartExtremeGrid.Part($"AddDays({days})", DatePartExtremeGrid.Const(step));
                    // As a parameter the step down fails for every row: the arm for the first day holds DATE '0001-01-01' + @n,
                    // which PostgreSQL computes while it plans, and its dates end in 4713 BC (22008).
                    if (days > 0) yield return new DatePartExtremeGrid.Part($"AddDays(@n = {days})", step);
                }
            }
        }

        /// <summary>
        /// A <c>GroupBy</c> that ends the query, by a part of a bound: over rows that share bounds, the extremes among them, and
        /// with a row that has none, whose group's key is <see langword="null"/> (#1032).
        /// </summary>
        private async Task FinalGroups<TPart>(DatePartExtremeGrid.Part part, List<CarrierRow<T, TRange, TRangeSet, TSet>> rows) where TPart : struct
        {
            // Npgsql types these as the value they are read from, on a column too, and EF Core cannot read the group's key.
            if (part.Name is "InUtc().LocalDateTime" or "ToDateTimeUtc()" || typeof(T) == typeof(DateTimeOffset) && typeof(TPart) == typeof(DateTime)) return;

            var body = (Expression<Func<T, TPart>>)part.Body;
            foreach (var (name, bound) in new[] { ("LowerBound()", Bound(DatePartExtremeGrid.LowerBoundOfRange)), ("UpperBound()", Upper) })
            {
                var values = rows.Select(r => (r.Id, Value: bound.Compile()(r)!.Value)).ToList();
                if (values.Any(v => !Reaches(part, v.Value))) continue;

                List<(int Id, TPart? Key)> keys;
                try { keys = [.. values.Select(v => (v.Id, (TPart?)body.Compile()(v.Value)))]; }
                catch (Exception exception) when (exception is ArgumentException or OverflowException) { continue; } // a step memory refuses

                static string Text(object? key) => DatePartExtremeGrid.Show(DatePartExtremeGrid.Stored(key));
                static string Groups(IEnumerable<(string Key, IEnumerable<int> Ids)> groups)
                    => string.Join("; ", groups.Select(g => $"{g.Key}: {string.Join(",", g.Ids.Order())}").Order(StringComparer.Ordinal));

                var bare = Groups(keys.GroupBy(k => Text(k.Key)).Select(g => (g.Key, g.Select(k => k.Id))));
                var all  = Groups(keys.Append((Id: 41, Key: (TPart?)null)).GroupBy(k => Text(k.Key)).Select(g => (g.Key, g.Select(k => k.Id))));

                var read     = Over(Over(bound, (Expression<Func<T?, T>>)(u => u!.Value)), body);
                var nullable = Over(read, (Expression<Func<TPart, TPart?>>)(k => k));
                var label    = $"{typeof(TRange).Name}.{name}";
                string? Differs(string memory, string database) => memory == database ? null : $"memory [{memory}], database [{database}]";

                if (!await Check($"{label} | final group by the part | {part.Name}, grouped", async db => Differs(
                        bare, Groups((await Rows(db).Where(r => r.Id > 10 && r.Id < 30).GroupBy(read).ToListAsync()).Select(g => (Text(g.Key), g.Select(r => r.Id)))))))
                    continue;

                await Check($"{label} | final group by the part as a nullable | {part.Name}, grouped", async db => Differs(
                    all, Groups((await Rows(db).Where(r => r.Id > 10 && r.Id < 30 || r.Id == 41).GroupBy(nullable).ToListAsync()).Select(g => (Text(g.Key), g.Select(r => r.Id))))));
                await Check($"{label} | final group by new {{ part, … }} | {part.Name}, grouped", async db => Differs(
                    all, Groups((await Rows(db).Where(r => r.Id > 10 && r.Id < 30 || r.Id == 41).GroupBy(Keyed(nullable, (r, k) => new { Part = k, r.Flag })).ToListAsync())
                                    .Select(g => (Text(g.Key.Part), g.Select(r => r.Id))))));
            }
        }

        /// <summary><paramref name="key"/> with its second parameter replaced by <paramref name="part"/>.</summary>
        private static Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TKey>> Keyed<TPart, TKey>(
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TPart>> part, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TPart, TKey>> key)
            => Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TKey>>(
                Replace(key.Body, key.Parameters[1], Replace(part.Body, part.Parameters[0], key.Parameters[0])), key.Parameters[0]);

        private static int Same(int n) => n;

        /// <summary>Every part, and what no translator knows: a method of the BCL's alone, and an argument only memory computes.</summary>
        private IEnumerable<DatePartExtremeGrid.Part> InMemory()
        {
            foreach (var part in Parts()) yield return part;
            var (offset, ticks, span) = (TimeSpan.FromHours(5), 3L, TimeSpan.FromHours(-2));
            DatePartExtremeGrid.Part P<TPart>(string name, Expression<Func<T, TPart>> body) => new(name, body);
            if (typeof(T) == typeof(DateTimeOffset))
            {
                yield return P("ToOffset(@p)", (Expression<Func<T, DateTimeOffset>>)(object)(Expression<Func<DateTimeOffset, DateTimeOffset>>)(d => d.ToOffset(offset)));
                yield return P("AddTicks(@p)", (Expression<Func<T, DateTimeOffset>>)(object)(Expression<Func<DateTimeOffset, DateTimeOffset>>)(d => d.AddTicks(ticks)));
                yield return P("Add(@p)", (Expression<Func<T, DateTimeOffset>>)(object)(Expression<Func<DateTimeOffset, DateTimeOffset>>)(d => d.Add(span)));
                yield return P("Subtract(@p)", (Expression<Func<T, DateTimeOffset>>)(object)(Expression<Func<DateTimeOffset, DateTimeOffset>>)(d => d.Subtract(span)));
            }
            else if (typeof(T) == typeof(DateTime))
            {
                yield return P("AddTicks(@p)", (Expression<Func<T, DateTime>>)(object)(Expression<Func<DateTime, DateTime>>)(d => d.AddTicks(ticks)));
                yield return P("AddDays(1).AddTicks(@p)", (Expression<Func<T, DateTime>>)(object)(Expression<Func<DateTime, DateTime>>)(d => d.AddDays(1).AddTicks(ticks)));
                yield return P("ToString(format)", (Expression<Func<T, string>>)(object)(Expression<Func<DateTime, string>>)(d => d.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)));
            }
            else if (typeof(T) == typeof(DateOnly))
            {
                yield return P("AddDays(Same(d.Day))", (Expression<Func<T, DateOnly>>)(object)(Expression<Func<DateOnly, DateOnly>>)(d => d.AddDays(Same(d.Day))));
                yield return P("AddDays(1).ToString(format)", (Expression<Func<T, string>>)(object)(Expression<Func<DateOnly, string>>)(d => d.AddDays(1).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>
        /// A final <c>Select</c> of a part of a plain column, of one behind an optional navigation, and of a bound, over rows
        /// away from the last and first days: memory's answer, whether the database or EF Core computes it.
        /// </summary>
        private async Task Evaluated<TPart>(DatePartExtremeGrid.Part part, List<CarrierRow<T, TRange, TRangeSet, TSet>> rows)
        {
            // Npgsql reads these as another type on a plain column too (the direct grid's note).
            if (typeof(T) == typeof(DateTimeOffset) && typeof(TPart) == typeof(DateTime)) return;

            var body     = (Expression<Func<T, TPart>>)part.Body;
            var nullable = typeof(TPart).IsValueType ? typeof(Nullable<>).MakeGenericType(typeof(TPart)) : typeof(TPart);
            var row      = Expression.Parameter(typeof(CarrierRow<T, TRange, TRangeSet, TSet>), "r");
            var other    = Expression.Property(row, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Other));
            Expression Of(Expression value) => Expression.Convert(Replace(body.Body, body.Parameters[0], value), nullable);

            // Npgsql's own on a column: a final Select of these reads the timestamp PostgreSQL makes of date + interval, and of
            // ToDateTimeUtc() as a nullable the Instant it is read from.
            var npgsqls = part.Name == "ToDateTimeUtc()" || typeof(T) == typeof(DateOnly) && (part.Name.StartsWith("AddMonths", StringComparison.Ordinal) || part.Name.StartsWith("AddYears", StringComparison.Ordinal));
            foreach (var (name, read) in new (string, Expression)[]
                     {
                         ("column", Of(Expression.Property(row, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Day)))),
                         ("column of an optional navigation", Of(Expression.Property(other, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Day)))),
                         ("test ? column of an optional navigation : null", Expression.Condition(
                             Expression.NotEqual(other, Expression.Constant(null, other.Type)), Of(Expression.Property(other, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Day))), Expression.Constant(null, nullable))),
                         ("UpperBound()", Of(Expression.Property(Replace(Upper.Body, Upper.Parameters[0], row), "Value"))),
                     })
            {
                if (npgsqls && name != "UpperBound()") continue;
                var inMemory = name.StartsWith("column of", StringComparison.Ordinal)
                                   ? Expression.Condition(Expression.Equal(other, Expression.Constant(null, other.Type)), Expression.Constant(null, nullable), read)
                                   : read;
                await (Task)typeof(Grid<T, TRange, TRangeSet, TSet>).GetMethod(nameof(Compared), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(nullable)
                            .Invoke(this, [$"{typeof(TRange).Name} | {name} | {part.Name}, evaluated", Expression.Lambda(read, row), Expression.Lambda(inMemory, row),
                                           rows.Where(r => !Equals(Upper.Compile()(r), type.Max) && !Equals(Upper.Compile()(r), type.Previous(type.Max))).ToList()])!;
            }
        }

        private async Task Compared<TPart>(
            string label, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TPart>> read, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, TPart>> inMemory,
            List<CarrierRow<T, TRange, TRangeSet, TSet>> rows)
        {
            var ids = rows.Select(r => r.Id).ToArray();
            List<TPart> expected;
            try { expected = [.. rows.Select(inMemory.Compile())]; }
            catch (Exception exception) when (exception is ArgumentException or OverflowException) { return; } // a step memory refuses
            await Check(label, async db =>
            {
                // The bound beside it makes the plugin look at the query.
                var answers = await Rows(db).Where(r => ids.Contains(r.Id) && r.Seats!.LowerBound() > 0).OrderBy(r => r.Id).Select(read).ToListAsync();
                return Same(answers.Cast<object?>(), expected.Cast<object?>(), ordered: true);
            });
        }

        private static string? Same(IEnumerable<object?> answers, IEnumerable<object?> expected, bool ordered)
        {
            static IEnumerable<string> Shown(IEnumerable<object?> values) => values.Select(v => Show(DatePartExtremeGrid.Stored(v)));
            // A DateTime's kind is not part of its equality, and Npgsql reads no offset or NodaTime's type for some.
            static string Show(object? value) => DatePartExtremeGrid.Show(value is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified) : value);
            var (database, memory) = (Shown(answers), Shown(expected));
            if (!ordered) (database, memory) = (database.Order(StringComparer.Ordinal), memory.Order(StringComparer.Ordinal));
            var (d, m) = (string.Join(", ", database), string.Join(", ", memory));
            return d == m ? null : $"memory [{m}], database [{d}]";
        }

        private static readonly Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> Upper = Bound(DatePartExtremeGrid.UpperBoundOfRange);

        private static Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> Bound(MethodInfo method)
        {
            var row = Expression.Parameter(typeof(CarrierRow<T, TRange, TRangeSet, TSet>), "r");
            return Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>>(
                Expression.Call(method.MakeGenericMethod(typeof(T)), Expression.Property(row, nameof(CarrierRow<T, TRange, TRangeSet, TSet>.Range))), row);
        }

        /// <summary>Queries over rows that share a bound, none with an id, each compared with memory row by row.</summary>
        private async Task Shared<TPart>(DatePartExtremeGrid.Part part, List<CarrierRow<T, TRange, TRangeSet, TSet>> rows)
        {
            var body = (Expression<Func<T, TPart>>)part.Body;
            foreach (var (name, bound) in new[] { ("LowerBound()", Bound(DatePartExtremeGrid.LowerBoundOfRange)), ("UpperBound()", Upper) })
            {
                if (rows.Select(bound.Compile()).Any(v => v is null || !Reaches(part, v.Value))) continue;
                var value  = Over(bound, (Expression<Func<T?, T>>)(u => u!.Value));
                var probe  = value.Compile()(rows[0]);
                object? answer;
                try { answer = body.Compile()(probe); } catch (Exception exception) when (exception is ArgumentException or OverflowException) { continue; }
                var test   = Test(body, answer);
                var ofKey  = Over((Expression<Func<Counted<T>, T>>)(x => x.Key), body);
                var column = Over((CarrierRow<T, TRange, TRangeSet, TSet> r) => r.Day, body);
                Expression<Func<T, bool>> equal = Expression.Lambda<Func<T, bool>>(Expression.Equal(body.Parameters[0], Expression.Constant(probe, typeof(T))), body.Parameters[0]);

                IQueryable<T> Values(IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>> all) => all.Select(value);
                IQueryable<Counted<T>> Groups(IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>> all)
                    => all.GroupBy(value).Select(g => new Counted<T> { Key = g.Key, Count = g.Count() });

                var questions = new List<(string, Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, IQueryable<object?>>)>
                {
                    ("Distinct, ordered by the part", all => Values(all).Distinct().OrderBy(body).Select(v => (object?)v)),
                    ("Distinct, the part", all => Values(all).Distinct().Select(body).Select(v => (object?)v)),
                    ("Distinct, Take, ordered by the part", all => Values(all).Distinct().OrderBy(v => v).Take(50).OrderBy(body).Select(v => (object?)v)),
                    ("Distinct, joined on the part", all => Values(all).Distinct().Join(all, body, column, (v, r) => (object?)v)),
                    ("Distinct, grouped by the part", all => Values(all).Distinct().GroupBy(body).Select(g => (object?)g.Count())),
                    ("the part, Distinct", all => Values(all).Select(body).Distinct().Select(v => (object?)v)),
                    ("group key, ordered by the part", all => Groups(all).OrderBy(ofKey).Select(x => (object?)x.Count)),
                    ("group key, Take, ordered by the part", all => Groups(all).OrderBy(x => x.Key).Take(50).OrderBy(ofKey).Select(x => (object?)x.Key)),
                    ("group key, Take, joined on the part", all => Groups(all).OrderBy(x => x.Key).Take(50).Join(all, ofKey, column, (x, r) => (object?)x.Key)),
                };
                if (test is not null)
                {
                    var both = Expression.Lambda<Func<T, bool>>(Expression.AndAlso(test.Body, Replace(equal.Body, equal.Parameters[0], test.Parameters[0])), test.Parameters[0]);
                    questions.AddRange(
                    [
                        ("Distinct, filtered", all => Values(all).Distinct().Where(test).Select(v => (object?)v)),
                        ("Distinct, Take, filtered", all => Values(all).Distinct().OrderBy(v => v).Take(50).Where(test).Select(v => (object?)v)),
                        ("Distinct, Take, filtered with the value", all => Values(all).Distinct().OrderBy(v => v).Take(50).Where(both).Select(v => (object?)v)),
                        ("Distinct, ordered by the part, filtered by the value", all => Values(all).Distinct().OrderBy(body).Where(equal).Select(v => (object?)v)),
                        ("group key, Take, filtered", all => Groups(all).OrderBy(x => x.Key).Take(50).Where(Over((Expression<Func<Counted<T>, T>>)(x => x.Key), test)).Select(x => (object?)x.Key)),
                        ("group key, Take, filtered with the value", all => Groups(all).OrderBy(x => x.Key).Take(50).Where(Over((Expression<Func<Counted<T>, T>>)(x => x.Key), both)).Select(x => (object?)x.Count)),
                    ]);
                }

                await using var translation = Open();
                var translates = true;
                try { _ = Values(Rows(translation)).OrderBy(body).ToQueryString(); } catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException) { translates = false; }

                foreach (var (question, ask) in questions)
                {
                    // EF Core applies DISTINCT before a part it computes in memory, and Npgsql reads these two as another type.
                    if (question == "the part, Distinct" && !translates
                     || question is "the part, Distinct" or "Distinct, the part" && typeof(T) == typeof(DateTimeOffset) && typeof(TPart) == typeof(DateTime)
                     // Npgsql types these as the value they are read from, on a column too, and EF Core cannot read the group's key.
                     || question == "Distinct, grouped by the part" && part.Name is "InUtc().LocalDateTime" or "ToDateTimeUtc()" or "DateTime" or "UtcDateTime"
                     // Boxed, an enum is read as the number it is stored as.
                     || question is "the part, Distinct" or "Distinct, the part" && typeof(TPart).IsEnum) continue;

                    List<object?> expected;
                    try { expected = [.. ask(rows.AsQueryable())]; }
                    catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or OverflowException) { continue; } // a step memory refuses, or a part with no order
                    await Check($"{typeof(TRange).Name}.{name} | {question} | {part.Name}, shared", async db => Same(await ask(Rows(db).Where(r => r.Id > 10 && r.Id < 30)).ToListAsync(), expected, ordered: false));
                }
            }
        }

        /// <summary>
        /// A step of 9998 years down is asked of the last days only: from any other it ends before 4713 BC, where PostgreSQL's
        /// dates do, and the server fails (22008) before its result can be held at the first day.
        /// </summary>
        private bool Reaches(DatePartExtremeGrid.Part part, T value)
            => (!part.Name.Contains("-3652058", StringComparison.Ordinal) || Equals(value, type.Max) || Equals(value, type.Previous(type.Max)))
            // A zone is a parameter, so the server computes the part, and NodaTime's first instant is below its first timestamp.
            && !(part.Name.StartsWith("InZone", StringComparison.Ordinal) && Equals(value, type.Min));

        private async Task Asked<TPart>(DatePartExtremeGrid.Part part, List<CarrierRow<T, TRange, TRangeSet, TSet>> rows)
        {
            var body  = (Expression<Func<T, TPart>>)part.Body;
            var first = part.Name is "Month" or "Hour" or "Date" or "AddDays(1)" or "AddHours(@n = -1)" or "PlusDays(1)" || part.Name.StartsWith("InUtc().M", StringComparison.Ordinal);

            await Control(part.Name, body);
            await NullTests(part.Name, body);

            foreach (var (name, place, every) in Places())
            {
                if (!every && !first) continue;

                foreach (var row in rows)
                {
                    var label = $"{typeof(TRange).Name}.{name}";
                    if (place.Compile()(row) is not { } value || !Reaches(part, value) || !DatePartExtremeGrid.Memory(part, value, out var answer)) continue;

                    foreach (var (carrier, of) in RowCarriers)
                    {
                        await Ask($"{label} | {carrier} | {part.Name}, row {row.Id} ({value})", body, answer,
                            db => Rows(db).Where(r => r.Id == row.Id), (db, query) => query.Select(of(place, db)), (db, query, test) => query.Where(Over(of(place, db), test)));
                        if (first) await Setter($"{label} | {carrier} | {part.Name}, row {row.Id} ({value})", row.Id, db => of(place, db), body, answer);
                    }

                    foreach (var (carrier, of) in QueryCarriers)
                        await Ask($"{label} | {carrier} | {part.Name}, row {row.Id} ({value})", body, answer,
                            db => Rows(db).Where(r => r.Id == row.Id), (db, query) => of(query, place, db), null);
                }
            }

            foreach (var row in rows)
                foreach (var value in row.Set!.Values)
                    if (row.Set.Values.All(v => Reaches(part, v)) && DatePartExtremeGrid.Memory(part, value, out var answer) && row.Set.Values.All(v => DatePartExtremeGrid.Memory(part, v, out _)))
                        await Elements(part, body, answer, row, value);
        }

        private static Expression<Func<TIn, TOut>> Over<TIn, TMid, TOut>(Expression<Func<TIn, TMid>> inner, Expression<Func<TMid, TOut>> outer)
            => Expression.Lambda<Func<TIn, TOut>>(Replace(outer.Body, outer.Parameters[0], inner.Body), inner.Parameters[0]);

        private static Expression<Func<T, bool>>? Test<TPart>(Expression<Func<T, TPart>> part, object? answer)
            => DatePartExtremeGrid.Equal(part.Body, answer) is { } equal ? Expression.Lambda<Func<T, bool>>(equal, part.Parameters[0]) : null;

        /// <summary>A filter on the part keeps the row, and a final <c>Select</c> of it reads memory's answer.</summary>
        private async Task Ask<TPart>(
            string label, Expression<Func<T, TPart>> part, object? answer,
            Func<CarrierDbContext, IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>> rows,
            Func<CarrierDbContext, IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, IQueryable<T>> values,
            Func<CarrierDbContext, IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, Expression<Func<T, bool>>, IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>>? filter)
        {
            if (Test(part, answer) is not { } test) return;

            var translated = await Check($"{label}, filtered", async db =>
            {
                var kept = filter is null ? await values(db, rows(db)).Where(test).CountAsync() : await filter(db, rows(db), test).CountAsync();
                return kept == 1 ? null : $"memory {DatePartExtremeGrid.Show(answer)}, database keeps {kept} rows";
            });
            // The direct grid reports Npgsql's reading of DateTimeOffset.DateTime as NodaTime's type, plain columns included.
            if (!translated || typeof(T) == typeof(DateTimeOffset) && typeof(TPart) == typeof(DateTime)) return;

            await Check($"{label}, projected", async db =>
            {
                var read = await values(db, rows(db)).Select(part).SingleAsync();
                return Equals(DatePartExtremeGrid.Stored(read), DatePartExtremeGrid.Stored(answer))
                           ? null
                           : $"memory {DatePartExtremeGrid.Show(answer)}, database {DatePartExtremeGrid.Show(read)}";
            });
        }

        private async Task Setter<TPart>(string label, int id, Func<CarrierDbContext, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T>>> value, Expression<Func<T, TPart>> part, object? answer)
        {
            if (Test(part, answer) is not { } test) return;
            Expression<Func<T, int>> flag = Expression.Lambda<Func<T, int>>(Expression.Condition(test.Body, Expression.Constant(1), Expression.Constant(0)), test.Parameters[0]);
            await Check($"{label}, in a setter", async db =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                var setter = Over(value(db), flag);
                await db.Set<CarrierRow<T, TRange, TRangeSet, TSet>>().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Flag, setter));
                return await Rows(db).Where(r => r.Id == id).Select(r => r.Flag).SingleAsync() == 1 ? null : $"memory {DatePartExtremeGrid.Show(answer)}, the setter writes 0";
            });
        }

        /// <summary>An element handed on inside its question, by a test and by <c>??</c>.</summary>
        private async Task Elements<TPart>(DatePartExtremeGrid.Part part, Expression<Func<T, TPart>> body, object? answer, CarrierRow<T, TRange, TRangeSet, TSet> row, T value)
        {
            if (Test(body, answer) is not { } test) return;
            var expected = row.Set!.Values.Count(v => DatePartExtremeGrid.Memory(part, v, out var other) && Equals(DatePartExtremeGrid.Stored(other), DatePartExtremeGrid.Stored(answer)));
            foreach (var (carrier, handed) in new (string, Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T, T>>)[]
                     {
                         ("test ? element : column", (r, e) => r.Id > 0 ? e : r.Day),
                         ("missing ?? element", (r, e) => r.Missing ?? e)
                     })
            {
                var question = Expression.Lambda<Func<T, bool>>(Replace(test.Body, test.Parameters[0], handed.Body), handed.Parameters[1]);
                Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, Func<T, bool>, int>> counted = (r, p) => r.Set!.Values.Count(p);
                var count = Expression.Lambda<Func<CarrierRow<T, TRange, TRangeSet, TSet>, int>>(
                    Replace(Replace(counted.Body, counted.Parameters[1], question), counted.Parameters[0], handed.Parameters[0]), handed.Parameters[0]);
                await Check($"{typeof(TSet).Name}.Values | {carrier} | {part.Name}, row {row.Id} ({value})", async db =>
                {
                    var read = await Rows(db).Where(r => r.Id == row.Id).Select(count).SingleAsync();
                    return read == expected ? null : $"memory counts {expected}, database {read}";
                });
            }
        }

        private static readonly Regex Beside = new(""" AND lower\(\w+\."Seats"\) > 0""", RegexOptions.CultureInvariant);

        /// <summary>The plain column through every carrier, beside a bound of another column, is written as without that bound.</summary>
        private async Task Control<TPart>(string name, Expression<Func<T, TPart>> part)
        {
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place = r => r.Day;
            if (Test(part, default(TPart)) is not { } test) return;

            await using var db = Open();
            static string Sql(Func<string> translate)
            {
                try { return translate(); }
                catch (Exception exception) { return "throws " + exception.GetType().Name; }
            }

            foreach (var (carrier, query) in
                     RowCarriers.SelectMany(c => new (string, Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, IQueryable>)[]
                                {
                                    ($"{c.Name}, filtered", rows => rows.Where(Over(c.Value(place, db), test)).Select(r => r.Id)),
                                    ($"{c.Name}, projected", rows => rows.Select(c.Value(place, db)).Select(part)),
                                    ($"{c.Name}, ordered", rows => rows.OrderBy(Over(c.Value(place, db), part)).Select(r => r.Id)),
                                })
                                .Concat(QueryCarriers.SelectMany(c => new (string, Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, IQueryable>)[]
                                {
                                    ($"{c.Name}, filtered", rows => c.Values(rows, place, db).Where(test)),
                                    ($"{c.Name}, projected", rows => c.Values(rows, place, db).Select(part)),
                                })))
            {
                var alone  = Sql(() => query(Rows(db).Where(r => r.Id < 10)).ToQueryString());
                var beside = Sql(() => query(Rows(db).Where(r => r.Id < 10 && r.Seats!.LowerBound() > 0)).ToQueryString());
                Interlocked.Increment(ref outcome.ControlAsked);
                if (!beside.StartsWith("throws", StringComparison.Ordinal) && !Beside.IsMatch(beside)) outcome.Failures.Add($"the control of {carrier} reads no bound:\n{beside}");
                // A part of a derived table's Instant that Npgsql cannot read back may run here, since its type is known.
                if (!alone.StartsWith("throws", StringComparison.Ordinal) && Beside.Replace(beside, "") != alone)
                    outcome.Failures.Add($"column {typeof(T).Name} | {carrier} | {name}: beside a bound the SQL is\n{beside}\n-- and without it --\n{alone}");
            }
        }

        /// <summary>
        /// The questions that ask whether the part is NULL, of a plain column at both extremes through every carrier: beside a
        /// bound the query answers, or fails, as it does without.
        /// </summary>
        private async Task NullTests<TPart>(string name, Expression<Func<T, TPart>> part)
        {
            Expression<Func<CarrierRow<T, TRange, TRangeSet, TSet>, T?>> place = r => r.Day;
            object? probe;
            try { probe = part.Compile()((T)type.Mid); } catch (Exception exception) when (exception is ArgumentException or OverflowException) { return; }
            if (Test(part, probe) is not { } equal) return;

            var parameter = equal.Parameters[0];
            var unequal   = Expression.Lambda<Func<T, bool>>(Expression.NotEqual(((BinaryExpression)equal.Body).Left, ((BinaryExpression)equal.Body).Right), parameter);
            var not       = Expression.Lambda<Func<T, bool>>(Expression.Not(equal.Body), parameter);
            var text      = typeof(TPart) == typeof(int)
                                ? Expression.Lambda<Func<T, string>>(Expression.Add(Expression.Constant("m"), Expression.Convert(part.Body, typeof(object)), typeof(string).GetMethod(nameof(string.Concat), [typeof(object), typeof(object)])), part.Parameters[0])
                                : null;

            var questions = new List<(string, Func<IQueryable<T>, IQueryable<object?>>)>
            {
                ("!=", values => values.Where(unequal).Select(v => (object?)v)),
                ("!(==)", values => values.Where(not).Select(v => (object?)v)),
                ("projected !=", values => values.Select(unequal).Select(v => (object?)v)),
                ("projected ==", values => values.Select(equal).Select(v => (object?)v)),
            };
            if (text is not null) questions.Add(("text", values => values.Select(text)));

            foreach (var (carrier, values) in RowCarriers.Select(c => (c.Name, (Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, CarrierDbContext, IQueryable<T>>)((rows, db) => rows.Select(c.Value(place, db)))))
                                                         .Concat(QueryCarriers.Select(c => (c.Name, (Func<IQueryable<CarrierRow<T, TRange, TRangeSet, TSet>>, CarrierDbContext, IQueryable<T>>)((rows, db) => c.Values(rows, place, db))))))
                foreach (var (question, ask) in questions)
                {
                    async Task<string> Answer(bool beside)
                    {
                        await using var db = Open();
                        var rows = beside ? Rows(db).Where(r => r.Id > 30 && r.Seats!.LowerBound() > 0) : Rows(db).Where(r => r.Id > 30);
                        try { return string.Join(", ", (await ask(values(rows, db)).ToListAsync()).Select(DatePartExtremeGrid.Show).Order(StringComparer.Ordinal)); }
                        catch (Exception exception) { return "throws " + exception.GetType().Name; }
                    }

                    var (alone, beside) = (await Answer(false), await Answer(true));
                    Interlocked.Increment(ref outcome.ControlAsked);
                    if (alone != beside && !alone.StartsWith("throws", StringComparison.Ordinal))
                        outcome.Failures.Add($"column {typeof(T).Name} | {carrier} | {name}, {question}: without a bound in the query [{alone}], beside one [{beside}]");
                }
        }

        /// <summary>Runs <paramref name="question"/>; <see langword="false"/> when EF Core does not translate it.</summary>
        private async Task<bool> Check(string label, Func<CarrierDbContext, Task<string?>> question)
        {
            Interlocked.Increment(ref outcome.Asked);
            try
            {
                await using var db = Open();
                if (await question(db) is { } difference) outcome.Failures.Add($"{label}: {difference}");
            }
            catch (Exception exception) when (DatePartExtremeGrid.Untranslated(exception))
            {
                outcome.Untranslated.Add(Regex.Replace(label, ", row .*", ""));
                return false;
            }
            catch (Exception exception)
            {
                var inner = exception.InnerException is PostgresException ? exception.InnerException : exception;
                outcome.Failures.Add($"{label}: {inner.GetType().Name}: {inner.Message.Split('\n')[0]}");
            }

            return true;
        }
    }
}

/// <summary>What a carrier projects: an anonymous type with a name.</summary>
public sealed class Pair<T>
{
    public int Id { get; set; }

    public T U { get; set; } = default!;
}

/// <summary>One row of the carrier grid: the places, a plain column, one that is NULL in every row, and a range no part is read from.</summary>
public sealed class CarrierRow<T, TRange, TRangeSet, TSet>
    where T : struct
{
    public int Id { get; set; }

    public TRange? Range { get; set; }

    public TRangeSet? Ranges { get; set; }

    public TSet? Set { get; set; }

    public Int32Range? Seats { get; set; }

    public T Day { get; set; }

    public T? Missing { get; set; }

    public int Flag { get; set; }

    public int? OtherId { get; set; }

    public CarrierRow<T, TRange, TRangeSet, TSet>? Other { get; set; }
}

/// <summary>A grouping's key and the rows that share it.</summary>
public sealed class Counted<T>
{
    public T Key { get; set; } = default!;

    public int Count { get; set; }
}

/// <summary>One table per temporal element type.</summary>
internal sealed class CarrierDbContext(string connectionString, string database) : DbContext
{
    private static readonly ConcurrentDictionary<string, Lazy<Task>> Created = new();

    internal static Task EnsureDatabase(string connectionString, string database) => Created.GetOrAdd(database, name => new Lazy<Task>(async () =>
    {
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE); CREATE DATABASE {name}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var context = new CarrierDbContext(connectionString, name);
        await context.Database.EnsureCreatedAsync();
    })).Value;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString,
            npgsql => npgsql.UseValueRangesNodaTime());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var type in DatePartExtremeGrid.Types)
        {
            var row = modelBuilder.Entity(typeof(CarrierRow<,,,>).MakeGenericType(type.Element, type.Range, type.RangeSet, type.Set));
            row.ToTable($"carrier_{type.Element.Name}");
            row.Property(nameof(CarrierRow<int, object, object, object>.Id)).ValueGeneratedNever();
            row.HasOne(nameof(CarrierRow<int, object, object, object>.Other)).WithMany().HasForeignKey(nameof(CarrierRow<int, object, object, object>.OtherId));
            if (type.Element == typeof(DateTime))
            {
                row.Property(nameof(CarrierRow<int, object, object, object>.Day)).HasColumnType("timestamp without time zone");
                row.Property(nameof(CarrierRow<int, object, object, object>.Missing)).HasColumnType("timestamp without time zone");
            }
        }
    }
}
