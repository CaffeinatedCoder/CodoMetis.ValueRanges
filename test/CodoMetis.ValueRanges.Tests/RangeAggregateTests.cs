using CodoMetis.ValueRanges.Core;
using IntSet = CodoMetis.ValueRanges.Int32RangeSet;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// Covers <c>RangeAgg</c> and <c>RangeIntersectAgg</c> — the in-memory counterparts of the
/// PostgreSQL <c>range_agg</c> and <c>range_intersect_agg</c> aggregates.
/// </summary>
[TestClass]
public class RangeAggregateTests
{
    // -------------------------------------------------------------------------
    // RangeAgg
    // -------------------------------------------------------------------------

    [TestMethod]
    public void RangeAgg_MergesOverlapsAndKeepsDisjointElements()
    {
        var result = new[]
        {
            Int32Range.CreateFinite(1, 5),
            Int32Range.CreateFinite(3, 8),   // overlaps the first — merged
            Int32Range.CreateFinite(20, 25)  // disjoint — kept separate
        }.RangeAgg();

        Assert.AreEqual(IntSet.From([Int32Range.CreateFinite(1, 8), Int32Range.CreateFinite(20, 25)]), result);
    }

    [TestMethod]
    public void RangeAgg_EmptySource_ReturnsEmptySet()
    {
        Assert.AreEqual(IntSet.Empty, Array.Empty<Int32Range>().RangeAgg());
    }

    [TestMethod]
    public void RangeAgg_DropsEmptyInputs()
    {
        var result = new[] { Int32Range.Empty, Int32Range.CreateFinite(1, 3) }.RangeAgg();

        Assert.AreEqual(1, result.Count);
    }

    [TestMethod]
    public void RangeAgg_WorksForContinuousTypes()
    {
        var result = new[]
        {
            DecimalRange.CreateFinite(1m, 5m),
            DecimalRange.CreateFinite(5m, 9m) // adjacent at 5 with complementary inclusiveness
        }.RangeAgg();

        Assert.AreEqual(1, result.Count);
        var merged = (IFiniteRange<decimal>)result[0];
        Assert.AreEqual(1m, merged.Start);
        Assert.AreEqual(9m, merged.End);
    }

    // -------------------------------------------------------------------------
    // RangeIntersectAgg
    // -------------------------------------------------------------------------

    [TestMethod]
    public void RangeIntersectAgg_ReturnsCommonIntersection()
    {
        var result = new[]
        {
            Int32Range.CreateFinite(1, 10),
            Int32Range.CreateFinite(5, 15),
            Int32Range.CreateFinite(0, 8)
        }.RangeIntersectAgg();

        Assert.AreEqual(Int32Range.CreateFinite(5, 8), result);
    }

    [TestMethod]
    public void RangeIntersectAgg_DisjointInputs_ReturnsEmptyRange()
    {
        var result = new[]
        {
            Int32Range.CreateFinite(1, 3),
            Int32Range.CreateFinite(10, 12)
        }.RangeIntersectAgg();

        Assert.AreEqual(Int32Range.Empty, result);
    }

    [TestMethod]
    public void RangeIntersectAgg_EmptySource_ReturnsNull()
    {
        Assert.IsNull(Array.Empty<Int32Range>().RangeIntersectAgg());
    }

    [TestMethod]
    public void RangeIntersectAgg_SingleElement_ReturnsThatElement()
    {
        var range = Int32Range.CreateFinite(1, 5);

        Assert.AreEqual(range, new[] { range }.RangeIntersectAgg());
    }

    [TestMethod]
    public void RangeIntersectAgg_InfinityIsNeutral()
    {
        var range = Int32Range.CreateFinite(1, 5);

        Assert.AreEqual(range, new[] { Int32Range.Infinite, range }.RangeIntersectAgg());
    }

    // -------------------------------------------------------------------------
    // Over a sequence of sets
    // -------------------------------------------------------------------------

    [TestMethod]
    public void RangeAgg_OverSets_IsTheUnionOfEverySet()
    {
        IntSet[] sets =
        [
            IntSet.From([Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(20, 25)]),
            IntSet.From([Int32Range.CreateFinite(6, 8)]),
            IntSet.Empty
        ];

        Assert.AreEqual("{[1,8],[20,25]}", sets.RangeAgg().ToString());
        Assert.AreEqual(IntSet.Empty, Array.Empty<IntSet>().RangeAgg());
        Assert.AreEqual(IntSet.Infinite, new[] { sets[0], IntSet.Infinite }.RangeAgg());
    }

    [TestMethod]
    public void RangeIntersectAgg_OverSets_KeepsWhatEverySetHolds()
    {
        IntSet[] sets =
        [
            IntSet.From([Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(20, 25)]),
            IntSet.From([Int32Range.CreateFinite(3, 22)])
        ];

        Assert.AreEqual("{[3,5],[20,22]}", sets.RangeIntersectAgg()!.ToString());
        Assert.IsNull(Array.Empty<IntSet>().RangeIntersectAgg(), "null for an empty source, as PostgreSQL's NULL");
        Assert.AreEqual(IntSet.Empty, new[] { sets[0], IntSet.Empty }.RangeIntersectAgg(), "an empty set empties the fold");
        Assert.AreEqual(IntSet.Empty, new[] { IntSet.Empty, sets[0] }.RangeIntersectAgg());
        Assert.AreEqual(sets[0], new[] { IntSet.Infinite, sets[0] }.RangeIntersectAgg(), "the infinite set is the identity");
    }

    // -------------------------------------------------------------------------
    // Null inputs, which range_agg and range_intersect_agg skip
    // -------------------------------------------------------------------------

    [TestMethod]
    public void EveryRangeOverload_SkipsANullRangeWhereverItStands()
    {
        var failures = AggregateNullInputs.Disagreements(typeof(Int32Range).Assembly, minimumRangeTypes: 9);

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void TheSetOverloads_SkipANullSetWhereverItStands()
    {
        var first  = IntSet.From([Int32Range.CreateFinite(1, 5), Int32Range.CreateFinite(20, 25)]);
        var second = IntSet.From([Int32Range.CreateFinite(3, 22)]);
        IntSet nothing = null!;

        foreach (var withNull in new[] { new[] { nothing, first, second }, [first, nothing, second], [first, second, nothing] })
        {
            Assert.AreEqual(new[] { first, second }.RangeAgg(), withNull.RangeAgg());
            Assert.AreEqual(new[] { first, second }.RangeIntersectAgg(), withNull.RangeIntersectAgg());
        }

        Assert.AreEqual(IntSet.Empty, new[] { nothing }.RangeAgg(), "nothing but nulls is an empty source");
        Assert.IsNull(new[] { nothing, nothing }.RangeIntersectAgg(), "nothing but nulls is an empty source");
    }

    /// <summary>
    /// <c>RangeAgg()</c> over sets unions them in one pass (the engine's <c>UnionAll</c>), not set by
    /// set. A running union, written out here, is the independent answer: over random sources of up
    /// to forty sets, with empty, infinite and half-unbounded sets among them, in both orders.
    /// </summary>
    [TestMethod]
    public void RangeAgg_OverSets_AnswersAsARunningUnionDoes()
    {
        var random   = new Random(275);
        var failures = new List<string>();

        for (var round = 0; round < 5_000; round++)
        {
            var sets = Enumerable.Range(0, random.Next(0, 41)).Select(_ => Draw(random)).ToList();

            var expected = sets.Aggregate(IntSet.Empty, (union, set) => union.Union(set));
            var actual   = sets.RangeAgg();
            var reversed = Enumerable.Reverse(sets).RangeAgg();

            if (!actual.Equals(expected) || !reversed.Equals(expected))
                failures.Add($"[{string.Join(", ", sets)}]: RangeAgg {actual}, reversed {reversed}, running union {expected}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures.Take(10)));

        static IntSet Draw(Random random) => random.Next(20) switch
        {
            0 => IntSet.Empty,
            1 => IntSet.Infinite,
            2 => IntSet.From(Int32Range.CreateUnboundedStart(random.Next(0, 60), true)),
            3 => IntSet.From(Int32Range.CreateUnboundedEnd(random.Next(0, 60), true)),
            _ => IntSet.From(Enumerable.Range(0, random.Next(1, 5)).Select(_ =>
            {
                var lower = random.Next(0, 60);
                return Int32Range.CreateFinite(lower, lower + random.Next(0, 4));
            }))
        };
    }

    /// <summary>
    /// The shapes the one-pass union decides itself: no set and only empty sets are the single
    /// <c>Empty</c>, an infinite set anywhere and two halves that meet are the single <c>Infinite</c>.
    /// </summary>
    [TestMethod]
    public void RangeAgg_OverSets_KeepsTheTwoDistinguishedSets()
    {
        var upTo5 = IntSet.From(Int32Range.CreateUnboundedStart(5, true));
        var from3 = IntSet.From(Int32Range.CreateUnboundedEnd(3, true));
        var one   = IntSet.From(Int32Range.CreateFinite(1, 3));

        Assert.AreSame(IntSet.Empty, Array.Empty<IntSet>().RangeAgg());
        Assert.AreSame(IntSet.Empty, new[] { IntSet.Empty, IntSet.Empty }.RangeAgg());
        Assert.AreSame(IntSet.Infinite, new[] { one, IntSet.Infinite, one }.RangeAgg());
        Assert.AreSame(IntSet.Infinite, new[] { upTo5, from3 }.RangeAgg());
        Assert.AreEqual(one, new[] { IntSet.Empty, one, IntSet.Empty }.RangeAgg());
        Assert.AreEqual("{(,5]}", new[] { one, upTo5 }.RangeAgg().ToString());
    }

    /// <summary>
    /// The set aggregates take a sequence whose elements may be <see langword="null"/>, as they skip
    /// one: the sets of a nullable property need no cast and raise no nullable warning. This project
    /// builds with warnings as errors, so compiling is the assertion. A per-type overload over
    /// <c>IEnumerable&lt;Int32RangeSet&gt;</c>, as 10.x declared it, warns here (CS8620).
    /// </summary>
    [TestMethod]
    public void TheSetOverloads_TakeANullableSource_WithoutAWarning()
    {
        IEnumerable<IntSet?> fromANullableProperty = [IntSet.From(Int32Range.CreateFinite(1, 3)), null];
        IntSet?[] array = [null, IntSet.From(Int32Range.CreateFinite(2, 9))];

        IntSet  union  = fromANullableProperty.Concat(array).RangeAgg();
        IntSet? common = fromANullableProperty.Concat(array).RangeIntersectAgg();

        Assert.AreEqual("{[1,9]}", union.ToString());
        Assert.AreEqual("{[2,3]}", common!.ToString());
    }

    /// <summary>
    /// The aggregates over ranges take a sequence read from a nullable property, which the test project
    /// builds with warnings as errors: one generic method per aggregate (#549), whose source element is
    /// nullable (#554). Before, each per-type overload took <c>IEnumerable&lt;Int32Range&gt;</c> and this
    /// call raised CS8620. The three type arguments are inferred from every receiver shape, in an
    /// expression tree too.
    /// </summary>
    [TestMethod]
    public void TheRangeAggregates_TakeANullableSource_WithoutAWarning_AndInferTheirTypes()
    {
        IEnumerable<Int32Range?> fromANullableProperty = [Int32Range.CreateFinite(1, 3), null];
        Int32Range?[] array = [null, Int32Range.CreateFinite(2, 9)];

        IntSet      union  = fromANullableProperty.Concat(array).RangeAgg();
        Int32Range? common = fromANullableProperty.Concat(array).RangeIntersectAgg();

        Assert.AreEqual("{[1,9]}", union.ToString());
        Assert.AreEqual("[2,3]", common!.ToString());

        List<Int32Range> list = [Int32Range.CreateFinite(1, 2)];
        Int32Range.Finite[] variants = [(Int32Range.Finite)Int32Range.CreateFinite(5, 6)];
        System.Collections.Immutable.ImmutableArray<Int64Range> immutable = [Int64Range.CreateFinite(1, 2)];

        Assert.AreEqual("{[1,2]}", list.RangeAgg().ToString());
        Assert.AreEqual("[5,6]", variants.RangeIntersectAgg()!.ToString());
        Int64RangeSet longs = immutable.RangeAgg();
        Assert.AreEqual("{[1,2]}", longs.ToString());

        System.Linq.Expressions.Expression<Func<IEnumerable<Int32Range?>, IntSet>> tree = ranges => ranges.RangeAgg();
        Assert.AreEqual("{[1,9]}", tree.Compile()(fromANullableProperty.Concat(array)).ToString());
    }
}
