using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question asked of a range set's ranges (#94), <c>Any</c>, <c>All</c>, <c>Count</c> and <c>LongCount</c> over
/// the set, after <c>Where</c>, answers in PostgreSQL as it does in memory, for every discovered range set type.
/// </summary>
/// <remarks>
/// Per type, six rows: the empty set, one finite range, the infinite set, two ranges with a gap, the set
/// holding everything outside the finite range, and a NULL column. Each question compares the ranges with
/// a range read back from a row, inlined as a constant and bound as a parameter, in a projection and in a
/// filter. A NULL column answers by the value set rule (#355): <c>Any</c> and <c>All</c> are false and
/// <c>Count</c> is NULL.
/// </remarks>
[TestClass]
public sealed class RangeSetElementQuestionParityTests
{
    private const int NullRow = 6;

    /// <summary>Every discovered range type with its range set type, from the producer interface it implements.</summary>
    internal static IReadOnlyList<(Type Range, Type Element, Type Set)> RangeSets { get; } =
    [
        .. FuzzTypes.Ranges.Select(t => (t.Range, t.Element, Set: t.Range.GetInterfaces()
                                                               .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRangeSetProducer<,,>))
                                                               .GetGenericArguments()[2]))
    ];

    [ClassInitialize]
    public static Task CreateDatabase(TestContext _) => QuestionDbContext.EnsureDatabase();

    [TestMethod]
    public async Task EveryRangeSetType_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsGreaterThanOrEqualTo(13, RangeSets.Count, "range set type discovery found too few types");

        var method   = typeof(RangeSetElementQuestionParityTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        var asked    = 0;

        await Parallel.ForEachAsync(RangeSets, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var (lines, count) = await (Task<(List<string>, int)>)method.MakeGenericMethod(type.Set, type.Range, type.Element).Invoke(null, [])!;
            foreach (var line in lines) failures.Add(line);
            Interlocked.Add(ref asked, count);
        });

        Assert.IsGreaterThan(500, asked, "too few questions were asked");
        Assert.IsEmpty(failures, $"{failures.Count} of {asked} answers differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(60)));
    }

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    private static async Task<(List<string>, int)> Sweep<TSet, TRange, T>()
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var finite      = TRange.CreateFinite(low, high, startInclusive: true, endInclusive: false);
        var name        = typeof(TSet).Name;

        await using (var write = new QuestionDbContext())
        {
            write.AddRange(
                new QuestionRow<TSet> { Id = 1, Value = TSet.From([]) },
                new QuestionRow<TSet> { Id = 2, Value = TSet.From([finite]) },
                new QuestionRow<TSet> { Id = 3, Value = TSet.From([TRange.Infinite]) },
                new QuestionRow<TSet> { Id = 4, Value = TSet.From([TRange.CreateUnboundedStart(low, endInclusive: false), TRange.CreateUnboundedEnd(high, startInclusive: true)]) },
                new QuestionRow<TSet> { Id = 5, Value = TSet.From([TRange.CreateUnboundedEnd(low, startInclusive: true)]) },
                new QuestionRow<TSet> { Id = NullRow, Value = null });
            await write.SaveChangesAsync();
        }

        List<QuestionRow<TSet>> rows;
        await using (var read = new QuestionDbContext())
            rows = await read.Set<QuestionRow<TSet>>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        var failures = new List<string>();
        var asked    = 0;

        // The comparands as loaded: the finite range, and one of the two ranges with a gap between them.
        foreach (var comparand in new[] { rows[1].Value![0], rows[3].Value![0] })
        {
            Expression inlined = Expression.Constant(comparand, typeof(TRange));
            Expression bound   = Expression.Field(Expression.Constant(new Box<TRange> { Value = comparand }), nameof(Box<TRange>.Value));

            foreach (var (form, c) in new[] { ("constant", inlined), ("parameter", bound) })
            {
                foreach (var (question, body, nullAnswer) in Questions<TSet, TRange, T>(c))
                {
                    var label = $"{name} {question} with {comparand} as a {form}";
                    asked++;
                    failures.AddRange(await QuestionParity.Projected(label, rows, body, nullAnswer));
                    if (body.ReturnType == typeof(bool))
                    {
                        asked++;
                        failures.AddRange(await QuestionParity.Filtered(label, rows, (Expression<Func<QuestionRow<TSet>, bool>>)body));
                    }
                }
            }
        }

        return (failures, asked);
    }

    private static IEnumerable<(string Name, LambdaExpression Body, object? NullAnswer)> Questions<TSet, TRange, T>(Expression c)
        where TSet : class, IRangeSet<TRange, T>
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var row    = Expression.Parameter(typeof(QuestionRow<TSet>), "r");
        var ranges = Expression.Convert(Expression.Property(row, nameof(QuestionRow<TSet>.Value)), typeof(IEnumerable<TRange>));

        LambdaExpression Element(Expression<Func<TRange, TRange, bool>> template)
        {
            var w = Expression.Parameter(typeof(TRange), "w");
            return Expression.Lambda(FuzzEngine.Splice(template, w, c), w);
        }

        Expression Call(Expression source, string method, params Expression[] arguments)
            => Expression.Call(typeof(Enumerable), method, [typeof(TRange)], [source, .. arguments]);

        (string, LambdaExpression, object?) Q(string name, Expression body, object? nullAnswer)
            => (name, Expression.Lambda(body, row), nullAnswer);

        var equal    = Element((w, x) => w == x);
        var overlaps = Element((w, x) => w.Overlaps(x));
        var within   = Element((w, x) => w.IsContainedBy(x));

        yield return Q("Any()", Call(ranges, "Any"), false);
        yield return Q("Any(==)", Call(ranges, "Any", equal), false);
        yield return Q("Any(Overlaps)", Call(ranges, "Any", overlaps), false);
        yield return Q("All(Overlaps)", Call(ranges, "All", overlaps), false);
        yield return Q("All(IsContainedBy)", Call(ranges, "All", within), false);
        yield return Q("!Any(Overlaps)", Expression.Not(Call(ranges, "Any", overlaps)), true);
        yield return Q("Count(Overlaps)", Expression.Convert(Call(ranges, "Count", overlaps), typeof(int?)), null);
        yield return Q("LongCount(==)", Expression.Convert(Call(ranges, "LongCount", equal), typeof(long?)), null);
        yield return Q("Where(Overlaps).Any()", Call(Call(ranges, "Where", overlaps), "Any"), false);
    }
}
