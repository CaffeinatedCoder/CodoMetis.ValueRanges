using System.Collections;
using System.Data.Common;
using CodoMetis.ValueRanges;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.NodaTime.Storage;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodaTime;
using NodaTime.Text;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal.Mapping;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.NodaTime.Internal;
// EF1001 here is EF's analyzer reading CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal
// as an internal namespace — it keys on the `EntityFrameworkCore.*.Internal` shape, not on an
// attribute. That warning is aimed at consumers of the plugin; this satellite is the same codebase
// and builds on those types by design.
#pragma warning disable EF1001


/// <summary>
/// Binds <see cref="YearMonthRange"/> to a month-aligned PostgreSQL <c>daterange</c>.
/// PostgreSQL has no month-granularity range type and <see cref="YearMonth"/> has no wire
/// representation, so every boundary converts through its days: a closed upper bound expands
/// to the last day of its month, which the server canonicalizes to an exclusive first-of-next-month.
/// The store types are shared with <c>DateRange</c>/<c>LocalDateRange</c> — lookups by CLR
/// type stay unambiguous, and store-name-only resolution remains with the first registration.
/// </summary>
/// <remarks>
/// The model is coarser than the <c>date</c> subtype, so <see cref="SupportsSqlConstruction"/>
/// is <see langword="false"/>: converting factory bounds elementwise cannot express a closed
/// month upper bound (the server would canonicalize by one day, not one month). Reads validate
/// month alignment — a <c>daterange</c> covering partial months fails loudly rather than
/// silently shifting boundaries.
/// </remarks>
internal sealed class YearMonthRangeTypeDefinition : IRangeTypeDefinition
{
    /// <summary>
    /// 9999-12 ends on 9999-12-31, which with Npgsql's infinity conversions off the server stores as ending
    /// before 10000-01-01, a date no <see cref="LocalDate"/> holds: a saved range ending inclusively on it is
    /// refused, as the date ranges' are (#627). With them on, a range an <c>ExecuteUpdate</c> computes in SQL
    /// is tested as theirs is (#939).
    /// </summary>
    public YearMonthRangeTypeDefinition()
        => LastDateRefusal.RegisterDateType(new YearMonth(9999, 12), startsInYearOne: false);

    public Type RangeClrType => typeof(YearMonthRange);

    public Type ElementClrType => typeof(YearMonth);

    public Type RangeSetClrType => typeof(YearMonthRangeSet);

    public string RangeStoreType => "daterange";

    public string MultirangeStoreType => "datemultirange";

    public string ElementStoreType => "date";

    public bool IsDiscrete => true;

    public bool SupportsSqlConstruction => false;

    /// <summary>
    /// A month back from the stored exclusive bound is the first day of the last month, as a <see cref="YearMonth"/>
    /// operand binds; a day back is its last day, which compares unequal to it (#506). 9999-12 ends on
    /// <c>infinity</c>.
    /// </summary>
    public CoarseUpperBound CoarseUpperBound { get; } = new("1 month", new YearMonth(9999, 12));

    /// <summary>
    /// <c>Length</c> counts the months between the bounds (#691). <c>-infinity</c> is the only lower bound that loads as
    /// the first ISO month, -9998-01, since PostgreSQL's dates start in 4714 BC, so every finite one is measured. An
    /// end in 9999-12 is stored as <c>infinity</c>, or as the finite 10000-01-01, which does not load, so the last
    /// measured exclusive upper bound is 9999-12-01, written as <c>DATE '9999-12-01'</c> through the element mapping.
    /// </summary>
    public ElapsedLength ElapsedLength { get; } = new(typeof(int), FirstMeasured: null, LastMeasured: new YearMonth(9999, 12), InMonths: true);

    public RelationalTypeMapping? ElementTypeMapping { get; } = new YearMonthTypeMapping();

    public RelationalTypeMapping RangeTypeMapping { get; } = new YearMonthRangeTypeMapping();

    public RelationalTypeMapping RangeSetTypeMapping { get; } = new YearMonthRangeSetTypeMapping();

    public object EmptyRange => YearMonthRange.Empty;

    public object EmptyRangeSet => YearMonthRangeSet.Empty;

    public object InfiniteRangeSet => YearMonthRangeSet.Infinite;
}

/// <summary>
/// The shared model↔provider conversions: a <see cref="YearMonthRange"/> travels as the
/// <see cref="NpgsqlRange{T}"/> of <see cref="LocalDate"/> covering exactly its months, and
/// its SQL literals print in the equivalent date form.
/// </summary>
internal static class YearMonthRangeConversion
{
    internal static NpgsqlRange<LocalDate> ToProvider(YearMonthRange model)
        => RangeProviderConversion.ToProvider(model.ToLocalDateRange(), normalizeValue: null);

    internal static YearMonthRange FromProvider(NpgsqlRange<LocalDate> provider)
        => RangeProviderConversion.FromProvider<LocalDateRange, LocalDate>(provider).ToYearMonthRange();

    internal static NpgsqlRange<LocalDate>[] ToProvider(YearMonthRangeSet set)
        => set.Select(ToProvider).ToArray();

    internal static YearMonthRangeSet SetFromProvider(NpgsqlRange<LocalDate>[] value)
        => YearMonthRangeSet.From(value.Select(FromProvider));

    internal static LocalDateRange DateForm(YearMonthRange model) => model.ToLocalDateRange();

    internal static LocalDateRangeSet DateForm(YearMonthRangeSet set)
        => LocalDateRangeSet.From(set.Select(range => range.ToLocalDateRange()));
}

/// <summary>
/// Maps <see cref="YearMonthRange"/> to a month-aligned <c>daterange</c> column.
/// </summary>
internal sealed class YearMonthRangeTypeMapping : RelationalTypeMapping, INpgsqlRangeTypeMapping
{
    internal YearMonthRangeTypeMapping()
        : base(new RelationalTypeMappingParameters(
                   new CoreTypeMappingParameters(
                       typeof(YearMonthRange),
                       new ValueConverter<YearMonthRange, NpgsqlRange<LocalDate>>(
                           model => YearMonthRangeConversion.ToProvider(model),
                           provider => YearMonthRangeConversion.FromProvider(provider)),
                       new ImmutableValueComparer<YearMonthRange>(),
                       new ImmutableValueComparer<YearMonthRange>(),
                       jsonValueReaderWriter: YearMonthRangeJsonValueReaderWriter.Instance),
                   "daterange"))
    {
    }

    private YearMonthRangeTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new YearMonthRangeTypeMapping(parameters);

    /// <inheritdoc />
    protected override void ConfigureParameter(DbParameter parameter)
    {
        base.ConfigureParameter(parameter);

        if (parameter is not NpgsqlParameter npgsqlParameter) return;

        // EF normally applies the value converter before the parameter is configured;
        // converting here as well keeps direct usage (e.g. raw SQL) working.
        if (npgsqlParameter.Value is YearMonthRange model)
            npgsqlParameter.Value = YearMonthRangeConversion.ToProvider(model);

        npgsqlParameter.DataTypeName = StoreType;
    }

    /// <inheritdoc />
    public override string GenerateSqlLiteral(object? value)
        => value is null ? $"NULL::{StoreType}" : base.GenerateSqlLiteral(value);

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value)
    {
        // A month literal must print in date form — [2024-01,2024-03] is not a daterange.
        var range = value switch
                    {
                        YearMonthRange model => YearMonthRangeConversion.DateForm(model),
                        NpgsqlRange<LocalDate> provider =>
                            RangeProviderConversion.FromProvider<LocalDateRange, LocalDate>(provider),
                        _ => throw new InvalidOperationException(
                                 $"Cannot generate a '{StoreType}' SQL literal for a value of type '{value.GetType()}'.")
                    };

        // The date form's store text: its invariant literal, with LocalDate.MaxIsoValue — the end of a
        // range up to 9999-12 — written as infinity, as Npgsql sends it.
        // A year before 1 goes in PostgreSQL's era form, which only a literal needs (#626).
        return $"'{PostgresEra.Literal(StoreText<LocalDateRange>.Format(range), StoreType)}'::{StoreType}";
    }
    // As ValueRangeTypeMapping: Npgsql 11's WITHOUT OVERLAPS and PERIOD accept only a mapping that implements
    // INpgsqlRangeTypeMapping (#150), and the value is already IComparable<T> in PostgreSQL's order.
    IComparer? INpgsqlRangeTypeMapping.CreateCurrentValueComparer(Type clrType) => null;
}

/// <summary>
/// Maps <see cref="YearMonthRangeSet"/> to a month-aligned
/// <c>datemultirange</c> column.
/// </summary>
internal sealed class YearMonthRangeSetTypeMapping : RelationalTypeMapping, INpgsqlRangeTypeMapping
{
    internal YearMonthRangeSetTypeMapping()
        : base(new RelationalTypeMappingParameters(
                   new CoreTypeMappingParameters(
                       typeof(YearMonthRangeSet),
                       new ValueConverter<YearMonthRangeSet, NpgsqlRange<LocalDate>[]>(
                           model => YearMonthRangeConversion.ToProvider(model),
                           provider => YearMonthRangeConversion.SetFromProvider(provider)),
                       new ImmutableValueComparer<YearMonthRangeSet>(),
                       new ImmutableValueComparer<YearMonthRangeSet>(),
                       jsonValueReaderWriter: YearMonthRangeSetJsonValueReaderWriter.Instance),
                   "datemultirange"))
    {
    }

    private YearMonthRangeSetTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new YearMonthRangeSetTypeMapping(parameters);

    /// <inheritdoc />
    protected override void ConfigureParameter(DbParameter parameter)
    {
        base.ConfigureParameter(parameter);

        if (parameter is not NpgsqlParameter npgsqlParameter) return;

        if (npgsqlParameter.Value is YearMonthRangeSet model)
            npgsqlParameter.Value = YearMonthRangeConversion.ToProvider(model);

        npgsqlParameter.DataTypeName = StoreType;
    }

    /// <inheritdoc />
    public override string GenerateSqlLiteral(object? value)
        => value is null ? $"NULL::{StoreType}" : base.GenerateSqlLiteral(value);

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value)
    {
        var set = value switch
                  {
                      YearMonthRangeSet model => YearMonthRangeConversion.DateForm(model),
                      NpgsqlRange<LocalDate>[] provider =>
                          LocalDateRangeSet.From(
                              provider.Select(RangeProviderConversion.FromProvider<LocalDateRange, LocalDate>)),
                      _ => throw new InvalidOperationException(
                               $"Cannot generate a '{StoreType}' SQL literal for a value of type '{value.GetType()}'.")
                  };

        // A year before 1 goes in PostgreSQL's era form, which only a literal needs (#626).
        return $"'{PostgresEra.Literal(StoreText<LocalDateRangeSet>.Format(set), StoreType)}'::{StoreType}";
    }
    // As ValueRangeTypeMapping: Npgsql 11's WITHOUT OVERLAPS and PERIOD accept only a mapping that implements
    // INpgsqlRangeTypeMapping (#150), and the value is already IComparable<T> in PostgreSQL's order.
    IComparer? INpgsqlRangeTypeMapping.CreateCurrentValueComparer(Type clrType) => null;
}

/// <summary>
/// Maps a <see cref="YearMonth"/> range element to a <c>date</c> — the first day of its month.
/// Used for bound values in translated SQL: parameters and constants convert to first-of-month
/// dates, and bound extractions (<c>lower</c>, <c>upper() - 1</c>) read back as the date's month.
/// </summary>
internal sealed class YearMonthTypeMapping : RelationalTypeMapping
{
    /// <summary>
    /// The first day of the month, rejecting a non-ISO calendar. Both families already reject
    /// non-ISO at construction (<c>YearMonthRange</c> and <c>YearMonthSet</c> alike), but a bare
    /// operand — <c>column @&gt; ARRAY[@p]</c>, a range bound comparison — reaches this mapping
    /// without passing either constructor. Silently taking <c>OnDayOfMonth(1)</c> of a non-ISO
    /// value would bind that calendar's year and month as if they were ISO.
    /// </summary>
    private static LocalDate FirstOfMonth(YearMonth value)
        => value.Calendar == CalendarSystem.Iso
               ? value.OnDayOfMonth(1)
               : throw new ArgumentException(
                     $"A YearMonth operand must be in the ISO calendar; got {YearMonthPattern.Iso.Format(value)} ({value.Calendar.Id}). "
                   + "A non-ISO year-month spans parts of two ISO months and has no lossless ISO equivalent.");

    internal YearMonthTypeMapping()
        : base(new RelationalTypeMappingParameters(
                   new CoreTypeMappingParameters(
                       typeof(YearMonth),
                       new ValueConverter<YearMonth, LocalDate>(
                           model => FirstOfMonth(model),
                           provider => provider.ToYearMonth())),
                   "date"))
    {
    }

    private YearMonthTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <inheritdoc />
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters)
        => new YearMonthTypeMapping(parameters);

    /// <inheritdoc />
    protected override void ConfigureParameter(DbParameter parameter)
    {
        base.ConfigureParameter(parameter);

        if (parameter is not NpgsqlParameter npgsqlParameter) return;

        if (npgsqlParameter.Value is YearMonth model)
            npgsqlParameter.Value = FirstOfMonth(model);

        npgsqlParameter.DataTypeName = StoreType;
    }

    /// <inheritdoc />
    protected override string GenerateNonNullSqlLiteral(object value)
    {
        var date = value switch
                   {
                       YearMonth model    => FirstOfMonth(model),
                       LocalDate provider => provider,
                       _ => throw new InvalidOperationException(
                                $"Cannot generate a '{StoreType}' SQL literal for a value of type '{value.GetType()}'.")
                   };

        return $"DATE '{PostgresEra.Literal(NodaStoreTemporal.Literal(date), StoreType)}'";
    }
}
