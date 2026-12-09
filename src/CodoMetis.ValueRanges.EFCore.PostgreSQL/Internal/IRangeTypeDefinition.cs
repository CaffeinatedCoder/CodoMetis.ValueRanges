using Microsoft.EntityFrameworkCore.Storage;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// Describes how one range type binds to PostgreSQL: its CLR types, its range and
/// multirange store types, and the corresponding type mappings. The non-generic view lets
/// the mapping source and translators work uniformly over all registered range types.
/// </summary>
internal interface IRangeTypeDefinition
{
    /// <summary>The range type, e.g. <c>DateRange</c>.</summary>
    Type RangeClrType { get; }

    /// <summary>The element type of the range, e.g. <see cref="DateOnly"/>.</summary>
    Type ElementClrType { get; }

    /// <summary>The range's own set type, e.g. <c>DateRangeSet</c>.</summary>
    Type RangeSetClrType { get; }

    /// <summary>
    /// The PostgreSQL range type name, e.g. <c>daterange</c>. Also the name of the range
    /// constructor function.
    /// </summary>
    string RangeStoreType { get; }

    /// <summary>
    /// The PostgreSQL multirange type name, e.g. <c>datemultirange</c>. Also the name of the
    /// multirange constructor function.
    /// </summary>
    string MultirangeStoreType { get; }

    /// <summary>
    /// The PostgreSQL subtype of the range, e.g. <c>date</c> for <c>daterange</c>. Used to
    /// resolve the element type mapping explicitly — the provider's CLR-type default can
    /// differ (e.g. <see cref="DateTime"/> defaults to <c>timestamptz</c>, but the
    /// <c>tsrange</c> subtype is <c>timestamp</c>).
    /// </summary>
    string ElementStoreType { get; }

    /// <summary>
    /// Whether the element domain is discrete (int, bigint, date). PostgreSQL canonicalizes
    /// discrete ranges to half-open <c>[lower, upper)</c> form while the model canonicalizes
    /// to closed <c>[lower, upper]</c>, so upper-bound extraction must compensate
    /// (<c>upper(x) - 1</c>) to keep server results equal to the in-memory results.
    /// </summary>
    bool IsDiscrete { get; }

    /// <summary>
    /// For a discrete type whose extremes Npgsql writes as <c>-infinity</c> / <c>infinity</c>, those extremes and
    /// the bounds memory loads for an exclusive bound at each, which the bound readers answer there. <see langword="null"/>
    /// for every other type, and with <c>Npgsql.DisableDateTimeInfinityConversions</c> set, where no extreme is an infinity.
    /// </summary>
    ExclusiveInfinity? ExclusiveInfinity => null;

    /// <summary>
    /// For a discrete type whose element spans several values of its store type (<c>YearMonthRange</c>, a month of
    /// dates), the step the upper bound readers take back from the stored bound instead of 1, and the element an
    /// inclusive <c>infinity</c> stands for. <see langword="null"/> for every other type.
    /// </summary>
    CoarseUpperBound? CoarseUpperBound => null;

    /// <summary>
    /// For a timestamp or date type whose <c>Length</c> is the time or the days between its bounds, how SQL measures it (#684, #689).
    /// <see langword="null"/> for every other type, whose <c>Length</c> the member translator knows by itself or
    /// leaves in memory.
    /// </summary>
    ElapsedLength? ElapsedLength => null;

    /// <summary>
    /// For a time or timestamp type whose <c>Split</c> steps by a span, how a question asked of its pieces binds the
    /// step (#652). <see langword="null"/> for every other type: a number, date or month range steps by a number, and a
    /// type that steps by a NodaTime <c>Period</c> splits in memory only.
    /// </summary>
    SplitStep? SplitStep => null;

    /// <summary>
    /// The type mapping for elements of the range, or <see langword="null"/> to resolve it
    /// from the type mapping source via <see cref="ElementClrType"/>/<see cref="ElementStoreType"/>.
    /// A definition whose element CLR type is unknown to the provider (e.g. NodaTime
    /// <c>YearMonth</c> stored as <c>date</c>) supplies its own converting mapping here.
    /// </summary>
    RelationalTypeMapping? ElementTypeMapping => null;

    /// <summary>
    /// Whether the PostgreSQL range constructor function can build this range in SQL.
    /// Requires the model's element granularity to equal the store subtype's granularity:
    /// converting the bounds elementwise preserves inclusiveness only then. A definition whose
    /// model is coarser than its subtype (e.g. months stored as <c>date</c>) opts out — the
    /// factory methods then evaluate client-side, and calls on column values fail to translate.
    /// </summary>
    bool SupportsSqlConstruction => true;

    /// <summary>The type mapping for the range type.</summary>
    RelationalTypeMapping RangeTypeMapping { get; }

    /// <summary>The type mapping for the set (multirange) type.</summary>
    RelationalTypeMapping RangeSetTypeMapping { get; }

    /// <summary>
    /// The range column mapped as the provider's own type (<c>NpgsqlRange&lt;T&gt;</c>), which is what a
    /// migration snapshot records a range property as. <see langword="null"/> where the definition has
    /// none: the type mapping source then leaves the pair to the provider (#561).
    /// </summary>
    RelationalTypeMapping? ProviderRangeTypeMapping => null;

    /// <summary>The multirange column mapped as the provider's own type (<c>NpgsqlRange&lt;T&gt;[]</c>); see <see cref="ProviderRangeTypeMapping"/>.</summary>
    RelationalTypeMapping? ProviderRangeSetTypeMapping => null;

    /// <summary>The <c>TRange.Empty</c> singleton, untyped.</summary>
    object EmptyRange { get; }

    /// <summary>The set type's <c>Empty</c> singleton, untyped: <c>'{}'</c>, what a value set with no elements bridges to (#487).</summary>
    object EmptyRangeSet { get; }

    /// <summary>The set type's <c>Infinite</c> singleton, untyped.</summary>
    object InfiniteRangeSet { get; }
}