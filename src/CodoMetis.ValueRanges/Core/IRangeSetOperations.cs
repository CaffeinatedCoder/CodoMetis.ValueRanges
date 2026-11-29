using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Serialization;

namespace CodoMetis.ValueRanges.Core;

/// <summary>
/// The part of a range set's contract that names the set type alone: the two distinguished sets,
/// the comparisons with another set and the algebra between two sets.
/// </summary>
/// <remarks>
/// It exists because C# does not infer type arguments from constraints. Code that is generic over a
/// set through <see cref="IRangeSetFactory{TSet,TRange,T}"/> has to name the range and element type
/// too; code constrained on this interface names one type parameter, which C# infers from an
/// argument. That is what lets <c>sets.RangeAgg()</c> and <c>sets.RangeIntersectAgg()</c> be one
/// generic method each instead of one overload per set type.
/// </remarks>
/// <typeparam name="TSet">The concrete range set type.</typeparam>
[JsonConverter(typeof(InterfaceDeclaredJsonConverter))]
public interface IRangeSetOperations<TSet> : IEquatable<TSet>, IComparable<TSet>
    where TSet : IRangeSetOperations<TSet>
{
    /// <summary>
    /// The union of any number of sets, in one pass. Internal: it is what <c>RangeAgg()</c> over sets
    /// runs, and it keeps this interface, like <see cref="IRangeSetFactory{TSet,TRange,T}"/>, to the
    /// set types of this package family.
    /// </summary>
    internal static abstract TSet UnionAll(IEnumerable<TSet> sets);

    /// <summary>The empty set — contains no ranges and no values.</summary>
    static abstract TSet Empty { get; }

    /// <summary>The set covering the entire domain — a single <see cref="IInfinityRange{T}"/> element.</summary>
    static abstract TSet Infinite { get; }

    /// <summary>
    /// Determines whether every value of <paramref name="other"/> is contained in this
    /// set — the multirange <c>@&gt;</c> operator.
    /// </summary>
    /// <param name="other">The set to test.</param>
    /// <returns>
    /// <see langword="true"/> if each element of <paramref name="other"/> is contained in
    /// this set; always <see langword="true"/> when <paramref name="other"/> is empty.
    /// </returns>
    /// <remarks>
    /// Each element of <paramref name="other"/> must be contained by a single element of
    /// this set — elements are disjoint and non-adjacent, so a contiguous range cannot span
    /// two of them. Delegates to <see cref="IRangeSet{TRange,T}.Contains(IRange{T})"/> per element: O(m log n).
    /// </remarks>
    bool Contains(TSet other);

    /// <summary>
    /// Determines whether every value of the set is contained in <paramref name="other"/> — the
    /// multirange <c>&lt;@</c> operator. Equivalent to <c>other.Contains(this)</c>.
    /// </summary>
    /// <param name="other">The set that should contain this set.</param>
    /// <returns>
    /// <see langword="true"/> if every element lies inside an element of <paramref name="other"/>;
    /// always <see langword="true"/> for the empty set.
    /// </returns>
    bool IsContainedBy(TSet other);

    /// <summary>
    /// Determines whether this set and <paramref name="other"/> share at least one value —
    /// the multirange <c>&amp;&amp;</c> operator.
    /// </summary>
    /// <param name="other">The set to test against.</param>
    /// <returns><see langword="true"/> if any pair of elements overlaps.</returns>
    /// <remarks>
    /// Probes with the smaller set and binary-searches the larger via
    /// <see cref="IRangeSet{TRange,T}.Overlaps(IRange{T})"/>: O(min(n,m) · log max(n,m)).
    /// </remarks>
    bool Overlaps(TSet other);

    /// <summary>
    /// Determines whether this set and <paramref name="other"/> are adjacent — the
    /// multirange <c>-|-</c> operator. Adjacency is <em>directional through the outer
    /// edges</em>, mirroring PostgreSQL: one set's last element must end exactly where the
    /// other set's first element begins. Interior boundaries never count.
    /// </summary>
    /// <param name="other">The set to test against.</param>
    /// <returns>
    /// <see langword="true"/> if one set attaches seamlessly after the other; always
    /// <see langword="false"/> when either set is empty or infinite.
    /// </returns>
    bool IsAdjacentTo(TSet other);

    /// <summary>
    /// Determines whether the whole set ends strictly before <paramref name="other"/>
    /// begins — the multirange <c>&lt;&lt;</c> operator, decided by this set's last element and the other's first.
    /// </summary>
    /// <param name="other">The set to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if this set's last element is strictly left of the first element of <paramref name="other"/>;
    /// always <see langword="false"/> when either set is empty.
    /// </returns>
    bool IsStrictlyLeftOf(TSet other);

    /// <summary>
    /// Determines whether the whole set begins strictly after <paramref name="other"/>
    /// ends — the multirange <c>&gt;&gt;</c> operator, decided by this set's first element and the other's last.
    /// </summary>
    /// <param name="other">The set to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if this set's first element is strictly right of the last element of <paramref name="other"/>;
    /// always <see langword="false"/> when either set is empty.
    /// </returns>
    bool IsStrictlyRightOf(TSet other);

    /// <summary>
    /// Determines whether the whole set does not extend to the right of <paramref name="other"/> —
    /// the multirange <c>&amp;&lt;</c> operator, comparing the upper bounds of the two last elements.
    /// </summary>
    /// <param name="other">The set to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if this set's last element does not extend right of the last element of <paramref name="other"/>;
    /// always <see langword="false"/> when either set is empty.
    /// </returns>
    bool DoesNotExtendRightOf(TSet other);

    /// <summary>
    /// Determines whether the whole set does not extend to the left of <paramref name="other"/> —
    /// the multirange <c>&amp;&gt;</c> operator, comparing the lower bounds of the two first elements.
    /// </summary>
    /// <param name="other">The set to compare against.</param>
    /// <returns>
    /// <see langword="true"/> if this set's first element does not extend left of the first element of <paramref name="other"/>;
    /// always <see langword="false"/> when either set is empty.
    /// </returns>
    bool DoesNotExtendLeftOf(TSet other);

    /// <summary>
    /// Returns the union of this set and <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The set to combine with.</param>
    /// <returns>A normalized set containing every value of both sets.</returns>
    /// <remarks>
    /// Both inputs are already sorted by lower bound, so they are merged into a single
    /// sorted stream in O(n + m) (rather than re-sorting the concatenation), then the
    /// greedy neighbour-merge runs once over the merged stream.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Union(TSet other);

    /// <summary>
    /// Returns the union of <paramref name="left"/> and <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to add to.</param>
    /// <param name="right">The set to combine with.</param>
    /// <returns>A normalized set containing every value of both sets.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator |(TSet left, TSet right);

    /// <summary>
    /// Returns the intersection of this set with <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The set to intersect with.</param>
    /// <returns>A normalized set containing the values common to both sets.</returns>
    /// <remarks>
    /// Both inputs are sorted, disjoint, and non-adjacent, so a two-pointer merge-join
    /// walks them in O(n + m) intersection calls (instead of the naive O(n · m) nested
    /// loop). The output is already sorted, disjoint, and non-adjacent — proved by case
    /// analysis on the pointer advance: each advance emits at most one intersection whose
    /// bounds lie strictly inside both input elements, so consecutive outputs inherit the
    /// real gaps of whichever input advanced — so the private constructor is used directly,
    /// skipping the re-normalization that <see cref="IRangeSetFactory{TSet,TRange,T}.From(IEnumerable{TRange})"/> would perform.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Intersect(TSet other);

    /// <summary>
    /// Returns the intersection of <paramref name="left"/> with <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to intersect.</param>
    /// <param name="right">The set to intersect with.</param>
    /// <returns>A normalized set containing the values common to both sets.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator &(TSet left, TSet right);

    /// <summary>
    /// Returns what remains of this set after removing every value covered by <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The set to subtract.</param>
    /// <returns>A normalized set of the remaining pieces.</returns>
    /// <remarks>
    /// Both inputs are sorted, disjoint, and non-adjacent, so a two-pointer walk subtracts
    /// <paramref name="other"/>'s elements from this set's elements in a single pass. Each
    /// element of this set is trimmed by the (contiguous run of) <paramref name="other"/>
    /// elements that overlap it; the <c>j</c> pointer only ever advances because
    /// <paramref name="other"/>'s elements that end before the current <c>this</c> element
    /// cannot overlap any later <c>this</c> element either. This avoids the
    /// O(|other| · normalization) cost of subtracting one element at a time and
    /// re-normalizing after each step.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    TSet Except(TSet other);

    /// <summary>
    /// Returns what remains of <paramref name="left"/> after removing every value covered by <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The set to subtract from.</param>
    /// <param name="right">The set to subtract.</param>
    /// <returns>A normalized set of the remaining pieces.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    static abstract TSet operator -(TSet left, TSet right);

    /// <summary>
    /// Returns the complement of this set — every value of the domain not covered by it.
    /// </summary>
    /// <returns>
    /// <see cref="Infinite"/> minus this set: the gaps between elements plus the unbounded
    /// stretches before the first and after the last element.
    /// </returns>
    TSet Complement();

    /// <summary>
    /// Returns the gaps between the set's elements: every value between its first and last
    /// element that the set does not cover.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="Complement"/>, nothing before the first element or after the last
    /// counts, so a set with fewer than two elements has no gaps. In an EF Core query this is
    /// <c>multirange(range_merge(set)) - set</c>.
    /// </remarks>
    /// <returns>
    /// <see cref="IRangeSet{TRange,T}.Merge"/> minus this set: one element per gap, in order, and
    /// <see cref="Empty"/> when the set is empty or a single range.
    /// </returns>
    TSet Gaps();

    /// <summary>
    /// Structural equality, delegating to <see cref="IEquatable{T}.Equals(T)"/>.
    /// Defined so that in-memory <c>==</c> agrees with the SQL <c>=</c> that the EF Core
    /// provider produces for multirange comparisons — the ranges themselves are records
    /// and already compare by value.
    /// </summary>
    static abstract bool operator ==(TSet? left, TSet? right);

    /// <summary>Structural inequality — the negation of <see cref="operator =="/>.</summary>
    static abstract bool operator !=(TSet? left, TSet? right);
}
