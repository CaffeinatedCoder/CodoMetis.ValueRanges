using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A <c>double</c> or <c>float</c> a statement converts to <c>decimal</c> beside a decimal or float range or set is the
/// <c>decimal</c> the running .NET converts it to (#1074): value by value over a generated set, and row by row for every form
/// that brings one to a range, a set, a <c>decimal</c> column or a setter, at the bound memory computes. Every expected value
/// comes from the runtime, never from a literal: the compiler folds <c>(decimal)0.1</c> with the runtime it runs on.
/// </summary>
[TestClass]
public sealed class DecimalConversionParityTests
{
    private static readonly DecimalRange Wide = DecimalRange.CreateFinite(-1e20m, 1e20m, true, true);

    /// <summary>
    /// Whether the running .NET converts every digit, as .NET 11 does. The tests run on both: .NET 10 keeps 15 digits of a
    /// <c>double</c>, as PostgreSQL does, and seven of a <c>float</c>.
    /// </summary>
    private static readonly bool IsExact = (decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A) != 0.1m;

    /// <summary>
    /// A <c>double</c> .NET 10 and PostgreSQL convert alike. .NET 10 scales it before it rounds, so the last of the 15 digits can be
    /// another one where it has 16 or more; the query keeps PostgreSQL's (<c>docs/migration.md</c>).
    /// </summary>
    private static double Alike(double value) => IsExact ? value : double.Parse(value.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>Bound as a parameter: EF Core inlines a <c>static readonly</c> field as a constant.</summary>
    private static decimal Captured { get; } = 0.1m;

    /// <summary>
    /// Ordinary decimals, one to twenty digits, halves of the last digit kept, exact ties at the 28th fraction digit, every
    /// magnitude from below the smallest <c>decimal</c> to above the largest, the values around each threshold where the number
    /// of digits changes, and what has no <c>decimal</c>.
    /// </summary>
    private static IEnumerable<double> Values()
    {
        var random = new Random(1074);
        for (var i = 0; i <= 400; i++) yield return i / 100.0;
        for (var digits = 1; digits <= 20; digits++)
            for (var i = 0; i < 25; i++)
                yield return double.Parse(string.Concat(Enumerable.Range(0, digits).Select(at => (char)('0' + random.Next(at == 0 ? 1 : 0, 10)))) + "E" + random.Next(-digits - 6, 8), CultureInfo.InvariantCulture);
        for (var i = 0; i < 300; i++) yield return Math.ScaleB((double)(random.NextInt64(1L << random.Next(1, 52)) | 1), -29);
        for (var i = 0; i < 300; i++) yield return random.NextInt64(1_000_000, 9_999_999) + 0.5;
        for (var i = 0; i < 1500; i++) yield return Math.ScaleB(1 + random.NextDouble(), random.Next(-100, 97));
        for (var exponent = -29; exponent <= 28; exponent++)
            foreach (var at in new[] { 7.9228162514264337593543950335 * Math.Pow(10, exponent), double.Parse("1E" + exponent, CultureInfo.InvariantCulture), double.Parse("5E" + exponent, CultureInfo.InvariantCulture) })
                foreach (var near in new[] { at, Math.BitIncrement(at), Math.BitDecrement(at) })
                    yield return near;
        foreach (var edge in new[] { 0.0, double.NegativeZero, double.Epsilon, 1e-310, double.MaxValue, Math.ScaleB(1, 96), Math.BitDecrement(Math.ScaleB(1, 96)), double.NaN, double.PositiveInfinity }) yield return edge;
    }

    [TestMethod]
    public async Task ADoubleOrFloat_IsTheDecimalTheRunningDotNetConvertsItTo()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("decimal_values");
        await using var context = new ValuesContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        foreach (var (value, index) in Values().SelectMany(value => new[] { value, -value }).Distinct().Select((value, index) => (value, index)))
            context.Rows.Add(new Value { Id = index, Double = value, Single = (float)value });
        await context.SaveChangesAsync();
        var rows = await context.Rows.AsNoTracking().OrderBy(row => row.Id).ToListAsync();

        // Read as text, so a value no decimal holds is seen as well: it keeps the cast, and nothing raises.
        var read = await context.Rows.Where(row => row.Prices.Contains(row.Price)).OrderBy(row => row.Id)
                                .Select(row => new { Double = ((decimal)row.Double).ToString(), Single = ((decimal)row.Single).ToString() }).ToListAsync();
        Assert.HasCount(rows.Count, read);

        var (wrong, texts, outside) = (new List<string>(), 0, 0);
        for (var i = 0; i < rows.Count; i++)
        {
            Held($"(decimal){rows[i].Double:R}", rows[i].Double, () => (decimal)rows[i].Double, read[i].Double);
            Held($"(decimal){rows[i].Single:R}f", rows[i].Single, () => (decimal)rows[i].Single, read[i].Single);
        }

        void Held(string what, double value, Func<decimal> memory, string stored)
        {
            decimal expected;
            try { expected = memory(); }
            catch (OverflowException) { outside++; return; }

            // One in the last of the 15 digits, or beyond the 28 fraction digits of a decimal, which numeric has more of.
            var apart = IsExact || what.EndsWith('f') ? 0m : Math.Abs(expected) * 1e-14m + 1e-28m;
            if (!decimal.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out var answered) || Math.Abs(answered - expected) > apart) wrong.Add($"{what}: {expected} / {stored}");
            // With .NET's scale: 1.25, and 2.3333333333333334813630699500 with its zeros.
            // .NET 10 gives some floats a zero more, 0.010 for 0.01f; the query gives none a zero, as 10.8.0.
            else if (!IsExact && what.EndsWith('f') && stored != Text(stored)) wrong.Add($"{what}, its text: {stored}");
            else if (IsExact && Math.Abs(value) > 1e-20 && ++texts > 0 && stored != expected.ToString(CultureInfo.InvariantCulture)) wrong.Add($"{what}, its text: {expected} / {stored}");
        }

        Assert.IsEmpty(wrong, $"{wrong.Count} of {rows.Count * 2} differ:{Environment.NewLine}{string.Join(Environment.NewLine, wrong.Take(20))}");
        Assert.IsGreaterThan(4000, rows.Count);
        if (IsExact) Assert.IsGreaterThan(500, texts);
        Assert.IsGreaterThan(20, outside);
        await Closed(connectionString);
    }

    /// <summary>
    /// A <c>decimal</c> of the row. <c>Amount</c> is kept as <c>double precision</c>, <c>Small</c> as <c>real</c>, <c>Stored</c> as
    /// <c>numeric</c>.
    /// </summary>
    private static readonly (string Name, Expression<Func<Row, decimal>> Value)[] Forms =
    [
        ("(decimal)Double", r => (decimal)r.Double), ("(decimal)Single", r => (decimal)r.Single), ("ToDecimal", r => Convert.ToDecimal(r.Double)), ("Amount", r => r.Amount), ("Small", r => r.Small),
        ("(decimal)Double * 1.1m", r => (decimal)r.Double * 1.1m), ("(decimal)Double / 3m", r => (decimal)r.Double / 3m), ("(decimal)Double + Stored", r => (decimal)r.Double + r.Stored), ("-(decimal)Double", r => -(decimal)r.Double), ("nested", r => ((decimal)r.Double + 1m) * 1.1m / 3m),
        ("(decimal)(Double * 1.1)", r => (decimal)(r.Double * 1.1)), ("(decimal)(Double + Single)", r => (decimal)(r.Double + r.Single)), ("(decimal)(Single + 0.1f)", r => (decimal)(r.Single + 0.1f)), ("(decimal)(double)(Single * 0.3f)", r => (decimal)(double)(r.Single * 0.3f)), ("(decimal)Sqrt", r => (decimal)Math.Sqrt(Math.Abs(r.Double))),
        ("a condition over both", r => r.Id % 2 == 0 ? r.Amount : r.Stored), ("a condition over a cast", r => r.Id % 2 == 0 ? (decimal)r.Double : 0.1m),
        ("Maybe ?? 0.1m", r => r.Maybe ?? 0.1m), ("Maybe ?? Stored", r => r.Maybe ?? r.Stored), ("Maybe ?? @p", r => r.Maybe ?? Captured), ("a condition over a parameter", r => r.Id % 2 == 0 ? Captured : r.Amount), ("(decimal?)Nullable ?? Amount", r => (decimal?)r.Nullable ?? r.Amount),
        ("Max(Amount, Stored)", r => Math.Max(r.Amount, r.Stored)), ("Min(Small, Amount)", r => Math.Min(r.Small, r.Amount)),
        ("Round of a cast", r => Math.Round((decimal)r.Single)), ("Round of a cast, one digit", r => Math.Round((decimal)r.Double, 1)), ("Floor of a cast", r => Math.Floor((decimal)r.Double)), ("(int) of a cast", r => (int)(decimal)r.Single), ("Convert.ToInt32 of a cast", r => Convert.ToInt32((decimal)r.Single)),
        ("Document.Amount", r => r.Document.Amount), ("(decimal)Document.Double", r => (decimal)r.Document.Double), ("(decimal)Values[0]", r => (decimal)r.Values[0]),
        ("(decimal)Kept", r => (decimal)r.Kept), ("(decimal)KeptSingle", r => (decimal)r.KeptSingle), ("(decimal)(double)Amount", r => (decimal)(double)r.Amount),
        ("a bound", r => DecimalRange.CreateFinite((decimal)r.Double, 1_000_000_000m, true, true).LowerBound()!.Value * 1.1m),
        ("(decimal)(Nullable ?? Single) as a library builds it", Unconverted((_, picked) => picked)), ("such a pick in a condition", Unconverted((r, picked) => r.Id % 2 == 0 ? picked : r.Double))
    ];

    /// <summary>The C# compiler converts <c>Single</c> to <c>double</c> here. <c>Expression.Coalesce</c> does not ask for it, and EF Core then calls the whole a <c>float</c>.</summary>
    private static Expression<Func<Row, decimal>> Unconverted(Expression<Func<Row, double, double>> within)
    {
        var row    = within.Parameters[0];
        var picked = Expression.Coalesce(Expression.Property(row, nameof(Row.Nullable)), Expression.Property(row, nameof(Row.Single)));
        return Expression.Lambda<Func<Row, decimal>>(Expression.Convert(ReplacingExpressionVisitor.Replace(within.Parameters[1], picked, within.Body), typeof(decimal)), row);
    }

    private static readonly HashSet<string> LongOnDotNet10 =
        ["(decimal)(Double * 1.1)", "(decimal)(Double + Single)", "(decimal)Sqrt", "(decimal)(double)(Single * 0.3f)", "(decimal)Double / 3m", "nested", "Round of a cast, one digit"];

    /// <summary>
    /// Those that can raise themselves, so a filter that asks about one keeps PostgreSQL's cast (<c>ConditionOrder</c>): computed in
    /// <c>double precision</c> or <c>real</c>, which overflow, or cast to an integer.
    /// </summary>
    private static readonly string[] Raising =
        ["(decimal)(Double * 1.1)", "(decimal)(Double + Single)", "(decimal)(Single + 0.1f)", "(decimal)(double)(Single * 0.3f)", "(decimal)Sqrt", "(int) of a cast", "Convert.ToInt32 of a cast"];

    /// <summary>A column kept as <c>double precision</c> or <c>real</c>, or picked beside one: <c>+ 1m</c> is computed in it.</summary>
    private static readonly string[] KeptOnes =
        ["Amount", "Small", "Document.Amount", "a condition over both", "a condition over a parameter", "Maybe ?? 0.1m", "Maybe ?? Stored", "Maybe ?? @p", "(decimal?)Nullable ?? Amount", "Max(Amount, Stored)", "Min(Small, Amount)"];

    /// <summary>
    /// Before each form is asked, <c>Target</c>, the bounds of the ranges and the set are set to what memory computes for it, so a
    /// value off by one in its last digit answers another way.
    /// </summary>
    [TestMethod]
    [DataRow(0), DataRow(1), DataRow(2), DataRow(3)]
    public async Task AConvertedDecimal_AnswersAsMemoryDoes_InEveryForm(int part)
    {
        ContainerLifecycle.RequireServer();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await CompositionDatabase.Create("decimal_forms");
        await using var context = new FormsContext(connectionString);
        await using var plain   = new FormsContext(connectionString, isPlain: true);
        await Seed(context);
        var (found, compared) = (new List<string>(), 0);

        foreach (var (name, form) in Forms.Where((_, index) => index % 4 == part))
        {
            // Computed with more digits than .NET 10 and PostgreSQL convert alike, or divided, where numeric keeps fewer than decimal.
            if (!IsExact && LongOnDotNet10.Contains(name)) continue;

            // On this line a range asked about a decimal kept as another type has no operator, as in 10.8.0.
            var refused = name.Contains("Amount") || name.Contains("Small") || name.Contains("Maybe") || name.Contains("both") || name.Contains("over a parameter");
            var rows = await Aimed(context, form);

            async Task Filter(string what, Expression<Func<Row, decimal, bool>> question)
            {
                var filter = On(form, question);
                // x + 1m of a column kept as double precision is computed in it.
                if (Raising.Contains(name) || what == "a factory" && KeptOnes.Contains(name)) await Same(what, c => c.Rows.Where(filter).Select(r => r.Id));
                else await Agree(what, async () => await context.Rows.Where(filter).Select(r => r.Id).ToListAsync(), () => rows.Where(filter.Compile()).Select(r => r.Id));
            }

            // As the statement without this step answers, or fails: 10.8.0 has no numrange over a double precision.
            async Task Same(string what, Func<FormsContext, IQueryable<int>> query)
            {
                compared++;
                var answered = await Answered(context);
                DecimalConversion.IsOff.Value = true;
                if (await Answered(plain) != answered) found.Add($"{name}, {what}: not as before");
                DecimalConversion.IsOff.Value = false;

                async Task<string> Answered(FormsContext asked)
                {
                    try { return string.Join(' ', (await query(asked).ToListAsync()).Order()); }
                    catch (PostgresException e) { return e.SqlState; }
                }
            }

            async Task Agree<T>(string what, Func<Task<List<T>>> database, Func<IEnumerable<T>> memory)
            {
                var expected = memory().Select(Text).Order(StringComparer.Ordinal).ToList();
                compared++;
                try
                {
                    var answered = (await database()).Select(Text).Order(StringComparer.Ordinal).ToList();
                    if (!expected.SequenceEqual(answered)) found.Add($"{name}, {what}: {expected.Except(answered).Count()} missing, {answered.Except(expected).Count()} extra; {expected.Except(answered).FirstOrDefault()} / {answered.Except(expected).FirstOrDefault()}");
                }
                catch (InvalidCastException) when (refused && what == "clamped") { }
                catch (PostgresException e) when (refused && e.SqlState == PostgresErrorCodes.UndefinedFunction && what is not ("a set" or "a set with it" or "a decimal" or "a JSON property" or "== a stored one" or "a stored one <= it" or "a list" or "a bound == it" or "a bound >= it")) { }
                catch (Exception e) { found.Add($"{name}, {what}: {e.GetBaseException().Message.Split('\n')[0]}"); }
            }

            async Task Project<T>(string what, Expression<Func<Row, decimal, T>> of)
            {
                var projection = Kept(On(form, of));
                await Agree(what, async () => await context.Rows.Where(r => Wide.Contains(r.Target)).Select(projection).ToListAsync(), () => rows.Select(projection.Compile()));
            }

            async Task Store<T>(string what, Expression<Func<Row, T>> property, Expression<Func<Row, decimal, T>> of)
            {
                var (set, read) = (On(form, of), property.Compile());
                var compute = set.Compile();
                await using var transaction = await context.Database.BeginTransactionAsync();
                await Agree(what, async () =>
                {
                    await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(property, set));
                    return (await context.Rows.AsNoTracking().ToListAsync()).Select(r => new Pair<T>(r.Id, read(r))).ToList();
                }, () => rows.Select(r => new Pair<T>(r.Id, compute(r))));
                await transaction.RollbackAsync();
            }

            await Filter("starts at it", (r, x) => r.From.Contains(x));
            await Filter("ends at it", (r, x) => r.To.Contains(x));
            await Filter("not above it", (r, x) => !r.Above.Contains(x));
            await Filter("a set", (r, x) => r.Set.Contains(x));
            await Filter("a range set", (r, x) => r.Ranges.Contains(x));
            await Filter("a factory", (r, x) => DecimalRange.CreateFinite(x, x + 1m, true, false).Contains(r.Target));
            await Filter("a bound == it", (r, x) => r.From.LowerBound() == x);
            await Filter("a bound >= it", (r, x) => r.To.UpperBound() >= x);
            await Filter("== a stored one", (r, x) => Wide.Contains(r.Target) && x == r.Target);
            await Filter("a stored one <= it", (r, x) => Wide.Contains(r.Target) && r.Target <= x);
            await Filter("a list", (r, x) => Wide.Contains(r.Target) && new[] { x, -7m }.Contains(r.Target));
            await Filter("in a condition", (r, x) => (r.From.Contains(x) ? 1 : 0) == 1);
            await Project("clamped", (r, x) => r.To.Clamp(x));
            await Project("a range", (r, x) => DecimalRange.CreateUnboundedEnd(x, true));
            await Project("a set with it", (r, x) => r.Set.Add(x).Count);
            await Store("a decimal", r => r.Stored, (r, x) => x);
            await Store("a range", r => r.Range, (r, x) => DecimalRange.CreateUnboundedEnd(x, true));
            await Store("a set", r => r.Set, (r, x) => r.Set.Add(x));
            // Copied out of the document as the text it holds, EF Core's own.
            if (name != "Document.Amount") await Store("a JSON property", r => r.Document.Exact, (r, x) => x);

            var max = On(form, (r, x) => x);
            var contains = Within(max, context.Rows);
            if (Raising.Contains(name)) await Same("a subquery", c => c.Rows.Where(Within(max, c.Rows)).Select(r => r.Id));
            else await Agree("a subquery", async () => await context.Rows.Where(contains).Select(r => r.Id).ToListAsync(), () => rows.Select(r => r.Id));

            var delete  = On(form, (r, x) => r.From.Contains(x));
            var deleted = delete.Compile();
            if (Raising.Contains(name)) continue;
            await using var deleting = await context.Database.BeginTransactionAsync();
            await Agree("ExecuteDelete", async () => { await context.Rows.Where(delete).ExecuteDeleteAsync(); return await context.Rows.Select(r => r.Id).ToListAsync(); }, () => rows.Where(r => !deleted(r)).Select(r => r.Id));
            await deleting.RollbackAsync();
        }

        Assert.IsEmpty(found, $"{found.Count} of {compared} differ from memory:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(40))}");
        Assert.IsGreaterThan(IsExact ? 160 : 120, compared);
        await Closed(connectionString);
    }

    /// <summary>
    /// What is selected, grouped or added up as a <c>numeric</c>: <c>numeric</c> holds more digits of a sum or product than a
    /// <c>decimal</c>, which Npgsql refuses to read.
    /// </summary>
    [TestMethod]
    public async Task WhatIsComputedFromAConvertedDouble_IsRoundedAsDecimalRoundsIt()
    {
        ContainerLifecycle.RequireServer();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await CompositionDatabase.Create("decimal_digits");
        await using var context = new FormsContext(connectionString);
        await Seed(context);
        var rows = await Aimed(context, r => (decimal)r.Double);
        var found = new List<string>();

        async Task Agree<T>(string what, Func<IQueryable<Row>, IQueryable<T>> query)
        {
            // With every zero at the end: the scale is part of what .NET gives.
            var expected = query(rows.AsQueryable()).AsEnumerable().Select(Whole).Order(StringComparer.Ordinal).ToList();
            var answered = (await query(context.Rows.AsNoTracking().Where(r => Wide.Contains(r.Target))).ToListAsync()).Select(Whole).Order(StringComparer.Ordinal).ToList();
            if (!expected.SequenceEqual(answered)) found.Add($"{what}: {expected.Except(answered).FirstOrDefault()} / {answered.Except(expected).FirstOrDefault()}");
        }

        await Agree("a product", q => q.Select(r => new { r.Id, X = (decimal)r.Double * 1.1m }));
        await Agree("a product with a half", q => q.Select(r => new { r.Id, X = (decimal)r.Double * 0.5m }));
        await Agree("a quotient", q => q.Select(r => new { r.Id, X = (decimal)r.Double / 2m }));
        await Agree("a remainder", q => q.Where(r => r.Double != 0).Select(r => new { r.Id, X = 0.50m % (decimal)r.Double, Y = (decimal)r.Double % 7m }));
        await Agree("a sum", q => q.Select(r => new { r.Id, X = (decimal)r.Double + 0.1m }));
        await Agree("a difference", q => q.Select(r => new { r.Id, X = 0.1m - (decimal)r.Double }));
        await Agree("a product over a derived table", q => q.OrderBy(r => r.Id).Select(r => new { r.Id, V = (decimal)r.Double }).Take(100).Select(x => new { x.Id, X = x.V * 1.1m }));
        await Agree("a grouping key", q => q.GroupBy(r => (decimal)r.Double).Select(g => new { g.Key, N = g.Count() }));
        await Agree("a computed grouping key", q => q.GroupBy(r => (decimal)r.Double * 1.1m).Select(g => new { g.Key, N = g.Count() }));
        await Agree("a key computed with", q => q.GroupBy(r => (decimal)r.Double).Select(g => new { g.Key, X = g.Key * 1.1m, N = g.Count() }));
        await Agree("Sum of one", q => q.GroupBy(r => r.Id).Select(g => new { g.Key, X = g.Sum(r => (decimal)r.Double * 1.1m) }));
        await Agree("Average of one", q => q.GroupBy(r => r.Id).Select(g => new { g.Key, X = g.Average(r => (decimal)r.Double) }));
        await Agree("Max", q => q.GroupBy(r => r.Id % 7).Select(g => new { g.Key, X = g.Max(r => (decimal)r.Double) }));
        await Agree("Distinct and ordered", q => q.Select(r => (decimal)r.Double * 1.1m).Distinct().OrderBy(x => x).Take(50));

        await Agree("a cast", q => q.Select(r => new { r.Id, X = (decimal)r.Double, Y = (decimal)r.Single }));

        // Nullable ?? Single without the compiler's conversion is a double that EF Core calls a float, also after an aggregate, a subquery or a DISTINCT.
        var row    = Expression.Parameter(typeof(Row), "r");
        var picked = Expression.Lambda<Func<Row, double>>(Expression.Coalesce(Expression.Property(row, nameof(Row.Nullable)), Expression.Property(row, nameof(Row.Single))), row);
        await Agree("the largest of such picks", q => q.GroupBy(r => r.Id % 7).Select(g => new { g.Key, X = (decimal)g.AsQueryable().Max(picked) }));
        await Agree("such a pick of another row", q => q.Select(r => new { r.Id, X = (decimal)q.Where(o => o.Id == r.Id).Select(picked).FirstOrDefault() }));
        await Agree("such picks, each once", q => q.Select(picked).Distinct().Select(x => (decimal)x));
        await Agree("such picks of a derived table", q => q.OrderBy(r => r.Id).Take(60).Select(picked).OrderBy(x => x).Take(50).Select(x => (decimal)x + 0.5m));
        await Agree("the text of a cast and a quotient", q => q.Select(r => new { r.Id, X = ((decimal)r.Double).ToString() + "/" + ((decimal)r.Double / 4m).ToString() }));
        if (IsExact) await Agree("a quotient of two casts", q => q.Where(r => r.Id % 8 != 4).Select(r => new { r.Id, X = (decimal)r.Double / (decimal)r.Id }));
        if (IsExact) await Agree("rounded", q => q.Select(r => new { r.Id, X = Math.Round((decimal)r.Double), Y = Math.Floor((decimal)r.Double), Z = (int)(decimal)(r.Double / 1e4), Q = Convert.ToInt64((decimal)r.Double) }));

        await Agree("a product of a Length", q => q.Select(r => new { r.Id, X = DecimalRange.CreateFinite((decimal)r.Double, (decimal)r.Double + 1.5m, true, true).Length!.Value * 1.1m }));

        // Memory rounds after each addition, the database once: a sum of many can differ in its last digits, and is read.
        var sums = await context.Rows.Where(r => Wide.Contains(r.Target)).GroupBy(r => r.Id % 7).Select(g => new { g.Key, X = g.Sum(r => (decimal)r.Double) }).ToListAsync();
        foreach (var sum in sums) Assert.IsLessThan(1e-18m, Math.Abs(sum.X - rows.Where(r => r.Id % 7 == sum.Key).Sum(r => (decimal)r.Double)));

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(connectionString);
    }

    /// <summary>
    /// What computes with a value is left alone (the review of PR #1145): halves round as they did or as .NET rounds them, an
    /// aggregate counts its own group, a column kept as <c>double precision</c> is computed with as it is kept, a column that keeps a
    /// <c>double</c> as <c>numeric</c> gets a <c>double</c>'s digits, and a function that may answer anew is called once a row.
    /// </summary>
    [TestMethod]
    public async Task WhatComputesWithAConvertedValue_AnswersAsBefore()
    {
        ContainerLifecycle.RequireServer();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await CompositionDatabase.Create("decimal_operators");
        await using var context = new FormsContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync("CREATE SEQUENCE ticks; CREATE FUNCTION ticked_single(v real) RETURNS real LANGUAGE sql VOLATILE AS 'SELECT (v + 0 * nextval(''ticks''))::real'; CREATE FUNCTION ticked(v double precision) RETURNS double precision LANGUAGE sql VOLATILE AS 'SELECT v + 0 * nextval(''ticks'')'");
        double[] values = [0.5, 1.5, 2.5, -2.5, 3.5, 123456.5, -0.25, 4, 100, 0.125, 1e13, 7, 7.7e17, 0.1, 1.234567];
        for (var i = 0; i < values.Length; i++)
            context.Rows.Add(new Row
            {
                Id = i + 1, Double = values[i], Single = (float)values[i], Amount = (decimal)values[i], Small = (decimal)(float)values[i], Maybe = i % 3 == 0 ? null : (decimal)values[i], Stored = i switch { 12 => 770_000_000_000_000_000.5m, 7 => 4.00m, _ => i % 4 == 0 ? (decimal)values[i] : i },
                Divisor = i % 4 == 0 ? 1m : 0m, Scaled = i == 10 ? 99_999_999m : Math.Clamp(Math.Round((decimal)values[i], 2), -99_999_999m, 99_999_999m), Third = (decimal)(values[i] / 3), Values = [values[i]], From = DecimalRange.CreateFinite(-1e20m, 1e20m, true, true), Document = new Held { Amount = (decimal)values[i] }
            });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var rows  = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var found = new List<string>();

        async Task Agree<T>(string what, Func<IQueryable<Row>, IQueryable<T>> query)
        {
            var expected = query(rows.AsQueryable()).AsEnumerable().Select(Whole).Order(StringComparer.Ordinal).ToList();
            try
            {
                var answered = (await query(context.Rows.AsNoTracking().Where(r => Wide.Contains(r.Target))).ToListAsync()).Select(Whole).Order(StringComparer.Ordinal).ToList();
                if (!expected.SequenceEqual(answered)) found.Add($"{what}: {expected.Except(answered).FirstOrDefault()} / {answered.Except(expected).FirstOrDefault()}");
            }
            catch (Exception e) { found.Add($"{what}: {e.GetBaseException().Message.Split('\n')[0]}"); }
        }

        var even = DecimalSet.From([2m, 4m, -2m, 0m, 123456m]);
        await Agree("Round of a kept one, in a set", q => q.Select(r => new { r.Id, X = even.Contains(Math.Round(r.Amount)), Y = even.Contains(Math.Round(r.Small)) }));
        await Agree("a quotient of a float", q => q.Where(r => r.Id != 13).Select(r => new { r.Id, X = (decimal)r.Single / 3m }));
        // Half of the 28th digit, to the even one, and 34 digits, which no decimal holds.
        await Agree("a product of a float with a half", q => q.Where(r => r.Id != 13).Select(r => new { r.Id, X = (decimal)r.Single * 1.0000000000000000000000000001m }));
        Assert.AreEqual("0.5", (await context.Rows.Where(r => Wide.Contains(r.Target) && r.Id == 15).Select(r => 0.5m % (decimal)r.Single).ToListAsync()).Single().ToString(CultureInfo.InvariantCulture), "a remainder smaller than its divisor");
        await Agree("Round and integers of a float", q => q.Where(r => r.Id != 11 && r.Id != 13).Select(r => new { r.Id, X = Math.Round((decimal)r.Single), Y = Math.Round((decimal)r.Single, 1), A = (int)(decimal)r.Single, C = Convert.ToInt32((decimal)r.Single), E = (int)((decimal)r.Single * 1.5m) }));
        // On .NET 10 a double keeps PostgreSQL's cast, and so what is around it, as in 10.8.0.
        if (IsExact) await Agree("Round of a cast", q => q.Select(r => new { r.Id, X = Math.Round((decimal)r.Single), Y = Math.Round((decimal)r.Double, 1) }));
        if (IsExact) await Agree("casts to integers", q => q.Where(r => r.Id != 11 && r.Id != 13).Select(r => new { r.Id, A = (int)(decimal)r.Single, B = (long)(decimal)r.Double, C = Convert.ToInt32((decimal)r.Single), D = Convert.ToInt64((decimal)r.Double), E = (int)((decimal)r.Double * 1.5m) }));
        await Agree("a sum by count(*)", q => q.GroupBy(r => r.Id % 3).Select(g => new { g.Key, X = (decimal)(g.Sum(r => r.Single) / g.Count()), Y = (decimal)(g.Sum(r => r.Double) / g.Count() * 2 + 1) }));
        await Agree("a decimal sum by count(*)", q => q.GroupBy(r => r.Id % 3).Select(g => new { g.Key, X = g.Sum(r => (decimal)r.Double) / g.Count(), Y = g.Sum(r => (decimal)r.Double) * g.Count() + 1m }));
        if (IsExact) await Agree("beside a filtered count", q => q.GroupBy(r => r.Id % 3).Select(g => new { g.Key, X = g.Sum(r => (decimal)r.Double) / g.Count(r => r.Id > 2) }));
        await Agree("a group kept by its average", q => q.GroupBy(r => r.Id % 3).Where(g => g.Sum(r => (decimal)r.Double) / g.Count() > 100m).Select(g => g.Key));
        await Agree("a correlated count", q => q.Select(r => new { r.Id, X = (decimal)r.Double * q.Count(o => o.Id < r.Id) }));
        await Agree("a kept one, computed and compared", q => q.Where(r => r.Id != 13).Where(r => r.Amount + 0.5m == r.Stored + 0.5m || Math.Min(r.Stored, r.Small) == r.Small && r.Small * 2m >= r.Stored).Select(r => r.Id));
        await Agree("the text of a quotient of kept ones", q => q.Where(r => new[] { 1, 3, 4, 7, 10 }.Contains(r.Id)).Select(r => new { r.Id, X = (r.Stored / r.Small).ToString() + "/" + (r.Stored / r.Amount) }));
        // A cast beside a numeric(10,2) column keeps its digits: 2.675 is not 2.68, and 1e13 fits.
        if (IsExact) await Agree("a cast beside a column with a scale", q => q.Select(r => new { r.Id, A = (decimal)r.Double == r.Scaled, B = (decimal)r.Double > r.Scaled, C = (decimal)r.Single - r.Scaled, D = r.Scaled * (decimal)r.Double }));
        if (IsExact) await Agree("a cast beside a column with a scale, filtered", q => q.Where(r => (decimal)r.Double / 3m > r.Scaled || (decimal)r.Double / 3m == r.Scaled).Select(r => r.Id));
        await Agree("a cast picked in double precision", q => q.Where(r => r.Id != 11 && r.Id != 13).Select(r => new { r.Id, X = (decimal)((double)Math.Min(r.Third, (decimal)(r.Double / 3)) * 12) }));
        // Beside a column kept as real the pick stays one: in double precision it would show digits the column does not have.
        Assert.IsFalse(context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => Math.Min((decimal)r.Double, r.Small)).ToQueryString().Contains("float8", StringComparison.Ordinal), "a pick beside a real");
        await Agree("a cast picked in double precision, compared", q => q.Where(r => Math.Max(r.Third, (decimal)r.Double) > 1m && Math.Min(r.Third, (decimal)r.Double) < 1e13m).Select(r => r.Id));
        await Agree("the smaller of a stored one and a cast", q => q.Select(r => new { r.Id, X = Math.Min(r.Stored, (decimal)r.Double), Y = Math.Min((decimal)r.Double, r.Stored) }));
        await Agree("a cast of a float beside a column with a scale", q => q.Select(r => new { r.Id, A = (decimal)r.Single == r.Scaled, B = (decimal)r.Single > r.Scaled, C = r.Scaled * (decimal)r.Single }));
        // Equal in double precision, and smaller by a digit that numeric holds.
        if (IsExact) await Agree("a kept one just below a stored one", q => q.Select(r => new { r.Id, A = r.Tenth < r.Next, B = r.Tenth <= r.Next, C = r.Next > r.Tenth, D = r.Tenth >= r.Next, E = r.Tenth == r.Next }));
        await Agree("a stored one rounded, compared with a kept one", q => q.Select(r => new { r.Id, X = Math.Round(r.Stored) == r.Amount }));
        await Agree("a stored one cast to an integer, in a list with a kept one", q => q.Where(r => new[] { r.Divisor - 7m, r.Amount }.Contains((decimal)(long)r.Stored)).Select(r => r.Id));
        if (IsExact) await Agree("a real or a stored one, as a double", q => q.Select(r => new { r.Id, X = (decimal)(double)(r.Id % 2 == 0 ? r.Small : r.Stored) }));
        await Agree("a condition that guards a division", q => q.Where(r => r.Amount <= r.Stored && r.Divisor > 0m && r.From.Contains(r.Stored / r.Divisor)).Select(r => r.Id));

        // Swapped, negative, NULL on either side, unequal, denied, and selected.
        await Agree("compared, selected", q => q.Where(r => IsExact || r.Id != 13).Select(r => new { r.Id, A = r.Amount == r.Stored, B = r.Stored == r.Amount, C = r.Amount != r.Stored, D = !(r.Amount < r.Stored), E = r.Stored > r.Amount, F = -r.Stored < r.Amount, G = r.Maybe == r.Stored, H = r.Maybe != r.Stored, I = r.Maybe >= r.Stored, J = !(r.Maybe >= r.Stored), K = r.Maybe == (r.Id > 3 ? (decimal?)r.Stored : null) }));
        await Agree("compared, filtered", q => q.Where(r => IsExact || r.Id != 13).Where(r => r.Maybe != r.Stored && !(r.Amount > r.Stored) || r.Stored <= r.Small).Select(r => r.Id));

        // A double column kept as numeric(38,17) holds what SaveChanges writes, which loads again.
        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Kept, r => (double)((decimal)r.Double / 3m)));
        var kept = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Kept).ToListAsync();
        for (var i = 0; i < values.Length; i++) Assert.AreEqual((double)((decimal)values[i] / 3m), kept[i], 1e-15 * Math.Abs(values[i]) + 1e-17, $"{values[i]:R} / 3");

        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Kept, r => (double)((decimal)r.Single / 3m)));
        kept = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Kept).ToListAsync();
        for (var i = 0; i < values.Length; i++) Assert.AreEqual((double)((decimal)(float)values[i] / 3m), kept[i], 1e-15 * Math.Abs(values[i]) + 1e-17, $"{(float)values[i]:R}f / 3");

        // A cast beside a column kept as real, picked and cast back: PostgreSQL would compute the pick in real.
        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Kept, r => (double)Math.Max((decimal)r.Double, r.Small)));
        if (IsExact) CollectionAssert.AreEqual(rows.Select(r => (double)Math.Max((decimal)r.Double, r.Small)).ToList(), await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Kept).ToListAsync());
        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Kept, r => (double)Math.Max((decimal)r.Single, r.Small)));
        CollectionAssert.AreEqual(rows.Select(r => (double)Math.Max((decimal)r.Single, r.Small)).ToList(), await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Kept).ToListAsync());

        // Of two equal decimals Math.Min returns the second, 4 and not 4.00.
        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Target, r => Math.Min(r.Stored, r.Amount)));
        Assert.AreEqual(string.Join(' ', rows.Select(r => Whole(Math.Min(r.Stored, r.Amount)))), string.Join(' ', (await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Select(r => Whole(r.Target))));

        await context.Rows.Where(r => Wide.Contains(r.Target)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Target, r => Math.Min(r.Stored, r.Small)));
        Assert.AreEqual("4", (await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 8)).Target.ToString(CultureInfo.InvariantCulture), "of 4.00 and 4, the second");

        await context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => new { X = (decimal)FormsContext.TickedSingle(r.Single) }).ToListAsync();
        Assert.AreEqual((long)values.Length, (await context.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM ticks").ToListAsync()).Single(), "calls of a volatile function of a float");
        Assert.AreEqual(values.Length, (await context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => (decimal)FormsContext.TickedSingle(r.Single) == (decimal)r.Single).ToListAsync()).Count(same => same), "a float beside a mapped function");
        await context.Database.ExecuteSqlRawAsync("ALTER SEQUENCE ticks RESTART");

        // Called once a row, however long the SQL of its conversion would be.
        await context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => new { X = (decimal)FormsContext.Ticked(r.Double), Y = (decimal)FormsContext.Ticked(r.Double) * 1.5m }).ToListAsync();
        Assert.AreEqual(2L * values.Length, (await context.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM ticks").ToListAsync()).Single(), "calls of a volatile function");
        // Beside one, the other side keeps PostgreSQL's cast as well: 0.1 is 0.1 on both. In a range, a list and a difference too.
        await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Double, 0.1));
        Assert.AreEqual(values.Length, (await context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => (decimal)FormsContext.Ticked(r.Double) == (decimal)r.Double
            && DecimalRange.CreateFinite((decimal)r.Double, 1m, true, true).Contains((decimal)FormsContext.Ticked(r.Double)) && (decimal)FormsContext.Ticked(r.Double) - (decimal)r.Double == 0m).ToListAsync()).Count(same => same), "beside a mapped function");
        var random = await context.Rows.Where(r => Wide.Contains(r.Target)).Select(r => (decimal)EF.Functions.Random() * 1.5m).ToListAsync();
        Assert.AreEqual(values.Length, random.Distinct().Count(), "one random number a row");

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(connectionString);
    }

    /// <summary>Memory has no <c>decimal</c> for an infinity or a <c>NaN</c>. A quotient of one is what PostgreSQL's cast gives, not NULL.</summary>
    [TestMethod]
    public async Task AnInfinityAndANaN_StayWhatTheyAre_WhateverIsComputedFromThem()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("decimal_infinity");
        await using var context = new FormsContext(connectionString);
        await using var plain   = new FormsContext(connectionString, isPlain: true);
        await Seed(context);
        foreach (var (id, value) in new[] { (1, double.PositiveInfinity), (2, double.NegativeInfinity), (3, double.NaN), (4, double.MaxValue) })
            await context.Rows.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Double, value).SetProperty(r => r.Single, (float)value));

        foreach (var (what, of) in new (string, Expression<Func<Row, bool>>)[]
                 {
                     ("/", r => Wide.Contains((decimal)r.Double / 3m)), ("%", r => Wide.Contains((decimal)r.Double % 3m)), ("*", r => Wide.Contains((decimal)r.Double * 1.1m)), ("+", r => Wide.Contains((decimal)r.Double + 1.1m)), ("-", r => Wide.Contains(-(decimal)r.Double)),
                     ("% of itself", r => Wide.Contains((decimal)r.Double % (decimal)r.Double)), ("Round", r => Wide.Contains(Math.Round((decimal)r.Double, 2))),
                     ("/ of a float", r => Wide.Contains((decimal)r.Single / 3m)), ("% of a float", r => Wide.Contains((decimal)r.Single % 3m)), ("* of a float", r => Wide.Contains((decimal)r.Single * 1.1m)), ("Round of a float", r => Wide.Contains(Math.Round((decimal)r.Single, 2)))
                 })
        {
            var now = await context.Rows.Where(r => r.Id <= 4).OrderBy(r => r.Id).Select(of).ToListAsync();
            DecimalConversion.IsOff.Value = true;
            CollectionAssert.AreEqual(await plain.Rows.Where(r => r.Id <= 4).OrderBy(r => r.Id).Select(of).ToListAsync(), now, what);
            DecimalConversion.IsOff.Value = false;
        }

        await Closed(connectionString);
    }

    /// <summary>A comparison of a column kept as <c>double precision</c> with a <c>numeric</c> one is still answered by the column's index.</summary>
    [TestMethod]
    public async Task AKeptColumnComparedWithANumericOne_UsesItsIndex()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("decimal_index");
        await using var context = new FormsContext(connectionString);
        await Seed(context);
        await context.Database.ExecuteSqlRawAsync("CREATE INDEX by_amount ON \"Rows\" (\"Amount\"); ANALYZE \"Rows\"");

        var sql = context.Rows.Where(r => Wide.Contains(r.Target)).Join(context.Rows, r => r.Stored, o => o.Amount, (r, o) => new { A = r.Id, B = o.Id }).ToQueryString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var plan = new NpgsqlCommand("SET enable_seqscan = off; SET enable_hashjoin = off; SET enable_mergejoin = off; EXPLAIN " + string.Join('\n', sql.Split('\n').Where(line => !line.StartsWith("--", StringComparison.Ordinal))).Replace("@Wide", "'[-1e20,1e20]'::numrange", StringComparison.Ordinal), connection);
        var lines = new List<string>();
        await using (var reader = await plan.ExecuteReaderAsync())
            while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        StringAssert.Contains(string.Join(Environment.NewLine, lines), "by_amount");
        await Closed(connectionString);
    }

    private static async Task Seed(FormsContext context)
    {
        await context.Database.EnsureCreatedAsync();
        var random = new Random(5);
        for (var i = 1; i <= 160; i++)
        {
            var value = (i % 8) switch { 0 => i / 8.0, 1 => i / 100.0, 2 => i / 3.0 * 0.7, 3 => i, 4 => -i / 100.0, 5 => random.NextDouble() * Math.Pow(10, random.Next(-6, 9)), 6 => i / 1000.0, _ => i * 0.1 + 0.2 };
            value = Alike(value);
            var single = (i % 4) switch { 0 => i / 8f, 1 => i / 100f, 2 => -i / 7f, _ => (float)random.NextDouble() * i };
            context.Rows.Add(new Row
            {
                Id = i, Double = value, Nullable = i % 5 == 0 ? null : value, Single = single, Amount = (decimal)value, Maybe = i % 4 == 0 ? null : (decimal)value, Small = (decimal)single, Stored = i % 2 == 0 ? (decimal)value : i / 100m,
                Kept = i / 100.0, KeptSingle = i / 100f, Values = [value, single], Document = new Held { Amount = (decimal)value, Double = value }
            });
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
    }

    /// <summary>The rows, with the ranges, the set and <c>Target</c> at the value memory computes for <paramref name="form"/>.</summary>
    private static async Task<List<Row>> Aimed(FormsContext context, Expression<Func<Row, decimal>> form)
    {
        var compute = form.Compile();
        foreach (var row in await context.Rows.ToListAsync())
        {
            var value = compute(row);
            (row.Target, row.From, row.To, row.Above, row.Set, row.Ranges) =
                (value, DecimalRange.CreateFinite(value, value + 1m, true, false), DecimalRange.CreateFinite(value - 1m, value, false, true), DecimalRange.CreateFinite(value, value + 1m, false, false), DecimalSet.From([value]), RangeSet<DecimalRange, decimal>.From([DecimalRange.CreateFinite(value, value, true, true)]));
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
    }

    private static Expression<Func<Row, T>> On<T>(Expression<Func<Row, decimal>> form, Expression<Func<Row, decimal, T>> position)
        => Expression.Lambda<Func<Row, T>>(new Substitute(position.Parameters[0], form.Parameters[0], position.Parameters[1], form.Body).Visit(position.Body)!, form.Parameters);

    private static Expression<Func<Row, Pair<T>>> Kept<T>(Expression<Func<Row, T>> value)
        => Expression.Lambda<Func<Row, Pair<T>>>(Expression.New(typeof(Pair<T>).GetConstructors()[0], Expression.Property(value.Parameters[0], nameof(Row.Id)), value.Body), value.Parameters);

    /// <summary><c>r => r.From.Contains(rows.Where(o => o.Id == r.Id).Max(form))</c>.</summary>
    private static Expression<Func<Row, bool>> Within(Expression<Func<Row, decimal>> form, IQueryable<Row> rows)
    {
        Expression<Func<Row, decimal, bool>> question = (r, x) => r.From.Contains(x);
        Expression<Func<Row, Row, bool>> same = (r, o) => o.Id == r.Id;
        var other  = Expression.Lambda<Func<Row, bool>>(new Substitute(same.Parameters[0], question.Parameters[0], same.Parameters[1], same.Parameters[1]).Visit(same.Body)!, same.Parameters[1]);
        var filter = Expression.Call(typeof(Queryable), nameof(Queryable.Where), [typeof(Row)], rows.Expression, Expression.Quote(other));
        var max    = Expression.Call(typeof(Queryable), nameof(Queryable.Max), [typeof(Row), typeof(decimal)], filter, Expression.Quote(form));
        return Expression.Lambda<Func<Row, bool>>(new Substitute(question.Parameters[1], max, question.Parameters[1], max).Visit(question.Body)!, question.Parameters[0]);
    }

    /// <summary>A row as text, without the zeros at the end of a number: a stored <c>decimal</c> and a computed one can differ in them.</summary>
    private static string Text<T>(T row)
        => System.Text.RegularExpressions.Regex.Replace(string.Create(CultureInfo.InvariantCulture, $"{row}"), @"\.(\d*?)0+(?=\D|$)", match => match.Groups[1].Length == 0 ? "" : "." + match.Groups[1].Value);

    /// <summary>With every zero at the end on .NET 11; on .NET 10 a double keeps numeric's scale, as in 10.8.0.</summary>
    private static string Whole<T>(T row) => IsExact ? string.Create(CultureInfo.InvariantCulture, $"{row}") : Text(row);

    private static async Task Closed(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private sealed class Substitute(Expression one, Expression oneBy, Expression other, Expression otherBy) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == one ? oneBy : node == other ? otherBy : base.Visit(node);
    }

    private sealed record Pair<T>(int Id, T? Value);

    public sealed class Value
    {
        public int Id { get; set; }

        public double Double { get; set; }

        public float Single { get; set; }

        public decimal Price { get; set; }

        public DecimalRange Prices { get; set; } = DecimalRange.Infinite;
    }

    private sealed class ValuesContext(string connectionString) : DbContext
    {
        public DbSet<Value> Rows => Set<Value>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Value>().Property(row => row.Id).ValueGeneratedNever();
    }

    public sealed class Row
    {
        public int Id { get; set; }

        public double Double { get; set; }

        public double? Nullable { get; set; }

        public float Single { get; set; }

        /// <summary>Kept as <c>double precision</c>.</summary>
        public decimal Amount { get; set; }

        /// <summary>Kept as <c>double precision</c>.</summary>
        public decimal? Maybe { get; set; }

        /// <summary>Kept as <c>real</c>.</summary>
        public decimal Small { get; set; }

        public decimal Stored { get; set; }

        /// <summary><c>numeric(10,2)</c>.</summary>
        public decimal Scaled { get; set; }

        /// <summary>A third of <see cref="Double"/>, kept as <c>double precision</c>.</summary>
        public decimal Third { get; set; }

        /// <summary>0.1, kept as <c>double precision</c>.</summary>
        public decimal Tenth { get; set; } = (decimal)BitConverter.Int64BitsToDouble(0x3FB999999999999A);

        /// <summary>The next <c>decimal</c> after 0.1's double.</summary>
        public decimal Next { get; set; } = 0.1000000000000000055511151232m;

        /// <summary>Zero where a condition keeps the row from being divided.</summary>
        public decimal Divisor { get; set; }

        /// <summary>Kept as <c>numeric</c>.</summary>
        public double Kept { get; set; }

        /// <summary>Kept as <c>numeric</c>.</summary>
        public float KeptSingle { get; set; }

        public double[] Values { get; set; } = [];

        public Held Document { get; set; } = new();

        public decimal Target { get; set; }

        public DecimalRange From { get; set; } = DecimalRange.Empty;

        public DecimalRange To { get; set; } = DecimalRange.Empty;

        public DecimalRange Above { get; set; } = DecimalRange.Empty;

        public DecimalRange Range { get; set; } = DecimalRange.Empty;

        public DecimalSet Set { get; set; } = DecimalSet.Empty;

        public RangeSet<DecimalRange, decimal> Ranges { get; set; } = RangeSet<DecimalRange, decimal>.Empty;
    }

    /// <summary>A JSON document. Its <c>Amount</c> is written as a <c>double</c>.</summary>
    public sealed class Held
    {
        public double Double { get; set; }

        public decimal Amount { get; set; }

        public decimal Exact { get; set; }
    }

    private sealed class FormsContext(string connectionString, bool isPlain = false) : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        /// <summary>A volatile function, which counts its calls.</summary>
        public static double Ticked(double value) => throw new NotSupportedException();

        public static float TickedSingle(float value) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            CompositionDatabase.Configure(optionsBuilder, connectionString);
            // Services of its own, because EF Core keeps the SQL of a query it has seen.
            if (isPlain) optionsBuilder.EnableServiceProviderCaching(false);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(() => Ticked(default)).HasName("ticked");
            modelBuilder.HasDbFunction(() => TickedSingle(default)).HasName("ticked_single");
            modelBuilder.Entity<Row>(row =>
            {
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Amount).HasConversion<double>();
                row.Property(r => r.Third).HasConversion<double>();
                row.Property(r => r.Tenth).HasConversion<double>();
                row.Property(r => r.Scaled).HasPrecision(10, 2);
                row.Property(r => r.Maybe).HasConversion<double?>();
                row.Property(r => r.Small).HasConversion<float>();
                row.Property(r => r.Kept).HasConversion<decimal>();
                row.Property(r => r.KeptSingle).HasConversion<decimal>();
                row.ComplexProperty(r => r.Document, document =>
                {
                    document.ToJson();
                    document.Property(d => d.Amount).HasConversion<double>();
                });
            });
        }
    }
}
