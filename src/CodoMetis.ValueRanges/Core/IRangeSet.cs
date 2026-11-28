using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// The instance view every range set type shares: an immutable, normalized set of disjoint ranges,
/// the in-memory counterpart of a PostgreSQL multirange (<c>int4multirange</c>,
/// <c>datemultirange</c>, …), read without naming the set type.
/// </summary>
/// <remarks>
/// <para>
/// A range set keeps one invariant at all times: its elements are sorted by lower bound, pairwise
/// disjoint and pairwise non-adjacent. Empty ranges are dropped on construction, overlapping or
/// adjacent inputs are merged, and any <see cref="IInfinityRange{T}"/> element collapses the whole
/// set to the infinite set. The members here rely on it for sub-linear answers.
/// </para>
/// <para>
/// The members whose operand or result is the set type itself (<c>Union</c>, <c>Contains</c> of
/// another set, …) are on <see cref="IRangeSetOperations{TSet}"/> and
/// <see cref="IRangeSetFactory{TSet,TRange,T}"/>. Like the range interfaces, the three are the
/// shared vocabulary of the shipped set types and not an extension point: implementing
/// <see cref="IRangeSetFactory{TSet,TRange,T}"/> needs an internal member.
/// </para>
/// </remarks>
/// <typeparam name="TRange">The concrete range type the set is composed of.</typeparam>
/// <typeparam name="T">The element type of the ranges.</typeparam>
[JsonConverter(typeof(InterfaceDeclaredJsonConverter))]
public interface IRangeSet<TRange, T> : IReadOnlyList<TRange>
    where TRange : IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <summary>
    /// Returns <see langword="true"/> if the set contains no ranges — equivalent to the
    /// PostgreSQL <c>isempty</c> function on multiranges.
    /// </summary>
    bool IsEmpty();

    /// <summary>
    /// Returns <see langword="true"/> if the set is unbounded on the left — its first
    /// element has no lower bound. Equivalent to the PostgreSQL <c>lower_inf</c> function
    /// on multiranges.
    /// </summary>
    bool IsUnboundedStart();

    /// <summary>
    /// Returns <see langword="true"/> if the set is unbounded on the right — its last
    /// element has no upper bound. Equivalent to the PostgreSQL <c>upper_inf</c> function
    /// on multiranges.
    /// </summary>
    bool IsUnboundedEnd();

    /// <summary>
    /// Returns <see langword="true"/> if the set covers the entire domain — the
    /// infinite set.
    /// </summary>
    /// <remarks>
    /// This is <em>not</em> <see cref="IsUnboundedStart"/> combined with
    /// <see cref="IsUnboundedEnd"/>. A set may run to infinity in both directions and still
    /// have a hole in the middle: <c>{(,5],[10,)}</c> is unbounded at both ends yet does not
    /// contain 7. Covering the whole domain means exactly one element, and that element an
    /// <see cref="IInfinityRange{T}"/> — which the normalization invariant makes the unique
    /// representation of full coverage.
    /// </remarks>
    bool IsInfinity();

    /// <summary>
    /// Returns <see langword="true"/> if the set is non-empty and bounded on both sides —
    /// every element has both a lower and an upper bound.
    /// </summary>
    /// <remarks>
    /// Only the first and last elements need testing: the sorted, disjoint, non-adjacent
    /// invariant leaves no way for an interior element to be unbounded.
    /// </remarks>
    bool IsFinite();

    /// <summary>
    /// Returns the lower bound of the set — the lower bound of its first element — or
    /// <see langword="null"/> when the set is empty or unbounded on the left.
    /// Equivalent to the PostgreSQL <c>lower</c> function on multiranges.
    /// </summary>
    T? LowerBound();

    /// <summary>
    /// Returns the upper bound of the set — the upper bound of its last element — or
    /// <see langword="null"/> when the set is empty or unbounded on the right.
    /// Equivalent to the PostgreSQL <c>upper</c> function on multiranges.
    /// </summary>
    T? UpperBound();

    /// <summary>
    /// Returns <see langword="true"/> if the set's first element has an inclusive lower
    /// bound — equivalent to the PostgreSQL <c>lower_inc</c> function on multiranges.
    /// </summary>
    bool LowerBoundInclusive();

    /// <summary>
    /// Returns <see langword="true"/> if the set's last element has an inclusive upper
    /// bound — equivalent to the PostgreSQL <c>upper_inc</c> function on multiranges.
    /// </summary>
    bool UpperBoundInclusive();

    /// <summary>
    /// Determines whether <paramref name="value"/> is contained in any range of the set.
    /// </summary>
    /// <param name="value">The value to test.</param>
    /// <returns><see langword="true"/> if some element contains the value.</returns>
    /// <remarks>
    /// Uses a binary search on the sorted lower bounds to locate the single element that
    /// could possibly contain <paramref name="value"/> (the last element whose lower bound
    /// is at or below the value), giving O(log n) instead of O(n).
    /// </remarks>
    bool Contains(T value);

    /// <summary>
    /// Determines whether <paramref name="range"/> is entirely contained within the set.
    /// </summary>
    /// <remarks>
    /// Because elements are pairwise disjoint and non-adjacent, a contiguous range can only
    /// be contained by a single element — spanning two elements would cross a real gap.
    /// A binary search on lower bounds locates the only candidate element in O(log n).
    /// </remarks>
    /// <param name="range">The range to test.</param>
    /// <returns>
    /// <see langword="true"/> if some element contains <paramref name="range"/>, or if
    /// <paramref name="range"/> is empty — the empty range is contained by every set,
    /// the empty set included.
    /// </returns>
    bool Contains(IRange<T> range);

    /// <summary>
    /// Determines whether every value of the set is contained in <paramref name="other"/> — the
    /// multirange <c>&lt;@</c> operator with a range on the right. Equivalent to
    /// <c>other.Contains(this)</c>.
    /// </summary>
    /// <param name="other">The range that should contain the set.</param>
    /// <returns>
    /// <see langword="true"/> if every element lies inside <paramref name="other"/>; always
    /// <see langword="true"/> for the empty set.
    /// </returns>
    bool IsContainedBy(IRange<T> other);

    /// <summary>
    /// Determines whether <paramref name="range"/> shares at least one value with the set.
    /// </summary>
    /// <param name="range">The range to test.</param>
    /// <returns><see langword="true"/> if some element overlaps <paramref name="range"/>.</returns>
    /// <remarks>
    /// Binary search on lower bounds narrows the test to a single candidate element in
    /// O(log n). The candidate is the rightmost element that starts before
    /// <paramref name="range"/> ends — a lower bound below the upper bound, or at it when both
    /// are inclusive. Every later element starts where the query has already stopped, and if the
    /// candidate's upper bound is below the query's lower bound, no element overlaps (upper
    /// bounds are strictly increasing in a normalized set, so all earlier elements end even
    /// earlier). Choosing the candidate by the bound value alone picked an element that starts
    /// exactly where the query stops, <c>[5,8)</c> for <c>[3,5)</c>, and missed the element
    /// before it; <c>Contains(IRange{T})</c> searches by the query's lower bound, where the
    /// value alone is the right key.
    /// </remarks>
    bool Overlaps(IRange<T> range);

    /// <summary>
    /// Determines whether the set is adjacent to <paramref name="other"/> — the multirange
    /// <c>-|-</c> operator. Adjacency is <em>directional through the outer edges</em>,
    /// mirroring PostgreSQL: <paramref name="other"/> must end exactly where the set's
    /// first element begins, or begin exactly where the set's last element ends. A range
    /// that touches an interior element — even the first element's inner side — is not
    /// adjacent to the set.
    /// </summary>
    /// <param name="other">The range to test against.</param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="other"/> attaches seamlessly before the
    /// first or after the last element; always <see langword="false"/> for an empty set,
    /// an infinite set, or an empty or infinite operand.
    /// </returns>
    bool IsAdjacentTo(IRange<T> other);

    /// <summary>
    /// Determines whether the whole set ends strictly before <paramref name="other"/>
    /// begins — the multirange <c>&lt;&lt;</c> operator, decided by the last element.
    /// </summary>
    /// <param name="other">The range to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if the last element is strictly left of <paramref name="other"/>;
    /// always <see langword="false"/> for an empty set or empty operand.
    /// </returns>
    bool IsStrictlyLeftOf(IRange<T> other);

    /// <summary>
    /// Determines whether the whole set begins strictly after <paramref name="other"/>
    /// ends — the multirange <c>&gt;&gt;</c> operator, decided by the first element.
    /// </summary>
    /// <param name="other">The range to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if the first element is strictly right of <paramref name="other"/>;
    /// always <see langword="false"/> for an empty set or empty operand.
    /// </returns>
    bool IsStrictlyRightOf(IRange<T> other);

    /// <summary>
    /// Determines whether the set does not extend to the right of <paramref name="other"/> —
    /// the multirange <c>&amp;&lt;</c> operator, comparing upper bounds via the last element.
    /// </summary>
    /// <param name="other">The range to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if the last element does not extend right of <paramref name="other"/>;
    /// always <see langword="false"/> for an empty set or empty operand.
    /// </returns>
    bool DoesNotExtendRightOf(IRange<T> other);

    /// <summary>
    /// Determines whether the set does not extend to the left of <paramref name="other"/> —
    /// the multirange <c>&amp;&gt;</c> operator, comparing lower bounds via the first element.
    /// </summary>
    /// <param name="other">The range to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if the first element does not extend left of <paramref name="other"/>;
    /// always <see langword="false"/> for an empty set or empty operand.
    /// </returns>
    bool DoesNotExtendLeftOf(IRange<T> other);

    /// <summary>
    /// Returns the smallest single range containing every value of the set, spanning any
    /// interior gaps — equivalent to the PostgreSQL <c>range_merge</c> function on
    /// multiranges. The empty set yields <see cref="IRangeFactory{TRange,T}.Empty"/>.
    /// </summary>
    /// <returns>The convex hull of the set: its first element merged with its last.</returns>
    TRange Merge();
}
