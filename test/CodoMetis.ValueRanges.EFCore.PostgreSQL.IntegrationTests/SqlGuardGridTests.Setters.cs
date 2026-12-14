using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;
using Measure64 = CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.FiniteFloatOperandParityTests.Measure<double>;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

// The setter half of the grid: what an ExecuteUpdate writes, from a value source, through a column mapping, read from
// the row itself, a joined row and a joined subquery's row.
public sealed partial class SqlGuardGridTests
{
    /// <summary>
    /// A setter question: <paramref name="Value"/>, <c>(r, v) =&gt; P</c>, written into <paramref name="Target"/>.
    /// A copy setter (<paramref name="Target"/> null) writes the value into the column its mapping names.
    /// </summary>
    internal sealed record Setter(string Step, string Name, Type ValueType, LambdaExpression? Target, LambdaExpression Value)
    {
        public Delegate Memory { get; } = Value.Compile();
    }

    private static Setter Write<T, TProperty>(string step, string name, Expression<Func<GridRow, TProperty>> target, Expression<Func<GridRow, T, TProperty>> value)
        => new(step, name, typeof(T), target, value);

    private static Setter Copy<T>() => new("FiniteFloatSql.Setters", $"copy {typeof(T).Name}", typeof(T), null, (Expression<Func<GridRow, T, T>>)((r, v) => v));

    /// <summary>The step a control setter names: it writes into a column no guard reads.</summary>
    internal const string Control = "(control: no guard)";

    internal static IReadOnlyList<Setter> Setters { get; } =
    [
        Write<double, double>(Control, "Copied = v", r => r.Copied, (r, v) => v),
        Write<double, Float64Range>("FiniteFloatSql.Setters", "Target = Float64Range.CreateUnboundedEnd(v)", r => r.Target, (r, v) => Float64Range.CreateUnboundedEnd(v, true)),
        Write<float, Float32Range>("FiniteFloatSql.Setters", "TargetRatio = Float32Range.CreateUnboundedEnd(v)", r => r.TargetRatio, (r, v) => Float32Range.CreateUnboundedEnd(v, true)),
        Write<double, Float64Range>("FiniteFloatSql.Setters", "Doc.Range = Float64Range.CreateUnboundedEnd(v)", r => r.Doc.Range, (r, v) => Float64Range.CreateUnboundedEnd(v, true)),
        Write<double, Float64Set>("FiniteFloatSql.Setters", "TargetWeights = Weights.Add(v)", r => r.TargetWeights, (r, v) => r.Weights.Add(v)),
        Write<Measure64, Float64Set<Measure64>>("FiniteFloatSql.Setters", "Wrapped = Wrapped.Add(v)", r => r.Wrapped, (r, v) => r.Wrapped.Add(v)),
        Write<string, StringSet>("ValueSetSqlGuard.Check", "Tags = Tags.Add(v)", r => r.Tags, (r, v) => r.Tags.Add(v)),
        Copy<Float64Range>(),
        Copy<Interval>(),
        Copy<Float64Set>(),
        Copy<Bag>()
    ];

    /// <summary>The mappings a float range or set can have, for the copy setters: each names the column it is copied into.</summary>
    internal static readonly IReadOnlyList<Mapping> CopyMappings =
    [
        new("float8range", typeof(Float64Range), nameof(GridRow.RangeOwn)),
        new("a converter to text", typeof(Float64Range), nameof(GridRow.RangeText)),
        new("a converter to float8range", typeof(Float64Range), nameof(GridRow.RangeSame)),
        new("a consumer's type converted to float8range", typeof(Interval), nameof(GridRow.RangeCustom)),
        new("a JSON property", typeof(Float64Range), "Doc.Range", Json: true),
        new("double precision[]", typeof(Float64Set), nameof(GridRow.SetOwn)),
        new("a converter to text", typeof(Float64Set), nameof(GridRow.SetText)),
        new("a consumer's type converted to double precision[]", typeof(Bag), nameof(GridRow.SetCustom)),
        new("a JSON property", typeof(Float64Set), "Doc.Set", Json: true)
    ];

    /// <summary>A source of one value, for a setter: its template <c>(c, r) =&gt; T</c> over the cell's mapping.</summary>
    internal sealed record ScalarSource(string Name, bool Mapped, bool Copies, Func<Type, object?, LambdaExpression?> Build, Func<Data, int, Type, object?> Value);

    internal static IReadOnlyList<ScalarSource> ScalarSources { get; } =
    [
        new("a column", true, true, (t, _) => Generic(nameof(ScalarColumnOf), t), (d, id, t) => Stored(d, id, t)),
        new("a computed value (CASE)", true, true, (t, _) => Generic(nameof(ScalarComputedOf), t), (d, id, t) => Stored(d, id, t)),
        new("a scalar subquery", true, true, (t, _) => Generic(nameof(ScalarSubqueryOf), t), (d, id, t) => Stored(d, id, t)),
        new("a parameter", false, false, (t, p) => Generic(nameof(ScalarParameterOf), t, p), (d, _, t) => Handed(d, t)),
        new("a constant (EF.Constant)", false, false, (t, p) => Generic(nameof(ScalarConstantOf), t, p), (d, _, t) => Handed(d, t)),
        new("a parameter of the other float type (EF.Parameter)", false, false,
            (t, p) => t == typeof(double) ? ScalarWidened((double)p!) : null, (d, _, t) => (double)(float)ParameterOf(d)),
        new("an element of an array column", true, false, (t, _) => t == typeof(double) ? ScalarElementOf() : t == typeof(float) ? ScalarSmallElementOf() : null,
            (d, id, t) => Stored(d, id, t)),
        new("a TPC type's own column, first", true, false, (t, _) => Generic(nameof(ScalarDogOf), t), (d, id, t) => Stored(d, id, t)),
        new("a table-valued function's row, first", true, false, (t, _) => Generic(nameof(ScalarFunctionOf), t), (d, id, t) => Stored(d, id, t)),
        new("a navigation with a query filter, first", true, false, (t, _) => Generic(nameof(ScalarNavigationOf), t), (d, id, t) => Stored(d, id, t))
    ];

    private static Expression<Func<GridContext, GridRow, T>> ScalarColumnOf<T>() => (c, r) => M.V<T>(r);

    private static Expression<Func<GridContext, GridRow, T>> ScalarComputedOf<T>() => (c, r) => r.Id > 0 ? M.V<T>(r) : M.V<T>(r);

    private static Expression<Func<GridContext, GridRow, T>> ScalarSubqueryOf<T>() => (c, r) => c.Rows.Where(o => o.Id == r.Id).Select(o => M.V<T>(o)).First();

    private static Expression<Func<GridContext, GridRow, T>> ScalarParameterOf<T>(T p) => (c, r) => p;

    private static Expression<Func<GridContext, GridRow, T>> ScalarConstantOf<T>(T p) => (c, r) => EF.Constant(p);

    private static Expression<Func<GridContext, GridRow, double>> ScalarWidened(double p)
    {
        var pf = (float)p;
        return (c, r) => (double)EF.Parameter(pf);
    }

    private static Expression<Func<GridContext, GridRow, double>> ScalarElementOf() => (c, r) => r.Arr[0];

    private static Expression<Func<GridContext, GridRow, float>> ScalarSmallElementOf() => (c, r) => r.SmallArr[0];

    private static Expression<Func<GridContext, GridRow, T>> ScalarDogOf<T>() => (c, r) => c.Animals.Where(a => a.Id == r.Id).Select(a => M.V<T>((GridDog)a)).First();

    private static Expression<Func<GridContext, GridRow, T>> ScalarFunctionOf<T>() => (c, r) => c.ReadingsOf(r.Id).Select(f => M.V<T>(f)).First();

    private static Expression<Func<GridContext, GridRow, T>> ScalarNavigationOf<T>() => (c, r) => r.Children.Select(h => M.V<T>(h)).First();

    /// <summary>A cell of the setter grid.</summary>
    internal sealed record SetterCell(Setter Setter, ScalarSource Source, Mapping? Mapping, Data Data)
    {
        public string Key => $"{Setter.Step} | {Setter.Name} | v = {Source.Name}{(Mapping is null ? "" : $" over {Mapping}")} | [{Data}]";

        public string Line(string outcome, string where, Expected? expected) => Failure(Setter.Step, Setter.Name, Source.Name, Data, outcome, Mapping, where, expected);
    }

    private static readonly string[] SetterForms = ["its own row", "a joined row", "a joined subquery's row"];

    /// <summary>The row whose value row <paramref name="id"/> is set from, by form: itself, or the next one, joined.</summary>
    private static int From(int form, int id) => form == 0 ? id : id % 4 + 1;

    internal static (List<(SetterCell Cell, LambdaExpression Template)> Cells, List<NotRun> NotRun) SetterCells()
    {
        var cells = new List<(SetterCell, LambdaExpression)>();
        var notRun = new List<NotRun>();
        foreach (var setter in Setters)
        foreach (var source in ScalarSources)
        foreach (var mapping in (setter.Target is null ? CopyMappings : Mappings).Where(m => m.Type == setter.ValueType).Cast<Mapping?>()
                                                                                .Where(m => source.Mapped || setter.Target is null)
                                                                                .DefaultIfEmpty(null))
        foreach (var data in setter.ValueType == typeof(string) ? [Data.Numbers] : new[] { Data.Numbers, Data.NotFinite })
        {
            if (!source.Mapped && mapping is not null) continue;
            var cell = new SetterCell(setter, source, source.Mapped ? mapping : null, data);
            if (setter.Target is null && !source.Copies)
            {
                notRun.Add(new(cell.Key, "a copy setter copies a range or set the row stores; this source gives one element"));
                continue;
            }

            if (source.Mapped && mapping is null)
            {
                notRun.Add(new(cell.Key, $"no mapping of a {setter.ValueType.Name} for this source"));
                continue;
            }

            if (mapping is not null && source.Name.Contains("first", StringComparison.Ordinal) && mapping.Json && !source.Name.Contains("navigation", StringComparison.Ordinal))
            {
                notRun.Add(new(cell.Key, "the grid's JSON document is on the table and on the navigation's rows, not on a TPC type or a function's row"));
                continue;
            }

            if (mapping is not null && source.Name == "an element of an array column" && OnlyTheElementType(mapping) is { } reason)
            {
                notRun.Add(new(cell.Key, reason));
                continue;
            }

            if (source.Build(setter.ValueType, Handed(data, setter.ValueType)) is not { } template)
            {
                notRun.Add(new(cell.Key, $"the source has no form for a {setter.ValueType.Name}"));
                continue;
            }

            cells.Add((cell, template));
        }

        return (cells, notRun);
    }

    /// <summary>What memory writes into each row, or a refusal where it throws; a text column copies as it is.</summary>
    private static Expected ExpectWritten(SetterCell cell, int form, List<GridRow> rows)
    {
        var (setter, source, mapping, data) = (cell.Setter, cell.Source, cell.Mapping, cell.Data);
        if (setter.ValueType == typeof(string) && Collation(new Source(source.Name, Kind.Computed, source.Mapped, (_, _) => null, (_, _, _) => []), mapping) == Collated.Refused)
            return new(Refused, null, "compared under a case-insensitive collation");

        // A subquery may find no row, so its value may be NULL, which a JSON property that is not nullable cannot hold:
        // ValueSetSqlGuard refuses it before the statement runs, whatever the rows hold.
        var json = setter.Target is null ? mapping!.Json : TargetIsJson(setter.Target);
        if (json && (source.Name.Contains("subquery", StringComparison.Ordinal) || source.Name.EndsWith("first", StringComparison.Ordinal)))
            return new(MaybeNull, null, "docs/efcore.md: a value that may be null written into a JSON property that is not nullable is refused");

        if (setter.Target is null)
        {
            // Rows 1 and 4 of the second data set hold a NaN and -Infinity that do not load.
            if (data == Data.NotFinite)
                return mapping!.Path is nameof(GridRow.RangeText) or nameof(GridRow.SetText)
                    ? new(WrittenAsItIs, null, "docs/efcore.md: a range or set that a value converter stores as text is written as it is")
                    : new(Refused, null, "ExecuteUpdate stores finite values only, also when it comes from a column that another tool wrote");
            return new(Shown(rows.Select(row => (row.Id, Read(rows.Single(o => o.Id == From(form, row.Id)), mapping!.Path)))), null, "memory");
        }

        try
        {
            var written = rows.Select(row =>
            {
                var from = rows.Single(o => o.Id == From(form, row.Id));
                return (row.Id, setter.Memory.DynamicInvoke(from, source.Value(data, from.Id, setter.ValueType)));
            }).ToList();
            return new(Shown(written), null, "memory");
        }
        catch (TargetInvocationException thrown) when (thrown.InnerException is ArgumentException)
        {
            return new(Refused, null, "memory throws");
        }
    }

    private static bool TargetIsJson(LambdaExpression target) => target.Body is MemberExpression { Expression: MemberExpression { Member.Name: nameof(GridRow.Doc) } };

    private const string WrittenAsItIs = "written; the rows do not load";

    private static object? Read(object row, string path) => path.Split('.').Aggregate(row, (o, name) => o.GetType().GetProperty(name)!.GetValue(o)!);

    private static string Shown(IEnumerable<(int Id, object? Value)> written)
        => "wrote " + string.Join("; ", written.OrderBy(w => w.Id).Select(w => $"{w.Id}: {Text(w.Value)}"));

    private static string Text(object? value) => value switch
    {
        Bag bag => "{" + string.Join(",", bag.Values.Select(Invariant)) + "}",
        Interval interval => $"[{Invariant(interval.From)},{Invariant(interval.To)}]",
        null => "NULL",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!
    };

    /// <summary>
    /// Every cell of the setter grid writes what memory builds into each row, or refuses where memory throws and
    /// leaves every row as it was, from the row itself, from a joined row and from a joined subquery's row.
    /// </summary>
    [TestMethod]
    public async Task EverySetterCell_WritesWhatMemoryBuilds_OrRefuses()
    {
        ContainerLifecycle.RequireServer();
        var clock = Stopwatch.StartNew();
        var (cells, notRun) = SetterCells();
        var failures = new List<string>();
        var untranslatable = new List<string>();
        var statements = 0;

        await Parallel.ForEachAsync(
            cells.GroupBy(c => (c.Cell.Setter, c.Cell.Data)),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (group, _) =>
            {
                var (setter, data) = group.Key;
                var connectionString = await Seed($"guard_grid_setter_{Setters.ToList().IndexOf(setter)}_{(int)data}", data);
                var local = new List<string>();
                var localUntranslatable = new List<string>();
                var asked = 0;
                try
                {
                    await using var context = new GridContext(connectionString);
                    var rows = Rows(data);
                    foreach (var (cell, template) in group)
                    for (var form = 0; form < SetterForms.Length; form++)
                    {
                        asked++;
                        var expected = ExpectWritten(cell, form, rows);
                        var outcome = await WrittenBy(context, cell, template, form);
                        if (outcome.StartsWith("untranslatable", StringComparison.Ordinal))
                            localUntranslatable.Add(cell.Line(outcome, $"from {SetterForms[form]}", null));
                        else if (!expected.Admits(outcome))
                            local.Add(cell.Line(outcome, $"from {SetterForms[form]}", expected));
                    }
                }
                finally
                {
                    NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
                }

                lock (failures)
                {
                    failures.AddRange(local);
                    untranslatable.AddRange(localUntranslatable);
                    statements += asked;
                }
            });

        failures = Recorded(failures, untranslatable, setters: true, out var recorded);
        failures.Sort(StringComparer.Ordinal);
        Dump(failures);
        Console.WriteLine($"SQL guard grid, setters: {cells.Count} cells, {statements} statements, {recorded} EF Core cannot write, "
                        + $"{notRun.Count} cells that cannot exist, {failures.Count} disagreements, {clock.Elapsed.TotalSeconds:F0} s");
        foreach (var line in untranslatable.Order(StringComparer.Ordinal)) Console.WriteLine($"CANNOT WRITE {line}");

        Candidates.Verdict(nameof(SqlGuardGridTests), failures, $"{failures.Count} of {statements} setter statements", shown: 60,
                           method: nameof(EverySetterCell_WritesWhatMemoryBuilds_OrRefuses));
    }

    /// <summary>What an <c>ExecuteUpdate</c> of the cell wrote into every row, read back before its transaction is rolled back.</summary>
    private static Task<string> WrittenBy(GridContext context, SetterCell cell, LambdaExpression template, int form)
    {
        var inliner = new Inliner(cell.Setter.Value, cell.Mapping, Expression.Constant(context));
        var row = template.Parameters[1];
        var value = inliner.Visit(template.Body);
        var body = new Replacer(new() { [cell.Setter.Value.Parameters[0]] = row, [cell.Setter.Value.Parameters[1]] = value }).Visit(cell.Setter.Value.Body);
        var target = cell.Setter.Target ?? Path(cell.Mapping!.Path);
        var propertyType = target.ReturnType;

        return InTransaction(context, async () =>
        {
            int count;
            if (form == 0)
            {
                count = await context.Rows.ExecuteUpdateAsync(SetterOf<GridRow>(target, Expression.Lambda(body, row), propertyType));
            }
            else
            {
                var pair = Expression.Parameter(typeof(Pair), "x");
                var onPair = (LambdaExpression lambda, string side)
                    => Expression.Lambda(new Replacer(new() { [lambda.Parameters[0]] = Expression.Property(pair, side) }).Visit(lambda.Body), pair);
                var joined = context.Rows.Join(form == 1 ? context.Rows : context.Rows.Where(s => s.Id > 0),
                                               r => r.Id % 4 + 1, s => s.Id, (r, s) => new Pair { R = r, S = s });
                count = await joined.ExecuteUpdateAsync(SetterOf<Pair>(onPair(target, nameof(Pair.R)), onPair(Expression.Lambda(body, row), nameof(Pair.S)), propertyType));
            }

            try
            {
                // Only the target: a row of the second data set holds values in other columns that do not load.
                var ids = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Id).ToListAsync();
                var read = Expression.Lambda<Func<GridRow, object>>(Expression.Convert(target.Body, typeof(object)), target.Parameters);
                var values = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(read).ToListAsync();
                var written = ids.Zip(values, (id, v) => (id, (object?)v)).ToList();
                return count == 4 ? Shown(written) : $"{count} affected; {Shown(written)}";
            }
            catch (Exception error) when (count == 4 && error is ArgumentException or FormatException or InvalidCastException or InvalidOperationException)
            {
                return WrittenAsItIs;
            }
        });
    }

    private static LambdaExpression Path(string path)
    {
        var row = Expression.Parameter(typeof(GridRow), "r");
        return Expression.Lambda(path.Split('.').Aggregate((Expression)row, Expression.Property), row);
    }


    /// <summary><c>s =&gt; s.SetProperty(target, value)</c>, for a property type known only at run time.</summary>
    private static Action<UpdateSettersBuilder<T>> SetterOf<T>(LambdaExpression target, LambdaExpression value, Type propertyType)
    {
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
}
