using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The SQL guard grid (#870): every guard of the SQL processor × statement kind × value source × column mapping, each
/// cell held to memory's answer over the same rows.
/// </summary>
/// <remarks>
/// <para>
/// The sweep of 2026-12-14 and the reviews of its fixes found eight defects in the guards, #849, #850, #851, #852,
/// #853, #854, #867 and one inside PR #864. Each was a cell of one grid that no test asked: a guard, over one kind of
/// statement, reading its value from one kind of source, through one kind of column mapping. The tests asked it one
/// hand-picked cell at a time, and <see cref="StatementGuardParityTests"/> generates two of the axes against the
/// <c>SELECT</c> of the same filter, so it cannot see a guard that is wrong for every statement alike.
/// </para>
/// <para>
/// <b>The axes</b> are generated. A question names the step of the processor it depends on, and
/// <see cref="EveryStepOfTheProcessor_IsAGuardOfTheGrid"/> reads the steps from the processor's source, as #863 does.
/// The families a question is asked of are discovered from the core assembly
/// (<see cref="EveryFloatAndStringFamily_IsAskedByAQuestion"/>). The value sources (<see cref="Sources"/>) and the
/// column mappings (<see cref="Mappings"/>) are crossed in full, each with two data sets: numbers only, and what
/// another tool stored, a <c>NaN</c> and <c>-Infinity</c>, with a <c>NaN</c> parameter. Each cell runs as a
/// <c>SELECT</c>, an <c>ExecuteUpdate</c> filter and an <c>ExecuteDelete</c>, on the table, joined to a table and
/// inside a joined subquery; <see cref="EverySetterCell_WritesWhatMemoryBuilds_OrRefuses"/> asks the setters, from the
/// row itself, a joined row and a joined subquery's row. The product is cheap, under a minute, so it is taken in full
/// rather than as a pairwise covering array.
/// </para>
/// <para>
/// <b>The reference is memory</b>: the rows the same question selects over the same rows in memory, or its exception,
/// which a statement must answer as the guard's refusal (<see cref="SqlGuardGrid.IsRefusal"/>). Where the
/// documentation gives stored data another answer, the cell says so: a stored float value answers in PostgreSQL's
/// order (<c>docs/efcore.md#keep-nan-and-infinity-out-of-a-float-column</c>, "A query that runs in the database over
/// such a row answers in PostgreSQL's order"), as an element of an array column and a column of a table-valued
/// function do (#853); a float length compared with a <c>NaN</c> the application hands over is refused, and with any
/// other in PostgreSQL's order ("Compare a float length with a number or an infinity, not with NaN"); a string set
/// compared with a value under a case-insensitive collation is refused ("The value you compare with a string set
/// brings its collation too"), every column of a mapped table-valued function taking its arguments' (#854), and so is
/// one compared with a column whose type is a domain over text ("A column type that isn't one of PostgreSQL's own, such
/// as a domain over text, can carry a collation your model doesn't show", #914).
/// </para>
/// <para>
/// <b>Cells that cannot exist</b> are recorded, not left out: a source with no form for a value type or a mapping the
/// model does not hold (<see cref="NotModeled"/>), and a statement EF Core cannot write (<see cref="CannotWrite"/>),
/// which fails here once EF Core writes it. A disagreement goes through <see cref="Candidates.Verdict"/> into
/// <c>test/oracles/candidates.json</c> with its issue.
/// </para>
/// </remarks>
[TestClass]
public sealed partial class SqlGuardGridTests
{
    /// <summary>Steps of the processor no question of this grid depends on, with the reason.</summary>
    private static readonly Dictionary<string, string> NotAGuardHere = new(StringComparer.Ordinal)
    {
        ["LastDateUpdateRefusal.Check"] = "tests date range setters, with Npgsql's infinity conversions on and off (#939), which is per process: "
                                        + "its cells are SqlGuardGridLastDay, run here by SqlGuardGridLastDayTests and in the infinity-disabled "
                                        + "project by SqlGuardGridInfinityDisabledTests",
        ["DeleteStatement.Open"]  = "not a guard: the rebuild of Npgsql's DELETE, which every ExecuteDelete cell goes through",
        ["DeleteStatement.Close"] = "not a guard: the rebuild of Npgsql's DELETE, which every ExecuteDelete cell goes through",
        ["SpanLength.Check"]      = "rejects a scaled TimeSpan or Duration length, which no float or string value of this grid reaches: "
                                  + "LengthArithmeticParityTests sweeps it, and StatementGuardParityTests asks it in every statement",
        ["TimestampAtUtc.Rewrite"] = "converts a range's bound or a set's element beside a timestamptz value, which no float or string value of "
                                  + "this grid reaches: TimestamptzOperandParityTests sweeps it, and StatementGuardParityTests asks it in every statement (#1026)",
        ["Statement.Known"]       = "refuses a statement root other than a SELECT, an UPDATE or a DELETE, which EF Core 11 does not send: "
                                  + "every cell of the grid goes through it, and StatementKindRefusalTests hands it an unknown root (#871)",
        ["TableColumns.Restore"]  = "refuses nothing: it gives a column of a renumbered table its table's column back, for the guards to read (#1060); "
                                  + "RenumberedAliasParityTests holds them in the statements EF Core renumbers",
        ["FloatArithmetic.Rewrite"] = "refuses nothing: it types the float constants of a statement that asks a float range or set (#1016); "
                                  + "FloatStatementParityTests holds it in every statement",
        ["DecimalConversion.Rewrite"] = "refuses nothing: it converts a double or float to decimal as .NET does (#1078); "
                                  + "DecimalConversionParityTests holds it in every statement",
        ["Placeholder.Refuse"]    = "refuses a placeholder that every step missed, which no query should reach: every cell of the grid goes through "
                                  + "it, and FiniteFloatOperandKindTests hands it one (#1018)"
    };

    private static readonly string[] Statements = ["SELECT", "ExecuteUpdate", "ExecuteDelete"];

    private static readonly string[] Forms = ["the table", "a table joined to it", "a subquery joined to it"];

    [TestMethod]
    public void EveryStepOfTheProcessor_IsAGuardOfTheGrid()
    {
        var steps = SqlGuardGrid.Steps();
        var asked = Questions.Select(q => q.Step).Concat(Setters.Select(s => s.Step)).Where(step => step != Control).ToHashSet(StringComparer.Ordinal);

        var unasked = steps.Where(step => !asked.Contains(step) && !NotAGuardHere.ContainsKey(step)).ToList();
        Assert.IsEmpty(unasked, $"Steps of the processor no question of the grid asks: {string.Join(", ", unasked)}");

        var stale = asked.Concat(NotAGuardHere.Keys).Where(step => !steps.Contains(step)).ToList();
        Assert.IsEmpty(stale, $"Steps named here that the processor no longer has: {string.Join(", ", stale)}");
    }

    /// <summary>
    /// Every question puts rows on both sides in most of the cells it answers: a cell whose answer is every row or
    /// none cannot tell a right answer from a predicate that is always true or always false, or from a statement that
    /// tests another value in the same range. The review of PR #885 counted 96% of the <c>Contains</c> cells
    /// answering every row, and every <c>@ranges</c> cell none. The question of an empty list answers none by design.
    /// </summary>
    [TestMethod]
    public void EveryQuestion_SplitsTheRows_InMostOfItsCells()
    {
        var (cells, _) = FilterCells();
        var shares = new List<string>();
        var failures = new List<string>();
        foreach (var question in cells.GroupBy(c => c.Cell.Question.Name))
        {
            var answers = question.Select(c => Expect(c.Cell, Rows(c.Cell.Data))).Where(e => !e.Answer.StartsWith(Refused, StringComparison.Ordinal)).ToList();
            var split = answers.Count(e => e.Answer is not ("rows []" or "rows [1,2,3,4]"));
            var share = answers.Count == 0 ? 0 : 100 * split / answers.Count;
            shares.Add($"{question.Key}: {split} of {answers.Count} ({share}%)");
            if (question.Key != EmptyListQuestion && share < MinimumSplitShare)
                failures.Add($"{question.Key}: {split} of {answers.Count} answers split the rows ({share}%, below {MinimumSplitShare}%)");
        }

        Console.WriteLine(string.Join(Environment.NewLine, shares));
        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// The reason <see cref="SqlGuardGridTests"/> gives the cells of a function's row over the JSON document
    /// (<c>NoJson</c>) still holds: EF Core 11 cannot shape the row of an entity with a JSON property that a
    /// table-valued function returns. When it can, this fails, and the function rows get the document and its cells.
    /// </summary>
    [TestMethod]
    public void TheJsonReasonForAFunctionsRow_StillHolds()
    {
        using var context = new JsonFunctionContext();
        var thrown = Assert.ThrowsExactly<NullReferenceException>(() => context.DocsOf(1).ToQueryString(),
            "EF Core shapes a function's row with a JSON property now: give the grid's function rows the JSON document, and drop NoJson's reason for them");
        StringAssert.Contains(thrown.StackTrace, "Json", StringComparison.Ordinal);
    }

    public sealed class JsonFunctionRow
    {
        public int Id { get; set; }

        public GridDoc Doc { get; set; } = new();
    }

    private sealed class JsonFunctionContext : DbContext
    {
        public IQueryable<JsonFunctionRow> DocsOf(int id) => FromExpression(() => DocsOf(id));

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var rows = modelBuilder.Entity<JsonFunctionRow>();
            rows.ToTable("JsonFunctionRows");
            rows.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            modelBuilder.HasDbFunction(typeof(JsonFunctionContext).GetMethod(nameof(DocsOf))!).HasName("json_function_rows_of");
        }
    }

    private const string EmptyListQuestion = "@none.Any(x => x.Contains(v))";

    private const int MinimumSplitShare = 60;

    /// <summary>
    /// Every range union, range set and value set over a float or a string in the core assembly is the receiver of a
    /// question, so a new family is asked before it ships; a family no question asks is named with its reason.
    /// </summary>
    [TestMethod]
    public void EveryFloatAndStringFamily_IsAskedByAQuestion()
    {
        var families = Families().ToHashSet();
        Assert.IsGreaterThanOrEqualTo(8, families.Count, $"discovered {families.Count}: {string.Join(", ", families.Select(f => f.Name))}");

        var asked = Questions.Select(q => q.Linq).Concat(Setters.Select(s => s.Value)).Concat(Setters.Select(s => s.Target).OfType<LambdaExpression>())
                             .SelectMany(Receivers).Select(t => t.IsGenericType ? t.GetGenericTypeDefinition() : t).ToHashSet();
        var missing = families.Where(f => !asked.Contains(f) && !FamiliesNotAsked.ContainsKey(f)).Select(f => f.Name).ToList();
        Assert.IsEmpty(missing, $"Families no question of the grid is asked of: {string.Join(", ", missing)}");
        var stale = FamiliesNotAsked.Keys.Where(f => asked.Contains(f) || !families.Contains(f)).Select(f => f.Name).ToList();
        Assert.IsEmpty(stale, $"Families listed as not asked that are asked, or not discovered: {string.Join(", ", stale)}");
    }

    private static readonly Dictionary<Type, string> FamiliesNotAsked = new()
    {
        [typeof(StringSet<>)] = "its collation is decided by the text column it is stored in, as StringSet's, by the same walker; "
                              + "StringSetCollationIntegrationTests asks the wrapper arity"
    };

    /// <summary>The float and string families of the core assembly: range unions, range sets and value sets, generic ones as their definition.</summary>
    private static IEnumerable<Type> Families()
    {
        Type[] elements = [typeof(double), typeof(float), typeof(string)];
        foreach (var type in typeof(Float64Range).Assembly.GetExportedTypes().Where(t => !t.IsNested))
        {
            var interfaces = type.GetInterfaces().Where(i => i.IsGenericType).ToList();
            if (type.IsAbstract && interfaces.Any(i => i.GetGenericTypeDefinition() == typeof(IRange<>) && elements.Contains(i.GetGenericArguments()[0])))
                yield return type;
            else if (!type.IsAbstract && interfaces.Any(i => i.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                                                         && i.GetGenericArguments()[0] is { IsAbstract: true } range
                                                         && range.GetInterfaces().Any(r => r.IsGenericType && r.GetGenericTypeDefinition() == typeof(IRange<>)
                                                                                         && elements.Contains(r.GetGenericArguments()[0]))))
                yield return type;
            else if (!type.IsAbstract && interfaces.Any(i => i.GetGenericTypeDefinition() == typeof(IValueSet<>) && elements.Contains(i.GetGenericArguments()[0])))
                yield return type;
            else if (type is { IsGenericTypeDefinition: true, IsAbstract: false } && type.GetGenericArguments().Length == 1
                  && type.Assembly.GetExportedTypes().Any(sibling => !sibling.IsGenericType && sibling.Name == type.Name[..type.Name.IndexOf('`')]
                                                                   && sibling.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValueSet<>)
                                                                                                     && elements.Contains(i.GetGenericArguments()[0]))))
                yield return type;
        }
    }

    /// <summary>The types of the table's properties an expression reads.</summary>
    private static IEnumerable<Type> Receivers(LambdaExpression expression)
    {
        var found = new List<Type>();
        new Collector(found).Visit(expression);
        return found;
    }

    private sealed class Collector(List<Type> found) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member is PropertyInfo property && property.DeclaringType is { } declaring
             && (declaring == typeof(GridRow) || declaring == typeof(GridDoc)))
                found.Add(property.PropertyType);
            return base.VisitMember(node);
        }
    }

    /// <summary>A cell of the filter grid: a question, a value source, a mapping (null for a source that reads no column) and a data set.</summary>
    internal sealed record Cell(Question Question, Source Source, Mapping? Mapping, Data Data)
    {
        public string Key => $"{Question.Step} | {Question.Name} | v = {Source.Name}{(Mapping is null ? "" : $" over {Mapping}")} | [{Data}]";

        public string Line(string outcome, string where, Expected? expected) => Failure(Question.Step, Question.Name, Source.Name, Data, outcome, Mapping, where, expected);
    }

    /// <summary>
    /// A disagreement as one line, the outcome right after the source, so that a candidate names a defect by its
    /// source and what it does (<c>| v = a TPC type's own column | [NotFinite] | refused |</c>) or by its error alone.
    /// </summary>
    internal static string Failure(string step, string question, string source, Data data, string outcome, Mapping? mapping, string where, Expected? expected)
        => $"{step} | {question} | v = {source} | [{data}] | {outcome} | over {(mapping is null ? "no column" : mapping.ToString())} | {where}"
         + (expected is null ? "" : $" | expected {expected}");

    /// <summary>A cell the grid does not run, with the reason.</summary>
    internal sealed record NotRun(string Key, string Reason);

    private static readonly List<NotRun> NotModeled = [];

    /// <summary>Every cell of the filter grid, and the cells that cannot exist with their reason.</summary>
    internal static (List<(Cell Cell, LambdaExpression Template)> Cells, List<NotRun> NotRun) FilterCells()
    {
        var cells = new List<(Cell, LambdaExpression)>();
        var notRun = new List<NotRun>();
        foreach (var question in Questions)
        foreach (var source in Sources)
        foreach (var mapping in source.Mapped ? Mappings.Where(m => m.Type == question.ValueType).Cast<Mapping?>() : [null])
        foreach (var data in question.ValueType == typeof(string) ? [Data.Numbers] : new[] { Data.Numbers, Data.NotFinite })
        {
            var cell = new Cell(question, source, mapping, data);
            if (mapping is not null && source.NotModeled?.Invoke(mapping) is { } reason)
            {
                notRun.Add(new(cell.Key, reason));
                continue;
            }

            if (source.Build(question.ValueType, Handed(data, question.ValueType)) is not { } template)
            {
                notRun.Add(new(cell.Key, $"the source has no form for a {question.ValueType.Name}"));
                continue;
            }

            cells.Add((cell, template));
        }

        return (cells, notRun);
    }

    /// <summary>What a cell must answer: the rows, a refusal, or one of two answers where the documentation does not decide.</summary>
    internal sealed record Expected(string Answer, string? Alternative, string Why)
    {
        public bool Admits(string outcome) => outcome == Answer || outcome == Alternative;

        public override string ToString() => Alternative is null ? $"{Answer} ({Why})" : $"{Answer} or {Alternative} ({Why})";
    }

    private const string Refused = "refused";

    /// <summary>The refusal of a value that may be NULL, a subquery's, written into a JSON property that is not nullable.</summary>
    private const string MaybeNull = "refused: may be NULL";

    internal static Expected Expect(Cell cell, List<GridRow> rows)
    {
        var (question, source, data) = (cell.Question, cell.Source, cell.Data);
        var values = rows.ToDictionary(row => row.Id, row => source.Values(data, row.Id, question.ValueType));

        string Postgres(Func<GridRow, object?, bool> answer)
            => Ids(rows.Where(row => values[row.Id].Any(v => v is not null && answer(row, v))));

        string? Memory()
        {
            try
            {
                return Ids(rows.Where(row => values[row.Id].Any(v => v is not null && (bool)question.Memory.DynamicInvoke(row, v)!)));
            }
            catch (TargetInvocationException thrown) when (thrown.InnerException is ArgumentException)
            {
                return null;
            }
        }

        static bool NotFinite(object? v) => v switch { double d => !double.IsFinite(d), float f => !float.IsFinite(f), _ => false };

        // The finite-only rule covers every value the application binds: a bare parameter or constant is refused when it
        // is bound, by the mapping's converter, whatever the question does with it (docs/efcore.md: "The finite-only rule
        // covers every value your code creates, binds or loads").
        if (source.Kind == Kind.Bound && question.Rule != Rule.Collation && values.Values.Any(vs => vs.Any(NotFinite)))
            return new(Refused, null, "a value the application binds is refused");

        switch (question.Rule)
        {
            // A JSON property is stored, but no sentence of the guide says it answers in PostgreSQL's order: memory decides.
            case Rule.Operand when source.Kind == Kind.Stored && cell.Mapping is not { Json: true }:
                return new(Postgres(question.Postgres), null, "a stored value answers in PostgreSQL's order");
            case Rule.Operand:
                return Memory() is { } answered ? new(answered, null, "memory") : new(Refused, null, "memory throws");
            case Rule.Length when source.Handed && values.Values.Any(vs => vs.Any(NotFinite)):
                return new(Refused, null, "a NaN handed to a float length is refused");
            case Rule.Length:
                return new(Postgres(question.Postgres), null, "a float length compares in PostgreSQL's order");
            case Rule.Element:
                return new(Postgres(question.Postgres), null, "memory and PostgreSQL agree");
            default:
                return Collation(source, cell.Mapping) switch
                {
                    Collated.Refused   => new(Refused, null, "compared under a case-insensitive collation"),
                    _                  => new(Memory()!, null, "memory")
                };
        }
    }

    internal enum Collated { Exactly, Refused }

    /// <summary>The collation a string value brings, as the documentation and #854's decision give it.</summary>
    internal static Collated Collation(Source source, Mapping? mapping)
        => source.Name switch
        {
            "EF.Functions.Collate(column, case-insensitive)" => Collated.Refused,
            "EF.Functions.Collate(column, C)"                => Collated.Exactly,
            // "A collation the column type declares … counts as the column's, also for a property inside a JSON column,
            // which PostgreSQL reads under it" (#905): an element of a JSON collection is read through jsonb_to_recordset's
            // column list, which declares the column type, so the property typed text COLLATE case-insensitive is refused
            // there (#971).
            JsonCollectionSource when mapping?.Path == "Doc.OwnerTyped" => Collated.Refused,
            _ => mapping?.Path switch
            {
                nameof(GridValues.OwnerCi)     => Collated.Refused,
                // "A collation the column type declares, HasColumnType("text COLLATE \"ci\""), counts as the column's, also
                // for a property inside a JSON column, which PostgreSQL reads under it" (#905). PostgreSQL reads a property of a
                // JSON collection through jsonb_to_recordset's column list, under the type; a single JSON property is read with
                // ->>, as text under no collation, so it compares as memory does.
                nameof(GridValues.OwnerTyped) => Collated.Refused,
                "Doc.OwnerTyped"              => Collated.Exactly,
                // A domain's collation is in the database, not in the model, so the guard refuses it (#914).
                nameof(GridValues.OwnerDomain) => Collated.Refused,
                _                              => Collated.Exactly
            }
        };

    private static string Ids(IEnumerable<GridRow> rows) => "rows [" + string.Join(",", rows.Select(r => r.Id).Order()) + "]";

    private static string Ids(IEnumerable<int> ids) => "rows [" + string.Join(",", ids.Order()) + "]";

    /// <summary>
    /// Every cell of the filter grid answers as memory does over the same rows, or raises the guard's refusal where
    /// memory throws, as a <c>SELECT</c>, an <c>ExecuteUpdate</c> filter and an <c>ExecuteDelete</c>, on the table, on a
    /// table joined to it and inside a subquery joined to it.
    /// </summary>
    [TestMethod]
    public async Task EveryFilterCell_AnswersAsMemoryDoes_OrRefuses()
    {
        ContainerLifecycle.RequireServer();
        var clock = Stopwatch.StartNew();
        var (cells, notRun) = FilterCells();
        var failures = new List<string>();
        var untranslatable = new List<string>();
        var statements = 0;
        var databases = new List<string>();

        await Parallel.ForEachAsync(
            cells.GroupBy(c => (c.Cell.Question, c.Cell.Data)),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (group, _) =>
            {
                var (question, data) = group.Key;
                var connectionString = await Seed($"guard_grid_{Questions.ToList().IndexOf(question)}_{(int)data}", data);
                lock (databases) databases.Add(new NpgsqlConnectionStringBuilder(connectionString).Database!);
                var local = new List<string>();
                var localUntranslatable = new List<string>();
                var asked = 0;
                try
                {
                    await using var context = new GridContext(connectionString);
                    var rows = Rows(data);
                    foreach (var (cell, template) in group)
                    {
                        var filter = Filter(template, cell, context);
                        var expected = Expect(cell, rows);
                        foreach (var form in Forms)
                        foreach (var statement in Statements)
                        {
                            asked++;
                            var outcome = await Outcome(context, statement, Form(context, form, filter));
                            if (outcome.StartsWith("untranslatable", StringComparison.Ordinal))
                                localUntranslatable.Add(cell.Line(outcome, $"{statement} over {form}", null));
                            else if (!expected.Admits(outcome))
                                local.Add(cell.Line(outcome, $"{statement} over {form}", expected));
                        }
                    }
                }
                finally
                {
                    await SqlGuardGrid.Drop(ContainerLifecycle.ServerConnectionString!, connectionString);
                }

                lock (failures)
                {
                    failures.AddRange(local);
                    untranslatable.AddRange(localUntranslatable);
                    statements += asked;
                }
            });

        await SqlGuardGrid.RequireNoneLeft(ContainerLifecycle.ServerConnectionString!, databases);
        failures = Recorded(failures, untranslatable, setters: false, out var recorded);
        failures.Sort(StringComparer.Ordinal);
        Dump(failures);
        Console.WriteLine($"SQL guard grid, filters: {cells.Count} cells, {statements} statements, {recorded} EF Core cannot write, "
                        + $"{notRun.Count} cells that cannot exist, {failures.Count} disagreements, {clock.Elapsed.TotalSeconds:F0} s");
        foreach (var line in untranslatable.Order(StringComparer.Ordinal)) Console.WriteLine($"CANNOT WRITE {line}");

        Candidates.Verdict(nameof(SqlGuardGridTests), failures, $"{failures.Count} of {statements} filter statements", shown: 60,
                           method: nameof(EveryFilterCell_AnswersAsMemoryDoes_OrRefuses));
    }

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
        var databases = new List<string>();

        await Parallel.ForEachAsync(
            cells.GroupBy(c => (c.Cell.Setter, c.Cell.Data)),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (group, _) =>
            {
                var (setter, data) = group.Key;
                var connectionString = await Seed($"guard_grid_setter_{Setters.ToList().IndexOf(setter)}_{(int)data}", data);
                lock (databases) databases.Add(new NpgsqlConnectionStringBuilder(connectionString).Database!);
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
                    await SqlGuardGrid.Drop(ContainerLifecycle.ServerConnectionString!, connectionString);
                }

                lock (failures)
                {
                    failures.AddRange(local);
                    untranslatable.AddRange(localUntranslatable);
                    statements += asked;
                }
            });

        await SqlGuardGrid.RequireNoneLeft(ContainerLifecycle.ServerConnectionString!, databases);
        failures = Recorded(failures, untranslatable, setters: true, out var recorded);
        failures.Sort(StringComparer.Ordinal);
        Dump(failures);
        Console.WriteLine($"SQL guard grid, setters: {cells.Count} cells, {statements} statements, {recorded} EF Core cannot write, "
                        + $"{notRun.Count} cells that cannot exist, {failures.Count} disagreements, {clock.Elapsed.TotalSeconds:F0} s");
        foreach (var line in untranslatable.Order(StringComparer.Ordinal)) Console.WriteLine($"CANNOT WRITE {line}");

        Candidates.Verdict(nameof(SqlGuardGridTests), failures, $"{failures.Count} of {statements} setter statements", shown: 60,
                           method: nameof(EverySetterCell_WritesWhatMemoryBuilds_OrRefuses));
    }

    /// <summary>
    /// The statements EF Core cannot write, or writes as SQL PostgreSQL refuses for a reason that is not a guard's: a
    /// pattern over the failure line, and the reason. A statement EF Core cannot write that no entry names fails, and so
    /// does an entry no statement meets any more, so a cell EF Core learns to write moves into the grid.
    /// </summary>
    private static readonly (Regex Line, string Reason, bool Setter)[] CannotWrite =
    [
        (new(@"\| InvalidOperationException: The column '(LevelText|Value)' is stored through a value converter .*\| over LevelText "),
         "a type of the consumer's own over a double, written as text, stores another type than the set does: refused in translation, before any guard (#1012)", false),
        (new(@"\| Wrapped = .*\| untranslatable, InvalidOperationException: The following 'ExecuteUpdate' or 'ExecuteDelete' expression could not be translated.*\| over LevelText "),
         "a type of the consumer's own over a double, written as text, stores another type than the set does: refused in translation, before any guard (#1012)", true),
        (new(@"\| PostgreSQL 42883: operator does not exist: (double precision|real) [<>] (character varying|text) \| over (AsText|SmallText|LevelText) "),
         "EF Core compares a value converted to text by its provider value, so a float compared with it is compared with text", false),
        (new(@"\| v = arithmetic with a constant \(v \+ 0\) \| \[\w+\] \| PostgreSQL 42883: operator does not exist: character varying \+ (integer|numeric|real|double precision) \| over (AsText|SmallText) "),
         "EF Core does arithmetic on a converted column's provider value, text, which has no + with a number", false),
        (new(@"\| PostgreSQL 42804: UNION types character varying and [a-z ]+ cannot be matched \| over (AsText|SmallText|LevelText) "),
         "EF Core writes a set operation's constant arm by its CLR type, not by the converter of the other arm's column", false),
        (new(@"\| InvalidOperationException: Unable to translate set operations when both sides don't assign values to the same properties in the nominal type\.[^|]*\| over (Level|LevelText|Light) "),
         "EF Core cannot write a set operation over a consumer's type a value converter stores", false),
        (new(@"^FiniteFloatSql\.Setters \| copy Float64Set \| v = a (computed value \(CASE\)|scalar subquery) \| \[\w+\] \| InvalidOperationException: 'ExecuteUpdate' cannot set the value set 'Doc\.Set' inside a JSON column"),
         "the package refuses a value set ExecuteUpdate would write into a JSON column with to_jsonb (ExecuteUpdateJsonTests): not a float guard's cell", true),
        (new(@"\| v = a TPC type's own column, first \| \[\w+\] \| InvalidOperationException: Unhandled expression '\[Microsoft\.EntityFrameworkCore\.Query\.Internal\.TpcTablesExpression\]'"),
         "EF Core cannot write a TPC hierarchy in a scalar subquery of an ExecuteUpdate setter: the control setter, which no guard reads, fails the same way", true),
        (new(@"^\(control: no guard\) \| Copied = v \| .*\| PostgreSQL 42804: column ""Copied"" is of type double precision but expression is of type character varying \| over (AsText|SmallText) "),
         "EF Core writes a value converted to text into a double column as text: the control shows it, no guard is involved", true)
    ];

    /// <summary>
    /// The failures no <see cref="CannotWrite"/> entry names; an entry of this sweep that names none of them is a failure
    /// of its own, since EF Core writes the cell now and it belongs in the grid.
    /// </summary>
    private static List<string> Recorded(List<string> failures, List<string> untranslatable, bool setters, out int recorded)
    {
        var lines = failures.Concat(untranslatable.Select(line => $"{line}: EF Core cannot write it; record it in CannotWrite with the reason")).ToList();
        var left = lines.Where(line => !CannotWrite.Any(entry => entry.Line.IsMatch(line))).ToList();
        recorded = lines.Count - left.Count;
        left.AddRange(CannotWrite.Where(entry => entry.Setter == setters && !lines.Any(entry.Line.IsMatch))
                                 .Select(entry => $"CannotWrite '{entry.Line}' meets no statement any more: move the cells into the grid ({entry.Reason})"));
        return left;
    }

    /// <summary>The cell's filter over the table's row: the template with the question, the mapping and the context put in.</summary>
    private static Expression<Func<GridRow, bool>> Filter(LambdaExpression template, Cell cell, GridContext context)
    {
        var body = new Inliner(cell.Question.Linq, cell.Mapping, Expression.Constant(context)).Visit(template.Body);
        return Expression.Lambda<Func<GridRow, bool>>(body, template.Parameters[1]);
    }

    private static IQueryable<GridRow> Form(GridContext context, string form, Expression<Func<GridRow, bool>> filter)
        => Array.IndexOf(Forms, form) switch
        {
            0 => context.Rows.Where(filter),
            1 => context.Rows.Join(context.Rows, r => r.Id, s => s.Id, (r, s) => new Pair { R = r, S = s }).Where(OnJoined(filter)).Select(x => x.R),
            2 => context.Rows.Join(context.Rows.Where(filter), r => r.Id, s => s.Id, (r, s) => r),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
        };

    public sealed class Pair
    {
        public GridRow R { get; set; } = null!;

        public GridRow S { get; set; } = null!;
    }

    /// <summary>The filter asked of the joined row, <c>x =&gt; filter(x.S)</c>.</summary>
    private static Expression<Func<Pair, bool>> OnJoined(Expression<Func<GridRow, bool>> filter)
    {
        var pair = Expression.Parameter(typeof(Pair), "x");
        var body = new Replacer(new() { [filter.Parameters[0]] = Expression.Property(pair, nameof(Pair.S)) }).Visit(filter.Body);
        return Expression.Lambda<Func<Pair, bool>>(body, pair);
    }

    private static Task<string> Outcome(GridContext context, string statement, IQueryable<GridRow> rows) => statement switch
    {
        "SELECT"        => Run(async () => Ids(await rows.AsNoTracking().Select(r => r.Id).ToListAsync())),
        "ExecuteUpdate" => InTransaction(context, async () =>
        {
            var count   = await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Note, r => r.Note + 1));
            var changed = await context.Rows.AsNoTracking().Where(r => r.Note != 0).Select(r => r.Id).ToListAsync();
            return count == changed.Count ? Ids(changed) : $"{count} affected, {Ids(changed)} changed";
        }),
        _ => InTransaction(context, async () =>
        {
            var count   = await rows.ExecuteDeleteAsync();
            var left    = await context.Rows.AsNoTracking().Select(r => r.Id).ToListAsync();
            var removed = Enumerable.Range(1, 4).Except(left).ToList();
            return count == removed.Count ? Ids(removed) : $"{count} affected, {Ids(removed)} removed";
        })
    };

    private static async Task<string> Run(Func<Task<string>> statement)
    {
        try { return await statement(); }
        catch (Exception error) { return Classify(error); }
    }

    private static async Task<string> InTransaction(GridContext context, Func<Task<string>> statement)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        try { return await statement(); }
        catch (Exception error) { return Classify(error); }
        finally { await transaction.RollbackAsync(); }
    }

    private static string Classify(Exception error)
    {
        var outcome = Classified(error);
        if (outcome != Refused && Environment.GetEnvironmentVariable("VALUERANGES_GRID_DUMP") is { Length: > 0 } path)
            lock (DumpLock)
                if (Traced.Add(outcome.Length > 60 ? outcome[..60] : outcome))
                    File.AppendAllText(path + ".traces", error + Environment.NewLine + Environment.NewLine);
        return outcome;
    }

    private static readonly HashSet<string> Traced = [];

    private static string Classified(Exception error)
        => SqlGuardGrid.IsRefusal(error) ? Refused
         : SqlGuardGrid.IsMaybeNullRefusal(error) ? MaybeNull
         : SqlGuardGrid.IsUntranslatable(error) ? $"untranslatable, {SqlGuardGrid.Describe(error)}"
         : SqlGuardGrid.Describe(error);

    /// <summary>
    /// Writes every disagreement and every statement EF Core cannot write to the file <c>VALUERANGES_GRID_DUMP</c> names, for
    /// triage: the failure message shows the first lines only.
    /// </summary>
    private static void Dump(List<string> failures)
    {
        if (Environment.GetEnvironmentVariable("VALUERANGES_GRID_DUMP") is not { Length: > 0 } path) return;
        lock (DumpLock) File.AppendAllLines(path, failures.Select(f => "FAIL " + f));
    }

    private static readonly object DumpLock = new();

    internal static string Invariant(double value) => value.ToString(CultureInfo.InvariantCulture);
}
