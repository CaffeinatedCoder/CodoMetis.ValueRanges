using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A range the code passes in, cut or listed by a step from the row, answers in PostgreSQL as in memory, and raises
/// only for a row memory throws for: <c>range.Split(r.Step)</c> for every range type whose <c>Split</c> a question
/// translates, and <c>range.Values(r.Step)</c> for every discrete one (#1146).
/// </summary>
/// <remarks>
/// PostgreSQL evaluates the arguments of <c>generate_series</c> while planning, to estimate its rows: for
/// <c>integer</c> and <c>bigint</c> on 16, and for <c>numeric</c> and the timestamps from 18 on. The raise of a constant
/// range was a constant itself, and so failed the query though no row reached it. The range is passed as a constant, as
/// a parameter and as the one element of an inline array, whose <c>VALUES</c> row PostgreSQL replaces by its constant.
/// </remarks>
[TestClass]
public sealed class ConstantRangeStepParityTests
{
    private const int ZeroStep = 4, NegativeStep = 5;

    /// <summary>Per step type: three steps memory takes, zero, and one below it.</summary>
    private static readonly Dictionary<Type, object[]> Steps = new()
    {
        [typeof(int)]      = [1, 2, 7, 0, -1],
        [typeof(long)]     = [1L, 2L, 7L, 0L, -1L],
        [typeof(decimal)]  = [1m, 1.37m, 7m, 0m, -1m],
        [typeof(TimeSpan)] = [TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(7), TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.FromHours(-1)],
        [typeof(Duration)] = [Duration.FromMinutes(30), Duration.FromMinutes(7), Duration.FromHours(1), Duration.Zero, Duration.FromHours(-1)]
    };

    /// <summary>Every range type and method that takes a step a query can read from the row.</summary>
    private static IReadOnlyList<(Type Range, Type Element, MethodInfo Method)> Stepped { get; } =
    [
        .. RangeSplitQuestionParityTests.Splittable.Select(t => (t.Range, t.Element, t.Range.GetMethod("Split", [t.Step])!)),
        .. RangeValuesQuestionParityTests.Discrete
                                         .Select(t => (t.Range, t.Element, Method: t.Range.GetMethod("Values", [typeof(int)]) ?? t.Range.GetMethod("Values", [typeof(long)])))
                                         .Where(t => t.Method is not null)
                                         .Select(t => (t.Range, t.Element, t.Method!))
    ];

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {StepContext.DatabaseName}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var context = new StepContext();
        await context.Database.EnsureCreatedAsync();
        Add<int>(context);
        Add<long>(context);
        Add<decimal>(context);
        Add<TimeSpan>(context);
        Add<Duration>(context);
        await context.SaveChangesAsync();

        static void Add<TStep>(StepContext context)
            => context.AddRange(Steps[typeof(TStep)].Select((step, i) => new StepRow<TStep> { Id = i + 1, Step = (TStep)step }));
    }

    [TestMethod]
    public async Task AStepFromTheRow_AnswersAsInMemory_AndRaisesOnlyWhereMemoryThrows()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.HasCount(9, Stepped.Where(t => t.Method.Name == "Split").ToList(), "types whose Split takes a step");
        Assert.HasCount(4, Stepped.Where(t => t.Method.Name == "Values").ToList(), "types whose Values takes a step");

        var ask      = typeof(ConstantRangeStepParityTests).GetMethod(nameof(Ask), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(Stepped, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (t, _) =>
        {
            var result = t.Method.ReturnType.GetGenericArguments()[0];
            foreach (var line in await (Task<List<string>>)ask.MakeGenericMethod(t.Range, t.Element, t.Method.GetParameters()[0].ParameterType, result).Invoke(null, [t.Method])!)
                failures.Add(line);
        });

        Assert.IsEmpty(failures, $"{failures.Count} differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal)));
    }

    private static async Task<List<string>> Ask<TRange, T, TStep, TResult>(MethodInfo method)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var range       = TRange.CreateFinite(low, high, startInclusive: true, endInclusive: true);
        var unbounded   = TRange.CreateUnboundedEnd(low, startInclusive: true);
        var failures    = new List<string>();
        var row         = Expression.Parameter(typeof(StepRow<TStep>), "r");
        var step        = Expression.Property(row, nameof(StepRow<TStep>.Step));

        // How many pieces or values, of the range as each form of operand.
        Expression Count(Expression of) => Expression.Call(typeof(Enumerable), nameof(Enumerable.Count), [typeof(TResult)], Expression.Call(of, method, step));
        Expression InAnArray(TRange value)
        {
            var element = Expression.Parameter(typeof(TRange), "w");
            var longer  = Expression.Lambda<Func<TRange, bool>>(Expression.GreaterThan(Count(element), Expression.Constant(1)), element);
            return Expression.Call(typeof(Enumerable), nameof(Enumerable.Count), [typeof(TRange)], Expression.NewArrayInit(typeof(TRange), Expression.Constant(value, typeof(TRange))), longer);
        }
        Expression<Func<StepRow<TStep>, int>> Question(Expression body) => Expression.Lambda<Func<StepRow<TStep>, int>>(body, row);

        (string Form, Func<TRange, Expression> Of)[] forms =
        [
            ("a constant", value => Count(Expression.Constant(value, typeof(TRange)))),
            ("a constant asked with Any", value => Expression.Condition(
                Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [typeof(TResult)], Expression.Call(Expression.Constant(value, typeof(TRange)), method, step)),
                Expression.Constant(1), Expression.Constant(0))),
            ("a parameter", value => Count(Expression.Field(Expression.Constant(new Box<TRange> { Value = value }), nameof(Box<TRange>.Value)))),
            ("an array's only element", InAnArray)
        ];

        foreach (var (form, of) in forms)
        {
            var label    = $"{typeof(TRange).Name}.{method.Name}, the range as {form}";
            var question = Question(of(range));
            var inMemory = question.Compile();
            await using var db = new StepContext();
            var rows     = db.Set<StepRow<TStep>>().AsNoTracking().OrderBy(r => r.Id);
            var loaded   = await rows.ToListAsync();

            if (!rows.Select(question).ToQueryString().Contains("generate_series", StringComparison.Ordinal))
                failures.Add($"{label}: does not run as SQL");
            await Equal($"{label}, positive steps", loaded.Where(r => r.Id < ZeroStep).Select(inMemory), rows.Where(r => r.Id < ZeroStep).Select(question));

            // Memory throws for a row it reads, and for no other.
            foreach (var id in new[] { ZeroStep, NegativeStep })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => inMemory(loaded[id - 1]));
                await Raises($"{label}, the step {loaded[id - 1].Step}", "the step must be greater than zero", rows.Where(r => r.Id == id).Select(question));
            }
            foreach (var open in new[] { unbounded, TRange.Infinite })
            {
                var overOpen = Question(of(open));
                Assert.ThrowsExactly<NotSupportedException>(() => overOpen.Compile()(loaded[0]));
                await Equal($"{label}, {open}, no row", [], rows.Where(r => r.Id < 0).Select(overOpen));
                await Raises($"{label}, {open}", "an unbounded range", rows.Where(r => r.Id == 1).Select(overOpen));
            }

            // The empty range has no pieces, and memory still looks at the step first.
            var overEmpty = Question(of(TRange.Empty));
            await Equal($"{label}, empty", loaded.Where(r => r.Id < ZeroStep).Select(overEmpty.Compile()), rows.Where(r => r.Id < ZeroStep).Select(overEmpty));
            foreach (var id in new[] { ZeroStep, NegativeStep })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => overEmpty.Compile()(loaded[id - 1]));
                await Raises($"{label}, empty, the step {loaded[id - 1].Step}", "the step must be greater than zero", rows.Where(r => r.Id == id).Select(overEmpty));
            }
        }

        return failures;

        async Task Equal(string label, IEnumerable<int> expected, IQueryable<int> query)
        {
            try
            {
                var (wanted, answered) = (string.Join(", ", expected), string.Join(", ", await query.ToListAsync()));
                if (wanted != answered) failures.Add($"{label}: {answered}, memory: {wanted}");
            }
            catch (PostgresException exception)
            {
                failures.Add($"{label}: {exception.SqlState}: {exception.MessageText}");
            }
        }

        async Task Raises(string label, string message, IQueryable<int> query)
        {
            try
            {
                failures.Add($"{label}: answers {string.Join(", ", await query.ToListAsync())}");
            }
            catch (PostgresException exception)
            {
                if (exception.SqlState is not ("22P02" or "22007") || !exception.MessageText.Contains(message, StringComparison.Ordinal))
                    failures.Add($"{label}: {exception.SqlState}: {exception.MessageText}");
            }
        }
    }

    /// <summary>
    /// The query as reported, in every place a statement takes it, and the raise of a range whose boundaries
    /// <see cref="decimal"/> rounds, which still fails for the row that reaches it.
    /// </summary>
    [TestMethod]
    public async Task ADecimalStepFromTheRow_AnswersAsInMemory_InEveryPlaceOfAStatement()
    {
        ContainerLifecycle.RequireDatabase();

        await using var db   = new StepContext();
        await using var work = await db.Database.BeginTransactionAsync();
        var rows   = db.Set<StepRow<decimal>>().AsNoTracking();
        var loaded = await rows.OrderBy(r => r.Id).ToListAsync();
        int Pieces(StepRow<decimal> r) => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count();
        void Same<T>(IEnumerable<T> expected, IEnumerable<T> actual, string place) => CollectionAssert.AreEqual(expected.ToList(), actual.ToList(), place);

        Same(loaded.Select(Pieces),
             await rows.OrderBy(r => r.Id).Select(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count()).ToListAsync(), "Select");
        Same(loaded.Where(r => Pieces(r) > 7).Select(r => r.Id),
             await rows.Where(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count() > 7).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(), "Where");
        Same(loaded.OrderBy(Pieces).ThenBy(r => r.Id).Select(r => r.Id),
             await rows.OrderBy(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count()).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync(), "OrderBy");
        Same(loaded.GroupBy(Pieces).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())),
             (await rows.GroupBy(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count()).Select(g => new { g.Key, Rows = g.Count() }).OrderBy(g => g.Key).ToListAsync())
            .Select(g => (g.Key, g.Rows)), "GroupBy");
        Same(loaded.SelectMany(r => loaded.Where(o => o.Id == Pieces(r)).Select(o => (r.Id, o.Id))).Order(),
             (await rows.Join(rows, r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count(), o => o.Id, (r, o) => new { r.Id, Other = o.Id }).ToListAsync())
            .Select(p => (p.Id, p.Other)).Order(), "Join");
        // The step the row refuses is behind a condition, which PostgreSQL reads first in a CASE.
        Same(loaded.Select(r => r.Step > 0m ? DecimalRange.CreateFinite(0m, 20m, true, false).Split(r.Step).Count() : -1),
             await rows.OrderBy(r => r.Id).Select(r => r.Step > 0m ? DecimalRange.CreateFinite(0m, 20m, true, false).Split(r.Step).Count() : -1).ToListAsync(), "a conditional");

        Assert.AreEqual(5, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Pieces, r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count())));
        Same(loaded.Select(Pieces), await rows.OrderBy(r => r.Id).Select(r => r.Pieces).ToListAsync(), "ExecuteUpdate");
        Assert.AreEqual(loaded.Count(r => Pieces(r) > 7), await rows.Where(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(Math.Abs(r.Step) + 1.37m).Count() > 7).ExecuteDeleteAsync(), "ExecuteDelete");
        await work.RollbackAsync();

        // 7e27 is cut at multiples of 3500000000000000000000000000.5, which decimal rounds: the database refuses the row.
        var raised = await Assert.ThrowsExactlyAsync<PostgresException>(
            () => rows.Where(r => r.Id == 1)
                      .Select(r => DecimalRange.CreateFinite(-7000000000000000000000000000m, 7000000000000000000000000000m, true, false)
                                               .Split(r.Step + 3499999999999999999999999999.5m).Count()).ToListAsync());
        StringAssert.Contains(raised.MessageText, "decimal cannot hold its boundaries exactly");
    }

    /// <summary>
    /// A NULL range column answers NULL whatever the step, and a NULL step, which memory cannot take, cuts no piece:
    /// the filter that keeps a constant range's raise changes neither.
    /// </summary>
    [TestMethod]
    public async Task ANullRangeOrANullStep_RaisesNothing()
    {
        ContainerLifecycle.RequireDatabase();

        await using var db   = new StepContext();
        await using var work = await db.Database.BeginTransactionAsync();
        var bounded = DecimalRange.CreateFinite(0m, 20m, true, false);
        db.AddRange(
            new NullableRow { Id = 1, Range = null, Step = 1m }, new NullableRow { Id = 2, Range = null, Step = 0m }, new NullableRow { Id = 3, Range = null, Step = null },
            new NullableRow { Id = 4, Range = bounded, Step = null }, new NullableRow { Id = 5, Range = DecimalRange.Empty, Step = null },
            new NullableRow { Id = 6, Range = DecimalRange.Empty, Step = 1m }, new NullableRow { Id = 7, Range = bounded, Step = 7m });
        await db.SaveChangesAsync();
        var rows = db.Set<NullableRow>().AsNoTracking().OrderBy(r => r.Id);

        CollectionAssert.AreEqual(new int?[] { null, null, null, 0, 0, 0, 3 }, await rows.Select(r => (int?)r.Range!.Split(r.Step!.Value).Count()).ToListAsync(), "a range column");
        CollectionAssert.AreEqual(new[] { 0, 0, 0 }, await rows.Where(r => r.Step == null).Select(r => DecimalRange.CreateFinite(0m, 20m, true, false).Split(r.Step!.Value).Count()).ToListAsync(), "a constant range");
        await work.RollbackAsync();
    }

    private sealed class NullableRow
    {
        public int Id { get; set; }

        public DecimalRange? Range { get; set; }

        public decimal? Step { get; set; }
    }

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    private sealed class StepRow<TStep>
    {
        public int Id { get; set; }

        public TStep Step { get; set; } = default!;

        public int Pieces { get; set; }
    }

    private sealed class StepContext : DbContext
    {
        public const string DatabaseName = "valueranges_constant_range_steps";

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { Database = DatabaseName }.ConnectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            Map<int>();
            Map<long>();
            Map<decimal>();
            Map<TimeSpan>();
            Map<Duration>();
            modelBuilder.Entity<NullableRow>().Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.HasPostgresRange("timerange", "time");

            void Map<TStep>() => modelBuilder.Entity<StepRow<TStep>>(row =>
            {
                row.ToTable($"steps_{typeof(TStep).Name}");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
        }
    }
}
