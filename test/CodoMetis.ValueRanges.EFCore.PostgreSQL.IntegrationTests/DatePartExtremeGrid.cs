using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The grid of #940: a part of a temporal value a query reads where the value may be stored as <c>-infinity</c> or
/// <c>infinity</c>, at both extremes and away from them, asked in PostgreSQL and compared with memory over the loaded row.
/// Linked into the infinity-disabled project, where the same grid must answer as memory does with no infinity stored.
/// </summary>
/// <remarks>
/// <para>
/// <b>The sites</b> are every place a query reads a temporal value out of a type of this library: <c>LowerBound()</c>,
/// <c>UpperBound()</c> and <c>Clamp</c> of a range, <c>LowerBound()</c> and <c>UpperBound()</c> of its range set, an
/// element of a value set (<c>Values.Count(e =&gt; …)</c>, <c>Values.Any(e =&gt; …)</c>), and a value of a discrete range's
/// <c>Values()</c>. <b>The parts</b> are every public instance property of the element type, discovered, and the
/// arithmetic Npgsql translates on it, one step each way. A part EF Core does not translate on a column is listed as
/// untranslated and compared with nothing: the cell is the database's own.
/// </para>
/// <para>
/// <b>The rows</b> hold the first value of the element type and the one after it, the last and the one before it, and a
/// value in 2026. A question is the part compared with memory's answer, as a parameter, in a filter, which can't fall
/// back to the client as a final projection could. A part memory throws for (the day after the last) is counted apart.
/// </para>
/// </remarks>
internal static class DatePartExtremeGrid
{
    /// <summary>Whether Npgsql maps the extremes to infinity in this process.</summary>
    public static bool InfinityConversions =>
        !(AppContext.TryGetSwitch("Npgsql.DisableDateTimeInfinityConversions", out var disabled) && disabled);

    /// <summary>One temporal element type: its range, range set and value set, its extremes, and a value away from them.</summary>
    internal sealed record Temporal(
        Type                 Element,
        Type                 Range,
        Type                 RangeSet,
        Type                 Set,
        object               Min,
        object               Max,
        object               Mid,
        Func<object, object> Next,
        Func<object, object> Previous,
        bool                 ListsFromMin,
        IReadOnlyList<Part>  Arithmetic)
    {
        /// <summary>
        /// The value a row holds beside the first value: the one after it, or for NodaTime, whose first value is below
        /// PostgreSQL's (-9998 against 4713 BC), the first day of year 1.
        /// </summary>
        public object AfterMin => Mid switch
        {
            LocalDate     => new LocalDate(1, 1, 1),
            LocalDateTime => new LocalDateTime(1, 1, 1, 0, 0),
            Instant       => Instant.FromUtc(1, 1, 1, 0, 0),
            _             => Next(Min)
        };
    }

    /// <summary>A part read from an element: a lambda from the element type.</summary>
    internal sealed record Part(string Name, LambdaExpression Body);

    private static Part P<T, TResult>(string name, Expression<Func<T, TResult>> body) => new(name, body);

    /// <summary>A part whose argument the lambda captures, which EF Core sends as a parameter.</summary>
    private static Part Q<T, TResult>(string name, int n, Func<int, Expression<Func<T, TResult>>> body) => new(name, body(n));

    /// <summary>A part with two captured arguments.</summary>
    private static Part Q2<T, TResult>(string name, int a, int b, Func<int, int, Expression<Func<T, TResult>>> body) => new(name, body(a, b));

    /// <summary>
    /// The shifts asked of each BCL type (#940 review): 0, ±1, ±2, a chain that returns to where it started, one that passes
    /// the extreme and comes back, and a part read after a step, each with constant and with parameter arguments.
    /// </summary>
    private static Part[] Shifts<T>(string unit, Func<int, Expression<Func<T, T>>> step, Func<int, int, Expression<Func<T, T>>> chain, Func<int, Expression<Func<T, int>>> read)
        =>
        [
            P($"{unit}(0)", Const(step(0))), Q($"{unit}(@n = 0)", 0, step),
            P($"{unit}(2)", Const(step(2))), Q($"{unit}(@n = 2)", 2, step),
            P($"{unit}(-2)", Const(step(-2))), Q($"{unit}(@n = -2)", -2, step),
            P($"{unit}(1).{unit}(-1)", Const(chain(1, -1))), Q2($"{unit}(@a = 1).{unit}(@b = -1)", 1, -1, chain),
            P($"{unit}(-1).{unit}(1)", Const(chain(-1, 1))), Q2($"{unit}(@a = -1).{unit}(@b = 1)", -1, 1, chain),
            P($"{unit}(1).part", Const(read(1))), Q($"{unit}(@n = 1).part", 1, read),
            P($"{unit}(-1).part", Const(read(-1))), Q($"{unit}(@n = -1).part", -1, read),
        ];

    /// <summary><paramref name="lambda"/> with its captured arguments written as constants, as a literal in the source is.</summary>
    private static Expression<TDelegate> Const<TDelegate>(Expression<TDelegate> lambda) => (Expression<TDelegate>)new Constants().Visit(lambda)!;

    private sealed class Constants : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
            => node.Expression is ConstantExpression { Value: { } closure } && node.Member is FieldInfo field
                   ? Expression.Constant(field.GetValue(closure), node.Type)
                   : base.VisitMember(node);
    }

    /// <summary>
    /// The element types whose extremes Npgsql writes as <c>-infinity</c> / <c>infinity</c>, with the arithmetic Npgsql
    /// translates on each (<c>NpgsqlDateTimeMethodTranslator</c>, <c>NpgsqlNodaTimeMethodCallTranslator</c>).
    /// </summary>
    internal static readonly Temporal[] Types =
    [
        new(typeof(DateOnly), typeof(DateRange), typeof(DateRangeSet), typeof(DateSet),
            DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(2026, 3, 15),
            v => ((DateOnly)v).AddDays(1), v => ((DateOnly)v).AddDays(-1), ListsFromMin: true,
            [
                P<DateOnly, DateOnly>("AddDays(1)", d => d.AddDays(1)),
                P<DateOnly, DateOnly>("AddDays(-1)", d => d.AddDays(-1)),
                P<DateOnly, DateOnly>("AddMonths(1)", d => d.AddMonths(1)),
                P<DateOnly, DateOnly>("AddMonths(-1)", d => d.AddMonths(-1)),
                P<DateOnly, DateOnly>("AddYears(1)", d => d.AddYears(1)),
                P<DateOnly, DateOnly>("AddYears(-1)", d => d.AddYears(-1)),
                P<DateOnly, DateTime>("ToDateTime(00:00)", d => d.ToDateTime(TimeOnly.MinValue)),
                Q<DateOnly, DateOnly>("AddDays(@n = 1)", 1, n => d => d.AddDays(n)),
                Q<DateOnly, DateOnly>("AddDays(@n = -1)", -1, n => d => d.AddDays(n)),
                Q<DateOnly, int>("AddDays(@n = -1).Day", -1, n => d => d.AddDays(n).Day),
                .. Shifts<DateOnly>("AddDays", n => d => d.AddDays(n), (a, b) => d => d.AddDays(a).AddDays(b), n => d => d.AddDays(n).Day),
            ]),
        new(typeof(DateTime), typeof(DateTimeRange), typeof(DateTimeRangeSet), typeof(DateTimeSet),
            DateTime.MinValue, DateTime.MaxValue, new DateTime(2026, 3, 15, 10, 30, 15, 123).AddTicks(4560),
            v => ((DateTime)v).AddDays(1), v => ((DateTime)v).AddDays(-1), ListsFromMin: true,
            [
                P<DateTime, DateTime>("AddDays(1)", d => d.AddDays(1)),
                P<DateTime, DateTime>("AddDays(-1)", d => d.AddDays(-1)),
                P<DateTime, DateTime>("AddHours(1)", d => d.AddHours(1)),
                P<DateTime, DateTime>("AddHours(-1)", d => d.AddHours(-1)),
                P<DateTime, DateTime>("AddMonths(-1)", d => d.AddMonths(-1)),
                P<DateTime, DateTime>("AddYears(1)", d => d.AddYears(1)),
                Q<DateTime, DateTime>("AddHours(@n = 1)", 1, n => d => d.AddHours(n)),
                Q<DateTime, DateTime>("AddHours(@n = -1)", -1, n => d => d.AddHours(n)),
                .. Shifts<DateTime>("AddHours", n => d => d.AddHours(n), (a, b) => d => d.AddHours(a).AddHours(b), n => d => d.AddHours(n).Hour),
                Q<DateTime, DateTime>("AddDays(@n = 0)", 0, n => d => d.AddDays(n)),
            ]),
        new(typeof(DateTimeOffset), typeof(DateTimeOffsetRange), typeof(DateTimeOffsetRangeSet), typeof(DateTimeOffsetSet),
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, new DateTimeOffset(2026, 3, 15, 10, 30, 15, 123, TimeSpan.Zero).AddTicks(4560),
            v => ((DateTimeOffset)v).AddDays(1), v => ((DateTimeOffset)v).AddDays(-1), ListsFromMin: true,
            [
                P<DateTimeOffset, DateTimeOffset>("AddDays(1)", d => d.AddDays(1)),
                P<DateTimeOffset, DateTimeOffset>("AddDays(-1)", d => d.AddDays(-1)),
                P<DateTimeOffset, DateTimeOffset>("AddHours(-1)", d => d.AddHours(-1)),
                Q<DateTimeOffset, DateTimeOffset>("AddHours(@n = -1)", -1, n => d => d.AddHours(n)),
                .. Shifts<DateTimeOffset>("AddHours", n => d => d.AddHours(n), (a, b) => d => d.AddHours(a).AddHours(b), n => d => d.AddHours(n).Hour),
                Q<DateTimeOffset, DateTimeOffset>("AddDays(@n = 0)", 0, n => d => d.AddDays(n)),
            ]),
        new(typeof(LocalDate), typeof(LocalDateRange), typeof(LocalDateRangeSet), typeof(LocalDateSet),
            LocalDate.MinIsoValue, LocalDate.MaxIsoValue, new LocalDate(2026, 3, 15),
            v => ((LocalDate)v).PlusDays(1), v => ((LocalDate)v).PlusDays(-1), ListsFromMin: false,
            [
                P<LocalDate, LocalDate>("PlusDays(1)", d => d.PlusDays(1)),
                P<LocalDate, LocalDate>("PlusDays(-1)", d => d.PlusDays(-1)),
                P<LocalDate, LocalDate>("PlusMonths(-1)", d => d.PlusMonths(-1)),
                P<LocalDate, LocalDate>("PlusYears(1)", d => d.PlusYears(1)),
                P<LocalDate, LocalDateTime>("AtMidnight()", d => d.AtMidnight()),
                Q<LocalDate, LocalDate>("PlusDays(@n = -1)", -1, n => d => d.PlusDays(n)),
                Q<LocalDate, LocalDate>("PlusDays(@n = 1)", 1, n => d => d.PlusDays(n)),
            ]),
        new(typeof(LocalDateTime), typeof(LocalDateTimeRange), typeof(LocalDateTimeRangeSet), typeof(LocalDateTimeSet),
            LocalDateTime.MinIsoValue, LocalDateTime.MaxIsoValue, new LocalDateTime(2026, 3, 15, 10, 30, 15, 123).PlusTicks(4560),
            v => ((LocalDateTime)v).PlusDays(1), v => ((LocalDateTime)v).PlusDays(-1), ListsFromMin: true,
            [
                P<LocalDateTime, LocalDateTime>("PlusDays(1)", d => d.PlusDays(1)),
                P<LocalDateTime, LocalDateTime>("PlusDays(-1)", d => d.PlusDays(-1)),
                P<LocalDateTime, LocalDateTime>("PlusHours(-1)", d => d.PlusHours(-1)),
                Q<LocalDateTime, LocalDateTime>("PlusHours(@n = -1)", -1, n => d => d.PlusHours(n)),
                Q<LocalDateTime, LocalDateTime>("PlusHours(@n = 1)", 1, n => d => d.PlusHours(n)),
            ]),
        new(typeof(Instant), typeof(InstantRange), typeof(InstantRangeSet), typeof(InstantSet),
            Instant.MinValue, Instant.MaxValue, Instant.FromUtc(2026, 3, 15, 10, 30, 15).PlusTicks(1234560),
            v => ((Instant)v).Plus(Duration.FromDays(1)), v => ((Instant)v).Minus(Duration.FromDays(1)), ListsFromMin: true,
            [
                P<Instant, Instant>("Plus(1 day)", d => d.Plus(Duration.FromDays(1))),
                P<Instant, Instant>("Minus(1 day)", d => d.Minus(Duration.FromDays(1))),
                Q<Instant, Instant>("Plus(@n hours = 1)", 1, n => d => d.Plus(Duration.FromHours(n))),
                Q<Instant, Instant>("Plus(@n hours = -1)", -1, n => d => d.Plus(Duration.FromHours(n))),
                P<Instant, int>("InUtc().Year", d => d.InUtc().Year),
                P<Instant, int>("InUtc().Month", d => d.InUtc().Month),
                P<Instant, int>("InUtc().Day", d => d.InUtc().Day),
                P<Instant, int>("InUtc().Hour", d => d.InUtc().Hour),
                P<Instant, LocalDateTime>("InUtc().LocalDateTime", d => d.InUtc().LocalDateTime),
                P<Instant, LocalDate>("InUtc().Date", d => d.InUtc().Date),
                P<Instant, DateTime>("ToDateTimeUtc()", d => d.ToDateTimeUtc()),
            ]),
    ];

    /// <summary>The properties of the element type, discovered, then its arithmetic.</summary>
    internal static IReadOnlyList<Part> Parts(Temporal type)
    {
        var element = Expression.Parameter(type.Element, "e");
        return
        [
            .. type.Element.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                   .Where(p => p.GetIndexParameters().Length == 0)
                   // Memory reads the machine's time zone, the server its session's: they agree on no value.
                   .Where(p => !(type.Element == typeof(DateTimeOffset) && p.Name == nameof(DateTimeOffset.LocalDateTime)))
                   .OrderBy(p => p.Name, StringComparer.Ordinal)
                   .Select(p => new Part(p.Name, Expression.Lambda(Expression.Property(element, p), element))),
            .. type.Arithmetic
        ];
    }

    /// <summary>What one run found.</summary>
    internal sealed class Outcome
    {
        public readonly ConcurrentBag<string> Failures      = [];
        public readonly ConcurrentBag<string> Untranslated  = [];
        public readonly ConcurrentBag<string> MemoryThrows  = [];
        public readonly ConcurrentBag<string> NotWritten    = [];

        /// <summary>The same parts read from a plain column of the element type: Npgsql's own answers, for comparison.</summary>
        public readonly ConcurrentBag<string> Column        = [];
        public int Asked;

        /// <summary>The control questions whose SQL was compared with Npgsql's own.</summary>
        public int ControlAsked;

        /// <summary>The questions memory throws for, asked for the answer the guide documents.</summary>
        public int Documented;

        /// <summary>Writes what was not asked or not compared, and the control, to the test's output.</summary>
        public void Write(TestContext output)
        {
            output.WriteLine($"asked {Asked}, {Documented} of them where memory throws (the statement fails, or a conversion gives the extreme)");
            output.WriteLine($"untranslated: {string.Join(", ", Untranslated.Distinct().Order(StringComparer.Ordinal))}");
            output.WriteLine($"memory throws: {string.Join("; ", MemoryThrows.Order(StringComparer.Ordinal))}");
            output.WriteLine($"rows not written: {string.Join("; ", NotWritten.Order(StringComparer.Ordinal))}");
            output.WriteLine("plain column (Npgsql's own answers):\n" + string.Join('\n', Column.Order(StringComparer.Ordinal)));
        }
    }

    /// <summary>Runs every site of every type against <paramref name="connectionString"/>'s server, in a database of its own.</summary>
    public static async Task<Outcome> Run(string connectionString, string database)
    {
        await GridDbContext.EnsureDatabase(connectionString, database);
        var outcome = new Outcome();

        await Parallel.ForEachAsync(Types, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var context = new Context(connectionString, database, outcome, type, Parts(type));
            await Column(context with { Outcome = new Outcome() }, outcome);
            await Ranges(context);
            await RangeSets(context);
            await Sets(context);
            if (type.Range.GetMethod("Values", Type.EmptyTypes) is not null) await Series(context);
        });

        return outcome;
    }

    private sealed record Context(string ConnectionString, string Database, Outcome Outcome, Temporal Type, IReadOnlyList<Part> Parts)
    {
        public GridDbContext Open() => new(ConnectionString, Database);
    }

    // ---- rows ----------------------------------------------------------------------------------------------------

    /// <summary>The three pairs every row is made of: at the first value, at the last, and away from both.</summary>
    private static (int Id, object From, object To)[] Pairs(Temporal type) =>
    [
        (1, type.Min, type.AfterMin),
        (2, type.Previous(type.Max), type.Max),
        (3, type.Mid, type.Next(type.Mid))
    ];

    private static object Range(Temporal type, object from, object to)
        => type.Range.GetMethod("CreateFinite", [type.Element, type.Element, typeof(bool), typeof(bool)])!.Invoke(null, [from, to, true, true])!;

    private static object From(Type owner, Type element, System.Collections.IList values)
    {
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        foreach (var value in values) list.Add(value);
        return owner.GetMethod("From", [typeof(IEnumerable<>).MakeGenericType(element)])!.Invoke(null, [list])!;
    }

    /// <summary>Writes each row in a statement of its own and loads the rows that were written, by id.</summary>
    private static async Task<List<(int Id, object Value)>> Write(Context context, Type owner, IEnumerable<(int Id, object Value)> rows)
    {
        var rowType = typeof(GridRow<>).MakeGenericType(owner);
        foreach (var (id, value) in rows)
        {
            await using var write = context.Open();
            var row = Activator.CreateInstance(rowType)!;
            rowType.GetProperty(nameof(GridRow<object>.Id))!.SetValue(row, id);
            rowType.GetProperty(nameof(GridRow<object>.Value))!.SetValue(row, value);
            write.Add(row);
            try
            {
                await write.SaveChangesAsync();
            }
            catch (Exception exception)
            {
                context.Outcome.NotWritten.Add($"{owner.Name} row {id} ({value}): {(exception.InnerException ?? exception).Message.Split('\n')[0]}");
            }
        }

        var load = typeof(DatePartExtremeGrid).GetMethod(nameof(Load), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(owner);
        return await (Task<List<(int, object)>>)load.Invoke(null, [context])!;
    }

    private static async Task<List<(int, object)>> Load<TOwner>(Context context) 
    {
        await using var read = context.Open();
        var rows = await read.Set<GridRow<TOwner>>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        return [.. rows.Select(r => (r.Id, (object)r.Value!))];
    }

    // ---- sites ---------------------------------------------------------------------------------------------------

    private static readonly MethodInfo LowerBoundOfRange = RangeExtension(nameof(RangeExtensions.LowerBound));
    private static readonly MethodInfo UpperBoundOfRange = RangeExtension(nameof(RangeExtensions.UpperBound));
    private static readonly MethodInfo ClampOfRange      = RangeExtension(nameof(RangeExtensions.Clamp));

    private static MethodInfo RangeExtension(string name)
        => typeof(RangeExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
                                  .Single(m => m.Name == name && m.GetParameters() is [var range, ..]
                                            && range.ParameterType.IsGenericType
                                            && range.ParameterType.GetGenericTypeDefinition() == typeof(IRange<>));

    /// <summary>A plain column of the element type, which no part of this library reads: the control.</summary>
    private static async Task Column(Context context, Outcome outcome)
    {
        var type  = context.Type;
        var rows  = await Write(context, type.Element, Pairs(type).SelectMany(p => new[] { (p.Id * 2 - 1, p.From), (p.Id * 2, p.To) }));
        await Site(context, type.Element, rows, $"column {type.Element.Name}", value => value, async (predicate, label) =>
        {
            // The plugin leaves a plain column to Npgsql: each question translates as it does with no plugin at all.
            var sql = typeof(DatePartExtremeGrid).GetMethod(nameof(ControlSql), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type.Element);
            string Translate(DbContext db)
            {
                try { return (string)sql.Invoke(null, [db, predicate])!; }
                catch (TargetInvocationException exception) { return "throws " + exception.InnerException!.GetType().Name; }
            }

            await using var with    = context.Open();
            await using var without = new PlainGridDbContext(context.ConnectionString, context.Database);
            var (plugin, npgsql) = (Translate(with), Translate(without));
            Interlocked.Increment(ref outcome.ControlAsked);
            if (plugin != npgsql) outcome.Failures.Add($"{label}: the control's SQL differs from Npgsql's own:\n{plugin}\n-- without the plugin --\n{npgsql}");
        });
        foreach (var line in context.Outcome.Failures) outcome.Column.Add(line);
        foreach (var line in context.Outcome.NotWritten) outcome.NotWritten.Add(line);
    }

    /// <summary>A bound or <c>Clamp</c> of a range, and a bound of a range set.</summary>
    private static async Task Ranges(Context context)
    {
        var type = context.Type;
        var rows = await Write(context, type.Range, Pairs(type).Select(p => (p.Id, Range(type, p.From, p.To))));

        foreach (var (name, method, argument) in new (string, MethodInfo, object?)[]
                 {
                     ("LowerBound()", LowerBoundOfRange, null),
                     ("UpperBound()", UpperBoundOfRange, null),
                     ($"Clamp(min)", ClampOfRange, type.Min),
                     ($"Clamp(max)", ClampOfRange, type.Max)
                 })
        {
            // With the conversions off, NodaTime's first value is sent as -9998, below PostgreSQL's 4713 BC, which the
            // server refuses (22008): the domain width, not a part (docs/architecture.md#domain-width-and-the-boundary).
            if (!InfinityConversions && argument is not null && argument.Equals(type.Min) && type.Min is not (DateOnly or DateTime or DateTimeOffset))
                continue;

            var generic = method.MakeGenericMethod(type.Element);
            await Site(context, type.Range, rows, $"{type.Range.Name}.{name}", value =>
            {
                Expression[] arguments = argument is null ? [value] : [value, Expression.Constant(argument, type.Element)];
                return Expression.Property(Expression.Call(generic, arguments), nameof(Nullable<int>.Value));
            });
        }
    }

    private static async Task RangeSets(Context context)
    {
        var type  = context.Type;
        var rows  = await Write(context, type.RangeSet, Pairs(type).Select(p => (p.Id, From(type.RangeSet, type.Range, new[] { Range(type, p.From, p.To) }))));

        foreach (var name in new[] { "LowerBound", "UpperBound" })
        {
            var method = type.RangeSet.GetMethod(name, Type.EmptyTypes)!;
            await Site(context, type.RangeSet, rows, $"{type.RangeSet.Name}.{name}()",
                value => Expression.Property(Expression.Call(value, method), nameof(Nullable<int>.Value)));
        }
    }

    /// <summary>
    /// Asks every part of the value <paramref name="site"/> reads from each row's value, in a filter:
    /// <c>part(site(r.Value)) == memory</c> must keep the row.
    /// </summary>
    private static async Task Site(
        Context context, Type owner, List<(int Id, object Value)> rows, string label, Func<Expression, Expression> site,
        Func<LambdaExpression, string, Task>? control = null)
    {
        var type  = context.Type;
        var row   = Expression.Parameter(typeof(GridRow<>).MakeGenericType(owner), "r");
        var value = Expression.Property(row, nameof(GridRow<object>.Value));

        foreach (var (id, loaded) in rows)
        {
            var element = Expression.Lambda(site(Expression.Constant(loaded, owner)), []).Compile().DynamicInvoke()!;

            foreach (var part in context.Parts)
            {
                var body = Inline(part, site(value));
                if (!Memory(part, element, out var answer, out var documented))
                {
                    // Memory throws: a step leaves the type's domain. The statement fails too, in a filter and a projection.
                    var where = Expression.Equal(Expression.Property(row, nameof(GridRow<object>.Id)), Expression.Constant(id));
                    if (Equal(body, body.Type.IsValueType ? Activator.CreateInstance(body.Type) : null) is not { } any) continue;
                    await Fails(context, owner, Expression.Lambda(Expression.AndAlso(where, any), row), $"{label}.{part.Name}, row {id} ({loaded}), filtered");
                    await Fails(context, owner, Expression.Lambda(Expression.Convert(body, typeof(object)), row), $"{label}.{part.Name}, row {id} ({loaded}), projected", id);
                    continue;
                }

                if (Equal(body, answer) is not { } equal) continue;

                var predicate = Expression.Lambda(
                    Expression.AndAlso(Expression.Equal(Expression.Property(row, nameof(GridRow<object>.Id)), Expression.Constant(id)), equal), row);
                if (control is not null) await control(predicate, $"{label}.{part.Name}, row {id}");
                Interlocked.Increment(ref context.Outcome.Asked);
                if (documented) Interlocked.Increment(ref context.Outcome.Documented);
                // A part that does not translate runs in memory in a final Select, where memory's own answer is the right one.
                if (!await Ask(context, owner, predicate, $"{label}.{part.Name}, row {id} ({loaded}): {(documented ? "documented" : "memory")} {Show(answer)}",
                               Expression.Lambda(Expression.Convert(body, typeof(object)), row)))
                    continue;
                // Npgsql reads DateTimeOffset.DateTime and UtcDateTime (AT TIME ZONE) as NodaTime's LocalDateTime when NodaTime
                // is on, and a final Select of either throws on a plain column too: Npgsql's own, not this library's.
                if (type.Element == typeof(DateTimeOffset) && part.Name is nameof(DateTimeOffset.DateTime) or nameof(DateTimeOffset.UtcDateTime))
                    continue;
                // Npgsql translates Instant.ToDateTimeUtc() as the instant itself, typed Instant, which a final Select cannot
                // read as a DateTime ("No coercion operator"): on a plain column too, Npgsql's own.
                if (type.Element == typeof(Instant) && part.Name == "ToDateTimeUtc()")
                    continue;
                Interlocked.Increment(ref context.Outcome.Asked);
                await Projected(context, owner, id, Expression.Lambda(body, row), answer,
                                $"{label}.{part.Name}, row {id} ({loaded}), projected: {(documented ? "documented" : "memory")} {Show(answer)}");
            }
        }
    }

    // ---- elements ------------------------------------------------------------------------------------------------

    /// <summary>An element of a value set: <c>Values.Count(e =&gt; part(e) == answer)</c> is memory's count, and <c>Any</c> keeps the row.</summary>
    private static async Task Sets(Context context)
    {
        var type = context.Type;
        var rows = await Write(context, type.Set, Pairs(type).Select(p => (p.Id, From(type.Set, type.Element, new[] { p.From, p.To }))));

        await Elements(context, type.Set, rows, $"{type.Set.Name}.Values",
            value => Expression.Convert(Expression.Property(value, nameof(IValueSet<int>.Values)), typeof(IEnumerable<>).MakeGenericType(type.Element)),
            loaded => ((System.Collections.IEnumerable)loaded.GetType().GetProperty(nameof(IValueSet<int>.Values))!.GetValue(loaded)!).Cast<object>());
    }

    /// <summary>A value of a discrete range's <c>Values()</c>, over five days at each end and away from both.</summary>
    private static async Task Series(Context context)
    {
        var type   = context.Type;
        var values = type.Range.GetMethod("Values", Type.EmptyTypes)!;
        object Step(object from, int days) => Enumerable.Range(0, days).Aggregate(from, (v, _) => type.Next(v));
        object Back(object to, int days)   => Enumerable.Range(0, days).Aggregate(to, (v, _) => type.Previous(v));

        var pairs = new List<(int, object)> { (12, Range(type, Back(type.Max, 4), type.Max)), (13, Range(type, type.Mid, Step(type.Mid, 4))) };
        if (type.ListsFromMin) pairs.Insert(0, (11, Range(type, type.Min, Step(type.Min, 4))));

        // The ranges are written to the range table, beside the rows of Ranges.
        var rows = (await Write(context, type.Range, pairs)).Where(r => r.Id >= 11).ToList();

        await Elements(context, type.Range, rows, $"{type.Range.Name}.Values()",
            value => Expression.Call(value, values),
            loaded => ((System.Collections.IEnumerable)values.Invoke(loaded, [])!).Cast<object>());
    }

    private static async Task Elements(
        Context context, Type owner, List<(int Id, object Value)> rows, string label,
        Func<Expression, Expression> elementsOf, Func<object, IEnumerable<object>> loadedElements)
    {
        var type    = context.Type;
        var row     = Expression.Parameter(typeof(GridRow<>).MakeGenericType(owner), "r");
        var source  = elementsOf(Expression.Property(row, nameof(GridRow<object>.Value)));
        var element = Expression.Parameter(type.Element, "e");
        var count   = Sequence("Count").MakeGenericMethod(type.Element);
        var any     = Sequence("Any").MakeGenericMethod(type.Element);

        var failing = new HashSet<(int, string)>();
        foreach (var (id, loaded) in rows)
        {
            var elements = loadedElements(loaded).ToList();
            foreach (var probe in elements)
            {
                foreach (var part in context.Parts)
                {
                    // Memory's question throws when the part throws for any element (DateOnly.MinValue.AddDays(-1)): the
                    // statement fails too. Asked once per row and part.
                    if (elements.Any(e => !Memory(part, e, out _)))
                    {
                        if (!failing.Add((id, part.Name))) continue;
                        if (Equal(Inline(part, element), Inline(part, element).Type.IsValueType ? Activator.CreateInstance(Inline(part, element).Type) : null) is not { } anyEqual) continue;
                        var throwing = Expression.Call(count, source, Expression.Lambda(anyEqual, element));
                        var rowWhere = Expression.Equal(Expression.Property(row, nameof(GridRow<object>.Id)), Expression.Constant(id));
                        await Fails(context, owner, Expression.Lambda(Expression.AndAlso(rowWhere, Expression.GreaterThanOrEqual(throwing, Expression.Constant(0))), row),
                                    $"{label}.Count(e => e.{part.Name} …), row {id} ({loaded}), filtered");
                        await Fails(context, owner, Expression.Lambda(Expression.Convert(throwing, typeof(object)), row),
                                    $"{label}.Count(e => e.{part.Name} …), row {id} ({loaded}), projected", id);
                        continue;
                    }

                    if (!Memory(part, probe, out var answer))
                    {
                        context.Outcome.MemoryThrows.Add($"{label}.{part.Name}, element {probe} of row {id}");
                        continue;
                    }

                    var documented = elements.Any(e => Memory(part, e, out _, out var d) && d);
                    if (documented) Interlocked.Increment(ref context.Outcome.Documented);

                    if (Equal(Inline(part, element), answer) is not { } equal) continue;
                    var question = Expression.Lambda(equal, element);
                    var expected = elements.Count(e => Memory(part, e, out var other) && Equals(Stored(other), Stored(answer)));
                    var where    = Expression.Equal(Expression.Property(row, nameof(GridRow<object>.Id)), Expression.Constant(id));

                    var counted = Expression.Call(count, source, question);
                    Interlocked.Increment(ref context.Outcome.Asked);
                    if (!await Ask(context, owner, Expression.Lambda(Expression.AndAlso(where, Expression.Equal(counted, Expression.Constant(expected))), row),
                              $"{label}.Count(e => e.{part.Name} == {Show(answer)}), row {id} ({loaded}): memory {expected}",
                              Expression.Lambda(Expression.Convert(counted, typeof(object)), row)))
                        continue;

                    Interlocked.Increment(ref context.Outcome.Asked);
                    await Projected(context, owner, id, Expression.Lambda(counted, row), expected,
                                    $"{label}.Count(e => e.{part.Name} == {Show(answer)}), row {id} ({loaded}), projected: memory {expected}");

                    Interlocked.Increment(ref context.Outcome.Asked);
                    await Ask(context, owner, Expression.Lambda(Expression.AndAlso(where, Expression.Call(any, source, question)), row),
                              $"{label}.Any(e => e.{part.Name} == {Show(answer)}), row {id} ({loaded}): memory keeps the row", null);
                }
            }
        }
    }

    private static MethodInfo Sequence(string name)
        => typeof(System.Linq.Enumerable).GetMethods().Single(m => m.Name == name && m.GetParameters().Length == 2
                                                   && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2);

    // ---- asking --------------------------------------------------------------------------------------------------

    /// <summary>The row passes <paramref name="predicate"/> in the database; a projection of the answer is shown when it does not.</summary>
    private static async Task<bool> Ask(Context context, Type owner, LambdaExpression predicate, string label, LambdaExpression? projection)
    {
        var method = typeof(DatePartExtremeGrid).GetMethod(nameof(Kept), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(owner);
        try
        {
            if (await (Task<bool>)method.Invoke(null, [context, predicate])!) return true;

            var shown = projection is null ? "no row" : await Shown(context, owner, projection);
            context.Outcome.Failures.Add($"{label}, database {shown}");
        }
        catch (Exception exception) when (Untranslated(exception))
        {
            context.Outcome.Untranslated.Add(label.Split(", row", 2)[0]);
            return false;
        }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } e } ? e : exception;
            inner = inner.InnerException is PostgresException ? inner.InnerException : inner;
            context.Outcome.Failures.Add($"{label}, database {inner.GetType().Name}: {inner.Message.Split('\n')[0]}");
        }

        return true;
    }

    /// <summary>
    /// The value <paramref name="projection"/> reads from row <paramref name="id"/> is <paramref name="answer"/>, to the
    /// store's resolution: a final <c>Select</c> of the part, which reads the column back as its CLR type, where a filter only
    /// compares it in SQL (an <c>AddMonths</c> that came back as <c>timestamp</c> broke only this).
    /// </summary>
    private static async Task Projected(Context context, Type owner, int id, LambdaExpression projection, object? answer, string label)
    {
        // Projected as its own type and boxed after: `(object)part` makes EF Core read an enum as its store's int.
        var method = typeof(DatePartExtremeGrid).GetMethod(nameof(ProjectRow), BindingFlags.NonPublic | BindingFlags.Static)!
                                                .MakeGenericMethod(owner, projection.ReturnType);
        try
        {
            var read = await (Task<object?>)method.Invoke(null, [context, id, projection])!;
            if (!Equals(Stored(read), Stored(answer)))
                context.Outcome.Failures.Add($"{label}, database {Show(read)}");
        }
        catch (Exception exception) when (Untranslated(exception))
        {
            context.Outcome.Untranslated.Add(label.Split(", row", 2)[0]);
        }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } e } ? e : exception;
            inner = inner.InnerException is PostgresException ? inner.InnerException : inner;
            context.Outcome.Failures.Add($"{label}, database {inner.GetType().Name}: {inner.Message.Split('\n')[0]}");
        }
    }

    private static async Task<object?> ProjectRow<TOwner, TResult>(Context context, int id, LambdaExpression projection)
    {
        await using var db = context.Open();
        return await db.Set<GridRow<TOwner>>().AsNoTracking().Where(r => r.Id == id)
                       .Select((Expression<Func<GridRow<TOwner>, TResult>>)projection).SingleAsync();
    }

    /// <summary>
    /// The statement fails as the guide says a step past the domain does: <c>PostgresException</c> <c>22007</c>, whose
    /// message says the value is past the last date or before the first date its type holds. A filter is
    /// <paramref name="query"/> as a predicate; a projection, of row <paramref name="id"/>.
    /// </summary>
    private static async Task Fails(Context context, Type owner, LambdaExpression query, string label, int? id = null)
    {
        Interlocked.Increment(ref context.Outcome.Asked);
        Interlocked.Increment(ref context.Outcome.Documented);
        try
        {
            if (id is { } row)
            {
                var project = typeof(DatePartExtremeGrid).GetMethod(nameof(ProjectRow), BindingFlags.NonPublic | BindingFlags.Static)!
                                                         .MakeGenericMethod(owner, typeof(object));
                var read = await (Task<object?>)project.Invoke(null, [context, row, query])!;
                context.Outcome.Failures.Add($"{label}: memory throws, database {Show(read)}");
            }
            else
            {
                var kept = typeof(DatePartExtremeGrid).GetMethod(nameof(Kept), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(owner);
                var answer = await (Task<bool>)kept.Invoke(null, [context, query])!;
                context.Outcome.Failures.Add($"{label}: memory throws, database {(answer ? "keeps the row" : "no row")}");
            }
        }
        catch (Exception exception) when (Untranslated(exception))
        {
            context.Outcome.Untranslated.Add(label.Split(", row", 2)[0]);
        }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } e } ? e : exception;
            inner = inner.InnerException is PostgresException ? inner.InnerException : inner;
            if (inner is PostgresException { SqlState: "22007" } failed
             && (failed.MessageText.Contains("is past the last date", StringComparison.Ordinal)
              || failed.MessageText.Contains("is before the first date", StringComparison.Ordinal)))
                return;

            // A part Npgsql does not translate (NodaTime's arithmetic) runs in memory in a final Select, and throws there.
            if (id is not null && inner is OverflowException or ArgumentOutOfRangeException)
                return;
            context.Outcome.Failures.Add($"{label}: memory throws, database {inner.GetType().Name}: {inner.Message.Split('\n')[0]}");
        }
    }

    private static bool Untranslated(Exception exception)
    {
        var inner = exception is TargetInvocationException { InnerException: { } e } ? e : exception;
        return inner is InvalidOperationException && inner.Message.Contains("could not be translated", StringComparison.Ordinal)
            || inner is NotSupportedException && inner.Message.Contains("only supports microsecond precision", StringComparison.Ordinal);
    }

    private static string ControlSql<T>(DbContext db, LambdaExpression predicate)
        => db.Set<GridRow<T>>().Where((Expression<Func<GridRow<T>, bool>>)predicate).ToQueryString();

    private static async Task<bool> Kept<TOwner>(Context context, LambdaExpression predicate) 
    {
        await using var db = context.Open();
        return await db.Set<GridRow<TOwner>>().AsNoTracking().CountAsync((Expression<Func<GridRow<TOwner>, bool>>)predicate) == 1;
    }

    private static async Task<string> Shown(Context context, Type owner, LambdaExpression projection)
    {
        try
        {
            var method = typeof(DatePartExtremeGrid).GetMethod(nameof(Project), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(owner);
            return await (Task<string>)method.Invoke(null, [context, projection])!;
        }
        catch (Exception exception)
        {
            var inner = exception is TargetInvocationException { InnerException: { } e } ? e : exception;
            return $"(projection: {inner.GetType().Name})";
        }
    }

    private static async Task<string> Project<TOwner>(Context context, LambdaExpression projection) 
    {
        await using var db = context.Open();
        var values = await db.Set<GridRow<TOwner>>().AsNoTracking().Select((Expression<Func<GridRow<TOwner>, object>>)projection).ToListAsync();
        return string.Join("|", values.Select(Show));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Memory's answer for <paramref name="part"/> of <paramref name="element"/>, or, where memory throws because a step
    /// leaves the type's domain, the answer the guide documents for the database: the step gives the extreme, and later
    /// steps go on from it (<c>docs/efcore.md#what-runs-where</c>). The four-argument form says which it is.
    /// </summary>
    private static bool Memory(Part part, object element, out object? answer) => Memory(part, element, out answer, out _);

    private static bool Memory(Part part, object element, out object? answer, out bool documented)
    {
        documented = false;
        try
        {
            answer = part.Body.Compile().DynamicInvoke(element);
            return true;
        }
        catch (TargetInvocationException)
        {
        }

        try
        {
            answer     = ((LambdaExpression)new Saturating().Visit(part.Body)!).Compile().DynamicInvoke(element);
            documented = true;
            return true;
        }
        catch (TargetInvocationException)
        {
            answer = null;
            return false;
        }
    }

    /// <summary>Makes a conversion to a type that ends before the value does give that type's extreme, as the database does.</summary>
    private sealed class Saturating : ExpressionVisitor
    {
        private static readonly MethodInfo SaturateMethod = typeof(Saturating).GetMethod(nameof(Saturate), BindingFlags.NonPublic | BindingFlags.Static)!;

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            if (visited is not { Object: { } owner } || Bounds(visited.Type) is not var (min, max))
                return visited;

            // A step past the domain is not saturated: it fails, in memory and in the database (#940). Only a conversion is.

            // A conversion to a type that ends before the value does (Instant.MinValue.ToDateTimeUtc()): past the end the
            // value is on, below or above its type's middle.
            if (visited.Arguments.Count == 0 && owner.Type != visited.Type && Types.FirstOrDefault(t => t.Element == owner.Type) is { } from)
                return Expression.Call(SaturateMethod.MakeGenericMethod(visited.Type),
                    Expression.Lambda(visited),
                    Expression.Condition(
                        Expression.LessThan(Expression.Call(Expression.Convert(owner, typeof(IComparable)), nameof(IComparable.CompareTo), null,
                            Expression.Convert(Expression.Constant(from.Mid), typeof(object))), Expression.Constant(0)),
                        Expression.Constant(-1.0), Expression.Constant(1.0)),
                    Expression.Constant(min, visited.Type), Expression.Constant(max, visited.Type));

            return visited;
        }

        private static (object, object)? Bounds(Type type)
            => Types.FirstOrDefault(t => t.Element == type) is { } temporal ? (temporal.Min, temporal.Max) : null;

        private static T Saturate<T>(Func<T> step, double by, T min, T max)
        {
            try
            {
                return step();
            }
            catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException or InvalidOperationException)
            {
                return by > 0 ? max : min;
            }
        }
    }

    /// <summary><paramref name="part"/>'s body over <paramref name="value"/>.</summary>
    private static Expression Inline(Part part, Expression value)
        => new Replacer(part.Body.Parameters[0], value).Visit(part.Body.Body)!;

    /// <summary><c>body == answer</c>, with the answer as a parameter, or <see langword="null"/> where the type has no equality to translate.</summary>
    private static Expression? Equal(Expression body, object? answer)
    {
        var box   = Activator.CreateInstance(typeof(Box<>).MakeGenericType(body.Type))!;
        box.GetType().GetField(nameof(Box<int>.Value))!.SetValue(box, answer);
        var bound = Expression.Field(Expression.Constant(box), nameof(Box<int>.Value));
        try
        {
            return Expression.Equal(body, bound);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="value"/> as the server holds it, to the microsecond (<c>docs/architecture.md#domain-width-and-the-boundary</c>,
    /// Precision): <see cref="DateTime.MaxValue"/>'s <c>TimeOfDay</c>, 23:59:59.9999999, and the 23:59:59.999999 a row one
    /// day earlier loads are one answer there. The extremes stay as they are while the server holds them as infinities; with
    /// the conversions off it holds them to the microsecond too.
    /// </summary>
    private static object? Stored(object? value) => value switch
    {
        TimeSpan span                                                         => new TimeSpan(span.Ticks / 10 * 10),
        TimeOnly time                                                         => new TimeOnly(time.Ticks / 10 * 10),
        DateTime time when !InfinityConversions || time != DateTime.MinValue && time != DateTime.MaxValue => new DateTime(time.Ticks / 10 * 10, time.Kind),
        DateTimeOffset time when !InfinityConversions || time != DateTimeOffset.MinValue && time != DateTimeOffset.MaxValue
                                                                              => new DateTimeOffset(time.UtcTicks / 10 * 10, TimeSpan.Zero),
        LocalTime time                                                        => LocalTime.FromTicksSinceMidnight(time.TickOfDay / 10 * 10),
        LocalDateTime time when !InfinityConversions || time != LocalDateTime.MinIsoValue && time != LocalDateTime.MaxIsoValue
                                                                              => time.Date + LocalTime.FromTicksSinceMidnight(time.TickOfDay / 10 * 10),
        Instant time when !InfinityConversions || time != Instant.MinValue && time != Instant.MaxValue
                                                                              => Instant.FromUnixTimeTicks(time.ToUnixTimeTicks() / 10 * 10),
        _                                                                     => value
    };

    private static string Show(object? value) => value switch
    {
        null              => "NULL",
        DateTime d        => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset d  => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        IFormattable f    => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _                 => value.ToString() ?? ""
    };

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    private sealed class Replacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : node;
    }
}

public sealed class GridRow<TValue>
{
    public int Id { get; set; }

    public TValue? Value { get; set; }
}

/// <summary>One table per range, range set and value set type of <see cref="DatePartExtremeGrid.Types"/>.</summary>
internal sealed class GridDbContext(string connectionString, string database) : DbContext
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

        await using var context = new GridDbContext(connectionString, name);
        await context.Database.EnsureCreatedAsync();
    })).Value;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString,
            npgsql => npgsql.UseValueRangesNodaTime());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var type in DatePartExtremeGrid.Types.SelectMany(t => new[] { t.Range, t.RangeSet, t.Set }))
        {
            var row = modelBuilder.Entity(typeof(GridRow<>).MakeGenericType(type));
            row.ToTable($"grid_{type.Name}");
            row.Property(nameof(GridRow<object>.Id)).ValueGeneratedNever();
            row.Property(nameof(GridRow<object>.Value)).IsRequired(false);
        }

        Control(modelBuilder);
    }

    /// <summary>The control: a plain column of each element type, stored as the range stores its bounds.</summary>
    internal static void Control(ModelBuilder modelBuilder)
    {
        foreach (var (element, storeType) in new (Type, string)[]
                 {
                     (typeof(DateOnly), "date"), (typeof(DateTime), "timestamp without time zone"),
                     (typeof(DateTimeOffset), "timestamp with time zone"), (typeof(LocalDate), "date"),
                     (typeof(LocalDateTime), "timestamp without time zone"), (typeof(Instant), "timestamp with time zone")
                 })
        {
            var row = modelBuilder.Entity(typeof(GridRow<>).MakeGenericType(element));
            row.ToTable($"grid_column_{element.Name}");
            row.Property(nameof(GridRow<object>.Id)).ValueGeneratedNever();
            row.Property(nameof(GridRow<object>.Value)).HasColumnType(storeType);
        }
    }

}

/// <summary>The control's tables with Npgsql alone, no plugin: what Npgsql translates a plain column's part to.</summary>
internal sealed class PlainGridDbContext(string connectionString, string database) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            new NpgsqlConnectionStringBuilder(connectionString) { Database = database }.ConnectionString,
            npgsql => npgsql.UseNodaTime());

    protected override void OnModelCreating(ModelBuilder modelBuilder) => GridDbContext.Control(modelBuilder);
}
