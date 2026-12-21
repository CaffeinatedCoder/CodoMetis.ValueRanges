using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The last-day half of the SQL guard grid (#870): <c>LastDateUpdateRefusal.Check</c>. Whether
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> is set is per process, so the same cells run in two test classes:
/// <c>SqlGuardGridInfinityDisabledTests</c> in the infinity-disabled project, with it set, and
/// <c>SqlGuardGridLastDayTests</c> here, with it not set (#939). This file is linked into the infinity-disabled project.
/// </summary>
/// <remarks>
/// <para>
/// Every date family the refusal covers is asked (<see cref="EveryDateFamily_IsAskedByASetter"/>): a value an
/// <c>ExecuteUpdate</c> writes into its column or into a JSON property, built from a value source through a column
/// mapping, from the row itself, a joined row and a joined subquery's row, over rows whose dates are numbers only and
/// rows where one date is the last day, 9999-12-31, and one range was stored by another tool as
/// <c>[2026-01-01,10000-01-01)</c>.
/// </para>
/// <para>
/// <b>The reference is memory</b>: the statement writes the value memory builds into each row, which loads again, or
/// refuses where the value would reach past the last day and leaves every row as it was
/// (<c>docs/efcore.md</c>, "With Npgsql.DisableDateTimeInfinityConversions set, a date range can't end on the last
/// day": a value the statement builds that ends on the last day, or starts after it, fails the statement). A range a
/// value converter stores as text is the library's literal, which loads, so it is written as it is. A plain date
/// column the setter writes (the control) is written whatever it holds, and shows a cell EF Core cannot write.
/// </para>
/// <para>
/// <b>With the conversions on</b> (<c>docs/efcore.md</c>, "With the conversions on, a date range a statement computes
/// can't end on the last day either"), a value the code passes in sends the last day as <c>infinity</c> and is written
/// and loads, so nothing is refused before the statement runs; a value the statement builds from a date another tool
/// stored as <c>'9999-12-31'</c> is refused when it runs, as with the conversions off.
/// </para>
/// </remarks>
public abstract class SqlGuardGridLastDay
{
    /// <summary>Whether Npgsql's infinity conversions are on in this process: the switch is read once, per process.</summary>
    private static readonly bool ConversionsOn
        = !(AppContext.TryGetSwitch("Npgsql.DisableDateTimeInfinityConversions", out var disabled) && disabled);

    /// <summary>The server's connection string, on which each data set gets a database of its own; null without Docker.</summary>
    protected abstract string? ServerConnectionString { get; }

    /// <summary>Marks the test inconclusive, or failed under CI, where there is no server.</summary>
    protected abstract void RequireDatabase();

    private const string Step = "LastDateUpdateRefusal.Check";

    private const string Control = "(control: no guard)";

    /// <summary>The statement failed when it ran, on the test the SQL holds (<c>22P02</c>): a value built in SQL.</summary>
    private const string Refused = "refused by the server";

    /// <summary>
    /// The statement was refused before it ran (<c>InvalidOperationException</c>): a range the code passes in, read
    /// wherever it stands in the setter ("ExecuteUpdate throws the same exception … for a value anywhere else in the
    /// setter, as in r =&gt; r.Id &gt; 0 ? range : r.Period").
    /// </summary>
    private const string RefusedBefore = "refused before it runs";

    private const string MaybeNull = "refused: may be NULL";

    /// <summary>The statement wrote every row, and a row no longer loads.</summary>
    private const string WrittenUnreadable = "written; the rows do not load";

    private static readonly DateOnly LastDay = DateOnly.MaxValue;

    private static readonly YearMonth FirstMonth = new(2026, 1);

    internal enum Data { Numbers, LastDay }

    [TestMethod]
    public void TheStep_IsOneTheProcessorRuns()
        => Assert.Contains(Step, SqlGuardGrid.Steps(), $"{Step} is no step of the processor any more; this grid asks it");

    /// <summary>Every range union and range set over a date of the core and NodaTime assemblies is written by a setter.</summary>
    [TestMethod]
    public void EveryDateFamily_IsAskedByASetter()
    {
        Type[] elements = [typeof(DateOnly), typeof(LocalDate), typeof(YearMonth)];
        var families = new[] { typeof(DateRange).Assembly, typeof(LocalDateRange).Assembly }
                       .SelectMany(assembly => assembly.GetExportedTypes())
                       .Where(type => !type.IsNested && type.GetInterfaces().Any(i => i.IsGenericType
                                && (i.GetGenericTypeDefinition() == typeof(IRange<>) && elements.Contains(i.GetGenericArguments()[0])
                                 || i.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) && i.GetGenericArguments()[0].GetInterfaces()
                                       .Any(r => r.IsGenericType && r.GetGenericTypeDefinition() == typeof(IRange<>) && elements.Contains(r.GetGenericArguments()[0])))))
                       .Select(type => type.IsAbstract || !type.BaseType!.IsAbstract ? type : type.BaseType!)
                       .Where(type => type.IsAbstract || type.Name.EndsWith("Set", StringComparison.Ordinal))
                       .ToHashSet();
        Assert.IsGreaterThanOrEqualTo(6, families.Count, string.Join(", ", families.Select(f => f.Name)));

        var asked = Setters.SelectMany(s => new[] { s.Target?.ReturnType, s.Value.ReturnType }).OfType<Type>().ToHashSet();
        var missing = families.Where(f => !asked.Contains(f)).Select(f => f.Name).ToList();
        Assert.IsEmpty(missing, $"Date families no setter of the grid writes: {string.Join(", ", missing)}");
    }

    /// <summary>A setter: <c>Value</c>, <c>(r, v) =&gt; P</c>, written into <c>Target</c>, or a copy into the mapping's own column.</summary>
    internal sealed record Setter(string Step, string Name, Type ValueType, LambdaExpression? Target, LambdaExpression Value)
    {
        public Delegate Memory { get; } = Value.Compile();

        /// <summary>
        /// Whether the range built from <c>v</c> also reads a column of the row (<c>CreateFinite(r.From, v)</c>), so that
        /// it is built in SQL whatever <c>v</c> is; one over <c>v</c> alone is built in memory from a parameter.
        /// </summary>
        public bool FactoryReadsTheRow { get; } = Value.Body.ToString().Contains("CreateFinite(r.", StringComparison.Ordinal);
    }

    private static Setter Write<T, TProperty>(string name, Expression<Func<DayRow, TProperty>> target, Expression<Func<DayRow, T, TProperty>> value, string step = Step)
        => new(step, name, typeof(T), target, value);

    private static Setter Copy<T>() => new(Step, $"copy {typeof(T).Name}", typeof(T), null, (Expression<Func<DayRow, T, T>>)((r, v) => v));

    internal static readonly IReadOnlyList<Setter> Setters =
    [
        Write<DateOnly, DateOnly>("Copied = v", r => r.Copied, (r, v) => v, Control),
        Write<DateOnly, DateRange>("Days = DateRange.CreateUnboundedEnd(v, false)", r => r.Days, (r, v) => DateRange.CreateUnboundedEnd(v, false)),
        Write<DateOnly, DateRange>("Days = DateRange.CreateFinite(From, v, true, true)", r => r.Days, (r, v) => DateRange.CreateFinite(r.From, v, true, true)),
        Write<DateOnly, DateRange>("Doc.Days = DateRange.CreateFinite(From, v, true, true)", r => r.Doc.Days, (r, v) => DateRange.CreateFinite(r.From, v, true, true)),
        Write<DateOnly, DateRangeSet>("Blocked = Blocked.Union(DateRange.CreateFinite(From, v, true, true))", r => r.Blocked,
                                      (r, v) => r.Blocked.Union(DateRange.CreateFinite(r.From, v, true, true))),
        Write<LocalDate, LocalDateRange>("LocalDays = LocalDateRange.CreateFinite(LocalFrom, v, true, true)", r => r.LocalDays,
                                         (r, v) => LocalDateRange.CreateFinite(r.LocalFrom, v, true, true)),
        Write<LocalDate, LocalDateRangeSet>("LocalBlocked = LocalBlocked.Union(LocalDateRange.CreateFinite(LocalFrom, v, true, true))", r => r.LocalBlocked,
                                            (r, v) => r.LocalBlocked.Union(LocalDateRange.CreateFinite(r.LocalFrom, v, true, true))),
        // From a fixed month: YearMonthRange's factories build a range in memory only (translation-support.json), so a
        // range built from a column cannot be written, and one built from a value the code passes in is sent as one.
        Write<YearMonth, YearMonthRange>("Months = YearMonthRange.CreateFinite(2026-01, v, true, true)", r => r.Months,
                                         (r, v) => YearMonthRange.CreateFinite(FirstMonth, v, true, true)),
        Write<YearMonth, YearMonthRangeSet>("MonthsBlocked = MonthsBlocked.Union(YearMonthRange.CreateFinite(2026-01, v, true, true))", r => r.MonthsBlocked,
                                            (r, v) => r.MonthsBlocked.Union(YearMonthRange.CreateFinite(FirstMonth, v, true, true))),
        Copy<DateRange>(),
        Copy<Span>(),
        // A whole JSON document copied from a row, which holds a date range (#920, #939).
        Copy<DayDoc>()
    ];

    /// <summary>A mapping: the CLR type and the property path that holds the value.</summary>
    internal sealed record Mapping(string Name, Type Type, string Path, bool Json = false)
    {
        public override string ToString() => $"{Path} ({Name})";
    }

    internal static readonly IReadOnlyList<Mapping> Mappings =
    [
        new("date", typeof(DateOnly), nameof(DayRow.Last)),
        new("a converter to text", typeof(DateOnly), nameof(DayRow.LastText)),
        new("a JSON property", typeof(DateOnly), "Doc.Last", Json: true),
        new("date", typeof(LocalDate), nameof(DayRow.LocalLast)),
        new("a converter to text", typeof(LocalDate), nameof(DayRow.LocalLastText)),
        new("a converter to the first day of the month", typeof(YearMonth), nameof(DayRow.Month)),
        new("daterange", typeof(DateRange), nameof(DayRow.RangeOwn)),
        new("a nullable daterange", typeof(DateRange), nameof(DayRow.MaybeRange)),
        new("a converter to text", typeof(DateRange), nameof(DayRow.RangeText)),
        new("a converter to daterange", typeof(DateRange), nameof(DayRow.RangeSame)),
        new("a JSON property", typeof(DateRange), "Doc.Range", Json: true),
        new("a consumer's type converted to daterange", typeof(Span), nameof(DayRow.RangeCustom)),
        new("a JSON document", typeof(DayDoc), nameof(DayRow.Doc), Json: true)
    ];

    /// <summary>A value source: a template <c>(c, r) =&gt; T</c> over the cell's mapping (<see cref="M.V{T}"/>).</summary>
    /// <remarks><c>Handed</c>: the source gives every row the value the code passes in, not its column's.</remarks>
    internal sealed record Source(string Name, bool Mapped, bool Copies, Func<Type, object?, LambdaExpression?> Build, bool Handed = false);

    internal static readonly IReadOnlyList<Source> Sources =
    [
        new("a column", true, true, (t, _) => Generic(nameof(ColumnOf), t)),
        new("a computed value (CASE)", true, true, (t, _) => Generic(nameof(ComputedOf), t)),
        new("a scalar subquery", true, true, (t, _) => Generic(nameof(SubqueryOf), t)),
        // A value the code passes in, nested in one the statement computes: what #828 found unread.
        new("a parameter behind a CASE", true, true, (t, p) => Generic(nameof(ParameterBehindACaseOf), t, p), Handed: true),
        new("a parameter", false, false, (t, p) => Generic(nameof(ParameterOf), t, p)),
        // The copy setters' own parameter: a range, or a consumer's type a converter stores as one (#873).
        new("a range parameter", true, true, (t, p) => t == typeof(DateRange) || t == typeof(Span) ? Generic(nameof(ParameterOf), t, p) : null, Handed: true),
        new("a constant (EF.Constant)", false, false, (t, p) => Generic(nameof(ConstantOf), t, p))
    ];

    private static Expression<Func<DayContext, DayRow, T>> ColumnOf<T>() => (c, r) => M.V<T>(r);

    private static Expression<Func<DayContext, DayRow, T>> ComputedOf<T>() => (c, r) => r.Id > 0 ? M.V<T>(r) : M.V<T>(r);

    private static Expression<Func<DayContext, DayRow, T>> SubqueryOf<T>() => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<T>(o)).First();

    private static Expression<Func<DayContext, DayRow, T>> ParameterOf<T>(T p) => (c, r) => p;

    private static Expression<Func<DayContext, DayRow, T>> ParameterBehindACaseOf<T>(T p) => (c, r) => r.Id > 0 ? p : M.V<T>(r);

    private static Expression<Func<DayContext, DayRow, T>> ConstantOf<T>(T p) => (c, r) => EF.Constant(p);

    private static LambdaExpression? Generic(string template, Type type, object? argument = null)
    {
        var method = typeof(SqlGuardGridLastDay).GetMethod(template, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        return (LambdaExpression?)method.Invoke(null, method.GetParameters().Length == 0 ? [] : [argument]);
    }

    internal static class M
    {
        /// <summary>The cell's mapping, the column it names, on the row <paramref name="o"/>.</summary>
        public static T V<T>(object o) => throw new NotSupportedException("a marker");
    }

    private sealed class Inliner(Mapping? mapping, Expression context) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(M)) return base.VisitMethodCall(node);
            var source = Visit(node.Arguments[0]);
            while (source is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } && source.Type == typeof(object)) source = operand;
            return mapping!.Path.Split('.').Aggregate(source, Expression.Property);
        }

        protected override Expression VisitParameter(ParameterExpression node) => node.Type == typeof(DayContext) ? context : node;
    }

    private sealed class Replacer(Dictionary<ParameterExpression, Expression> replacements) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => replacements.TryGetValue(node, out var to) ? to : node;
    }

    internal sealed record Cell(Setter Setter, Source Source, Mapping? Mapping, Data Data)
    {
        public string Line(string outcome, string where, string? expected)
            => $"{Setter.Step} | {Setter.Name} | v = {Source.Name} | [{Data}] | {outcome} | over {(Mapping is null ? "no column" : Mapping.ToString())} | {where}"
             + (expected is null ? "" : $" | expected {expected}");
    }

    private static readonly string[] Forms = ["its own row", "a joined row", "a joined subquery's row"];

    private static int From(int form, int id) => form == 0 ? id : id % 4 + 1;

    internal static List<(Cell Cell, LambdaExpression Template)> Cells()
    {
        var cells = new List<(Cell, LambdaExpression)>();
        foreach (var setter in Setters)
        // A whole document is copied from a column only: EF Core writes no CASE, subquery or parameter of a JSON document here.
        foreach (var source in Sources.Where(s => (s.Copies || setter.Target is not null) && (setter.ValueType != typeof(DayDoc) || s.Name == "a column")))
        foreach (var mapping in source.Mapped ? Mappings.Where(m => m.Type == setter.ValueType).Cast<Mapping?>() : [null])
        foreach (var data in new[] { Data.Numbers, Data.LastDay })
            if (source.Build(setter.ValueType, Handed(data, setter.ValueType)) is { } template)
                cells.Add((new Cell(setter, source, mapping, data), template));
        return cells;
    }

    /// <summary>
    /// The statements EF Core cannot write, or writes as SQL PostgreSQL refuses for a reason that is not a guard's: a
    /// pattern over the failure line and the reason. An entry no statement meets fails.
    /// </summary>
    private static readonly (System.Text.RegularExpressions.Regex Line, string Reason)[] CannotWrite =
    [
        (new(@"\| PostgreSQL 42883: (operator does not exist: date <= text|function daterange\(text, unknown, unknown\) does not exist) \| over LastText "),
         "a date held as text is not cast into a date element on purpose (#893): text reads by DateStyle, so a date range factory or the last-day check over it fails with 42883; the guide does not say so yet (#922)"),
        (new(@"^\(control: no guard\) \| Copied = v \| .*\| PostgreSQL 42804: column ""Copied"" is of type date but expression is of type text \| over LastText "),
         "EF Core writes a value converted to text into a date column as text: the control shows it, no guard is involved"),
        (new(@"^LastDateUpdateRefusal\.Check \| (Months|MonthsBlocked) = .*\| InvalidOperationException: The following 'ExecuteUpdate' or 'ExecuteDelete' expression could not be translated.*\| over Month "),
         "YearMonthRange's factories build a range in memory only (translation-support.json, docs/efcore.md#store-a-yearmonthrange): one from a column cannot be written"),
        (new(@"^LastDateUpdateRefusal\.Check \| (Months|MonthsBlocked) = .*\| v = a constant \(EF\.Constant\) \| .*could not be translated"),
         "EF Core cannot write EF.Constant of a YearMonth, which is no scalar it maps, inside a factory it computes in memory")
    ];

    /// <summary>
    /// Every setter cell writes what memory builds into each row, which loads again, or refuses where the value would
    /// reach past the last day and leaves every row as it was, from the row itself, a joined row and a joined subquery's
    /// row.
    /// </summary>
    [TestMethod]
    public async Task EverySetterCell_WritesWhatMemoryBuilds_OrRefusesPastTheLastDay()
    {
        RequireDatabase();
        var clock = Stopwatch.StartNew();
        var cells = Cells();
        var failures = new List<string>();
        var statements = 0;
        var databases = new List<string>();

        foreach (var data in new[] { Data.Numbers, Data.LastDay })
        {
            var connectionString = await Seed(data);
            databases.Add(new NpgsqlConnectionStringBuilder(connectionString).Database!);
            try
            {
                await using var context = new DayContext(connectionString);
                var rows = Rows(data);
                foreach (var (cell, template) in cells.Where(c => c.Cell.Data == data))
                for (var form = 0; form < Forms.Length; form++)
                {
                    statements++;
                    var expected = Expect(cell, form, rows);
                    var outcome = await WrittenBy(context, cell, template, form);
                    if (outcome != expected) failures.Add(cell.Line(outcome, $"from {Forms[form]}", expected));
                }
            }
            finally
            {
                await SqlGuardGrid.Drop(ServerConnectionString!, connectionString);
            }
        }

        await SqlGuardGrid.RequireNoneLeft(ServerConnectionString!, databases);

        var lines = failures.ToList();
        failures = [.. lines.Where(line => !CannotWrite.Any(entry => entry.Line.IsMatch(line)))];
        failures.AddRange(CannotWrite.Where(entry => !lines.Any(entry.Line.IsMatch))
                                     .Select(entry => $"CannotWrite '{entry.Line}' meets no statement any more: move the cells into the grid ({entry.Reason})"));
        failures.Sort(StringComparer.Ordinal);
        if (Environment.GetEnvironmentVariable("VALUERANGES_GRID_DUMP") is { Length: > 0 } dump) File.AppendAllLines(dump, failures.Select(f => "FAIL " + f));
        Console.WriteLine($"SQL guard grid, last day: {cells.Count} cells, {statements} statements, {lines.Count - failures.Count} EF Core cannot write, "
                        + $"{failures.Count} disagreements, {clock.Elapsed.TotalSeconds:F0} s");

        Candidates.Verdict(GetType().Name, failures, $"{failures.Count} of {statements} last-day setter statements", shown: 60);
    }

    /// <summary>What memory writes into each row, or a refusal where a value reaches past the last day.</summary>
    private static string Expect(Cell cell, int form, List<DayRow> rows)
    {
        var (setter, mapping, data) = (cell.Setter, cell.Mapping, cell.Data);

        // A subquery may find no row, so a JSON property that is not nullable is refused it before the statement runs.
        var json = setter.Target is null ? mapping!.Json : setter.Target.Body is MemberExpression { Expression: MemberExpression { Member.Name: nameof(DayRow.Doc) } };
        if (json && cell.Source.Name == "a scalar subquery") return MaybeNull;

        if (setter.Target is null && cell.Source.Handed)
        {
            // The range the code passes in, in every row: refused where it ends on the last day ("ExecuteUpdate throws the
            // same exception when you set a column to such a value"), except into a column a converter stores as text, which
            // holds the literal ("A range that a value converter stores as text isn't a date range in the database, so
            // ExecuteUpdate writes it as it is, and the row loads", #896).
            // With the conversions on the last day is sent as infinity, and the range loads (#939).
            var range = Handed(data, setter.ValueType);
            return data == Data.LastDay && mapping!.Path != nameof(DayRow.RangeText) && !ConversionsOn ? RefusedBefore : Shown(rows.Select(row => (row.Id, range)));
        }

        if (setter.Target is null)
        {
            // Another tool stored [2026-01-01,10000-01-01) in row 1, which no DateRange holds; a text column holds the literal.
            if (data == Data.LastDay && mapping!.Path != nameof(DayRow.RangeText)) return Refused;
            return Shown(rows.Select(row => (row.Id, Read(rows.Single(o => o.Id == From(form, row.Id)), mapping!.Path))));
        }

        var written = rows.Select(row =>
        {
            var from = rows.Single(o => o.Id == From(form, row.Id));
            var v = cell.Source.Mapped && !cell.Source.Handed ? Read(from, mapping!.Path) : Handed(data, setter.ValueType);
            return (row.Id, Value: v, Written: setter.Memory.DynamicInvoke(from, v));
        }).ToList();

        if (setter.Step == Control) return Shown(written.Select(w => (w.Id, w.Written)));

        // A parameter makes the whole value one EF Core computes in memory and sends: refused where memory's
        // range ends on the last day, and written as memory built it otherwise, [10000-01-01,) as the empty range. A column
        // or EF.Constant is built in SQL: a range that ends on the last day, or starts after it, fails the statement.
        var builtInSql = cell.Source.Mapped || setter.FactoryReadsTheRow || cell.Source.Name.StartsWith("a constant", StringComparison.Ordinal);
        // With the conversions on a last day the code passes in, as a parameter or EF.Constant, reaches the server as
        // infinity, and the range built from it ends there and loads; only a date read from the row is the real 9999-12-31 (#939).
        var realLastDay = !ConversionsOn || cell.Source.Mapped && !cell.Source.Handed;
        if (builtInSql) return written.Any(w => IsLastDay(w.Value)) && realLastDay ? Refused : Shown(written.Select(w => (w.Id, w.Written)));
        return written.Any(w => EndsOnTheLastDay(w.Written)) && !ConversionsOn ? RefusedBefore : Shown(written.Select(w => (w.Id, w.Written)));
    }

    /// <summary>Whether a range, or a range of a range set, ends inclusively on the last day its type holds.</summary>
    private static bool EndsOnTheLastDay(object? value) => value switch
    {
        DateRange.Finite { End: var end } => end == LastDay,
        DateRange.UnboundedStart { End: var end } => end == LastDay,
        LocalDateRange.Finite { End: var end } => end == new LocalDate(9999, 12, 31),
        LocalDateRange.UnboundedStart { End: var end } => end == new LocalDate(9999, 12, 31),
        YearMonthRange.Finite { End: var end } => end == new YearMonth(9999, 12),
        YearMonthRange.UnboundedStart { End: var end } => end == new YearMonth(9999, 12),
        System.Collections.IEnumerable ranges => ranges.Cast<object>().Any(EndsOnTheLastDay),
        _ => false
    };

    private static bool IsLastDay(object? value) => value switch
    {
        DateOnly day => day == LastDay,
        LocalDate day => day == new LocalDate(9999, 12, 31),
        YearMonth month => month == new YearMonth(9999, 12),
        _ => false
    };

    private static object? Read(object row, string path) => path.Split('.').Aggregate<string, object?>(row, (o, name) => o!.GetType().GetProperty(name)!.GetValue(o));

    private static string Shown(IEnumerable<(int Id, object? Value)> written)
        => "wrote " + string.Join("; ", written.OrderBy(w => w.Id).Select(w => $"{w.Id}: {Convert.ToString(w.Value, CultureInfo.InvariantCulture)}"));

    /// <summary>What an <c>ExecuteUpdate</c> of the cell wrote into every row, read back before its transaction is rolled back.</summary>
    private static async Task<string> WrittenBy(DayContext context, Cell cell, LambdaExpression template, int form)
    {
        var row = template.Parameters[1];
        var value = new Inliner(cell.Mapping, Expression.Constant(context)).Visit(template.Body);
        var body = new Replacer(new() { [cell.Setter.Value.Parameters[0]] = row, [cell.Setter.Value.Parameters[1]] = value }).Visit(cell.Setter.Value.Body);
        var target = cell.Setter.Target ?? PathOf(cell.Mapping!.Path);

        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            int count;
            if (form == 0)
            {
                count = await context.Rows.ExecuteUpdateAsync(SetterOf<DayRow>(target, Expression.Lambda(body, row)));
            }
            else
            {
                var pair = Expression.Parameter(typeof(DayPair), "x");
                LambdaExpression OnPair(LambdaExpression lambda, string side)
                    => Expression.Lambda(new Replacer(new() { [lambda.Parameters[0]] = Expression.Property(pair, side) }).Visit(lambda.Body), pair);
                var joined = context.Rows.Join(form == 1 ? context.Rows : context.Rows.Where(s => s.Id > 0),
                                               r => r.Id % 4 + 1, s => s.Id, (r, s) => new DayPair { R = r, S = s });
                count = await joined.ExecuteUpdateAsync(SetterOf<DayPair>(OnPair(target, nameof(DayPair.R)), OnPair(Expression.Lambda(body, row), nameof(DayPair.S))));
            }

            try
            {
                var ids = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
                var read = Expression.Lambda<Func<DayRow, object>>(Expression.Convert(target.Body, typeof(object)), target.Parameters);
                var values = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(read).ToListAsync();
                var written = Shown(ids.Zip(values, (id, v) => (id, (object?)v)));
                return count == 4 ? written : $"{count} affected; {written}";
            }
            catch (Exception) when (count == 4)
            {
                return WrittenUnreadable;
            }
        }
        catch (Exception error)
        {
            return SqlGuardGrid.IsRefusal(error) ? (Server(error) ? Refused : RefusedBefore)
                 : SqlGuardGrid.IsMaybeNullRefusal(error) ? MaybeNull
                 : SqlGuardGrid.Describe(error);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static bool Server(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is PostgresException) return true;
        return false;
    }

    private static LambdaExpression PathOf(string path)
    {
        var row = Expression.Parameter(typeof(DayRow), "r");
        return Expression.Lambda(path.Split('.').Aggregate((Expression)row, Expression.Property), row);
    }

    private static Action<UpdateSettersBuilder<T>> SetterOf<T>(LambdaExpression target, LambdaExpression value)
    {
        var propertyType = target.ReturnType;
        var setProperty = typeof(UpdateSettersBuilder<T>).GetMethods()
                                                         .Single(m => m.Name == nameof(UpdateSettersBuilder<T>.SetProperty)
                                                                   && m.GetParameters() is [{ ParameterType.IsGenericType: true } p0, { ParameterType.IsGenericType: true } p1]
                                                                   && p0.ParameterType.GetGenericTypeDefinition() == typeof(Expression<>)
                                                                   && p1.ParameterType.GetGenericTypeDefinition() == typeof(Expression<>))
                                                         .MakeGenericMethod(propertyType);
        var func = typeof(Func<,>).MakeGenericType(typeof(T), propertyType);
        var typedTarget = Expression.Lambda(func, target.Body, target.Parameters);
        var typedValue = Expression.Lambda(func, value.Body.Type == propertyType ? value.Body : Expression.Convert(value.Body, propertyType), value.Parameters);
        return builder => setProperty.Invoke(builder, [typedTarget, typedValue]);
    }

    /// <summary>The date of row <paramref name="id"/> in every date column: the last day in row 1 of the second data set.</summary>
    private static DateOnly DayOf(Data data, int id) => data == Data.LastDay && id == 1 ? LastDay : new DateOnly(2026, 6, 10 + id);

    private static object? Typed(DateOnly day, Type type)
        => type == typeof(DateOnly) ? day
         : type == typeof(LocalDate) ? LocalDate.FromDateOnly(day)
         : type == typeof(YearMonth) ? new YearMonth(day.Year, day.Month)
         : null;

    /// <summary>The value the code passes in: the last day, or a range that ends on it, in the second data set.</summary>
    private static object? Handed(Data data, Type type)
        => type == typeof(DateRange) ? DateRange.CreateFinite(new DateOnly(2026, 7, 1), data == Data.LastDay ? LastDay : new DateOnly(2026, 8, 1), true, true)
         : type == typeof(Span) ? new Span(new DateOnly(2026, 7, 1), data == Data.LastDay ? LastDay : new DateOnly(2026, 8, 1))
         : Typed(data == Data.LastDay ? LastDay : new DateOnly(2026, 7, 1), type);

    internal static List<DayRow> Rows(Data data)
    {
        List<DayRow> rows = [.. Enumerable.Range(1, 4).Select(id => Row(id, DayOf(data, id)))];
        // What another tool stored in row 1 (Seed): a text column holds the literal, which loads.
        if (data == Data.LastDay) rows[0].RangeText = DateRange.CreateFinite(new DateOnly(2026, 1, 1), LastDay, true, true);
        return rows;
    }

    private static DayRow Row(int id, DateOnly day) => new()
    {
        Id            = id,
        From          = new DateOnly(2026, 1, id),
        LocalFrom     = new LocalDate(2026, 1, id),
        FromMonth     = new YearMonth(2026, id),
        Last          = day,
        LastText      = day,
        LocalLast     = LocalDate.FromDateOnly(day),
        LocalLastText = LocalDate.FromDateOnly(day),
        Month         = new YearMonth(day.Year, day.Month),
        Days          = DateRange.Empty,
        Blocked       = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2020, 1, 1), new DateOnly(2020, 2, 1))]),
        LocalDays     = LocalDateRange.Empty,
        LocalBlocked  = LocalDateRangeSet.Empty,
        Months        = YearMonthRange.Empty,
        MonthsBlocked = YearMonthRangeSet.Empty,
        RangeOwn      = DateRange.CreateFinite(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id), true, true),
        MaybeRange    = DateRange.CreateFinite(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id), true, true),
        RangeText     = DateRange.CreateFinite(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id), true, true),
        RangeSame     = DateRange.CreateFinite(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id), true, true),
        RangeCustom   = new Span(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id)),
        Doc           = new DayDoc { Last = day, Days = DateRange.Empty, Range = DateRange.CreateFinite(new DateOnly(2026, 1, id), new DateOnly(2026, 2, id), true, true) }
    };

    private async Task<string> Seed(Data data)
    {
        var name = $"last_day_grid_{(int)data}_{Guid.NewGuid():N}";
        await using (var server = new NpgsqlConnection(ServerConnectionString))
        {
            await server.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", server);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name }.ConnectionString;
        await using var seed = new DayContext(connectionString);
        await seed.Database.EnsureCreatedAsync();
        // The rows hold numbers: SaveChanges refuses a last day, so the second data set is written as another tool would.
        seed.Rows.AddRange(Rows(Data.Numbers));
        await seed.SaveChangesAsync();
        if (data == Data.LastDay)
        {
            // Npgsql's own command: EF Core's raw SQL reads the braces of a JSON path as placeholders.
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                """
                UPDATE "DayRows" SET "Last" = '9999-12-31', "LastText" = '9999-12-31', "LocalLast" = '9999-12-31', "LocalLastText" = '9999-12-31',
                    "Month" = '9999-12-01', "RangeOwn" = '[2026-01-01,10000-01-01)', "MaybeRange" = '[2026-01-01,10000-01-01)', "RangeText" = '[2026-01-01,9999-12-31]',
                    "RangeSame" = '[2026-01-01,10000-01-01)', "RangeCustom" = '[2026-01-01,10000-01-01)',
                    "Doc" = jsonb_set(jsonb_set("Doc", '{Last}', '"9999-12-31"'), '{Range}', '"[2026-01-01,10000-01-01)"')
                  WHERE "Id" = 1
                """, connection);
            await command.ExecuteNonQueryAsync();
        }

        return connectionString;
    }

    /// <summary>A consumer's own type that a value converter stores as a <c>daterange</c> (#867).</summary>
    public sealed record Span(DateOnly From, DateOnly To)
    {
        public override string ToString() => $"[{From:yyyy-MM-dd},{To:yyyy-MM-dd}]";
    }

    public sealed class DayRow
    {
        public int Id { get; set; }

        public DateOnly From { get; set; }

        public LocalDate LocalFrom { get; set; }

        public YearMonth FromMonth { get; set; }

        public DateOnly Last { get; set; }

        public DateOnly LastText { get; set; }

        public LocalDate LocalLast { get; set; }

        public LocalDate LocalLastText { get; set; }

        public YearMonth Month { get; set; }

        public DateOnly Copied { get; set; }

        public DateRange Days { get; set; } = DateRange.Empty;

        public DateRangeSet Blocked { get; set; } = DateRangeSet.Empty;

        public LocalDateRange LocalDays { get; set; } = LocalDateRange.Empty;

        public LocalDateRangeSet LocalBlocked { get; set; } = LocalDateRangeSet.Empty;

        public YearMonthRange Months { get; set; } = YearMonthRange.Empty;

        public YearMonthRangeSet MonthsBlocked { get; set; } = YearMonthRangeSet.Empty;

        public DateRange RangeOwn { get; set; } = DateRange.Empty;

        public DateRange RangeText { get; set; } = DateRange.Empty;

        public DateRange? MaybeRange { get; set; }

        public DateRange RangeSame { get; set; } = DateRange.Empty;

        public Span RangeCustom { get; set; } = new(default, default);

        public DayDoc Doc { get; set; } = new();
    }

    public sealed class DayDoc
    {
        public DateOnly Last { get; set; }

        public DateRange Days { get; set; } = DateRange.Empty;

        public DateRange Range { get; set; } = DateRange.Empty;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{{Last {Last:yyyy-MM-dd}, Days {Days}, Range {Range}}}");
    }

    public sealed class DayPair
    {
        public DayRow R { get; set; } = null!;

        public DayRow S { get; set; } = null!;
    }

    internal sealed class DayContext(string connectionString) : DbContext
    {
        public DbSet<DayRow> Rows => Set<DayRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var rows = modelBuilder.Entity<DayRow>();
            rows.ToTable("DayRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            rows.Property(r => r.LastText).HasConversion<string>().HasColumnType("text");
            rows.Property(r => r.LocalLastText).HasConversion(
                // The last day passed in as a range stores it, or the converter is refused (#1073).
                v => v == LocalDate.MaxIsoValue && ConversionsOn ? "infinity" : v == LocalDate.MinIsoValue && ConversionsOn ? "-infinity" : v.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture),
                v => v == "infinity" ? LocalDate.MaxIsoValue : v == "-infinity" ? LocalDate.MinIsoValue : LocalDate.FromDateOnly(DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture)));
            // A YearMonth is no scalar EF Core maps: a consumer stores it as the first day of its month.
            foreach (var month in new Expression<Func<DayRow, YearMonth>>[] { r => r.FromMonth, r => r.Month })
                rows.Property(month).HasConversion(v => new DateOnly(v.Year, v.Month, 1), v => new YearMonth(v.Year, v.Month));
            rows.Property(r => r.RangeText).HasConversion(v => v.ToString(), v => DateRange.Parse(v, null));
            rows.Property(r => r.RangeSame).HasConversion(v => v, v => v).HasColumnType("daterange");
            rows.Property(r => r.RangeCustom).HasConversion(new ValueConverter<Span, DateRange>(
                v => DateRange.CreateFinite(v.From, v.To, true, true),
                v => new Span(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End))).HasColumnType("daterange");
        }
    }
}
