using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Every step of the SQL processor answers the same for a <c>SELECT</c>, an <c>ExecuteUpdate</c> and an
/// <c>ExecuteDelete</c> of one filter, joined and not (#849).
/// </summary>
/// <remarks>
/// <para>
/// The steps run on the tree the provider's processor returns (<c>ValueRangesParameterBasedSqlProcessorFactory</c>).
/// For a delete, Npgsql's is a <c>PgDeleteExpression</c>, which shows a visitor its predicate and neither its table
/// nor its <c>USING</c> items: a float column was tested as a computed value (<c>22P02</c> on a stored <c>NaN</c>,
/// <c>42883</c> on the placeholder of a joined one), a <c>NaN</c> compared with a float length in a joined subquery
/// was not refused and deleted every joined row, and a joined <c>Union</c> reached the server as its placeholder.
/// A step that judged a statement by the node it expects could miss another the same way.
/// </para>
/// <para>
/// <b>The oracle</b> is the <c>SELECT</c> of the filter on its own: the rows it answers, or the error it raises. Each
/// statement must affect those rows (read back inside a transaction that is rolled back) or raise that error, in
/// three forms: the filter on the table, on a table joined to it, and inside a subquery joined to it. The filter is
/// asked with a <c>NaN</c> and with a number, over rows that hold numbers only and over rows where another tool
/// stored a <c>NaN</c> and an infinity in a plain column, so a step that refused everything fails here too.
/// </para>
/// <para>
/// <b>Generated:</b> each question names the step it depends on, and
/// <see cref="EveryStepOfTheProcessor_IsAsked"/> reads the steps from the processor's source, so a step added to the
/// pipeline fails here until it is asked or <see cref="NotAsked"/> says why it cannot be.
/// </para>
/// <para>
/// <b>A name is not enough:</b> a question must reach its step. Turning a step off for one kind of statement only, a
/// <c>DELETE</c>, an <c>UPDATE</c> or a <c>SELECT</c>, or for a joined <c>UPDATE</c>, fails this class for every step
/// (measured for #849; <c>delete-hides-its-tables-from-the-sql-steps</c> and
/// <c>empty-list-rewrite-skips-a-delete</c> are its seeds). Turning one off everywhere fails no row here, since the
/// <c>SELECT</c> loses it too: what each step answers is held by its own parity tests. The empty-list rewrite changes
/// no answer (#319), so its question asks the SQL every statement sends.
/// </para>
/// </remarks>
[TestClass]
public sealed class StatementGuardParityTests
{
    private const string Processor = "src/CodoMetis.ValueRanges.EFCore.PostgreSQL/Query/ValueRangesParameterBasedSqlProcessorFactory.cs";

    /// <summary>Steps of the processor no question here depends on, with the reason.</summary>
    private static readonly Dictionary<string, string> NotAsked = new(StringComparer.Ordinal)
    {
        ["LastDateUpdateRefusal.Check"] =
            "registers a check only where Npgsql.DisableDateTimeInfinityConversions is set, which is per process "
          + "(the InfinityDisabled project); it reads UPDATE setters only, and an UpdateExpression reaches the steps as EF Core built it, "
          + "which the joined setter questions here hold for the other setter steps",
        ["JsonRangeText.Rewrite"] =
            "changes no answer under the session this sweep runs in, and only the text of an UPDATE setter into a JSON document: "
          + "SessionTextGridTests holds it under each setting, from the row's own columns and a joined row's",
        ["DeleteStatement.Open"]  = "not a guard: the rebuild of Npgsql's DELETE this sweep holds",
        ["DeleteStatement.Close"] = "not a guard: the rebuild of Npgsql's DELETE this sweep holds",
        ["Statement.Known"]       = "refuses a root that is not a SELECT, an UPDATE or a DELETE, which no statement EF Core 11 sends reaches; "
                                  + "StatementKindRefusalTests hands it one (#871), and every question here passes through it",
        ["TableColumns.Restore"]  = "refuses nothing: it gives a column of a renumbered table its table's column back (#1060); RenumberedAliasParityTests "
                                  + "asks the guards that read it in every statement",
        ["FloatArithmetic.Rewrite"] = "refuses nothing: it types the float constants of a statement that asks a float range or set (#1016); "
                                  + "FloatStatementParityTests holds it in every statement",
        ["DecimalConversion.Rewrite"] = "refuses nothing: it converts a double or float to decimal as .NET does (#1078); "
                                  + "DecimalConversionParityTests holds it in every statement",
        ["Placeholder.Refuse"]    = "refuses a placeholder every step missed, which no question here leaves; FiniteFloatOperandKindTests "
                                  + "hands it one (#1018), and every question here passes through it"
    };

    private static readonly double[] Values = [double.NaN, 1.5];

    private static readonly string[] Forms = ["the table", "a table joined to it", "a subquery joined to it"];

    /// <summary>A filter that depends on one step of the processor.</summary>
    /// <param name="Step">The step, as the processor's source calls it.</param>
    /// <param name="Name">The filter as it reads in a message.</param>
    /// <param name="Filter">The filter, given the value of <c>@p</c>.</param>
    /// <param name="Sent">
    /// For a step whose answer does not change without it, what it guarantees in the SQL every statement sends: the
    /// problem with one command's text, or null.
    /// </param>
    private sealed record Question(string Step, string Name, Func<double, Expression<Func<GuardRow, bool>>> Filter, Func<string, string?>? Sent = null);

    private static readonly Float64Set More = Float64Set.From(2.0, 3.0);

    private static IEnumerable<Question> Questions()
    {
        Float64Range[] none = [];
        Float64Range[] some = [Float64Range.CreateFinite(5, 6)];

        yield return new("FiniteFloatSql.Columns", "Score.Contains(Plain)", _ => r => r.Score.Contains(r.Plain));
        yield return new("FiniteFloatSql.Columns", "Weights.Contains(Plain)", _ => r => r.Weights.Contains(r.Plain));
        yield return new("FiniteFloatSql.Columns", "Bands.Contains(Plain)", _ => r => r.Bands.Contains(r.Plain));
        yield return new("FiniteFloatSql.Columns", "Score.Contains(Plain + @p)", p => r => r.Score.Contains(r.Plain + p));
        yield return new("FiniteFloatSql.Columns", "Weights.Contains(Plain * @p)", p => r => r.Weights.Contains(r.Plain * p));
        // A float parameter where a double is taken reaches the operator behind a conversion (#851).
        yield return new("FiniteFloatSql.Columns", "Score.Contains(EF.Parameter((float)@p))", p => Widened((float)p, pf => r => r.Score.Contains(EF.Parameter(pf))));
        yield return new("FiniteFloatSql.Columns", "Weights.Contains(EF.Constant((float)@p))", p => Widened((float)p, pf => r => r.Weights.Contains(EF.Constant(pf))));
        // Elements held as text and as numeric through a value converter: tested by their store type (#850).
        yield return new("FiniteFloatSql.Columns", "Weights.Contains(Id < 2 ? Level : Fallback), text", _ => r => r.Weights.Contains(r.Id < 2 ? r.Level : r.Fallback));
        yield return new("FiniteFloatSql.Columns", "Score.Contains(Id < 2 ? Amount : Spare), numeric", _ => r => r.Score.Contains(r.Id < 2 ? r.Amount : r.Spare));
        // A double declared float, float(53) or as a domain keeps that name as its store type, and is still a number.
        yield return new("FiniteFloatSql.Columns", "Score.Contains(AsFloat + 0), float", _ => r => r.Score.Contains(r.AsFloat + 0));
        yield return new("FiniteFloatSql.Columns", "Score.Contains(AsFloat53 + 0), float(53)", _ => r => r.Score.Contains(r.AsFloat53 + 0));
        yield return new("FiniteFloatSql.Columns", "Score.Contains(AsDomain + 0), a domain", _ => r => r.Score.Contains(r.AsDomain + 0));
        yield return new("FiniteFloatSql.Columns", "Score.Contains(Id > 0 ? AsFloat : Plain), float first", _ => r => r.Score.Contains(r.Id > 0 ? r.AsFloat : r.Plain));
        // An element of a stored array column holds what the table stores (#853).
        yield return new("FiniteFloatSql.Columns", "Score.Contains(Arr[0])", _ => r => r.Score.Contains(r.Arr[0]));
        yield return new("FiniteFloatSql.Columns", "Arr.Any(v => Score.Contains(v))", _ => r => r.Arr.Any(v => r.Score.Contains(v)));
        yield return new("FiniteFloatSql.Columns", "Arr.Any(v => Score.Contains(v + @p))", p => r => r.Arr.Any(v => r.Score.Contains(v + p)));
        yield return new("FloatLengthWidening.Retype", "Score.Length < Plain * 0 + @p", p => r => r.Score.Length < r.Plain * 0 + p);
        yield return new("FloatLengthWidening.Retype", "Score.Length < Id + @p", p => r => r.Score.Length < r.Id + p);
        yield return new("EmptyCollectionRewriter.Rewrite", "@none.Any(x => x.Overlaps(Score))", _ => r => none.Any(x => x.Overlaps(r.Score)));
        yield return new("EmptyCollectionRewriter.Rewrite", "@some.Any(x => x.Overlaps(Score))", _ => r => some.Any(x => x.Overlaps(r.Score)));
        // The step's one change is latent (#319): an ordering column typed as the range sorts the no rows of an empty list
        // as well as an integer does, so no answer shows it, and the SQL each statement sends is asked instead.
        yield return new("EmptyCollectionRewriter.Rewrite", "@none.Where(x => x.Overlaps(Score)).FirstOrDefault() == null",
                         _ => r => none.Where(x => x.Overlaps(r.Score)).FirstOrDefault() == null, OrderedAsAnInteger);
        yield return new("ValueSetSqlGuard.Check", "Weights.Union(@more).Count == 3", _ => r => r.Weights.Union(More).Count == 3);
        yield return new("ValueSetSqlGuard.Check", "Weights.Intersect(@more).Count == 1", _ => r => r.Weights.Intersect(More).Count == 1);
        yield return new("ValueSetSqlGuard.Check", "Weights.Except(@more).Count == 1", _ => r => r.Weights.Except(More).Count == 1);
        yield return new("ValueSetSqlGuard.Check", "Weights.Add(Id + @p).Count == 3", p => r => r.Weights.Add(r.Id + p).Count == 3);
        yield return new("ValueSetSqlGuard.Check", "Codes.ToRangeSet().Contains(2)", _ => r => r.Codes.ToRangeSet().Contains(2));
        yield return new("ValueSetSqlGuard.Check", "Tags.Contains(Collate(Owner, case_insensitive))",
                         _ => r => r.Tags.Contains(EF.Functions.Collate(r.Owner, "case_insensitive")));
        yield return new("MultirangeCount.Expand", "Bands.Count == 2", _ => r => r.Bands.Count == 2);
        yield return new("SetElementSubquery.Expand", "Weights.Values.Any(w => w > Id + @p)", p => r => r.Weights.Values.Any(w => w > r.Id + p));
        yield return new("SetElementSubquery.Expand", "Weights.Values.Count(w => w > 1) == 1", _ => r => r.Weights.Values.Count(w => w > 1) == 1);
        // A bound compared with a timestamptz value (#1026). The session is in UTC here, where the conversion changes no
        // answer, so what each statement sends is asked too; TimestamptzOperandParityTests asks the answers outside UTC.
        yield return new("TimestampAtUtc.Rewrite", "Shift.LowerBound() == Started", _ => r => r.Shift.LowerBound() == r.Started, ConvertedInUtc);
        // A scaled span length is rejected in every statement, as in the SELECT (#967).
        yield return new("SpanLength.Check", "Stay.Length * (Plain + @p) > 1h", p => r => r.Stay.Length!.Value * (r.Plain + p) > TimeSpan.FromHours(1));
        yield return new("SpanLength.Check", "Stay.Length / Id > 1h", _ => r => r.Stay.Length!.Value / r.Id > TimeSpan.FromHours(1));
    }

    /// <summary>The ordering column of an empty list, <c>_ord</c>, is written as the integer it is for a list with elements.</summary>
    private static string? OrderedAsAnInteger(string sql)
        => !sql.Contains("AS _ord", StringComparison.Ordinal) ? "no _ord column"
         : Regex.Match(sql, @"NULL::[^,]+ AS _ord") is { Success: true } typed ? $"writes {typed.Value}"
         : null;

    private static string? ConvertedInUtc(string sql)
        => sql.Contains("AT TIME ZONE 'UTC'", StringComparison.Ordinal) ? null : "compares a timestamp with a timestamptz in the session's time zone";

    /// <summary>The filter over a captured <c>float</c>, so the query reads it as a closure member of that type.</summary>
    private static Expression<Func<GuardRow, bool>> Widened(float pf, Func<float, Expression<Func<GuardRow, bool>>> filter) => filter(pf);

    private sealed record Setter(string Step, string Name, Func<double, Action<UpdateSettersBuilder<GuardRow>>> Plain, Func<double, Action<UpdateSettersBuilder<Pair>>> Joined);

    private static IEnumerable<Setter> Setters()
    {
        yield return new("FiniteFloatSql.Setters", "Score = CreateUnboundedEnd(Plain + @p)",
                         p => s => s.SetProperty(r => r.Score, r => Float64Range.CreateUnboundedEnd(r.Plain + p)),
                         p => s => s.SetProperty(x => x.R.Score, x => Float64Range.CreateUnboundedEnd(x.S.Plain + p)));
        yield return new("FiniteFloatSql.Setters", "Score = CreateUnboundedStart(Plain)",
                         _ => s => s.SetProperty(r => r.Score, r => Float64Range.CreateUnboundedStart(r.Plain, true)),
                         _ => s => s.SetProperty(x => x.R.Score, x => Float64Range.CreateUnboundedStart(x.S.Plain, true)));
        yield return new("FiniteFloatSql.Setters", "Weights = Weights.Add(Plain + @p)",
                         p => s => s.SetProperty(r => r.Weights, r => r.Weights.Add(r.Plain + p)),
                         p => s => s.SetProperty(x => x.R.Weights, x => x.S.Weights.Add(x.S.Plain + p)));
        // A range held as text through a value converter is not a float range in SQL (#850).
        yield return new("FiniteFloatSql.Setters", "Final = Draft, text",
                         _ => s => s.SetProperty(r => r.Final, r => r.Draft),
                         _ => s => s.SetProperty(x => x.R.Final, x => x.S.Draft));
        yield return new("ValueSetSqlGuard.Check", "Doc.Tags = Tags",
                         _ => s => s.SetProperty(r => r.Doc.Tags, r => r.Tags),
                         _ => s => s.SetProperty(x => x.R.Doc.Tags, x => x.S.Tags));
    }

    [TestMethod]
    public void EveryStepOfTheProcessor_IsAsked()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, Processor));
        var process = source[source.IndexOf("public override Expression Process(", StringComparison.Ordinal)..];
        var steps = Regex.Matches(process, @"\b([A-Z]\w+)\.([A-Z]\w+)\(")
                         .Select(m => m.Value.TrimEnd('('))
                         .Where(step => !step.StartsWith("Dependencies.", StringComparison.Ordinal))
                         .ToHashSet(StringComparer.Ordinal);
        Assert.IsTrue(steps.Count >= 8, $"read {steps.Count} steps from {Processor}: {string.Join(", ", steps)}");

        var asked = Questions().Select(q => q.Step).Concat(Setters().Select(s => s.Step)).ToHashSet(StringComparer.Ordinal);
        var unasked = steps.Where(step => !asked.Contains(step) && !NotAsked.ContainsKey(step)).ToList();
        Assert.IsEmpty(unasked, $"Steps of the processor no question asks: {string.Join(", ", unasked)}");

        var stale = asked.Concat(NotAsked.Keys).Where(step => !steps.Contains(step)).ToList();
        Assert.IsEmpty(stale, $"Steps named here that the processor no longer has: {string.Join(", ", stale)}");
    }

    [TestMethod]
    public async Task EveryStatementOfAFilter_AffectsTheRowsItsSelectAnswers_JoinedOrNot()
    {
        ContainerLifecycle.RequireServer();
        var differences = new List<string>();
        var asked = 0;

        foreach (var (data, stored) in Datasets())
        {
            var connectionString = await Seed(stored);
            try
            {
                await using var context = new GuardContext(connectionString);
                foreach (var question in Questions())
                foreach (var p in Values)
                {
                    var filter    = question.Filter(p);
                    var what      = $"[{data}] {question.Step}: {question.Name}, @p = {p.ToString(CultureInfo.InvariantCulture)}";
                    var reference = await Select(context, Form(context, Forms[0], filter));

                    foreach (var form in Forms)
                    {
                        foreach (var (statement, outcome) in new (string, Func<Task<string>>)[]
                                 {
                                     ("SELECT", () => Select(context, Form(context, form, filter))),
                                     ("ExecuteUpdate", () => Update(context, Form(context, form, filter))),
                                     ("ExecuteDelete", () => Delete(context, Form(context, form, filter)))
                                 })
                        {
                            asked++;
                            context.Sent.Clear();
                            var answered = await outcome();
                            if (answered != reference)
                                differences.Add($"{what}; {statement} over {form}: {answered}; the SELECT over the table: {reference}");

                            // The command of the statement itself; an update or a delete reads its rows back after it.
                            if (question.Sent is { } sent && sent(context.Sent.FirstOrDefault() ?? "") is { } problem)
                                differences.Add($"{what}; {statement} over {form}: {problem}");
                        }
                    }
                }
            }
            finally
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
            }
        }

        Assert.IsEmpty(differences, $"{differences.Count} of {asked} statements:{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
    }

    [TestMethod]
    public async Task ExecuteUpdate_WritesTheSameFromAJoinedRow_AsFromItsOwn()
    {
        ContainerLifecycle.RequireServer();
        var differences = new List<string>();
        var asked = 0;

        foreach (var (data, stored) in Datasets())
        {
            var connectionString = await Seed(stored);
            try
            {
                await using var context = new GuardContext(connectionString);
                foreach (var setter in Setters())
                foreach (var p in Values)
                {
                    var what      = $"[{data}] {setter.Step}: {setter.Name}, @p = {p.ToString(CultureInfo.InvariantCulture)}";
                    var reference = await Written(context, () => context.Rows.ExecuteUpdateAsync(setter.Plain(p)));

                    foreach (var (form, pairs) in new (string, IQueryable<Pair>)[]
                             {
                                 (Forms[1], context.Rows.Join(context.Rows, r => r.Id, s => s.Id, (r, s) => new Pair { R = r, S = s })),
                                 (Forms[2], context.Rows.Join(context.Rows.Where(s => s.Id > 0), r => r.Id, s => s.Id, (r, s) => new Pair { R = r, S = s }))
                             })
                    {
                        asked++;
                        var written = await Written(context, () => pairs.ExecuteUpdateAsync(setter.Joined(p)));
                        if (written != reference)
                            differences.Add($"{what}; from {form}: {written}; from the row itself: {reference}");
                    }
                }
            }
            finally
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
            }
        }

        Assert.IsEmpty(differences, $"{differences.Count} of {asked} statements:{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
    }

    /// <summary>Rows that hold numbers only, and rows where another tool stored a <c>NaN</c> and an infinity in the plain column.</summary>
    private static IEnumerable<(string Name, string? Stored)> Datasets()
    {
        yield return ("numbers", null);
        yield return ("a stored NaN and -Infinity",
                      """UPDATE "Rows" SET "Plain" = 'NaN', "Level" = 'NaN', "Amount" = 'NaN', "Arr" = ARRAY['NaN', 1]::double precision[], "AsFloat" = 'NaN', "AsFloat53" = 'NaN', "AsDomain" = 'NaN' WHERE "Id" = 1; UPDATE "Rows" SET "Plain" = '-Infinity' WHERE "Id" = 4;""");
    }

    private static IQueryable<GuardRow> Form(GuardContext context, string form, Expression<Func<GuardRow, bool>> filter)
        => Array.IndexOf(Forms, form) switch
        {
            0 => context.Rows.Where(filter),
            1 => context.Rows.Join(context.Rows, r => r.Id, s => s.Id, (r, s) => new Pair { R = r, S = s }).Where(OnJoined(filter)).Select(x => x.R),
            2 => context.Rows.Join(context.Rows.Where(filter), r => r.Id, s => s.Id, (r, s) => r),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, null)
        };

    /// <summary>The filter asked of the joined row, <c>x =&gt; filter(x.S)</c>.</summary>
    private static Expression<Func<Pair, bool>> OnJoined(Expression<Func<GuardRow, bool>> filter)
    {
        var pair = Expression.Parameter(typeof(Pair), "x");
        var body = new Replacer(filter.Parameters[0], Expression.Property(pair, nameof(Pair.S))).Visit(filter.Body);
        return Expression.Lambda<Func<Pair, bool>>(body, pair);
    }

    private sealed class Replacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private static async Task<string> Select(GuardContext context, IQueryable<GuardRow> rows)
    {
        try { return Rows(await rows.AsNoTracking().Select(r => r.Id).ToListAsync()); }
        catch (Exception error) { return Describe(error); }
    }

    /// <summary>The rows an <c>ExecuteUpdate</c> changed, read back before its transaction is rolled back.</summary>
    private static Task<string> Update(GuardContext context, IQueryable<GuardRow> rows)
        => InTransaction(context, async () =>
        {
            var count   = await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Note, r => r.Note + 1));
            var changed = await context.Rows.AsNoTracking().Where(r => r.Note != 0).Select(r => r.Id).ToListAsync();
            return count == changed.Count ? Rows(changed) : $"{count} affected, {Rows(changed)} changed";
        });

    /// <summary>The rows an <c>ExecuteDelete</c> removed, read back before its transaction is rolled back.</summary>
    private static Task<string> Delete(GuardContext context, IQueryable<GuardRow> rows)
        => InTransaction(context, async () =>
        {
            var count   = await rows.ExecuteDeleteAsync();
            var left    = await context.Rows.AsNoTracking().Select(r => r.Id).ToListAsync();
            var removed = Enumerable.Range(1, 4).Except(left).ToList();
            return count == removed.Count ? Rows(removed) : $"{count} affected, {Rows(removed)} removed";
        });

    /// <summary>What an <c>ExecuteUpdate</c> wrote into every row, read back before its transaction is rolled back.</summary>
    private static Task<string> Written(GuardContext context, Func<Task<int>> update)
        => InTransaction(context, async () =>
        {
            var count = await update();
            var rows  = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
            return $"{count} affected; " + string.Join("; ", rows.Select(r => $"{r.Id}: {r.Score} {r.Weights} {r.Final} {r.Doc.Tags}"));
        });

    private static async Task<string> InTransaction(GuardContext context, Func<Task<string>> statement)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        try { return await statement(); }
        catch (Exception error) { return Describe(error); }
        finally { await transaction.RollbackAsync(); }
    }

    private static string Rows(IEnumerable<int> ids) => "rows [" + string.Join(",", ids.Order()) + "]";

    /// <summary>
    /// An error by where it was raised: PostgreSQL's code and message, or the type and message of the exception the
    /// library threw before the statement ran.
    /// </summary>
    private static string Describe(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is PostgresException postgres) return $"PostgreSQL {postgres.SqlState}: {postgres.MessageText}";

        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is ArgumentException) return $"{inner.GetType().Name}: {FirstLine(inner.Message)}";

        return $"{error.GetType().Name}: {FirstLine(error.Message)}";
    }

    private static string FirstLine(string message) => message.Split('\n')[0].Trim();

    private static async Task<string> Seed(string? stored)
    {
        var connectionString = await CompositionDatabase.Create("statement_guards");
        await using var seed = new GuardContext(connectionString);
        await seed.Database.ExecuteSqlRawAsync("CREATE DOMAIN my_float AS double precision");
        await seed.Database.EnsureCreatedAsync();
        seed.Rows.AddRange(
            Row(1, Float64Range.CreateUnboundedEnd(0), [Float64Range.CreateUnboundedEnd(0)], [1.0], 1, "a", "A"),
            Row(2, Float64Range.CreateFinite(0, 10), [Float64Range.CreateFinite(0, 1), Float64Range.CreateFinite(2, 10)], [1.0, 2.0], 2, "b", "B"),
            Row(3, Float64Range.Infinite, [Float64Range.Infinite], [1.0, 3.0], 3, "c", "x"),
            Row(4, Float64Range.CreateUnboundedStart(0), [Float64Range.CreateUnboundedStart(0)], [1.0, 4.0], -4, "d", "y"));
        await seed.SaveChangesAsync();
#pragma warning disable EF1002 // The literals of Datasets, never input.
        if (stored is not null) await seed.Database.ExecuteSqlRawAsync(stored);
#pragma warning restore EF1002
        return connectionString;
    }

    private static GuardRow Row(int id, Float64Range score, Float64Range[] bands, double[] weights, double plain, string tag, string owner) => new()
    {
        Id      = id,
        Score   = score,
        Bands   = Float64RangeSet.From(bands),
        Weights = Float64Set.From(weights),
        Plain   = plain,
        Codes   = Int32Set.From(id),
        Draft   = score,
        Arr      = [plain, 1],
        Level    = plain,
        Fallback = plain + 0.5,
        Amount   = plain,
        Spare    = 1,
        AsFloat   = plain,
        AsFloat53 = plain,
        AsDomain  = plain,
        Tags    = StringSet.From(tag),
        Owner   = owner,
        Doc     = new GuardDoc { Tags = StringSet.From(tag) }
    };

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    public sealed class GuardRow
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public double Plain { get; set; }

        public Int32Set Codes { get; set; } = Int32Set.Empty;

        public double[] Arr { get; set; } = [];

        /// <summary>Stored as text.</summary>
        public Float64Range Draft { get; set; } = Float64Range.Empty;

        /// <summary>Stored as text.</summary>
        public Float64Range Final { get; set; } = Float64Range.Empty;

        /// <summary>Stored as text.</summary>
        public double Level { get; set; }

        /// <summary>Stored as text.</summary>
        public double Fallback { get; set; }

        /// <summary>Stored as <c>numeric</c>.</summary>
        public double Amount { get; set; }

        /// <summary>Stored as <c>numeric</c>.</summary>
        public double Spare { get; set; }

        /// <summary>Declared <c>float</c>.</summary>
        public double AsFloat { get; set; }

        /// <summary>Declared <c>float(53)</c>.</summary>
        public double AsFloat53 { get; set; }

        /// <summary>Declared as a domain over <c>double precision</c>.</summary>
        public double AsDomain { get; set; }

        public DateTimeRange Shift { get; set; } = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1, 8, 0, 0), new DateTime(2026, 1, 1, 16, 0, 0), true, false);

        /// <summary><c>timestamp with time zone</c>: the start of <see cref="Shift"/> on the first row only.</summary>
        public DateTime Started { get => new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc).AddHours(Id - 1); private set { } }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public string Owner { get; set; } = "";

        public int Note { get; set; }

        /// <summary>An hour on every row: only the rejection of its scaled length is asked.</summary>
        public DateTimeRange Stay { get; set; } = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 10, 0, 0), true, false);

        public GuardDoc Doc { get; set; } = new();
    }

    public sealed class GuardDoc
    {
        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    public sealed class Pair
    {
        public GuardRow R { get; set; } = null!;

        public GuardRow S { get; set; } = null!;
    }

    private sealed class Recorder(List<string> sent) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            sent.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            sent.Add(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class GuardContext(string connectionString) : DbContext
    {
        public DbSet<GuardRow> Rows => Set<GuardRow>();

        /// <summary>The text of every command sent, in order.</summary>
        public List<string> Sent { get; } = [];

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                                 connectionString,
                                 npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()))
                             .AddInterceptors(new Recorder(Sent));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            var rows = modelBuilder.Entity<GuardRow>();
            rows.ToTable("Rows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            rows.Property(r => r.Draft).HasConversion(v => v.ToString(), v => Float64Range.Parse(v, null));
            rows.Property(r => r.Final).HasConversion(v => v.ToString(), v => Float64Range.Parse(v, null));
            rows.Property(r => r.Level).HasConversion<string>();
            rows.Property(r => r.Fallback).HasConversion<string>();
            rows.Property(r => r.Amount).HasConversion<decimal>();
            rows.Property(r => r.Spare).HasConversion<decimal>();
            rows.Property(r => r.AsFloat).HasColumnType("float");
            rows.Property(r => r.AsFloat53).HasColumnType("float(53)");
            rows.Property(r => r.AsDomain).HasColumnType("my_float");
        }
    }
}
