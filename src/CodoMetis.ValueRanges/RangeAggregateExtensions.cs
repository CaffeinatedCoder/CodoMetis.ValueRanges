using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges;

/// <summary>
/// Aggregate operations over sequences of ranges — the in-memory counterparts of the
/// PostgreSQL <c>range_agg</c> and <c>range_intersect_agg</c> aggregate functions.
/// The EF Core provider translates them to those aggregates inside grouped queries.
/// </summary>
/// <remarks>
/// The overloads over ranges are declared per range type because C# cannot infer the element type
/// <c>T</c> from the range type alone (constraints do not participate in type inference). The
/// overloads over sets are generic over the set type alone
/// (<see cref="IRangeSetOperations{TSet}"/>), which C# does infer from the source, and so serve
/// every range set type, the NodaTime ones included.
/// </remarks>
public static class RangeAggregateExtensions
{
    /// <summary>
    /// Aggregates the ranges into a normalized range set —
    /// equivalent to the PostgreSQL <c>range_agg</c> aggregate. Overlapping and adjacent
    /// inputs are merged; empty inputs are dropped.
    /// </summary>
    /// <remarks>
    /// An empty source yields the empty set. Note that PostgreSQL
    /// aggregates return <c>NULL</c> over zero rows, so the translated SQL can materialize
    /// <see langword="null"/> where the in-memory operation returns the empty set.
    /// A <see langword="null"/> range is skipped, as PostgreSQL skips a <c>NULL</c> input, so a source
    /// of nothing but nulls is an empty source.
    /// </remarks>
    /// <param name="source">The ranges to aggregate.</param>
    /// <returns>A normalized set covering every value of every input range.</returns>
    public static Int32RangeSet RangeAgg(this IEnumerable<Int32Range> source)
        => Int32RangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static Int64RangeSet RangeAgg(this IEnumerable<Int64Range> source)
        => Int64RangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static DecimalRangeSet RangeAgg(this IEnumerable<DecimalRange> source)
        => DecimalRangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static Float64RangeSet RangeAgg(this IEnumerable<Float64Range> source)
        => Float64RangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static Float32RangeSet RangeAgg(this IEnumerable<Float32Range> source)
        => Float32RangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static DateRangeSet RangeAgg(this IEnumerable<DateRange> source)
        => DateRangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static DateTimeRangeSet RangeAgg(this IEnumerable<DateTimeRange> source)
        => DateTimeRangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static DateTimeOffsetRangeSet RangeAgg(this IEnumerable<DateTimeOffsetRange> source)
        => DateTimeOffsetRangeSet.From(WithoutNulls(source));

    /// <inheritdoc cref="RangeAgg(IEnumerable{Int32Range})"/>
    public static TimeRangeSet RangeAgg(this IEnumerable<TimeRange> source)
        => TimeRangeSet.From(WithoutNulls(source));

    /// <summary>
    /// Intersects all ranges of the sequence into a single range — equivalent to the
    /// PostgreSQL <c>range_intersect_agg</c> aggregate.
    /// </summary>
    /// <remarks>
    /// An empty source yields <see langword="null"/>, matching the <c>NULL</c> PostgreSQL
    /// returns for aggregates over zero rows. Disjoint inputs collapse to
    /// <see cref="IRangeFactory{TRange,T}.Empty"/>.
    /// A <see langword="null"/> range is skipped, as PostgreSQL skips a <c>NULL</c> input, so a source
    /// of nothing but nulls is an empty source.
    /// </remarks>
    /// <param name="source">The ranges to intersect.</param>
    /// <returns>
    /// The intersection of all input ranges, or <see langword="null"/> for an empty source.
    /// </returns>
    public static Int32Range? RangeIntersectAgg(this IEnumerable<Int32Range> source)
        => IntersectAggCore<Int32Range, int>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static Int64Range? RangeIntersectAgg(this IEnumerable<Int64Range> source)
        => IntersectAggCore<Int64Range, long>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static DecimalRange? RangeIntersectAgg(this IEnumerable<DecimalRange> source)
        => IntersectAggCore<DecimalRange, decimal>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static Float64Range? RangeIntersectAgg(this IEnumerable<Float64Range> source)
        => IntersectAggCore<Float64Range, double>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static Float32Range? RangeIntersectAgg(this IEnumerable<Float32Range> source)
        => IntersectAggCore<Float32Range, float>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static DateRange? RangeIntersectAgg(this IEnumerable<DateRange> source)
        => IntersectAggCore<DateRange, DateOnly>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static DateTimeRange? RangeIntersectAgg(this IEnumerable<DateTimeRange> source)
        => IntersectAggCore<DateTimeRange, DateTime>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static DateTimeOffsetRange? RangeIntersectAgg(this IEnumerable<DateTimeOffsetRange> source)
        => IntersectAggCore<DateTimeOffsetRange, DateTimeOffset>(WithoutNulls(source));

    /// <inheritdoc cref="RangeIntersectAgg(IEnumerable{Int32Range})"/>
    public static TimeRange? RangeIntersectAgg(this IEnumerable<TimeRange> source)
        => IntersectAggCore<TimeRange, TimeOnly>(WithoutNulls(source));

    /// <summary>
    /// Aggregates the sets into one normalized set, the union of all of them — equivalent to the
    /// PostgreSQL <c>range_agg</c> aggregate over multiranges.
    /// </summary>
    /// <remarks>
    /// An empty source yields the empty set, and an empty set adds nothing.
    /// A <see langword="null"/> set is skipped, as PostgreSQL skips a <c>NULL</c> input.
    /// As with the range overloads, PostgreSQL returns <c>NULL</c> over zero rows.
    /// </remarks>
    /// <param name="source">The sets to aggregate.</param>
    /// <typeparam name="TSet">The range set type, inferred from the source: <c>sets.RangeAgg()</c>.</typeparam>
    /// <returns>A normalized set covering every value of every input set.</returns>
    public static TSet RangeAgg<TSet>(this IEnumerable<TSet> source)
        where TSet : class, IRangeSetOperations<TSet>
    {
        var sets = WithoutNulls(source).ToList();
        if (sets.Count == 0) return TSet.Empty;

        // Pairwise, in rounds: each round walks every element once, so n sets cost O(N log n) element
        // steps over their N ranges. A running union would walk the growing result once per set.
        while (sets.Count > 1)
        {
            var merged = new List<TSet>((sets.Count + 1) / 2);
            for (var i = 0; i + 1 < sets.Count; i += 2)
                merged.Add(sets[i].Union(sets[i + 1]));

            if (sets.Count % 2 == 1) merged.Add(sets[^1]);
            sets = merged;
        }

        return sets[0];
    }

    /// <summary>
    /// Intersects all sets of the sequence into one set — equivalent to the PostgreSQL
    /// <c>range_intersect_agg</c> aggregate over multiranges.
    /// </summary>
    /// <remarks>
    /// An empty source yields <see langword="null"/>, matching the <c>NULL</c> PostgreSQL returns
    /// for aggregates over zero rows. Sets with no value in common, or an empty set among the
    /// inputs, give the empty set. A <see langword="null"/> set is skipped, as
    /// PostgreSQL skips a <c>NULL</c> input, so a source of nothing but nulls is an empty source.
    /// </remarks>
    /// <param name="source">The sets to intersect.</param>
    /// <typeparam name="TSet">The range set type, inferred from the source: <c>sets.RangeIntersectAgg()</c>.</typeparam>
    /// <returns>
    /// The values common to every input set, or <see langword="null"/> for an empty source.
    /// </returns>
    public static TSet? RangeIntersectAgg<TSet>(this IEnumerable<TSet> source)
        where TSet : class, IRangeSetOperations<TSet>
    {
        TSet? accumulator = null;
        foreach (var set in WithoutNulls(source))
        {
            accumulator = accumulator is null ? set : accumulator.Intersect(set);
        }

        return accumulator;
    }

    private static TRange? IntersectAggCore<TRange, T>(IEnumerable<TRange> source)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        TRange? accumulator = null;
        foreach (var range in source)
        {
            accumulator = accumulator is null ? range : accumulator.Intersect(range);
        }

        return accumulator;
    }

    /// <summary>
    /// The source without its <see langword="null"/> elements. PostgreSQL's aggregates skip a
    /// <c>NULL</c> input, so a group over a nullable column aggregates the values it has.
    /// </summary>
    private static IEnumerable<TItem> WithoutNulls<TItem>(IEnumerable<TItem?> source)
        where TItem : class
        => source.OfType<TItem>();
}
