using CodoMetis.ValueRanges.Core;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// Shape-based conversion between the range discriminated unions and the Npgsql provider
/// representations (<see cref="NpgsqlRange{T}"/> for ranges, <see cref="NpgsqlRange{T}"/>
/// arrays for multiranges). Works for any range type purely through the structural variant
/// interfaces — no per-type code.
/// </summary>
internal static class RangeProviderConversion
{
    /// <summary>
    /// Converts a range to its <see cref="NpgsqlRange{T}"/> provider representation.
    /// </summary>
    /// <param name="range">The range to convert.</param>
    /// <param name="normalizeValue">
    /// An optional per-element normalization applied on the way to the database, e.g. forcing
    /// <see cref="DateTimeKind.Unspecified"/> for <c>timestamp</c> or UTC for <c>timestamptz</c>.
    /// </param>
    public static NpgsqlRange<T> ToProvider<T>(IRange<T> range, Func<T, T>? normalizeValue)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        return range switch
               {
                   IEmptyRange<T> => NpgsqlRange<T>.Empty,
                   IInfinityRange<T> => new NpgsqlRange<T>(
                       default, lowerBoundIsInclusive: false, lowerBoundInfinite: true,
                       default, upperBoundIsInclusive: false, upperBoundInfinite: true),
                   IFiniteRange<T> finite => new NpgsqlRange<T>(
                       Normalize(finite.Start), finite.StartInclusive, lowerBoundInfinite: false,
                       Normalize(finite.End), finite.EndInclusive, upperBoundInfinite: false),
                   IUnboundedStartRange<T> unboundedStart => new NpgsqlRange<T>(
                       default, lowerBoundIsInclusive: false, lowerBoundInfinite: true,
                       Normalize(unboundedStart.End), unboundedStart.EndInclusive, upperBoundInfinite: false),
                   IUnboundedEndRange<T> unboundedEnd => new NpgsqlRange<T>(
                       Normalize(unboundedEnd.Start), unboundedEnd.StartInclusive, lowerBoundInfinite: false,
                       default, upperBoundIsInclusive: false, upperBoundInfinite: true),
                   _ => throw new InvalidOperationException($"Unknown range variant: {range.GetType()}.")
               };

        T Normalize(T value) => normalizeValue is null ? value : normalizeValue(value);
    }

    /// <summary>
    /// Refuses a range whose inclusive end is the last date of its type while Npgsql's infinity
    /// conversions are off (#627). PostgreSQL canonicalizes <c>[x, 9999-12-31]</c> to
    /// <c>[x, 10000-01-01)</c>, which <see cref="DateOnly"/> and NodaTime's <c>LocalDate</c> can't hold,
    /// so the row would save and never load again. With the conversions on, the last date is
    /// <c>infinity</c> and the range is stored as it is, so nothing is refused.
    /// </summary>
    public static void RequireLoadable<T>(IRange<T> range)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (InclusiveLastValue<T>.Refused is not { } last) return;

        var end = range switch
                  {
                      IFiniteRange<T> { EndInclusive: true } finite                 => finite.End,
                      IUnboundedStartRange<T> { EndInclusive: true } unboundedStart => unboundedStart.End,
                      _                                                              => (T?)null
                  };

        if (end is { } value && value.Equals(last))
            throw new InvalidOperationException(
                "The range " + ((IFormattable)range).ToString(null, System.Globalization.CultureInfo.InvariantCulture)
              + " ends inclusively on the last date its type holds. With Npgsql.DisableDateTimeInfinityConversions set, "
              + "PostgreSQL stores that end as the day after it, which no .NET date type can read, so the row would save "
              + "and never load again. End the range exclusively on that date, or leave its end unbounded.");
    }

    /// <summary>
    /// Converts an <see cref="NpgsqlRange{T}"/> read from the database back to the range type.
    /// Discrete types re-canonicalize to their closed form at construction.
    /// </summary>
    public static TRange FromProvider<TRange, T>(NpgsqlRange<T> value)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (value.IsEmpty) return TRange.Empty;

        return (value.LowerBoundInfinite, value.UpperBoundInfinite) switch
               {
                   (true, true)  => TRange.Infinite,
                   (true, false) => TRange.CreateUnboundedStart(value.UpperBound, value.UpperBoundIsInclusive),
                   (false, true) => TRange.CreateUnboundedEnd(value.LowerBound, value.LowerBoundIsInclusive),
                   (false, false) => TRange.CreateFinite(
                       value.LowerBound, value.UpperBound,
                       value.LowerBoundIsInclusive, value.UpperBoundIsInclusive)
               };
    }

    /// <summary>
    /// Converts a range set to its multirange provider representation —
    /// an array of <see cref="NpgsqlRange{T}"/> elements.
    /// </summary>
    public static NpgsqlRange<T>[] ToProvider<TRange, T>(IRangeSet<TRange, T> set, Func<T, T>? normalizeValue)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.Select(range => ToProvider(range, normalizeValue)).ToArray();

    /// <summary><see cref="RequireLoadable{T}(IRange{T})"/> for every range of a set.</summary>
    public static void RequireLoadable<TRange, T>(IRangeSet<TRange, T> set)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        foreach (var range in set) RequireLoadable(range);
    }

    /// <summary>
    /// Converts a multirange read from the database back to a normalized
    /// range set.
    /// </summary>
    public static TSet SetFromProvider<TSet, TRange, T>(NpgsqlRange<T>[] value)
        where TSet : IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => TSet.From(value.Select(FromProvider<TRange, T>));
}

/// <summary>
/// The last value of a discrete element type that a stored range may not end on inclusively, or null:
/// set through <see cref="LastDateRefusal.Register{T}"/> while Npgsql's infinity conversions are off (#627).
/// </summary>
internal static class InclusiveLastValue<T>
    where T : struct
{
    internal static T? Refused { get; set; }
}

/// <summary>
/// The element types whose last value a saved range may not end on inclusively, as checks over a property
/// value of any type: a range of that element type, or a set of such ranges (#627). Read by
/// <see cref="Query.ValueRangesSaveChangesInterceptor"/>.
/// </summary>
internal static class LastDateRefusal
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Action<object>> s_checks = new();

    internal static bool Any => !s_checks.IsEmpty;

    /// <summary>Whether a range of <paramref name="elementType"/> is refused when it ends on the type's last value.</summary>
    internal static bool Covers(Type elementType) => s_checks.ContainsKey(elementType);

    /// <summary>Refuses a saved range of <typeparamref name="T"/> that ends inclusively on <paramref name="last"/>.</summary>
    internal static void Register<T>(T last)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        InclusiveLastValue<T>.Refused = last;
        s_checks.TryAdd(typeof(T), static value =>
        {
            switch (value)
            {
                case IRange<T> range:
                    RangeProviderConversion.RequireLoadable(range);
                    break;
                case IEnumerable<IRange<T>> set:
                    foreach (var range in set) RangeProviderConversion.RequireLoadable(range);
                    break;
            }
        });
    }

    /// <summary>Throws for a property value that is a range, or a set of ranges, this would store unreadable.</summary>
    internal static void Check(object? value)
    {
        if (value is null) return;
        foreach (var check in s_checks.Values) check(value);
    }
}
