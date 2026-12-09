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
/// A question asked of a discrete range's values (#651), <c>Any</c>, <c>All</c>, <c>Count</c> and <c>LongCount</c>
/// over <c>Values()</c> and <c>Values(step)</c>, after <c>Where</c>, answers in PostgreSQL as it does in memory, for
/// every discovered range type that has <c>Values()</c>.
/// </summary>
/// <remarks>
/// Per type, six rows: the empty range, a range of the probe bounds, one value, a range that ends at the element
/// type's last value (for a date, the <c>infinity</c> sentinel), a range that starts at its first value where
/// PostgreSQL holds it, and a NULL column. Each question compares the values with values read back from the rows,
/// inlined as a constant and bound as a parameter, in a projection and in a filter, and steps by one, by
/// amounts that do and do not divide the range, and by a step past the range's end. A NULL column answers by
/// the value set rule (#355). An unbounded range and a step of zero or less fail in the database, as they
/// throw in memory.
/// </remarks>
[TestClass]
public sealed class RangeValuesQuestionParityTests
{
    private const int NullRow = 6;

    /// <summary>Every discovered range type with a <c>Values()</c> of its own: the discrete ones.</summary>
    internal static IReadOnlyList<(Type Range, Type Element)> Discrete { get; } =
        [.. FuzzTypes.Ranges.Where(t => t.Range.GetMethod("Values", Type.EmptyTypes) is not null)];

    /// <summary>A range at each end of the element type, where PostgreSQL can store and enumerate it.</summary>
    private static readonly Dictionary<Type, (object? FirstEnd, object LastEnd)> Ends = new()
    {
        [typeof(int)]       = (Int32Range.CreateFinite(int.MinValue, int.MinValue + 3), Int32Range.CreateFinite(int.MaxValue - 4, int.MaxValue, endInclusive: false)),
        [typeof(long)]      = (Int64Range.CreateFinite(long.MinValue, long.MinValue + 3), Int64Range.CreateFinite(long.MaxValue - 4, long.MaxValue, endInclusive: false)),
        [typeof(DateOnly)]  = (DateRange.CreateFinite(DateOnly.MinValue, new DateOnly(1, 1, 5)), DateRange.CreateFinite(new DateOnly(9999, 12, 25), DateOnly.MaxValue)),
        // NodaTime's first dates are before PostgreSQL's first date: the database cannot list them (RangeSeries).
        [typeof(LocalDate)] = (null, LocalDateRange.CreateFinite(new LocalDate(9999, 12, 25), new LocalDate(9999, 12, 31))),
        [typeof(YearMonth)] = (null, YearMonthRange.CreateFinite(new YearMonth(9999, 9), new YearMonth(9999, 12)))
    };

    [ClassInitialize]
    public static Task CreateDatabase(TestContext _) => QuestionDbContext.EnsureDatabase();

    [TestMethod]
    public async Task EveryDiscreteRangeType_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsGreaterThanOrEqualTo(5, Discrete.Count, "discrete range type discovery found too few types");

        var method   = typeof(RangeValuesQuestionParityTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        var asked    = 0;

        await Parallel.ForEachAsync(Discrete, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var (lines, count) = await (Task<(List<string>, int)>)method.MakeGenericMethod(type.Range, type.Element).Invoke(null, [])!;
            foreach (var line in lines) failures.Add(line);
            Interlocked.Add(ref asked, count);
        });

        Assert.IsGreaterThan(1000, asked, "too few questions were asked");
        Assert.IsEmpty(failures, $"{failures.Count} of {asked} answers differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(60)));
    }

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    private static async Task<(List<string>, int)> Sweep<TRange, T>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (low, high)       = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var (firstEnd, lastEnd) = Ends[typeof(T)];
        var name              = typeof(TRange).Name;

        await using (var write = new QuestionDbContext())
        {
            write.AddRange(
                new QuestionRow<TRange> { Id = 1, Value = TRange.Empty },
                new QuestionRow<TRange> { Id = 2, Value = TRange.CreateFinite(low, high, startInclusive: true, endInclusive: true) },
                new QuestionRow<TRange> { Id = 3, Value = TRange.CreateFinite(high, high, startInclusive: true, endInclusive: true) },
                new QuestionRow<TRange> { Id = 4, Value = (TRange)lastEnd },
                new QuestionRow<TRange> { Id = 5, Value = (TRange?)firstEnd ?? TRange.CreateFinite(low, low, startInclusive: true, endInclusive: true) },
                new QuestionRow<TRange> { Id = NullRow, Value = null });
            await write.SaveChangesAsync();
        }

        List<QuestionRow<TRange>> rows;
        await using (var read = new QuestionDbContext())
            rows = await read.Set<QuestionRow<TRange>>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        var failures = new List<string>();
        var asked    = 0;

        // The comparands as loaded: a value inside the probe range, the last value of the range at the end, and the
        // first value of the range at the start.
        var comparands = new[] { Values(rows[1]).ElementAt(2), Values(rows[3]).Last(), Values(rows[4]).First() };
        // The stepping overload: a number of the range's own unit, or for LocalDateRange a Period, which stays in memory.
        var stepped    = typeof(TRange).GetMethods().Single(m => m.Name == "Values" && m.GetParameters().Length == 1);
        var step       = stepped.GetParameters()[0].ParameterType is var type && (type == typeof(int) || type == typeof(long)) ? stepped : null;

        foreach (var comparand in comparands)
        {
            Expression inlined = Expression.Constant(comparand, typeof(T));
            Expression bound   = Expression.Field(Expression.Constant(new Box<T> { Value = comparand }), nameof(Box<T>.Value));

            foreach (var (form, c) in new[] { ("constant", inlined), ("parameter", bound) })
            {
                foreach (var (question, body, nullAnswer) in Questions<TRange, T>(c, step))
                {
                    var label = $"{name} {question} with {TRange.FormatValue(comparand, null, System.Globalization.CultureInfo.InvariantCulture)} as a {form}";
                    asked++;
                    failures.AddRange(await QuestionParity.Projected(label, rows, body, nullAnswer));
                    if (body.ReturnType == typeof(bool))
                    {
                        asked++;
                        failures.AddRange(await QuestionParity.Filtered(label, rows, (Expression<Func<QuestionRow<TRange>, bool>>)body));
                    }
                }
            }
        }

        // An unbounded range and a step of zero fail in the database, where memory throws. The range comes from the
        // column: over a captured range EF Core lists the values in memory before the query, as memory would.
        var column    = Expression.Property(Expression.Parameter(typeof(QuestionRow<TRange>), "r"), nameof(QuestionRow<TRange>.Value));
        var merge     = typeof(RangeExtensions).GetMethods()
                                               .Single(m => m.Name == "Merge" && m.GetGenericArguments().Length == 2 && m.GetParameters().Length == 2)
                                               .MakeGenericMethod(typeof(TRange), typeof(T));
        var captured  = Expression.Field(Expression.Constant(new Box<TRange> { Value = TRange.CreateUnboundedEnd(low, startInclusive: true) }), nameof(Box<TRange>.Value));
        var unbounded = Expression.Call(merge, column, Expression.Convert(captured, typeof(IRange<T>)));
        var raising   = new List<(string, Expression)> { ("Values() of a column merged with an unbounded range", Expression.Call(unbounded, typeof(TRange).GetMethod("Values", Type.EmptyTypes)!)) };
        if (step is not null)
            raising.Add(("Values(0) of a column", Expression.Call(column, step, Expression.Constant(Convert.ChangeType(0, step.GetParameters()[0].ParameterType), step.GetParameters()[0].ParameterType))));

        foreach (var (what, source) in raising)
        {
            asked++;
            var row  = (ParameterExpression)column.Expression!;
            var any  = Expression.Call(
                typeof(Enumerable).GetMethods().Single(m => m.Name == "Any" && m.GetParameters().Length == 2).MakeGenericMethod(typeof(T)),
                source,
                Expression.Lambda(Expression.GreaterThanOrEqual(Expression.Property(row, nameof(QuestionRow<TRange>.Id)), Expression.Constant(0)), Expression.Parameter(typeof(T), "v")));
            var memo = Expression.Lambda<Func<QuestionRow<TRange>, bool>>(any, row).Compile();
            if (Thrown(() => memo(rows[1])) is not (NotSupportedException or ArgumentOutOfRangeException))
                failures.Add($"{name} {what}: memory does not throw");

            await using var db = new QuestionDbContext();
            try
            {
                await db.Set<QuestionRow<TRange>>().Select(Expression.Lambda<Func<QuestionRow<TRange>, bool>>(any, row)).ToListAsync();
                failures.Add($"{name} {what}: the database answers where memory throws");
            }
            catch (PostgresException exception) when (exception.SqlState is "22P02" or "22007" or "22008")
            {
            }
            catch (Exception exception)
            {
                failures.Add($"{name} {what}: {exception.GetType().Name}: {exception.Message.Split('\n')[0]}");
            }
        }

        return (failures, asked);

        static Exception? Thrown(Action action)
        {
            try { action(); return null; }
            catch (Exception exception) { return exception; }
        }

        static IEnumerable<T> Values(QuestionRow<TRange> row)
            => (IEnumerable<T>)typeof(TRange).GetMethod("Values", Type.EmptyTypes)!.Invoke(row.Value, [])!;
    }

    private static IEnumerable<(string Name, LambdaExpression Body, object? NullAnswer)> Questions<TRange, T>(Expression c, MethodInfo? stepped)
        where TRange : class
        where T : struct, IEquatable<T>
    {
        var row   = Expression.Parameter(typeof(QuestionRow<TRange>), "r");
        var range = Expression.Property(row, nameof(QuestionRow<TRange>.Value));
        var e     = Expression.Parameter(typeof(T), "e");

        Expression ValuesOf(object? step)
            => step is null
                   ? Expression.Call(range, typeof(TRange).GetMethod("Values", Type.EmptyTypes)!)
                   : Expression.Call(range, stepped!, step as Expression ?? Expression.Constant(Convert.ChangeType(step, StepType()), StepType()));
        Type StepType() => stepped!.GetParameters()[0].ParameterType;

        LambdaExpression Element(Func<Expression, Expression> body) => Expression.Lambda(body(e), e);
        Expression Equal(Expression left)    => Expression.Equal(left, c, false, typeof(T).GetMethod("op_Equality", [typeof(T), typeof(T)]));
        Expression NotEqual(Expression left) => Expression.Not(Equal(left));

        Expression Call(Expression source, string method, params Expression[] arguments)
        {
            var generic = typeof(Enumerable).GetMethods()
                                            .Single(m => m.Name == method && m.GetParameters().Length == arguments.Length + 1
                                                      && (arguments.Length == 0 || m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2));
            return Expression.Call(generic.MakeGenericMethod(typeof(T)), [source, .. arguments]);
        }

        (string, LambdaExpression, object?) Q(string name, Expression body, object? nullAnswer)
            => (name, Expression.Lambda(body, row), nullAnswer);

        var values = ValuesOf(null);
        yield return Q("Values().Any()", Call(values, "Any"), false);
        yield return Q("Values().Any(==)", Call(values, "Any", Element(Equal)), false);
        yield return Q("Values().All(!=)", Call(values, "All", Element(NotEqual)), false);
        yield return Q("!Values().Any(==)", Expression.Not(Call(values, "Any", Element(Equal))), true);
        yield return Q("Values().Count()", Expression.Convert(Call(values, "Count"), typeof(int?)), null);
        yield return Q("Values().Count(==)", Expression.Convert(Call(values, "Count", Element(Equal)), typeof(int?)), null);
        yield return Q("Values().LongCount(!=)", Expression.Convert(Call(values, "LongCount", Element(NotEqual)), typeof(long?)), null);
        yield return Q("Values().Where(!=).Any()", Call(Call(values, "Where", Element(NotEqual)), "Any"), false);

        if (stepped is null) yield break;

        // 1 steps as Values() does, 2 and 7 do and don't divide the probe range, 400 passes the end of every
        // range but the date and month ones, and int.MaxValue / 2 passes the domain's end where a range reaches it.
        foreach (var step in new object[] { 1, 2, 7, 400, int.MaxValue / 2 })
        {
            var walk = ValuesOf(step);
            yield return Q($"Values({step}).Count()", Expression.Convert(Call(walk, "Count"), typeof(int?)), null);
            yield return Q($"Values({step}).Any(==)", Call(walk, "Any", Element(Equal)), false);
            yield return Q($"Values({step}).All(!=)", Call(walk, "All", Element(NotEqual)), false);
        }

        // The step bound as a parameter.
        var box = Activator.CreateInstance(typeof(Box<>).MakeGenericType(StepType()))!;
        box.GetType().GetField(nameof(Box<int>.Value))!.SetValue(box, Convert.ChangeType(3, StepType()));
        var bound = ValuesOf(Expression.Field(Expression.Constant(box), nameof(Box<int>.Value)));
        yield return Q("Values(@3).Count()", Expression.Convert(Call(bound, "Count"), typeof(int?)), null);
        yield return Q("Values(@3).Any(==)", Call(bound, "Any", Element(Equal)), false);
    }
}
