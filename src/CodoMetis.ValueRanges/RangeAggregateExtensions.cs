using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges;

/// <summary>
/// Aggregate operations over sequences of ranges — the in-memory counterparts of the
/// PostgreSQL <c>range_agg</c> and <c>range_intersect_agg</c> aggregate functions.
/// The EF Core provider translates them to those aggregates inside grouped queries.
/// </summary>
/// <remarks>
/// Four generic methods serve every range and range set type, the NodaTime ones included. C# does not
/// infer a type argument from a constraint, so the methods over ranges take their source as
/// <see cref="IRangeSetProducer{TRange,T,TSet}"/>, which every range type implements and which names
/// the element and set types; the methods over sets are generic over the set type alone
/// (<see cref="IRangeSetOperations{TSet}"/>). Before 11.0.0 the methods over ranges were one overload
/// per range type, and the NodaTime ones were in <c>NodaTimeRangeAggregateExtensions</c> (#549).
/// </remarks>
public static class RangeAggregateExtensions
{
    /// <summary>
    /// Aggregates the ranges into a normalized range set —
    /// equivalent to the PostgreSQL <c>range_agg</c> aggregate. Overlapping and adjacent
    /// inputs are merged; empty inputs are dropped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An empty source yields the empty set. Note that PostgreSQL
    /// aggregates return <c>NULL</c> over zero rows, so the translated SQL can materialize
    /// <see langword="null"/> where the in-memory operation returns the empty set.
    /// A <see langword="null"/> range is skipped, as PostgreSQL skips a <c>NULL</c> input, so a source
    /// of nothing but nulls is an empty source.
    /// </para>
    /// <para>
    /// One method serves every range type, the NodaTime ones included: C# infers all three type
    /// arguments from the source, <c>ranges.RangeAgg()</c>, because every range type is an
    /// <see cref="IRangeSetProducer{TRange,T,TSet}"/> that names its set type (#549).
    /// </para>
    /// </remarks>
    /// <param name="source">The ranges to aggregate. The element type is nullable, so a sequence read from a nullable property needs no cast.</param>
    /// <typeparam name="TRange">The range type, inferred from the source.</typeparam>
    /// <typeparam name="T">The element type of the range.</typeparam>
    /// <typeparam name="TSet">The range's own set type, <c>Int32RangeSet</c> for <c>Int32Range</c>.</typeparam>
    /// <returns>A normalized set covering every value of every input range.</returns>
    public static TSet RangeAgg<TRange, T, TSet>(this IEnumerable<IRangeSetProducer<TRange, T, TSet>?> source)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        ArgumentNullException.ThrowIfNull(source);
        return TSet.From(Ranges(source));
    }

    /// <summary>
    /// Intersects all ranges of the sequence into a single range — equivalent to the
    /// PostgreSQL <c>range_intersect_agg</c> aggregate.
    /// </summary>
    /// <remarks>
    /// An empty source yields <see langword="null"/>, matching the <c>NULL</c> PostgreSQL
    /// returns for aggregates over zero rows. Disjoint inputs collapse to
    /// <see cref="IRangeFactory{TRange,T}.Empty"/>.
    /// A <see langword="null"/> range is skipped, as PostgreSQL skips a <c>NULL</c> input, so a source
    /// of nothing but nulls is an empty source. One method serves every range type, as
    /// <see cref="RangeAgg{TRange,T,TSet}(IEnumerable{IRangeSetProducer{TRange,T,TSet}})"/> does.
    /// </remarks>
    /// <param name="source">The ranges to intersect. The element type is nullable, as for <c>RangeAgg</c>.</param>
    /// <typeparam name="TRange">The range type, inferred from the source.</typeparam>
    /// <typeparam name="T">The element type of the range.</typeparam>
    /// <typeparam name="TSet">The range's own set type; it takes no part in the answer, and is there so C# can infer the other two.</typeparam>
    /// <returns>
    /// The intersection of all input ranges, or <see langword="null"/> for an empty source.
    /// </returns>
    public static TRange? RangeIntersectAgg<TRange, T, TSet>(this IEnumerable<IRangeSetProducer<TRange, T, TSet>?> source)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        ArgumentNullException.ThrowIfNull(source);

        TRange? accumulator = null;
        foreach (var range in Ranges(source))
        {
            accumulator = accumulator is null ? range : accumulator.Intersect(range);
        }

        return accumulator;
    }

    /// <summary>
    /// Aggregates the sets into one normalized set, the union of all of them — equivalent to the
    /// PostgreSQL <c>range_agg</c> aggregate over multiranges.
    /// </summary>
    /// <remarks>
    /// An empty source yields the empty set, and an empty set adds nothing.
    /// A <see langword="null"/> set is skipped, as PostgreSQL skips a <c>NULL</c> input.
    /// As with the range overloads, PostgreSQL returns <c>NULL</c> over zero rows.
    /// </remarks>
    /// <param name="source">The sets to aggregate. The element type is nullable, so a sequence read from a nullable property needs no cast.</param>
    /// <typeparam name="TSet">The range set type, inferred from the source: <c>sets.RangeAgg()</c>.</typeparam>
    /// <returns>A normalized set covering every value of every input set.</returns>
    public static TSet RangeAgg<TSet>(this IEnumerable<TSet?> source)
        where TSet : class, IRangeSetOperations<TSet>
        => TSet.UnionAll(WithoutNulls(source));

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
    /// <param name="source">The sets to intersect. The element type is nullable, as for <c>RangeAgg</c>.</param>
    /// <typeparam name="TSet">The range set type, inferred from the source: <c>sets.RangeIntersectAgg()</c>.</typeparam>
    /// <returns>
    /// The values common to every input set, or <see langword="null"/> for an empty source.
    /// </returns>
    public static TSet? RangeIntersectAgg<TSet>(this IEnumerable<TSet?> source)
        where TSet : class, IRangeSetOperations<TSet>
    {
        TSet? accumulator = null;
        foreach (var set in WithoutNulls(source))
        {
            accumulator = accumulator is null ? set : accumulator.Intersect(set);
        }

        return accumulator;
    }

    /// <summary>The ranges of the source, its <see langword="null"/> elements skipped (<see cref="WithoutNulls{TItem}"/>).</summary>
    private static IEnumerable<TRange> Ranges<TRange, T, TSet>(IEnumerable<IRangeSetProducer<TRange, T, TSet>?> source)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
        where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        => WithoutNulls(source).Cast<TRange>();

    /// <summary>
    /// The source without its <see langword="null"/> elements. PostgreSQL's aggregates skip a
    /// <c>NULL</c> input, so a group over a nullable column aggregates the values it has.
    /// </summary>
    private static IEnumerable<TItem> WithoutNulls<TItem>(IEnumerable<TItem?> source)
        where TItem : class
        => source.OfType<TItem>();
}
