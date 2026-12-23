using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

// The algebra behind every range set type (Int32RangeSet, DateRangeSet, … and the four in the NodaTime
// satellite). Each of those types holds one engine and forwards to it, so a set's semantics are
// decided here and nowhere else: the invariant, the merge-joins, the null rules and the literal.
//
// The invariant, at all times: the elements are sorted by lower bound, pairwise disjoint and pairwise
// non-adjacent; empty ranges are dropped on construction, overlapping or adjacent inputs are merged,
// and any IInfinityRange element collapses the whole set to Infinite. Zero elements is the empty set.
//
// Until 11.0.0 this was the public RangeSet<TRange, T> (#275). The body is the same; the public
// documentation of each member now lives on IRangeSet, IRangeSetOperations and IRangeSetFactory.
internal sealed class RangeSetEngine<TRange, T> : IReadOnlyList<TRange>
    where TRange : IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    public static RangeSetEngine<TRange, T> Empty { get; } = new([]);

    public static RangeSetEngine<TRange, T> Infinite { get; } = new([TRange.Infinite]);

    public static IComparer<TRange> LowerBoundComparer => RangeLowerBoundComparer<TRange, T>.Instance;

    private readonly ImmutableArray<TRange> _elements;

    // True when the set is the Infinite singleton (a single IInfinityRange element).
    // Because Normalize collapses any Infinity input to [TRange.Infinite], a set containing
    // an Infinity element always has exactly one element.
    private bool IsInfiniteSet => _elements.Length == 1 && _elements[0] is IInfinityRange<T>;

    // Trusted: the caller guarantees the elements already satisfy the invariant
    // (sorted, disjoint, non-adjacent, no empties, no infinity alongside others).
    private RangeSetEngine(ImmutableArray<TRange> elements) => _elements = elements;

    public static RangeSetEngine<TRange, T> From(IEnumerable<TRange> ranges)
        => CollapseSingletons(Normalize(ranges));

    public static RangeSetEngine<TRange, T> From(params ReadOnlySpan<TRange> ranges)
        => CollapseSingletons(Normalize(ranges));

    // The union of any number of sets: range_agg over multiranges. Every input already holds the
    // invariant, so its elements go straight into the sort and greedy merge From ends in, with none
    // of From's per-range checks: one pass over all N ranges and one sort, as the generic
    // RangeSet<TRange, T> aggregate did through From(sets.SelectMany(…)). A running union would
    // walk the growing result once per set.
    public static RangeSetEngine<TRange, T> UnionAll(IEnumerable<RangeSetEngine<TRange, T>> sets)
    {
        RangeSetEngine<TRange, T>? first   = null;
        List<TRange>?              working = null;

        foreach (var set in sets)
        {
            if (set.IsInfiniteSet) return Infinite;
            if (set._elements.IsEmpty) continue;

            if (first is null)
            {
                first = set;
                continue;
            }

            working ??= [.. first._elements];
            working.AddRange(set._elements);
        }

        // No set, or one: nothing to merge. Two sets and more can merge into the infinite one,
        // (,5] with [3,), so the result is collapsed as every other is.
        return working is null
                   ? first ?? Empty
                   : CollapseSingletons(GreedyMerge(working, alreadySorted: false));
    }

    // Applies the singleton collapses (empty → Empty, single Infinity → Infinite) to an
    // already-normalized array. Used by From and by the merge-join set operations, which
    // produce output that already satisfies the invariant and so can skip re-normalization.
    private static RangeSetEngine<TRange, T> CollapseSingletons(ImmutableArray<TRange> normalized)
        => normalized.Length switch
           {
               0                                         => Empty,
               1 when normalized[0] is IInfinityRange<T> => Infinite,
               _                                         => new(normalized)
           };

    private static ImmutableArray<TRange> Normalize(IEnumerable<TRange> ranges)
    {
        // Fast path: a materialized single-element collection holding a non-empty,
        // non-infinity range is already normalized — skip the list/sort/merge entirely.
        // This is the common case for RangeSet.From([range]) and the wrap path used by
        // RangeExtensions.Union/Except when one operand is a single range.
        if (ranges is IReadOnlyCollection<TRange> { Count: 1 } single)
            return NormalizeSingle(single.First());

        var working  = new List<TRange>();
        var infinite = false;
        foreach (var range in ranges)
        {
            // A null anywhere refuses the whole call, so every input is read, also after an
            // infinity has decided the result.
            if (range is null) throw NullRange();
            if (range is IEmptyRange<T>) continue;
            if (range is IInfinityRange<T>) infinite = true;
            else if (!infinite) working.Add(range);
        }

        return infinite ? [TRange.Infinite] : NormalizeCollected(working);
    }

    // The span counterpart of Normalize(IEnumerable). Shares the single-element fast path and
    // the sort/merge tail with it, so the two entry points cannot drift apart on the invariant.
    private static ImmutableArray<TRange> Normalize(ReadOnlySpan<TRange> ranges)
    {
        if (ranges.Length == 1)
            return NormalizeSingle(ranges[0]);

        var working  = new List<TRange>(ranges.Length);
        var infinite = false;
        foreach (var range in ranges)
        {
            if (range is null) throw NullRange();
            if (range is IEmptyRange<T>) continue;
            if (range is IInfinityRange<T>) infinite = true;
            else if (!infinite) working.Add(range);
        }

        return infinite ? [TRange.Infinite] : NormalizeCollected(working);
    }

    // A lone range is already normalized once the two singleton inputs are folded away. The three
    // bounded shapes are named, so a value that is none of the five is refused here and cannot become
    // an element (the rule for every shape dispatch under Internals/, which this file now is).
    private static ImmutableArray<TRange> NormalizeSingle(TRange only)
        => only switch
           {
               null              => throw NullRange(),
               IEmptyRange<T>    => [],
               IInfinityRange<T> => [TRange.Infinite],
               IFiniteRange<T> or IUnboundedStartRange<T> or IUnboundedEndRange<T> => [only],
               _                 => throw new InvalidOperationException($"Unknown range variant: {only.GetType()}.")
           };

    // A null range is not an empty one: the set refuses it, as the value sets refuse a null
    // element, rather than dropping it and reporting fewer ranges than the caller supplied.
    private static ArgumentException NullRange()
        => new("A range set cannot contain a null range.", "ranges");

    // Sorts and merges the surviving ranges. The caller has already dropped empties and
    // short-circuited on Infinity.
    private static ImmutableArray<TRange> NormalizeCollected(List<TRange> working)
        => working.Count switch
           {
               0 => [],
               1 => [working[0]], // already trivially sorted and merged
               _ => GreedyMerge(working, alreadySorted: false)
           };

    // Greedy left-to-right merge of adjacent or overlapping neighbours. The input must be
    // sorted by lower bound (the RangeSet invariant); if `alreadySorted` is false the
    // working list is sorted in place first. The output preserves the sorted invariant and
    // is pairwise disjoint and pairwise non-adjacent.
    private static ImmutableArray<TRange> GreedyMerge(List<TRange> sorted, bool alreadySorted)
    {
        if (!alreadySorted)
            sorted.Sort(RangeSetHelpers.CompareByLowerBound<TRange, T>);

        var builder = ImmutableArray.CreateBuilder<TRange>(sorted.Count);
        var current = sorted[0];
        for (int i = 1; i < sorted.Count; i++)
        {
            var next = sorted[i];
            if (current.Overlaps(next) || current.IsAdjacentTo(next))
            {
                current = current.MergeWith<TRange>(next);
            }
            else
            {
                builder.Add(current);
                current = next;
            }
        }

        builder.Add(current);
        return builder.ToImmutable();
    }

    // Merges two already-normalized element arrays (each sorted, disjoint, non-adjacent,
    // no empties, no Infinity) into a single stream sorted by lower bound. Used by Union
    // to avoid re-sorting two inputs that are each already sorted.
    private static ImmutableArray<TRange> MergeSorted(
        ImmutableArray<TRange> a,
        ImmutableArray<TRange> b
    )
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;

        var builder = ImmutableArray.CreateBuilder<TRange>(a.Length + b.Length);
        int i       = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (RangeSetHelpers.CompareByLowerBound<TRange, T>(a[i], b[j]) <= 0)
                builder.Add(a[i++]);
            else
                builder.Add(b[j++]);
        }

        while (i < a.Length) builder.Add(a[i++]);
        while (j < b.Length) builder.Add(b[j++]);
        return builder.MoveToImmutable();
    }

    // -------------------------------------------------------------------------
    // IReadOnlyList<TRange>
    // -------------------------------------------------------------------------

    public int Count => _elements.Length;

    public TRange this[int index] => _elements[index];

    public IEnumerator<TRange> GetEnumerator() => ((IEnumerable<TRange>)_elements).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // -------------------------------------------------------------------------
    // State checks
    // -------------------------------------------------------------------------

    public bool IsEmpty() => _elements.IsEmpty;

    public bool IsUnboundedStart() =>
        !_elements.IsEmpty && _elements[0] is IUnboundedStartRange<T> or IInfinityRange<T>;

    public bool IsUnboundedEnd() =>
        !_elements.IsEmpty && _elements[^1] is IUnboundedEndRange<T> or IInfinityRange<T>;

    public bool IsInfinity() => IsInfiniteSet;

    public bool IsFinite() =>
        !_elements.IsEmpty && !IsUnboundedStart() && !IsUnboundedEnd();

    // -------------------------------------------------------------------------
    // Bound accessors
    // -------------------------------------------------------------------------

    public T? LowerBound() => _elements.IsEmpty ? null : _elements[0].LowerBound();

    public T? UpperBound() => _elements.IsEmpty ? null : _elements[^1].UpperBound();

    public bool LowerBoundInclusive() => !_elements.IsEmpty && _elements[0].LowerBoundInclusive();

    public bool UpperBoundInclusive() => !_elements.IsEmpty && _elements[^1].UpperBoundInclusive();

    // -------------------------------------------------------------------------
    // Query operations
    // -------------------------------------------------------------------------

    public bool Contains(T value)
    {
        // The infinite set contains every value, and its single element has no lower bound to
        // binary-search on — RangeLowerBound throws for IInfinityRange rather than inventing one.
        // Every other query here guards this first; until 8.0.0 this one did not, so
        // RangeSet.Infinite.Contains(value) threw where the single-range overload answered true.
        value = ((IRange<T>)TRange.Empty).NormalizeElement(value);
        if (IsInfiniteSet) return true;

        int idx = RangeSetHelpers.LastIndexWithLowerBoundAtOrBelow<TRange, T>(_elements, value);
        return idx >= 0 && _elements[idx].Contains(value);
    }

    public bool Contains(IRange<T> range)
    {
        // A predicate with a null operand is false, as a predicate over a NULL column is in a
        // query (#350). The same holds for every predicate below.
        if (range is null) return false;

        // ∅ ⊆ S for every S. This has to come before the empty-set guard rather than after it:
        // the two are the same question, since From drops empty elements and so the empty range
        // and the empty set are each other's normalized form. It is also the reading
        // Contains(RangeSet) has always applied, by iterating zero elements.
        if (range is IEmptyRange<T>) return true;

        if (_elements.IsEmpty) return false;
        if (range is IInfinityRange<T>) return IsInfiniteSet;

        // The infinite set contains every non-empty range. Also keeps the Infinity element
        // away from the bound helpers below, which reject that shape.
        if (IsInfiniteSet) return true;

        // Unbounded-start query (-∞, E]: only an IUnboundedStartRange element (which sorts
        // first) could contain it; if the first element isn't one, nothing can.
        if (range is IUnboundedStartRange<T>)
            return _elements[0] is IUnboundedStartRange<T> && _elements[0].Contains(range);

        // Query has a finite lower bound S: find the last element whose lower bound ≤ S —
        // the only candidate that could contain the query. Earlier elements end before S
        // (disjoint + sorted); later elements start after S.
        // The bound is finite: an unbounded start returned above, and an empty or infinite query earlier.
        var (lowerValue, _, _) = RangeSetHelpers.RangeLowerBound<T>(range);
        int idx = RangeSetHelpers.LastIndexWithLowerBoundAtOrBelow<TRange, T>(_elements, lowerValue);
        return idx >= 0 && _elements[idx].Contains(range);
    }

    public bool Contains(RangeSetEngine<TRange, T>? other)
    {
        if (other is null) return false;

        foreach (var range in other._elements)
        {
            if (!Contains(range)) return false;
        }

        return true;
    }

    public bool IsContainedBy(IRange<T> other) =>
        // A range has no gaps, so it holds the set exactly when it holds the outermost elements.
        other is not null && (_elements.IsEmpty || (other.Contains(_elements[0]) && other.Contains(_elements[^1])));

    public bool IsContainedBy(RangeSetEngine<TRange, T>? other) => other is not null && other.Contains(this);

    public bool Overlaps(IRange<T> range)
    {
        if (range is null || _elements.IsEmpty || range is IEmptyRange<T>) return false;
        if (range is IInfinityRange<T>) return true; // any non-empty element overlaps infinity

        // The infinite set overlaps every non-empty range. Also keeps the Infinity element
        // away from the bound helpers below, which reject that shape.
        if (IsInfiniteSet) return true;

        // Unbounded-end query [S, +∞): only the last element could possibly extend past S,
        // because upper bounds are strictly increasing. If the last element's upper bound
        // is below S, no element reaches S; otherwise the last element overlaps.
        if (range is IUnboundedEndRange<T>)
            return _elements[^1].Overlaps(range);

        // Query has a finite upper bound E: find the last element that starts before E — not the
        // last whose lower bound is ≤ E, which on a continuous domain is an element starting at E
        // that shares no value with a query ending there exclusively, while the element before it may.
        // The bound is finite: an unbounded end returned above, and an empty or infinite query earlier.
        var (upperValue, upperInclusive, _) = RangeSetHelpers.RangeUpperBound<T>(range);
        int idx = RangeSetHelpers.LastIndexStartingBefore<TRange, T>(_elements, upperValue, upperInclusive);
        return idx >= 0 && _elements[idx].Overlaps(range);
    }

    public bool Overlaps(RangeSetEngine<TRange, T>? other)
    {
        if (other is null) return false;

        var (probe, target) = other._elements.Length <= _elements.Length ? (other, this) : (this, other);
        foreach (var range in probe._elements)
        {
            if (target.Overlaps(range)) return true;
        }

        return false;
    }

    // -------------------------------------------------------------------------
    // Positional comparisons
    //
    // PostgreSQL compares multiranges positionally through their outermost elements
    // only: << and &> look at the first element, >> and &< at the last, and -|- at
    // the outermost boundaries of both operands. A range that would be adjacent to an
    // interior gap of the set is NOT adjacent to the set. These methods mirror that
    // exactly.
    // -------------------------------------------------------------------------

    public bool IsAdjacentTo(IRange<T> other)
    {
        if (other is null || _elements.IsEmpty || IsInfiniteSet) return false;
        if (other is IEmptyRange<T> or IInfinityRange<T>) return false;

        var (otherUpper, otherUpperInc, otherUpperInf) = RangeSetHelpers.RangeUpperBound<T>(other);
        var (otherLower, otherLowerInc, otherLowerInf) = RangeSetHelpers.RangeLowerBound<T>(other);
        var (firstLower, firstLowerInc, firstLowerInf) = RangeSetHelpers.RangeLowerBound<T>(_elements[0]);
        var (lastUpper, lastUpperInc, lastUpperInf)    = RangeSetHelpers.RangeUpperBound<T>(_elements[^1]);

        return (!otherUpperInf && !firstLowerInf
                && RangeBoundHelpers.BoundaryMeetsAdjacently<TRange, T>(
                    otherUpper, otherUpperInc, firstLower, firstLowerInc))
            || (!lastUpperInf && !otherLowerInf
                && RangeBoundHelpers.BoundaryMeetsAdjacently<TRange, T>(
                    lastUpper, lastUpperInc, otherLower, otherLowerInc));
    }

    public bool IsAdjacentTo(RangeSetEngine<TRange, T>? other)
    {
        if (other is null || _elements.IsEmpty || other._elements.IsEmpty) return false;
        if (IsInfiniteSet || other.IsInfiniteSet) return false;

        var (thisLower, thisLowerInc, thisLowerInf)   = RangeSetHelpers.RangeLowerBound<T>(_elements[0]);
        var (thisUpper, thisUpperInc, thisUpperInf)   = RangeSetHelpers.RangeUpperBound<T>(_elements[^1]);
        var (otherLower, otherLowerInc, otherLowerInf) = RangeSetHelpers.RangeLowerBound<T>(other._elements[0]);
        var (otherUpper, otherUpperInc, otherUpperInf) = RangeSetHelpers.RangeUpperBound<T>(other._elements[^1]);

        return (!thisUpperInf && !otherLowerInf
                && RangeBoundHelpers.BoundaryMeetsAdjacently<TRange, T>(
                    thisUpper, thisUpperInc, otherLower, otherLowerInc))
            || (!otherUpperInf && !thisLowerInf
                && RangeBoundHelpers.BoundaryMeetsAdjacently<TRange, T>(
                    otherUpper, otherUpperInc, thisLower, thisLowerInc));
    }

    public bool IsStrictlyLeftOf(IRange<T> other) =>
        !_elements.IsEmpty && _elements[^1].IsStrictlyLeftOf(other);

    public bool IsStrictlyLeftOf(RangeSetEngine<TRange, T>? other) =>
        other is not null && !_elements.IsEmpty && !other._elements.IsEmpty && _elements[^1].IsStrictlyLeftOf(other._elements[0]);

    public bool IsStrictlyRightOf(IRange<T> other) =>
        !_elements.IsEmpty && _elements[0].IsStrictlyRightOf(other);

    public bool IsStrictlyRightOf(RangeSetEngine<TRange, T>? other) =>
        other is not null && !_elements.IsEmpty && !other._elements.IsEmpty && _elements[0].IsStrictlyRightOf(other._elements[^1]);

    public bool DoesNotExtendRightOf(IRange<T> other) =>
        !_elements.IsEmpty && _elements[^1].DoesNotExtendRightOf(other);

    public bool DoesNotExtendRightOf(RangeSetEngine<TRange, T>? other) =>
        other is not null && !_elements.IsEmpty && !other._elements.IsEmpty && _elements[^1].DoesNotExtendRightOf(other._elements[^1]);

    public bool DoesNotExtendLeftOf(IRange<T> other) =>
        !_elements.IsEmpty && _elements[0].DoesNotExtendLeftOf(other);

    public bool DoesNotExtendLeftOf(RangeSetEngine<TRange, T>? other) =>
        other is not null && !_elements.IsEmpty && !other._elements.IsEmpty && _elements[0].DoesNotExtendLeftOf(other._elements[0]);

    // -------------------------------------------------------------------------
    // Set operations
    // -------------------------------------------------------------------------

    public RangeSetEngine<TRange, T> Union(TRange other) =>
        other is IEmptyRange<T> ? this : From(_elements.Append(other));

    public RangeSetEngine<TRange, T> Union(RangeSetEngine<TRange, T> other)
    {
        if (other.Count == 0) return this;
        if (Count       == 0) return other;
        if (IsInfiniteSet || other.IsInfiniteSet) return Infinite;

        var merged = MergeSorted(_elements, other._elements);
        // The merged stream is sorted but may contain overlapping/adjacent neighbours
        // across the two inputs — run the greedy merge once.
        var builder = ImmutableArray.CreateBuilder<TRange>(merged.Length);
        var current = merged[0];
        for (int i = 1; i < merged.Length; i++)
        {
            var next = merged[i];
            if (current.Overlaps(next) || current.IsAdjacentTo(next))
                current = current.MergeWith<TRange>(next);
            else
            {
                builder.Add(current);
                current = next;
            }
        }

        builder.Add(current);
        return CollapseSingletons(builder.ToImmutable());
    }

    public RangeSetEngine<TRange, T> Intersect(TRange other)
    {
        if (other is IEmptyRange<T>) return Empty;

        // Clipping each element against the same range preserves order, disjointness,
        // and non-adjacency (gaps can only grow) — the invariant holds without re-normalizing.
        var builder = ImmutableArray.CreateBuilder<TRange>();
        foreach (var element in _elements)
        {
            var intersection = element.Intersect(other);
            if (intersection is not IEmptyRange<T>) builder.Add(intersection);
        }

        return builder.Count == 0 ? Empty : new(builder.ToImmutable());
    }

    public RangeSetEngine<TRange, T> Intersect(RangeSetEngine<TRange, T> other)
    {
        if (Count == 0 || other.Count == 0) return Empty;
        if (IsInfiniteSet) return other;
        if (other.IsInfiniteSet) return this;

        var results = ImmutableArray.CreateBuilder<TRange>();
        int i       = 0, j = 0;
        while (i < _elements.Length && j < other._elements.Length)
        {
            var a            = _elements[i];
            var b            = other._elements[j];
            var intersection = a.Intersect(b);
            if (intersection is not IEmptyRange<T>)
                results.Add(intersection);
            // Advance the pointer whose element ends first — that element can no longer
            // overlap any element the other iterator will reach.
            if (RangeSetHelpers.UpperBoundLessThan<T>(a, b))
                i++;
            else
                j++;
        }

        return CollapseSingletons(results.ToImmutable());
    }

    public RangeSetEngine<TRange, T> Except(TRange other)
    {
        if (other is IEmptyRange<T>) return this;

        // X \ (-∞, +∞) is the empty set for every X. Without this the infinite-set branch below
        // asked the engine to shape ∞ \ ∞, which no arm covers: until 8.0.0 the fallback there
        // answered ∞, so RangeSet.Infinite.Except(TRange.Infinite) returned the whole domain.
        // The RangeSet overload has always guarded its own infinite operand this way.
        if (other is IInfinityRange<T>) return Empty;

        if (IsInfiniteSet) return ComplementOfSingle(other);

        // The pieces of each element, as the range-level Except shapes them. That method returns a set
        // type, which the engine does not know, so the three cases are written out here.
        var results = new List<TRange>();
        foreach (var element in _elements)
        {
            if (!element.Overlaps(other))
            {
                results.Add(element);
                continue;
            }

            if (other.Contains(element)) continue;

            var (left, right) = ExceptEngine.Execute<TRange, T>(element, other);
            results.Add(left);
            if (right is not null) results.Add(right);
        }

        return From(results);
    }

    public RangeSetEngine<TRange, T> Except(RangeSetEngine<TRange, T> other)
    {
        if (other.Count == 0) return this;
        if (other.IsInfiniteSet) return Empty;
        if (Count == 0) return this;
        if (IsInfiniteSet) return ComplementOfSet(other);

        return MergeExcept(other);
    }

    // Two-pointer subtraction: walks `this` and `other` together. For each element of `this`,
    // finds the run of `other` elements that overlap it and trims the element in place,
    // emitting left pieces as they are split off and keeping the right piece as `current`.
    // `j` is the durable cursor into `other` (monotonic across elements of `this`); `jj`
    // is the per-element probe cursor so the next element of `this` starts where the
    // previous one left off (an `other` element that ended inside the previous `this`
    // element may also overlap the next one).
    private RangeSetEngine<TRange, T> MergeExcept(RangeSetEngine<TRange, T> other)
    {
        var results       = new List<TRange>();
        int j             = 0;
        var otherElements = other._elements;

        foreach (var ti in _elements)
        {
            // Skip other elements that end strictly before ti starts — they can no longer
            // overlap ti or any later element of this set.
            while (j < otherElements.Length && RangeSetHelpers.IsStrictlyLeftOf<T>(otherElements[j], ti))
                j++;

            var current = ti;
            int jj      = j;
            while (jj < otherElements.Length)
            {
                var o = otherElements[jj];
                // `other` is sorted by lower bound, so once `o` starts strictly right of
                // `current`'s end, no later `o` can overlap `current` either.
                if (!current.Overlaps(o)) break;
                // `o` fully consumes `current`: nothing left to emit from this element.
                if (o.Contains(current))
                {
                    current = TRange.Empty; // sentinel: fully consumed
                    break;
                }

                // Subtract o from current via the same engine RangeExtensions.Except uses,
                // returning the leftover piece(s) directly — no intermediate RangeSet.
                var (left, right) = SubtractOne(current, o);
                if (right is null)
                {
                    current = left;
                }
                else
                {
                    results.Add(left);
                    current = right;
                }

                jj++;
            }

            if (current is not IEmptyRange<T>)
                results.Add(current);
        }

        return From(results);
    }

    // Dispatches a single subtraction (current \ o) to ExceptEngine.
    // Callers guarantee `current.Overlaps(o)` and `!o.Contains(current)`, so the engine
    // always returns a non-empty Left and an optional non-empty Right (one-piece trim or
    // two-piece split). `current` is never IInfinityRange here (the Infinite case is
    // handled by ComplementOfSet/ComplementOfSingle before this is reached).
    private static (TRange Left, TRange? Right) SubtractOne(TRange current, IRange<T> o)
        => ExceptEngine.Execute<TRange, T>(current, o);

    // Complement of a single range within the entire domain: (-∞, +∞) \ r.
    // Callers guarantee r is neither empty nor Infinity — Except(TRange) short-circuits both
    // before reaching here, since ∞ \ ∅ is ∞ and ∞ \ ∞ is the empty set, and neither is a
    // subtraction the engine should be asked to shape.
    private RangeSetEngine<TRange, T> ComplementOfSingle(TRange r)
    {
        var (left, right) = ExceptEngine.Execute<TRange, T>(TRange.Infinite, r);
        return right is null
                   ? RangeSetEngine<TRange, T>.From([left])
                   : RangeSetEngine<TRange, T>.From([left, right]);
    }

    // Complement of a normalized (sorted, disjoint, non-adjacent, non-Infinite) set within
    // the entire domain: (-∞, +∞) \ other. Walks `other` once, emitting the gaps between
    // consecutive elements plus the unbounded stretches before the first and after the last
    // element, with boundary inclusiveness flipped at each cut point. Runs in O(|other|)
    // instead of O(|other|²) which the repeated `Except(TRange)` accumulation would cost.
    private static RangeSetEngine<TRange, T> ComplementOfSet(RangeSetEngine<TRange, T> other)
    {
        var results = new List<TRange>(other._elements.Length + 1);

        // The lower "cursor" starts at -∞ and advances to each element's upper bound
        // (with inclusiveness flipped) after the gap before that element is emitted.
        bool cursorInfinite  = true; // cursor is -∞ initially
        T    cursorValue     = default!;
        bool cursorInclusive = false;

        foreach (var o in other._elements)
        {
            var (oLower, oLowerIncl, oLowerInf, oUpper, oUpperIncl, oUpperInf) =
                BoundsOf(o);

            // Emit the piece from the cursor to o's lower bound, with inclusiveness
            // flipped at o's lower bound. If o is unbounded on the left, this piece
            // would be (-∞, -∞) — empty — so it is skipped.
            if (!oLowerInf)
            {
                if (cursorInfinite)
                    results.Add(TRange.CreateUnboundedStart(oLower, !oLowerIncl));
                else
                    results.Add(TRange.CreateFinite(
                                    cursorValue, oLower, cursorInclusive, !oLowerIncl));
            }

            // Advance the cursor to o's upper bound (with inclusiveness flipped).
            if (oUpperInf)
            {
                // o extends to +∞, so the "after" stretch is empty. Since `other` is
                // sorted + disjoint, no later element can follow — stop emitting.
                cursorInfinite = true;
                break;
            }

            cursorInfinite  = false;
            cursorValue     = oUpper;
            cursorInclusive = !oUpperIncl;
        }

        // Final piece: from the cursor to +∞. Skipped if the cursor is +∞ (we broke out
        // above after an IUnboundedEndRange element) or -∞ (only when `other` is empty,
        // which the caller excludes — ComplementOfSet is only reached for non-empty other).
        if (!cursorInfinite)
            results.Add(TRange.CreateUnboundedEnd(cursorValue, cursorInclusive));

        return From(results);
    }

    // Returns (Lower, LowerIncl, LowerInfinite, Upper, UpperIncl, UpperInfinite) for any
    // non-empty range shape. The Lower/Upper values are `default` for unbounded sides and
    // must not be read when the corresponding Infinite flag is true. A set holding the infinity
    // range holds nothing else, and the only caller excludes that set via IsInfiniteSet first.
    private static (T Lower, bool LowerIncl, bool LowerInfinite,
        T Upper, bool UpperIncl, bool UpperInfinite) BoundsOf(IRange<T> range)
        => range switch
           {
               IFiniteRange<T> f => (f.Start, f.StartInclusive, false,
                                     f.End, f.EndInclusive, false),
               IUnboundedStartRange<T> s => (default!, false, true,
                                             s.End, s.EndInclusive, false),
               IUnboundedEndRange<T> e => (e.Start, e.StartInclusive, false,
                                           default!, false, true),
               // The infinity range never reaches here: Except returns Empty for an infinite operand
               // before the complement walk, so it is unreachable like every other shape left (#112).
               _ => throw new System.Diagnostics.UnreachableException(
                        $"BoundsOf reached a {range.GetType().Name}; Except handles the infinite set before the complement walk.")
           };

    public RangeSetEngine<TRange, T> Complement() => Infinite.Except(this);

    public RangeSetEngine<TRange, T> Gaps() =>
        _elements.Length < 2 ? Empty : From([Merge()]).Except(this);

    public RangeSetEngine<TRange, T> Gaps(TRange window) => From([window]).Except(this);

    public TRange Merge() =>
        _elements.Length switch
        {
            0 => TRange.Empty,
            1 => _elements[0],
            _ => _elements[0].Merge(_elements[^1])
        };

    // -------------------------------------------------------------------------
    // Equality
    // -------------------------------------------------------------------------

    public bool Equals(RangeSetEngine<TRange, T>? other) =>
        other is not null && (ReferenceEquals(this, other) || _elements.SequenceEqual(other._elements));

    public override bool Equals(object? obj) => Equals(obj as RangeSetEngine<TRange, T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var element in _elements) hash.Add(element);
        return hash.ToHashCode();
    }

    public static bool operator ==(RangeSetEngine<TRange, T>? left, RangeSetEngine<TRange, T>? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(RangeSetEngine<TRange, T>? left, RangeSetEngine<TRange, T>? right) =>
        !(left == right);

    public int CompareTo(RangeSetEngine<TRange, T>? other)
    {
        if (other is null) return 1;
        if (ReferenceEquals(this, other)) return 0;

        // multirange_cmp: the first element pair that differs decides, then the element count.
        int shared = Math.Min(_elements.Length, other._elements.Length);
        for (int i = 0; i < shared; i++)
        {
            int comparison = RangeOrder.Compare<T>(_elements[i], other._elements[i]);
            if (comparison != 0) return comparison;
        }

        return _elements.Length.CompareTo(other._elements.Length);
    }

    // -------------------------------------------------------------------------
    // IFormattable / IParsable
    // -------------------------------------------------------------------------

    public string ToString(string? format, IFormatProvider? provider)
    {
        if (_elements.IsEmpty)
            return "{}";

        var sb = new StringBuilder("{");
        sb.Append(_elements[0].ToString(format, provider));
        for (var i = 1; i < _elements.Length; i++)
        {
            sb.Append(',');
            sb.Append(_elements[i].ToString(format, provider));
        }

        sb.Append('}');
        return sb.ToString();
    }

    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    // The span forms write what ToString writes (#41): the set types forward here, as they do for ToString.
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        charsWritten = 0;
        var literal = new LiteralWriter(stackalloc char[SpanLiteral.StackChars], destination.Length);
        try
        {
            return TryAppend(ref literal, format, provider) && literal.TryCopyTo(destination, out charsWritten);
        }
        finally
        {
            literal.Return();
        }
    }

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        bytesWritten = 0;
        var literal = new LiteralWriter(stackalloc char[SpanLiteral.StackChars], utf8Destination.Length);
        try
        {
            return TryAppend(ref literal, format, provider) && literal.TryCopyTo(utf8Destination, out bytesWritten);
        }
        finally
        {
            literal.Return();
        }
    }

    private bool TryAppend(ref LiteralWriter literal, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        if (!literal.TryAppend('{')) return false;

        for (var i = 0; i < _elements.Length; i++)
        {
            if (i > 0 && !literal.TryAppend(',')) return false;
            if (!RangeFormat.TryAppend<TRange, T>(ref literal, _elements[i], format, provider)) return false;
        }

        return literal.TryAppend('}');
    }

    /// <param name="s">The multirange literal.</param>
    /// <param name="provider">Unused: the literal is invariant.</param>
    /// <param name="setType">The range set type being read, which a refusal names (<see cref="LiteralFormatException.TargetType"/>).</param>
    public static RangeSetEngine<TRange, T> Parse(string s, IFormatProvider? provider, Type setType)
        => Parse(s.AsSpan(), provider, setType);

    /// <inheritdoc cref="Parse(string, IFormatProvider?, Type)"/>
    public static RangeSetEngine<TRange, T> Parse(ReadOnlySpan<char> s, IFormatProvider? provider, Type setType)
    {
        // TRange exposes both Parse overloads through ISpanParsable, so this string argument
        // binds to the span one — it bound to the string overload before ISpanParsable was
        // added. Harmless today: every range type's two overloads are the same RangeFormat
        // call. A range type whose span parser diverged from its string parser would change
        // this result silently, and nothing here would catch it.
        try
        {
            var literals = RangeFormat.SplitSetLiterals(s);
            return From(literals.Select(l => TRange.Parse(l, provider)));
        }
        catch (FormatException ex)
        {
            // The engine is shared by every range set type, so the set type names itself (#44).
            throw LiteralFormatException.For(ex, s, setType);
        }
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out RangeSetEngine<TRange, T> result)
        => TryParse((s ?? string.Empty).AsSpan(), provider, out result);

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out RangeSetEngine<TRange, T> result)
    {
        try
        {
            var literals = RangeFormat.SplitSetLiterals(s);
            result = From(literals.Select(l => TRange.Parse(l, provider)));
            return true;
        }
        catch
        {
            result = Empty;
            return false;
        }
    }
}
