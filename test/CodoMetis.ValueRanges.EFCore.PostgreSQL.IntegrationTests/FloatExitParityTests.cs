using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// In a statement that asks a float range, a <c>float</c> is a <c>real</c> everywhere, and where it leaves <c>float</c> it
/// behaves as in .NET (#1016): converted to an integer it is truncated, to <c>decimal</c> or a column kept as
/// <c>numeric</c> it keeps its digits, and a function's result is rounded to a <c>float</c>. Held over every
/// <c>i / 100f</c> from -3 to 3, row by row, in a projection, a filter, a grouping key and a setter.
/// </summary>
[TestClass]
public sealed class FloatExitParityTests
{
    private static readonly Float32Range Wide = Float32Range.CreateFinite(-5000f, 5000f);

    private static readonly (string Name, Expression<Func<Row, float>> Value)[] Values =
    [
        ("Small", r => r.Small), ("Small + 0.1f", r => r.Small + 0.1f), ("Small * 10f", r => r.Small * 10f), ("Small * 0.3f", r => r.Small * 0.3f), ("Small / 0.1f", r => r.Small / 0.1f), ("-Small", r => -r.Small),
        ("Numeric + 0.1f", r => r.Numeric + 0.1f), ("Decimal * 10f", r => r.Decimal * 10f), ("Decimal + Small", r => r.Decimal + r.Small), ("Short + 0.1f", r => r.Short + 0.1f), ("Double + 0.1f", r => r.Double + 0.1f),
        ("Sqrt", r => MathF.Sqrt(MathF.Abs(r.Small))), ("Sqrt * 10f", r => MathF.Sqrt(MathF.Abs(r.Small)) * 10f), ("Sqrt of Decimal", r => MathF.Sqrt(MathF.Abs(r.Decimal))),
        ("Round(Small * 10f)", r => MathF.Round(r.Small * 10f)), ("Floor(Small * 10f) * 0.1f", r => MathF.Floor(r.Small * 10f) * 0.1f),
        ("a condition", r => r.Id % 2 == 0 ? r.Small * 0.3f : 0.7f), ("a condition over Numeric", r => r.Id % 2 == 0 ? r.Numeric : r.Small), ("Max", r => Math.Max(r.Small, 0.3f)), ("coalesce", r => r.Maybe ?? 0.1f),
        ("(float)Exact + 0.1f", r => (float)r.Exact + 0.1f), ("a mapped function", r => ExitContext.Twice(r.Small))
    ];

    [TestMethod]
    public async Task AFloatThatLeavesFloat_IsConvertedAsDotNetConvertsIt_InEveryPosition()
    {
        ContainerLifecycle.RequireServer();
        // float.ToString() writes the culture's decimal separator, in memory only.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await Seeded("float_exits");
        await using var context = new ExitContext(connectionString);
        var rows = await context.Rows.AsNoTracking().ToListAsync();
        var found = new List<string>();
        var compared = 0;

        async Task Agree<T>(string what, Func<IQueryable<Row>, IQueryable<T>> query)
        {
            var expected = query(rows.AsQueryable()).AsEnumerable().Select(Text).Order(StringComparer.Ordinal).ToList();
            try
            {
                var answered = (await query(context.Rows.AsNoTracking()).ToListAsync()).Select(Text).Order(StringComparer.Ordinal).ToList();
                compared++;
                if (!expected.SequenceEqual(answered))
                    found.Add($"{what}: {expected.Except(answered).Count()} rows missing, {answered.Except(expected).Count()} extra; {expected.Except(answered).FirstOrDefault()} / {answered.Except(expected).FirstOrDefault()}");
            }
            catch (Exception e) when (e is PostgresException or InvalidOperationException) { found.Add($"{what}: {e.Message.Split('\n')[0]}"); }
        }

        async Task Exit<T>(string exit, Expression<Func<Row, float, T>> of)
        {
            foreach (var (name, value) in Values)
            {
                var left = On(value, of);
                var kept = Expression.Lambda<Func<Row, Kept<T>>>(
                    Expression.MemberInit(Expression.New(typeof(Kept<T>)),
                                          Expression.Bind(typeof(Kept<T>).GetProperty("Id")!, Expression.Property(left.Parameters[0], "Id")),
                                          Expression.Bind(typeof(Kept<T>).GetProperty("Value")!, left.Body)),
                    left.Parameters);
                await Agree($"{name}, {exit}, projected", q => q.Where(r => Wide.Contains(r.Small)).Select(kept));
                await Agree($"{name}, {exit}, a grouping key", q => q.Where(r => Wide.Contains(r.Small)).GroupBy(left).Select(g => new { g.Key, N = g.Count() }));
                if (left is Expression<Func<Row, bool>> filter)
                    await Agree($"{name}, {exit}, a filter", q => q.Where(r => Wide.Contains(r.Small)).Where(filter).Select(r => r.Id));
            }
        }

        await Exit("itself", (r, x) => x);
        await Exit("(int)", (r, x) => (int)x);
        await Exit("(short)", (r, x) => (short)x);
        await Exit("(long)", (r, x) => (long)x);
        await Exit("(int) + 1", (r, x) => (int)x + 1);
        await Exit("(int)(double)", (r, x) => (int)(double)x);
        await Exit("(int)(decimal)", (r, x) => (int)(decimal)x);
        await Exit("Convert.ToInt32", (r, x) => Convert.ToInt32(x));
        await Exit("Convert.ToInt32 or (int)", (r, x) => r.Id % 3 > 0 ? Convert.ToInt32(x * 25f) : (int)(x * 25f));
        await Exit("(int) or Convert.ToInt32", (r, x) => r.Id % 3 > 0 ? (int)(x * 25f) : Convert.ToInt32(x * 25f));
        await Exit("Convert.ToInt32 == (int)", (r, x) => Convert.ToInt32(x * 2.5f) == (int)(x * 25f) / 10);
        await Exit("Convert.ToInt32 == (int) of the same", (r, x) => Convert.ToInt32(x * 2.5f) == (int)(x * 2.5f));
        await Exit("Convert.ToInt64 of a double", (r, x) => Convert.ToInt64((double)x));
        await Exit("(double)", (r, x) => (double)x);
        await Exit("(decimal) > 0.255m", (r, x) => (decimal)x > 0.255m);
        await Exit("(decimal) of both sides", (r, x) => (decimal)(x + 0.1f) == (decimal)(r.Small + 0.1f));
        await Exit("ToString", (r, x) => x.ToString());
        await Exit("a mapped function", (r, x) => ExitContext.Twice(x));
        await Exit("== Small + 0.1f", (r, x) => x == r.Small + 0.1f);
        await Exit(">= 0.6f", (r, x) => x >= 0.6f);
        await Exit("< 0.3f", (r, x) => x < 0.3f);
        await Exit("== -0.5f", (r, x) => x == -0.5f);
        await Exit("== Numeric", (r, x) => x == r.Numeric);
        await Exit("<= Decimal", (r, x) => x <= r.Decimal);
        await Exit("== Short", (r, x) => x == r.Short);
        await Exit("== Wider", (r, x) => x == r.Wider);

        // A float kept as numeric mixed with a real, beside a decimal: EF Core drops the conversion, and PostgreSQL compares in
        // double precision. Converted to numeric at fifteen digits it would miss the stored value.
        await Agree("a Max over Numeric, (decimal) == a stored one", q => q.Where(r => Wide.Contains(r.Small) && (decimal)Math.Max(r.Numeric, 0.3f) == r.Precise).Select(r => r.Id));
        await Agree("a condition over Numeric, (decimal) == a stored one", q => q.Where(r => Wide.Contains(r.Small) && (decimal)(r.Id % 2 == 0 ? r.Numeric : r.Small) == r.Precise).Select(r => r.Id));

        Assert.IsEmpty(found, $"{found.Count} of {compared} differ from memory:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(60))}");
        Assert.IsGreaterThanOrEqualTo(900, compared, "Too few queries ran.");

        await Closed(connectionString);
    }

    /// <summary>
    /// A function PostgreSQL computes in <c>double precision</c> gives the correctly rounded <c>float</c> of memory's argument,
    /// projected and stored. It is held to <c>Math</c> in <c>double</c>, rounded once, and not to <c>MathF</c>, whose last digit
    /// is the platform's math library's: on macOS it is one ulp off for some of these rows.
    /// </summary>
    [TestMethod]
    public async Task AFunctionOverAComputedFloat_IsTheCorrectlyRoundedFloat()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("float_exit_functions");
        await using var context = new ExitContext(connectionString);
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var found = new List<string>();

        foreach (var (name, function, rounded) in new (string, Expression<Func<Row, float>>, Func<Row, double>)[]
                 {
                     ("Pow of a product", r => MathF.Pow(r.Small * 0.3f, 2f), r => Math.Pow(r.Small * 0.3f, 2)), ("Pow of a sum", r => MathF.Pow(r.Small + 0.1f, 2f), r => Math.Pow(r.Small + 0.1f, 2)),
                     ("Exp", r => MathF.Exp(r.Small + 0.1f), r => Math.Exp(r.Small + 0.1f)), ("Sin", r => MathF.Sin(r.Small + 0.1f), r => Math.Sin(r.Small + 0.1f)),
                     ("Cos", r => MathF.Cos(r.Small * 0.3f), r => Math.Cos(r.Small * 0.3f)), ("Asin", r => MathF.Asin(r.Small * 0.3f), r => Math.Asin(r.Small * 0.3f)),
                     ("Atan2", r => MathF.Atan2(r.Small, 0.3f), r => Math.Atan2(r.Small, 0.3f))
                 })
        {
            var expected = rows.Select(r => (float)rounded(r)).ToList();

            var projected = await context.Rows.Where(r => Wide.Contains(r.Small)).OrderBy(r => r.Id).Select(function).ToListAsync();
            if (!expected.SequenceEqual(projected)) found.Add($"{name}, projected: {expected.Zip(projected).Count(pair => pair.First != pair.Second)} rows");

            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Rows.Where(r => Wide.Contains(r.Small)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Decimal, function));
            var stored = await context.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Decimal).ToListAsync();
            await transaction.RollbackAsync();
            if (!expected.SequenceEqual(stored)) found.Add($"{name}, stored: {expected.Zip(stored).Count(pair => pair.First != pair.Second)} rows");
        }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        await Closed(connectionString);
    }

    [TestMethod]
    public async Task ASetterThatWritesAFloatIntoAnotherType_StoresWhatMemoryComputes()
    {
        ContainerLifecycle.RequireServer();
        // float.ToString() writes the culture's decimal separator, in memory only.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var connectionString = await Seeded("float_exit_setters");
        await using var context = new ExitContext(connectionString);
        var rows = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var found = new List<string>();

        async Task Store<T>(string target, Expression<Func<Row, T>> property, Expression<Func<Row, float, T>> of, Func<T, T>? rounded = null)
        {
            var (read, questions) = (property.Compile(), new (string, Expression<Func<Row, bool>>)[] { ("a filter", r => Wide.Contains(r.Small)), ("another setter", r => true) });
            foreach (var (name, value) in Values)
            foreach (var (where, question) in questions)
            {
                var set = On(value, of);
                var memory = set.Compile();
                await using var transaction = await context.Database.BeginTransactionAsync();
                await context.Rows.Where(question).ExecuteUpdateAsync(s =>
                {
                    s.SetProperty(property, set);
                    if (where == "another setter") s.SetProperty(r => r.Ratio, r => Float32Range.CreateFinite(r.Small, r.Small + 1f, true, true));
                });
                var stored = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
                await transaction.RollbackAsync();

                var wrong = rows.Zip(stored).Where(pair => memory(pair.First) is var computed && !Equals(rounded is null ? computed : rounded(computed), read(pair.Second))).ToList();
                if (wrong.Count > 0) found.Add($"{target} = {name}, the question in {where}: {wrong.Count} rows, row {wrong[0].First.Id}: {memory(wrong[0].First)} / {read(wrong[0].Second)}");
            }
        }

        await Store("Small", r => r.Small, (r, x) => x);
        await Store("Numeric", r => r.Numeric, (r, x) => x);
        await Store("Decimal", r => r.Decimal, (r, x) => x);
        await Store("Short", r => r.Short, (r, x) => x, x => (float)Math.Round((decimal)x, 2, MidpointRounding.AwayFromZero));
        await Store("Double", r => r.Double, (r, x) => x);
        await Store("Text", r => r.Text, (r, x) => x);
        await Store("Wider", r => r.Wider, (r, x) => x);
        await Store("Whole", r => r.Whole, (r, x) => (int)x);
        await Store("Whole, Convert.ToInt32", r => r.Whole, (r, x) => Convert.ToInt32(x));
        await Store("Document.Value", r => r.Document.Value, (r, x) => x);

        Assert.IsEmpty(found, $"{found.Count} setters store something else:{Environment.NewLine}{string.Join(Environment.NewLine, found.Take(40))}");
        await Closed(connectionString);
    }

    /// <summary>
    /// A float question inside the operand of another answers as memory does, in a condition, an index and a subquery. Writing
    /// it ended the process in the form of PR #1044 that its review read.
    /// </summary>
    [TestMethod]
    public async Task AQuestionInsideTheOperandOfAnother_AnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("float_exit_nested");
        await using var context = new ExitContext(connectionString);
        await context.Rows.ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Ratio, r => Float32Range.CreateFinite(r.Decimal * 0.5f - 0.3f, r.Decimal * 0.5f + 0.3f, true, true))
            .SetProperty(r => r.Lights, r => r.Id % 2 == 0 ? r.Lights.Add(r.Small) : r.Lights.Add(0f)));
        var rows = await context.Rows.AsNoTracking().ToListAsync();

        foreach (var (what, query) in new (string, Func<IQueryable<Row>, IQueryable<Row>>)[]
                 {
                     ("a condition", q => q.Where(r => r.Ratio.Contains(r.Ratio.Contains(r.Small) ? r.Small + 0.1f : 0.1f))),
                     ("an index", q => q.Where(r => r.Ratio.Contains(r.Values[r.Ratio.Contains(r.Small) ? 1 : 0]))),
                     ("a condition, a set", q => q.Where(r => r.Lights.Contains(r.Ratio.Contains(r.Small) ? r.Small : 0f))),
                     ("a subquery", q => q.Where(r => r.Ratio.Contains(q.Where(o => o.Ratio.Contains(o.Small) && o.Id < r.Id + 20).Max(o => (float?)o.Small) ?? 0.1f))),
                     ("a set over a filtered subquery", q => q.Where(r => r.Lights.Contains(q.Where(o => o.Ratio.Contains(o.Small) && o.Id <= r.Id).Max(o => (float?)o.Small) ?? 0f))),
                     ("in two places", q => q.Where(r => r.Ratio.Contains(r.Ratio.Contains(r.Small) ? r.Small : 0f) && r.Small >= 0.2f))
                 })
        {
            var expected = query(rows.AsQueryable()).Select(r => r.Id).Order().ToList();
            Assert.IsNotEmpty(expected, what);
            CollectionAssert.AreEqual(expected, await query(context.Rows).Select(r => r.Id).OrderBy(id => id).ToListAsync(), what);
        }

        await Closed(connectionString);
    }

    /// <summary>
    /// A float written into text with a maximum length that it does not fit is refused, as 10.7.0 and SaveChanges refuse it.
    /// An explicit cast to varchar(4) cuts the text short instead, and stored "0.12" for 0.125 (#1051).
    /// </summary>
    [TestMethod]
    public async Task AFloatWrittenIntoTextTooShortForIt_IsRefused_NotCut()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("float_exit_brief");
        await using var context = new ExitContext(connectionString);

        foreach (var (where, question) in new (string, Expression<Func<Row, bool>>)[] { ("a filter", r => Wide.Contains(r.Small)), ("no question", r => r.Small > 0f) })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => context.Rows.Where(question).ExecuteUpdateAsync(s => s.SetProperty(r => r.Brief, r => r.Small * 0f + 0.125f)), where);
            Assert.AreEqual(PostgresErrorCodes.StringDataRightTruncation, refused.SqlState, where);
        }

        Assert.AreEqual(0, await context.Rows.CountAsync(r => r.Brief != 0f), "no row changed");
        await Closed(connectionString);
    }

    /// <summary>A query filter that asks a float range brings the rule into every query on the entity, as documented.</summary>
    [TestMethod]
    public async Task AQueryFilterThatAsksAFloatRange_BringsTheRuleIntoEveryQuery()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("float_exit_filter");
        await using var context = new ExitContext(connectionString, filtered: true);
        var rows = await context.Rows.AsNoTracking().ToListAsync();

        CollectionAssert.AreEqual(rows.Where(r => r.Small == 0.2f).Select(r => r.Id).ToList(), await context.Rows.Where(r => r.Small == 0.2f).Select(r => r.Id).ToListAsync());
        Assert.AreEqual(0, await context.Rows.IgnoreQueryFilters().CountAsync(r => r.Small == 0.2f), "without the question EF Core's own SQL finds no row");
        await Closed(connectionString);
    }

    private static Expression<Func<Row, T>> On<T>(Expression<Func<Row, float>> value, Expression<Func<Row, float, T>> exit)
        => Expression.Lambda<Func<Row, T>>(new Substitute(exit.Parameters[0], value.Parameters[0], exit.Parameters[1], value.Body).Visit(exit.Body)!, value.Parameters);

    /// <summary>A row as text. -0 and 0 are one grouping key, and which of them stands for the group is the plan's choice.</summary>
    private static string Text<T>(T row) => System.Text.RegularExpressions.Regex.Replace(string.Create(CultureInfo.InvariantCulture, $"{row}"), @"= -0(?![.\d])", "= 0");

    private static async Task<string> Seeded(string database)
    {
        var connectionString = await CompositionDatabase.Create(database);
        await using var context = new ExitContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync("CREATE FUNCTION twice(v real) RETURNS real LANGUAGE sql IMMUTABLE AS 'SELECT v * 2'");
        for (var i = -300; i <= 300; i++)
        {
            var small = i / 100f;
            context.Rows.Add(new Row
            {
                Id = i + 301, Small = small, Maybe = i % 5 == 0 ? null : small, Numeric = small + 0.1f, Decimal = small + 0.1f, Short = MathF.Round(small, 2), Double = small + 0.1f, Text = small,
                Wider = small + 0.1f, Exact = i / 100m, Precise = (decimal)(small + 0.1f), Values = [small * 0.3f, small]
            });
        }

        await context.SaveChangesAsync();
        return connectionString;
    }

    private static async Task Closed(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private sealed class Substitute(Expression one, Expression oneBy, Expression other, Expression otherBy) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == one ? oneBy : node == other ? otherBy : base.Visit(node);
    }

    private sealed record Kept<T>
    {
        public int Id { get; init; }

        public T? Value { get; init; }
    }

    public sealed class Row
    {
        public int Id { get; set; }

        public float Small { get; set; }

        public float? Maybe { get; set; }

        /// <summary>A <c>numeric</c> column.</summary>
        public float Numeric { get; set; }

        /// <summary>Converted to <c>decimal</c>.</summary>
        public float Decimal { get; set; }

        /// <summary>Converted to <c>decimal</c>, <c>numeric(10,2)</c>.</summary>
        public float Short { get; set; }

        /// <summary>Converted to <c>double</c>.</summary>
        public float Double { get; set; }

        /// <summary>Converted to <c>string</c>.</summary>
        public float Text { get; set; }

        /// <summary>Text of at most four characters.</summary>
        public float Brief { get; set; }

        public double Wider { get; set; }

        public decimal Exact { get; set; }

        /// <summary><c>(decimal)(Small + 0.1f)</c>, every digit.</summary>
        public decimal Precise { get; set; }

        public int Whole { get; set; }

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public float[] Values { get; set; } = [];

        public Held Document { get; set; } = new();
    }

    /// <summary>A JSON document.</summary>
    public sealed class Held
    {
        public float Value { get; set; }
    }

    private sealed class ExitContext(string connectionString, bool filtered = false) : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        public static float Twice(float value) => value * 2;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
            if (filtered) optionsBuilder.EnableServiceProviderCaching(false);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float4range", "real");
            modelBuilder.HasDbFunction(() => Twice(default)).HasName("twice");
            modelBuilder.Entity<Row>(row =>
            {
                if (filtered) row.HasQueryFilter(r => Wide.Contains(r.Small));
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Numeric).HasColumnType("numeric");
                row.Property(r => r.Decimal).HasConversion<decimal>();
                row.Property(r => r.Short).HasConversion<decimal>().HasPrecision(10, 2);
                row.Property(r => r.Double).HasConversion<double>();
                row.Property(r => r.Text).HasConversion<string>();
                row.Property(r => r.Brief).HasConversion<string>().HasMaxLength(4);
                row.ComplexProperty(r => r.Document, document => document.ToJson());
            });
        }
    }
}
