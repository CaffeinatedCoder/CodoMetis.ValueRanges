using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using NodaTime;
using Npgsql;
using NpgsqlTypes;
using DateRangeSet = CodoMetis.ValueRanges.RangeSet<CodoMetis.ValueRanges.DateRange, System.DateOnly>;
using LocalDateRangeSet = CodoMetis.ValueRanges.RangeSet<CodoMetis.ValueRanges.LocalDateRange, NodaTime.LocalDate>;
using YearMonthRangeSet = CodoMetis.ValueRanges.RangeSet<CodoMetis.ValueRanges.YearMonthRange, NodaTime.YearMonth>;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The rule "a date range this library writes loads again", asked of both of its ends and of every carrier (#976,
/// #1015, #1019): a range column, a range set, an array of ranges, a property inside a JSON document and the whole
/// document, over <see cref="DateRange"/>, <see cref="LocalDateRange"/>, <see cref="YearMonthRange"/>, Npgsql's own
/// ranges and a type of the consumer's own converted to <c>NpgsqlRange&lt;DateTime&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// No cell states what it expects. Each writes its value twice: once past the guards, in plain SQL or as the parameter
/// the property's mapping binds, and once as a consumer does, with <c>SaveChanges</c> or <c>ExecuteUpdate</c>. The
/// second must be refused exactly where the row the first wrote does not load, and where it is written it must load the
/// value the first one loads. So a value that loads and is refused is a disagreement, as is a row left unreadable.
/// </para>
/// <para>
/// Linked into the InfinityDisabled project, because whether a bound is sent as <c>infinity</c> is decided once per
/// process. Each write runs in a transaction that is rolled back.
/// </para>
/// </remarks>
internal static partial class UnloadableDateRangeGrid
{
    private const int Target = 1;
    private const int Source = 2;

    /// <summary>What a statement stores or another tool stored: both ends, each kind of bound, and the infinities.</summary>
    private static readonly string[] Literals =
    [
        "empty", "(,)", "[2026-01-01,2026-02-01)",
        // The first day, and before it.
        "[0001-01-01,2026-02-01)", "(,0001-01-01)", "(,2026-02-01)", "[0001-12-01 BC,2026-02-01)", "(,0001-12-01 BC)",
        "[0001-12-01 BC,)", "[0044-03-01 BC,0001-12-01 BC)", "[4714-12-01 BC,2026-02-01)",
        "[-infinity,2026-02-01)", "(-infinity,2026-02-01)", "[-infinity,)", "[-infinity,-infinity]",
        // The last day, and after it.
        "[2026-01-01,9999-12-01)", "[2026-01-01,9999-12-31)", "[9999-12-31,)", "[9999-12-01,)", "[2026-01-01,)",
        "[2026-01-01,10000-01-01)", "[10000-01-01,)", "[10000-01-01,10001-01-01)",
        "[2026-01-01,infinity)", "[2026-01-01,infinity]", "[infinity,)", "[infinity,infinity]",
        // Both.
        "[0001-12-01 BC,10000-01-01)", "[-infinity,infinity]"
    ];

    /// <summary>
    /// What a month range can't hold whichever end it is at: bounds inside a month, which fail to load by name
    /// (<c>docs/ranges.md</c>) and are not this rule's subject.
    /// </summary>
    private static readonly string[] InsideAMonth =
        ["[2026-01-01,9999-12-31)", "[9999-12-31,)", "(-infinity,2026-02-01)", "[-infinity,-infinity]", "[infinity,)", "[infinity,infinity]"];

    private static bool OfMonths(Type type)
        => type == typeof(YearMonthRange) || type == typeof(YearMonthRangeSet) || type.IsArray && OfMonths(type.GetElementType()!) || type.IsGenericType && OfMonths(type.GetGenericArguments()[0]);

    private static IEnumerable<string> LiteralsOf(Type type)
        => OfMonths(type) ? Literals.Except(InsideAMonth) : Literals;

    public static async Task<(int Cells, int Refused, List<string> Disagreements)> Run(string connectionString)
    {
        // A data source of its own. EF Core shares one per connection string, and the integration project's other contexts
        // turn on EnableUnmappedTypes, under which Npgsql does not read a datemultirange[] column at all.
        connectionString = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = "unloadable date ranges" }.ConnectionString;
        await GridContext.Create(connectionString);
        var grid = new Cells<GridRow>(connectionString, "unloadable_grid", pairs => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)));

        // What a statement computes: the value comes from another row's column.
        await grid.Computed("DateRange", r => r.Day, "Day", "daterange");
        await grid.Computed("DateRangeSet", r => r.Days, "Days", "datemultirange");
        await grid.Computed("DateRange[]", r => r.DayArray, "DayArray", "daterange[]");
        await grid.Computed("NpgsqlRange<DateOnly>", r => r.Npg, "Npg", "daterange");
        await grid.Computed("NpgsqlRange<DateOnly>[] as a multirange", r => r.NpgSet, "NpgSet", "datemultirange");
        await grid.Computed("NpgsqlRange<DateOnly>[]", r => r.NpgArray, "NpgArray", "daterange[]");
        await grid.Computed("LocalDateRange", r => r.Noda, "Noda", "daterange");
        await grid.Computed("LocalDateRangeSet", r => r.NodaSet, "NodaSet", "datemultirange");
        await grid.Computed("NpgsqlRange<LocalDate>", r => r.NpgNoda, "NpgNoda", "daterange");
        await grid.Computed("NpgsqlRange<LocalDate>[]", r => r.NpgNodaArray, "NpgNodaArray", "daterange[]");
        await grid.Computed("YearMonthRange", r => r.Month, "Month", "daterange");
        await grid.Computed("YearMonthRangeSet", r => r.Months, "Months", "datemultirange");
        await grid.Computed("converted to NpgsqlRange<DateTime>", r => r.Moment, "Moment", "daterange");
        await grid.Computed("converted to NpgsqlRange<DateTime>[]", r => r.MomentArray, "MomentArray", "daterange[]");

        await grid.Serialized("DateRange", r => r.Doc.Day, r => r.Day, "Day", "Day", "daterange");
        await grid.Serialized("DateRangeSet", r => r.Doc.Days, r => r.Days, "Days", "Days", "datemultirange");
        await grid.Serialized("LocalDateRange", r => r.Doc.Noda, r => r.Noda, "Noda", "Noda", "daterange");
        await grid.Serialized("LocalDateRangeSet", r => r.Doc.NodaSet, r => r.NodaSet, "NodaSet", "NodaSet", "datemultirange");
        await grid.Serialized("YearMonthRange", r => r.Doc.Month, r => r.Month, "Month", "Month", "daterange");
        await grid.Serialized("YearMonthRangeSet", r => r.Doc.Months, r => r.Months, "Months", "Months", "datemultirange");

        await grid.Serialized("DateRange[]", r => r.Doc.DayArray, r => r.DayArray, "DayArray", "DayArray", "daterange[]");
        await grid.Copied("DateRange[]", r => r.Doc.DayArray, "DayArray", "daterange[]");
        await grid.Copied("DateRange", r => r.Doc.Day, "Day", "daterange");
        await grid.Copied("DateRangeSet", r => r.Doc.Days, "Days", "datemultirange");
        await grid.Copied("LocalDateRange", r => r.Doc.Noda, "Noda", "daterange");
        await grid.Copied("LocalDateRangeSet", r => r.Doc.NodaSet, "NodaSet", "datemultirange");
        await grid.Copied("YearMonthRange", r => r.Doc.Month, "Month", "daterange");
        await grid.Copied("YearMonthRangeSet", r => r.Doc.Months, "Months", "datemultirange");

        // What a consumer passes: SaveChanges, a parameter and a constant.
        DateOnly[]  days    = [DateOnly.MinValue, DateOnly.MinValue.AddDays(1), new(2026, 1, 1), DateOnly.MaxValue.AddDays(-1), DateOnly.MaxValue];
        LocalDate[] noda    = [LocalDate.MinIsoValue, new(1, 1, 1), new(2026, 1, 1), LocalDate.MaxIsoValue.PlusDays(-1), LocalDate.MaxIsoValue];
        YearMonth[] months  = [new(-9998, 1), new(1, 1), new(2026, 1), new(9999, 11), new(9999, 12)];
        DateTime[]  moments = [DateTime.MinValue, new(2026, 1, 1), new(2026, 1, 1, 12, 0, 0), new(9999, 12, 30), new(9999, 12, 31), new(9999, 12, 31, 12, 0, 0), DateTime.MaxValue];

        await grid.Passed("DateRange", r => r.Day, (r, v) => r.Day = v, "Day", Ranges<DateRange, DateOnly>(days));
        await grid.Passed("DateRangeSet", r => r.Days, (r, v) => r.Days = v, "Days", Ranges<DateRange, DateOnly>(days).Select(v => DateRangeSet.From([v])));
        await grid.Passed("NpgsqlRange<DateOnly>", r => r.Npg, (r, v) => r.Npg = v, "Npg", Npgsql(days));
        await grid.Passed("NpgsqlRange<DateOnly>[] as a multirange", r => r.NpgSet, (r, v) => r.NpgSet = v, "NpgSet", Npgsql(days).Select(v => new[] { v }));
        await grid.Passed("NpgsqlRange<DateOnly>[]", r => r.NpgArray, (r, v) => r.NpgArray = v, "NpgArray", Npgsql(days).Select(v => new[] { NpgsqlRange<DateOnly>.Empty, v }));
        await grid.Passed("LocalDateRange", r => r.Noda, (r, v) => r.Noda = v, "Noda", Ranges<LocalDateRange, LocalDate>(noda));
        await grid.Passed("LocalDateRangeSet", r => r.NodaSet, (r, v) => r.NodaSet = v, "NodaSet", Ranges<LocalDateRange, LocalDate>(noda).Select(v => LocalDateRangeSet.From([v])));
        await grid.Passed("NpgsqlRange<LocalDate>", r => r.NpgNoda, (r, v) => r.NpgNoda = v, "NpgNoda", Npgsql(noda));
        await grid.Passed("NpgsqlRange<LocalDate>[]", r => r.NpgNodaArray, (r, v) => r.NpgNodaArray = v, "NpgNodaArray", Npgsql(noda).Select(v => new[] { NpgsqlRange<LocalDate>.Empty, v }));
        await grid.Passed("YearMonthRange", r => r.Month, (r, v) => r.Month = v, "Month", Ranges<YearMonthRange, YearMonth>(months));
        await grid.Passed("YearMonthRangeSet", r => r.Months, (r, v) => r.Months = v, "Months", Ranges<YearMonthRange, YearMonth>(months).Select(v => YearMonthRangeSet.From([v])));
        await grid.Passed("converted to NpgsqlRange<DateTime>", r => r.Moment, (r, v) => r.Moment = v, "Moment", Npgsql(moments).Select(v => new Moment(v)));
        await grid.Passed("converted to NpgsqlRange<DateTime>[]", r => r.MomentArray, (r, v) => r.MomentArray = v, "MomentArray", Npgsql(moments).Select(v => new Moments([NpgsqlRange<DateTime>.Empty, v])));
        await grid.Passed("NpgsqlRange<DateTime> on tsrange", r => r.Stamp, (r, v) => r.Stamp = v, "Stamp", Npgsql(moments));

        await grid.PassedIntoADocument("DateRange", r => r.Doc.Day, (r, v) => r.Doc.Day = v, "Day", r => r.Day, Ranges<DateRange, DateOnly>(days));
        await grid.PassedIntoADocument("DateRangeSet", r => r.Doc.Days, (r, v) => r.Doc.Days = v, "Days", r => r.Days, Ranges<DateRange, DateOnly>(days).Select(v => DateRangeSet.From([v])));
        await grid.PassedIntoADocument("LocalDateRange", r => r.Doc.Noda, (r, v) => r.Doc.Noda = v, "Noda", r => r.Noda, Ranges<LocalDateRange, LocalDate>(noda));
        await grid.PassedIntoADocument("LocalDateRangeSet", r => r.Doc.NodaSet, (r, v) => r.Doc.NodaSet = v, "NodaSet", r => r.NodaSet, Ranges<LocalDateRange, LocalDate>(noda).Select(v => LocalDateRangeSet.From([v])));
        await grid.PassedIntoADocument("YearMonthRange", r => r.Doc.Month, (r, v) => r.Doc.Month = v, "Month", r => r.Month, Ranges<YearMonthRange, YearMonth>(months));
        await grid.PassedIntoADocument("YearMonthRangeSet", r => r.Doc.Months, (r, v) => r.Doc.Months = v, "Months", r => r.Months, Ranges<YearMonthRange, YearMonth>(months).Select(v => YearMonthRangeSet.From([v])));

        var (count, refused, disagreements) = await Configured(connectionString);
        return (grid.Count + count, grid.Refused + refused, [.. grid.Disagreements, .. disagreements]);
    }

    /// <summary>Every pair of bounds over <paramref name="values"/>, each inclusive, exclusive or absent, and the empty range.</summary>
    private static IEnumerable<NpgsqlRange<T>> Npgsql<T>(T[] values)
        where T : struct, IComparable<T>
    {
        yield return NpgsqlRange<T>.Empty;
        (T Value, bool Inclusive, bool Infinite)[] bounds = [(default, false, true), .. values.SelectMany(v => new[] { (v, true, false), (v, false, false) })];
        foreach (var lower in bounds)
        foreach (var upper in bounds)
            if (lower.Infinite || upper.Infinite || lower.Value.CompareTo(upper.Value) < 0 || (lower.Value.CompareTo(upper.Value) == 0 && lower.Inclusive == upper.Inclusive && lower.Inclusive))
                yield return new NpgsqlRange<T>(lower.Value, lower.Inclusive, lower.Infinite, upper.Value, upper.Inclusive, upper.Infinite);
    }

    /// <summary>The same pairs through the library's factories, as distinct values.</summary>
    private static IEnumerable<TRange> Ranges<TRange, T>(T[] values)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => Npgsql(values)
           .Select(r => r.IsEmpty ? TRange.Empty
                      : (r.LowerBoundInfinite, r.UpperBoundInfinite) switch
                        {
                            (true, true)  => TRange.Infinite,
                            (true, false) => TRange.CreateUnboundedStart(r.UpperBound, r.UpperBoundIsInclusive),
                            (false, true) => TRange.CreateUnboundedEnd(r.LowerBound, r.LowerBoundIsInclusive),
                            _             => TRange.CreateFinite(r.LowerBound, r.UpperBound, r.LowerBoundIsInclusive, r.UpperBoundIsInclusive)
                        })
           .Distinct();

    private sealed class Cells<TRow>(string connectionString, string table, Func<IQueryable<Pair<TRow>>, Task<int>> copyDocument)
        where TRow : class, IGridRow
    {
        public int Count { get; private set; }
        public int Refused { get; private set; }
        public List<string> Disagreements { get; } = [];

        /// <summary><c>r.X = the other row's X</c>, the other row written in plain SQL.</summary>
        public async Task Computed<T>(string name, Expression<Func<TRow, T>> property, string column, string storeType)
        {
            foreach (var literal in LiteralsOf(typeof(T)))
            foreach (var text in Stored(literal, storeType))
                await Cell(
                    $"{name} | computed | {text}", property,
                    context => Store(context, Target, $"\"{column}\" = '{text}'::{storeType}"),
                    async context =>
                    {
                        await Store(context, Source, $"\"{column}\" = '{text}'::{storeType}");
                        var other = context.Set<TRow>().Where(o => o.Id == Source).Select(property);
                        await Row(context).ExecuteUpdateAsync(s => s.SetProperty(property, r => other.First()));
                    });
        }

        /// <summary><c>r.Doc.X = the other row's column X</c>, which EF Core hands to <c>to_jsonb</c>.</summary>
        public async Task Serialized<T>(string name, Expression<Func<TRow, T>> property, Expression<Func<TRow, T>> held, string key, string column, string storeType)
        {
            foreach (var literal in LiteralsOf(typeof(T)))
            foreach (var text in Stored(literal, storeType))
                await Cell(
                    $"Doc, {name} | computed | {text}", property,
                    context => Store(context, Target, $"\"Doc\" = jsonb_set(\"Doc\", '{{{key}}}', to_jsonb('{text}'::{storeType}))"),
                    async context =>
                    {
                        await Store(context, Source, $"\"{column}\" = '{text}'::{storeType}");
                        await Pairs(context).ExecuteUpdateAsync(s => s.SetProperty(Through(property, nameof(Pair<TRow>.R)), Through(held, nameof(Pair<TRow>.O))));
                    });
        }

        /// <summary><c>r.Doc.X = o.Doc.X</c> and <c>r.Doc = o.Doc</c>, the other document written in plain SQL.</summary>
        public async Task Copied<T>(string name, Expression<Func<TRow, T>> property, string key, string storeType)
        {
            foreach (var literal in LiteralsOf(typeof(T)))
            foreach (var text in Stored(literal, storeType))
            foreach (var whole in new[] { false, true })
                await Cell(
                    $"Doc, {name} | {(whole ? "the document copied" : "copied")} | {text}", property,
                    context => Store(context, Target, $"\"Doc\" = jsonb_set(\"Doc\", '{{{key}}}', to_jsonb('{text}'::{storeType}))"),
                    async context =>
                    {
                        await Store(context, Source, $"\"Doc\" = jsonb_set(\"Doc\", '{{{key}}}', to_jsonb('{text}'::{storeType}))");
                        var pairs = Pairs(context);
                        if (whole) await copyDocument(pairs);
                        else await pairs.ExecuteUpdateAsync(s => s.SetProperty(Through(property, nameof(Pair<TRow>.R)), Through(property, nameof(Pair<TRow>.O))));
                    });
        }

        /// <summary>A value passed: an entity modified, a parameter, and a constant.</summary>
        public async Task Passed<T>(string name, Expression<Func<TRow, T>> property, Action<TRow, T> set, string column, IEnumerable<T> values)
        {
            foreach (var value in values)
            foreach (var (form, write) in Writes(property, set, value))
                await Cell($"{name} | {form} | {Text(value)}", property, context => Bind(context, property, value, $"\"{column}\" = @p"), write);
        }

        /// <summary>
        /// A value passed into a document. <c>SaveChanges</c> writes the library's own text there, which always loads;
        /// <c>ExecuteUpdate</c> sends the value as the range it is, which PostgreSQL prints.
        /// </summary>
        public async Task PassedIntoADocument<T>(
            string name, Expression<Func<TRow, T>> property, Action<TRow, T> set, string key, Expression<Func<TRow, T>> sentAs, IEnumerable<T> values)
        {
            foreach (var value in values)
            foreach (var (form, write) in Writes(property, set, value))
                await Cell(
                    $"Doc, {name} | {form} | {Text(value)}", property,
                    context => form == "SaveChanges"
                                   ? Task.CompletedTask
                                   : Bind(context, sentAs, value, $"\"Doc\" = jsonb_set(\"Doc\", '{{{key}}}', to_jsonb(@p))"),
                    write,
                    form == "SaveChanges" ? Text(value) : null);
        }

        private IEnumerable<(string, Func<GridContext, Task>)> Writes<T>(Expression<Func<TRow, T>> property, Action<TRow, T> set, T value)
        {
            yield return ("SaveChanges", async context =>
            {
                var row = await Row(context).AsTracking().SingleAsync();
                set(row, value);
                await context.SaveChangesAsync();
            });
            yield return ("a parameter", context => Row(context).ExecuteUpdateAsync(s => s.SetProperty(property, value)));
            // Npgsql can't write a constant of a type converted to its range: its mapping looks for the bounds on that type.
            if (value is not Moment)
                yield return ("a constant", context => Row(context).ExecuteUpdateAsync(s => s.SetProperty(property, r => EF.Constant(value))));
        }

        /// <summary>One cell: <paramref name="past"/> writes past the guards, <paramref name="write"/> as a consumer does.</summary>
        private async Task Cell<T>(string name, Expression<Func<TRow, T>> property, Func<GridContext, Task> past, Func<GridContext, Task> write, string? expected = null)
        {
            Count++;
            var (loads, held) = expected is null ? await Outcome(property, past) : ("loads", expected);
            var (outcome, got) = await Outcome(property, write);
            if (outcome == "refused") Refused++;

            var agrees = loads switch
            {
                "loads"         => outcome == "loads" && got == held,
                "does not load" => outcome == "refused",
                // The server takes no such parameter, as -9998-01-01 sent as a date, or a DateRange[], which Npgsql binds as a
                // multirange (42804). A constant may still be written, and then it loads.
                _               => outcome != "does not load"
            };
            if (!agrees)
                Disagreements.Add($"{name} | {outcome}{(got is null ? "" : " " + got)} | past the guards: {loads}{(held is null ? "" : " " + held)}");
        }

        private async Task<(string, string?)> Outcome<T>(Expression<Func<TRow, T>> property, Func<GridContext, Task> write)
        {
            await using var context = new GridContext(connectionString);
            await using var transaction = await context.Database.BeginTransactionAsync();
            try
            {
                await write(context);
            }
            catch (InvalidOperationException refusal) when (refusal.Message.Contains("on the last date its type holds", StringComparison.Ordinal))
            {
                return ("refused", null);
            }
            catch (PostgresException refusal) when (refusal.SqlState == PostgresErrorCodes.InvalidTextRepresentation && refusal.MessageText.Contains("past the last day", StringComparison.Ordinal))
            {
                return ("refused", null);
            }
            catch (Exception error)
            {
                return ($"{error.GetType().Name}: {(error.InnerException ?? error).Message.Split('\n')[0]}", null);
            }

            try
            {
                // The whole row for a document; the one property for a column, where another column's value is not asked.
                context.ChangeTracker.Clear();
                return ("loads", Text(property.Compile()(await Row(context).AsNoTracking().SingleAsync())));
            }
            catch (Exception)
            {
                return ("does not load", null);
            }
        }

        private static IQueryable<TRow> Row(GridContext context) => context.Set<TRow>().Where(r => r.Id == Target);

        private static IQueryable<Pair<TRow>> Pairs(GridContext context)
            => Row(context).Join(context.Set<TRow>().Where(o => o.Id == Source), r => 1, o => 1, (r, o) => new Pair<TRow> { R = r, O = o });

        private static Expression<Func<Pair<TRow>, T>> Through<T>(Expression<Func<TRow, T>> property, string side)
        {
            var pair = Expression.Parameter(typeof(Pair<TRow>), "x");
            return Expression.Lambda<Func<Pair<TRow>, T>>(ReplacingExpressionVisitor.Replace(property.Parameters[0], Expression.Property(pair, side), property.Body), pair);
        }

        private async Task Store(GridContext context, int id, string assignment)
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
            command.CommandText = $"UPDATE {table} SET {assignment} WHERE \"Id\" = {id}";
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>The value as the parameter its property's mapping binds, outside any statement of EF Core's.</summary>
        private async Task Bind<T>(GridContext context, Expression<Func<TRow, T>> property, T value, string assignment)
        {
            var member  = ((MemberExpression)property.Body).Member.Name;
            var mapping = context.Model.FindEntityType(typeof(TRow))!.FindProperty(member)!.GetRelationalTypeMapping();
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
            command.Parameters.Add(mapping.CreateParameter(command, "p", value));
            command.CommandText = $"UPDATE {table} SET {assignment} WHERE \"Id\" = {Target}";
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>The literal as the store type holds it: alone, and behind another range, which hides it from a test of the outer bounds.</summary>
        private static IEnumerable<string> Stored(string literal, string storeType)
        {
            switch (storeType)
            {
                case "datemultirange":
                    yield return literal == "empty" ? "{}" : $"{{{literal}}}";
                    if (literal.StartsWith("[10000", StringComparison.Ordinal) || literal.StartsWith("[infinity", StringComparison.Ordinal))
                        yield return $"{{[2020-01-01,2020-02-01),{literal}}}";
                    if (literal.EndsWith("BC)", StringComparison.Ordinal) || literal == "[-infinity,-infinity]")
                        yield return $"{{{literal},[2020-01-01,)}}";
                    // A last day sent as infinity beside a range past it.
                    if (literal == "[2026-01-01,10000-01-01)")
                        yield return $"{{{literal},[infinity,infinity]}}";
                    break;
                case "datemultirange[]":
                    yield return $$"""{"{[2020-01-01,)}","{{{(literal == "empty" ? "" : literal)}}}"}""";
                    break;
                case "daterange[]":
                    yield return $$"""{"[2020-01-01,)",NULL,"{{literal}}"}""".Replace("NULL,", "", StringComparison.Ordinal);
                    break;
                default:
                    yield return literal;
                    break;
            }
        }
    }

    private static string Text(object? value)
        => value switch
        {
            null                                              => "null",
            IFormattable formattable                          => formattable.ToString(null, CultureInfo.InvariantCulture),
            IOwn own                                          => Text(own.Held),
            Moment moment                                     => Text(moment.Range),
            Moments moments                                   => Text(moments.Ranges),
            System.Collections.IEnumerable items and not string => "{" + string.Join(",", items.Cast<object?>().Select(Text)) + "}",
            NpgsqlRange<DateOnly> range                       => Bounds(range),
            NpgsqlRange<LocalDate> range                      => Bounds(range),
            NpgsqlRange<DateTime> range                       => Bounds(range),
            _                                                 => value.ToString()!
        };

    private static string Bounds<T>(NpgsqlRange<T> range)
        => range.IsEmpty ? "empty" : string.Create(
               CultureInfo.InvariantCulture,
               $"{(range.LowerBoundIsInclusive ? '[' : '(')}{(range.LowerBoundInfinite ? "" : Bound(range.LowerBound))},{(range.UpperBoundInfinite ? "" : Bound(range.UpperBound))}{(range.UpperBoundIsInclusive ? ']' : ')')}");

    private static string Bound(object? value)
        => value is DateTime moment ? moment.ToString("O", CultureInfo.InvariantCulture) : ((IFormattable)value!).ToString(value is DateOnly ? "O" : "uuuu-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A type of the consumer's own, stored as Npgsql's range of <see cref="DateTime"/> in a <c>daterange</c> column.</summary>
    public sealed record Moment(NpgsqlRange<DateTime> Range);

    public sealed record Moments(NpgsqlRange<DateTime>[] Ranges);

    public interface IGridRow
    {
        int Id { get; }
    }

    public sealed class Pair<TRow>
    {
        public required TRow R { get; set; }
        public required TRow O { get; set; }
    }

    public sealed class GridRow : IGridRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
        public DateRange[] DayArray { get; set; } = [];
        public NpgsqlRange<DateOnly> Npg { get; set; } = NpgsqlRange<DateOnly>.Empty;
        public NpgsqlRange<DateOnly>[] NpgSet { get; set; } = [];
        public NpgsqlRange<DateOnly>[] NpgArray { get; set; } = [];
        public LocalDateRange Noda { get; set; } = LocalDateRange.Empty;
        public LocalDateRangeSet NodaSet { get; set; } = LocalDateRangeSet.Empty;
        public NpgsqlRange<LocalDate> NpgNoda { get; set; } = NpgsqlRange<LocalDate>.Empty;
        public NpgsqlRange<LocalDate>[] NpgNodaArray { get; set; } = [];
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public YearMonthRangeSet Months { get; set; } = YearMonthRangeSet.Empty;
        public Moment Moment { get; set; } = new(NpgsqlRange<DateTime>.Empty);
        public Moments MomentArray { get; set; } = new([]);
        public NpgsqlRange<DateTime> Stamp { get; set; } = NpgsqlRange<DateTime>.Empty;
        public GridDocument Doc { get; set; } = new();
    }

    public sealed class GridDocument
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
        public LocalDateRange Noda { get; set; } = LocalDateRange.Empty;
        public LocalDateRangeSet NodaSet { get; set; } = LocalDateRangeSet.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public YearMonthRangeSet Months { get; set; } = YearMonthRangeSet.Empty;
        public DateRange[] DayArray { get; set; } = [];
    }

    private sealed class GridContext(string connectionString) : DbContext
    {
        public static async Task Create(string connectionString)
        {
            await using var context = new GridContext(connectionString);
            // Seeded in SQL: EF Core binds an empty DateRange[] as a datemultirange, which a daterange[] column refuses.
            await context.Database.ExecuteSqlRawAsync(
                """
                DROP TABLE IF EXISTS unloadable_grid;
                CREATE TABLE unloadable_grid ("Id" integer PRIMARY KEY, "Day" daterange NOT NULL, "Days" datemultirange NOT NULL, "DayArray" daterange[] NOT NULL,
                    "Npg" daterange NOT NULL, "NpgSet" datemultirange NOT NULL, "NpgArray" daterange[] NOT NULL,
                    "Noda" daterange NOT NULL, "NodaSet" datemultirange NOT NULL, "NpgNoda" daterange NOT NULL, "NpgNodaArray" daterange[] NOT NULL,
                    "Month" daterange NOT NULL, "Months" datemultirange NOT NULL, "Moment" daterange NOT NULL, "MomentArray" daterange[] NOT NULL, "Stamp" tsrange NOT NULL, "Doc" jsonb NOT NULL);
                INSERT INTO unloadable_grid
                SELECT i, 'empty', '{{}}', '{{}}', 'empty', '{{}}', '{{}}', 'empty', '{{}}', 'empty', '{{}}', 'empty', '{{}}', 'empty', '{{}}', 'empty',
                       '{{"Day": "empty", "Days": "{{}}", "Noda": "empty", "NodaSet": "{{}}", "Month": "empty", "Months": "{{}}", "DayArray": []}}'
                FROM generate_series(1, 2) AS i;
                """);
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            MapConfigured(modelBuilder);
            modelBuilder.Entity<GridRow>(row =>
            {
                row.ToTable("unloadable_grid");
                row.Property(r => r.Id).ValueGeneratedNever();
                foreach (var (name, storeType) in new[]
                         {
                             ("DayArray", "daterange[]"), ("Npg", "daterange"), ("NpgSet", "datemultirange"), ("NpgArray", "daterange[]"),
                             ("NpgNoda", "daterange"), ("NpgNodaArray", "daterange[]"), ("Stamp", "tsrange")
                         })
                    row.Property(name).HasColumnType(storeType);
                row.Property(r => r.Moment).HasConversion(v => v.Range, v => new Moment(v)).HasColumnType("daterange");
                row.Property(r => r.MomentArray).HasConversion(v => v.Ranges, v => new Moments(v)).HasColumnType("daterange[]");
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
        }
    }
}
