using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// The generic implementation of <see cref="IRangeTypeDefinition"/>: given only the two
/// store type names (and an optional element normalization for the way to the database),
/// it derives all CLR types and builds the range and multirange type mappings.
/// </summary>
/// <typeparam name="TRange">The range type, e.g. <c>DateRange</c>.</typeparam>
/// <typeparam name="T">The element type of the range.</typeparam>
/// <typeparam name="TSet">The range set type of <typeparamref name="TRange"/>, e.g. <c>DateRangeSet</c>.</typeparam>
internal sealed class RangeTypeDefinition<TRange, T, TSet> : IRangeTypeDefinition
    where TRange : class, IRangeFactory<TRange, T>, IRange<T>, IRangeSetProducer<TRange, T, TSet>
    where TSet : class, IRangeSetFactory<TSet, TRange, T>, IRangeSet<TRange, T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <param name="rangeStoreType">The range store type, e.g. <c>tsrange</c>.</param>
    /// <param name="multirangeStoreType">The multirange store type, e.g. <c>tsmultirange</c>.</param>
    /// <param name="elementStoreType">The element store type, e.g. <c>timestamp without time zone</c>.</param>
    /// <param name="normalizeValue">
    /// The reinterpretation a bound needs before Npgsql accepts it — <c>DateTimeKind.Unspecified</c>
    /// for <c>timestamp</c>, offset zero for <c>timestamptz</c>.
    /// </param>
    /// <param name="storeValue">
    /// The bound at the store's resolution, applied after <paramref name="normalizeValue"/>: for a
    /// temporal type <see cref="StoreTemporal"/>'s truncation, so a parameter, a JSON document and a
    /// SQL literal all carry the value Npgsql would send. Kept apart from the normalization so that
    /// one stays the element normalization the core type applies.
    /// </param>
    /// <param name="infinityText">
    /// <c>-infinity</c> / <c>infinity</c> for a bound Npgsql maps to it, otherwise <see langword="null"/>.
    /// </param>
    /// <param name="exclusiveInfinity">
    /// For a discrete type, the extremes <paramref name="infinityText"/> writes as infinities and the bound memory
    /// loads for an exclusive bound at each (<see cref="IRangeTypeDefinition.ExclusiveInfinity"/>). It applies only while
    /// <paramref name="infinityText"/> maps them, so not with <c>Npgsql.DisableDateTimeInfinityConversions</c> set.
    /// </param>
    /// <param name="splitStep">
    /// For a time or timestamp type, how a question asked of its <c>Split</c> binds the step (<see cref="IRangeTypeDefinition.SplitStep"/>, #652).
    /// </param>
    /// <param name="elapsedLength">
    /// For a timestamp or date type, how SQL measures its <c>Length</c> (<see cref="IRangeTypeDefinition.ElapsedLength"/>, #684, #689).
    /// </param>
    internal RangeTypeDefinition(
        string                         rangeStoreType,
        string                         multirangeStoreType,
        string                         elementStoreType,
        Func<T, T>?                    normalizeValue    = null,
        Func<T, T>?                    storeValue        = null,
        Func<T, string?>?              infinityText      = null,
        (T Min, T? Lower, T Max, T? Upper)? exclusiveInfinity = null,
        ElapsedLength?                 elapsedLength     = null,
        SplitStep?                     splitStep         = null)
    {
        ElapsedLength = elapsedLength;
        SplitStep     = splitStep;

        RangeStoreType      = rangeStoreType;
        MultirangeStoreType = multirangeStoreType;
        ElementStoreType    = elementStoreType;

        if (exclusiveInfinity is { } bounds && infinityText?.Invoke(bounds.Min) is not null && infinityText(bounds.Max) is not null)
            ExclusiveInfinity = new ExclusiveInfinity(bounds.Min, bounds.Lower, bounds.Max, bounds.Upper);

        // The server reads an inclusive end on the last date as the day after it, which no .NET date type
        // holds. With the infinity conversions off the writes refuse that range (#627); with them on only a
        // date the statement computes reaches the server as that date, and ExecuteUpdate tests it there (#939).
        if (exclusiveInfinity is { } last)
            LastDateRefusal.RegisterDateType(last.Max, startsInYearOne: last.Lower is not null);

        var toStore = (normalizeValue, storeValue) switch
                      {
                          (null, null)   => null,
                          ({ } n, null)  => n,
                          (null, { } v)  => v,
                          ({ } n, { } v) => (Func<T, T>)(bound => v(n(bound)))
                      };

        var range = new ValueRangeTypeMapping<TRange, T>(rangeStoreType, toStore, infinityText);
        var set   = new ValueRangeSetTypeMapping<TSet, TRange, T>(multirangeStoreType, toStore, infinityText);

        RangeTypeMapping            = range;
        RangeSetTypeMapping         = set;
        ProviderRangeTypeMapping    = range.ForProviderType();
        ProviderRangeSetTypeMapping = set.ForProviderType();

        // A bound or element operand — range @> x, a constructor argument — has to reach the store as
        // the range's own bounds do: normalized (a non-UTC DateTimeOffset otherwise throws on the way to
        // a timestamptz parameter) and at the store's resolution (a constant was Npgsql's literal).
        // Ranges without either keep the provider's element mapping.
        ElementTypeMapping = toStore is null && infinityText is null
                                 ? null
                                 : new RangeElementTypeMapping<TRange, T>(
                                     elementStoreType, toStore ?? (static value => value), infinityText ?? (static _ => null));
    }

    public Type RangeClrType => typeof(TRange);

    public Type ElementClrType => typeof(T);

    public Type RangeSetClrType => typeof(TSet);

    public string RangeStoreType { get; }

    public string MultirangeStoreType { get; }

    public string ElementStoreType { get; }

    // A domain with a successor function is discrete; continuous types return null.
    public bool IsDiscrete { get; } = TRange.NextValueAfter(default) is not null;

    public ExclusiveInfinity? ExclusiveInfinity { get; }

    public ElapsedLength? ElapsedLength { get; }

    public SplitStep? SplitStep { get; }

    public RelationalTypeMapping RangeTypeMapping { get; }

    public RelationalTypeMapping RangeSetTypeMapping { get; }

    public RelationalTypeMapping ProviderRangeTypeMapping { get; }

    public RelationalTypeMapping ProviderRangeSetTypeMapping { get; }

    public RelationalTypeMapping? ElementTypeMapping { get; }

    public object EmptyRange => TRange.Empty;

    public object EmptyRangeSet => TSet.Empty;

    public object InfiniteRangeSet => TSet.Infinite;
}