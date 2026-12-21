using CodoMetis.ValueRanges;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.NodaTime.Internal;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodaTime;
using NodaTime.Text;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

// ReSharper disable once CheckNamespace — conventional namespace for options builder extensions,
// so UseValueRangesNodaTime is discoverable without an extra using.
namespace Microsoft.EntityFrameworkCore;
// EF1001 here is EF's analyzer reading CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal
// as an internal namespace — it keys on the `EntityFrameworkCore.*.Internal` shape, not on an
// attribute. That warning is aimed at consumers of the plugin; this satellite is the same codebase
// and builds on those types by design.
#pragma warning disable EF1001


/// <summary>
/// CodoMetis.ValueRanges NodaTime extension method for <see cref="NpgsqlDbContextOptionsBuilder"/>.
/// </summary>
public static class NpgsqlValueRangesNodaTimeDbContextOptionsBuilderExtensions
{
    /// <summary>
    /// How <see cref="Duration"/> computes its <c>Total*</c> members: the days, rounded down, times the unit's count per
    /// day, plus the nanosecond of the day divided by the unit's nanoseconds, each in <see cref="double"/> (measured
    /// against NodaTime over two million lengths, #967). A length's totals are computed so in SQL.
    /// </summary>
    private static readonly SpanTotals DurationTotals = new(
        typeof(Duration),
        [
            new(nameof(Duration.TotalDays), SpanTotalKind.DaysAndNanoseconds, 1, NodaConstants.NanosecondsPerDay),
            new(nameof(Duration.TotalHours), SpanTotalKind.DaysAndNanoseconds, NodaConstants.HoursPerDay, NodaConstants.NanosecondsPerHour),
            new(nameof(Duration.TotalMinutes), SpanTotalKind.DaysAndNanoseconds, NodaConstants.MinutesPerDay, NodaConstants.NanosecondsPerMinute),
            new(nameof(Duration.TotalSeconds), SpanTotalKind.DaysAndNanoseconds, NodaConstants.SecondsPerDay, NodaConstants.NanosecondsPerSecond),
            new(nameof(Duration.TotalMilliseconds), SpanTotalKind.DaysAndNanoseconds, NodaConstants.MillisecondsPerDay, NodaConstants.NanosecondsPerMillisecond),
            new(nameof(Duration.TotalTicks), SpanTotalKind.DaysAndNanoseconds, NodaConstants.TicksPerDay, NodaConstants.NanosecondsPerTick),
            new(nameof(Duration.TotalNanoseconds), SpanTotalKind.DaysAndNanoseconds, NodaConstants.NanosecondsPerDay, 1)
        ]);

    // Constructed once: definitions build their type mappings eagerly, and Register is an
    // idempotent no-op for already-known range CLR types on every later options build.
    private static readonly IRangeTypeDefinition[] Definitions =
        [
            // No Kind or offset reinterpretation: a LocalDateTime is wall-clock time by construction
            // and an Instant is an instant. The calendar-bearing types normalize to ISO, as their
            // factories do with the bounds — a no-op for a bound, but it backs the element mapping
            // of a bare operand (`range @> @p`), where a non-ISO value would otherwise bind its own
            // calendar's year/month/day as if they were ISO. What remains is the store's
            // resolution — nanoseconds truncated to microseconds and the extremes written as
            // infinity, exactly as Npgsql sends them, so a JSON document and a SQL literal carry
            // the value a parameter would.
            // A bound reader answers an exclusive infinite bound as memory loads it (#489), on the upper side only:
            // memory starts (-infinity on -9998-01-02, the day after LocalDate.MinIsoValue, which is below
            // PostgreSQL's 4714 BC, so the lower side keeps the extreme.
            new RangeTypeDefinition<LocalDateRange, LocalDate, LocalDateRangeSet>(
                "daterange", "datemultirange", "date",
                normalizeValue: static value => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso),
                infinityText: NodaStoreTemporal.InfinityText,
                exclusiveInfinity: (LocalDate.MinIsoValue, null, LocalDate.MaxIsoValue, new LocalDate(9999, 12, 30)),
                // Length is upper - lower in days. LocalDate.MinIsoValue is below PostgreSQL's 4714 BC, so every finite
                // lower bound is measured; the upper side is DateRange's: to an exclusive 9999-12-30 (#689).
                elapsedLength: new ElapsedLength(typeof(int), FirstMeasured: null, LastMeasured: new LocalDate(9999, 12, 30))),
            new RangeTypeDefinition<LocalDateTimeRange, LocalDateTime, LocalDateTimeRangeSet>(
                "tsrange", "tsmultirange", "timestamp without time zone",
                normalizeValue: static value => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso),
                storeValue: NodaStoreTemporal.Truncate, infinityText: NodaStoreTemporal.InfinityText),
            // Length is the interval between the bounds, read as a Duration, where the plugin reads an interval
            // as a Period unless asked for a type. Instant.MinValue is below PostgreSQL's 4714 BC, so only
            // -infinity loads as it, and every finite lower bound is measured from (#684).
            new RangeTypeDefinition<InstantRange, Instant, InstantRangeSet>(
                "tstzrange", "tstzmultirange", "timestamp with time zone",
                storeValue: NodaStoreTemporal.Truncate, infinityText: NodaStoreTemporal.InfinityText,
                elapsedLength: new ElapsedLength(typeof(Duration), FirstMeasured: null, Totals: DurationTotals),
                // Split steps by a Duration, bound as its nanoseconds: exact, as a TimeSpan's ticks are not (#652).
                splitStep: new SplitStep(
                    new ValueConverter<Duration, decimal>(
                        step => (decimal)step.ToBigIntegerNanoseconds(), nanoseconds => Duration.FromNanoseconds((System.Numerics.BigInteger)nanoseconds)),
                    1_000, FirstValueInDatabase: false)),

            // YearMonth has no PostgreSQL representation: this definition stores the range
            // as a month-aligned daterange, converting every boundary through its days.
            new YearMonthRangeTypeDefinition()
        ];

    private static readonly ISetTypeDefinition[] SetDefinitions =
        [
            // Literal texts use the ISO patterns explicitly: NodaTime's IFormattable with a
            // null format produces the culture's long form, not ISO.
            //
            // The calendar-bearing types normalize to ISO, mirroring what their From methods
            // do. Stored elements are already ISO — a set can only be built through From — but
            // the normalization also backs the element mapping used for a bare probe in
            // `column @> ARRAY[@p]`, where a non-ISO value would otherwise bind its own
            // calendar's year/month/day as if they were ISO.
            //
            // The temporal sets also truncate to the store's microsecond and write the extremes as
            // infinity, as Npgsql does, and a JSON document holds those store values (storeText).
            new SetTypeDefinition<LocalDateSet, LocalDate>(
                "date",
                static value => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso),
                NodaStoreTemporal.Literal,
                storeText: true),
            new SetTypeDefinition<LocalDateTimeSet, LocalDateTime>(
                "timestamp without time zone",
                static value => value.Calendar == CalendarSystem.Iso ? value : value.WithCalendar(CalendarSystem.Iso),
                NodaStoreTemporal.Literal,
                storeValue: NodaStoreTemporal.Truncate, storeText: true),

            // An Instant is an instant and a LocalTime a time of day by construction — neither
            // carries a calendar, so the store's resolution is all there is to normalize.
            new SetTypeDefinition<InstantSet, Instant>(
                "timestamp with time zone", literalText: NodaStoreTemporal.Literal,
                storeValue: NodaStoreTemporal.Truncate, storeText: true),
            new SetTypeDefinition<LocalTimeSet, LocalTime>(
                "time without time zone", literalText: NodaTime.Text.LocalTimePattern.ExtendedIso.Format,
                storeValue: NodaStoreTemporal.Truncate, storeText: true),

            // YearMonth has no PostgreSQL representation: this definition stores the set
            // as a month-aligned date[], converting every element through its first day.
            new YearMonthSetTypeDefinition()
        ];

    // The validated-wrapper arities. A family cannot be registered as a closed definition —
    // its element type is whatever the consumer supplies — so each is registered as an open
    // generic whose instantiations the core registry builds on demand.
    //
    // Every one pins the ISO pattern as the format handed to the element's IFormattable, for
    // the same reason the closed definitions above pass a literalText: NodaTime's null-format
    // output is the culture's form. The element's own ToString(format, provider) is what
    // produces it, so a wrapper that forwards its format argument — which is what the
    // generators emit — needs no configuration.
    //
    // Every family sets requireRoundTrip, as the core families do since 10.0.0 (#53): the element's
    // text, read back through the store primitive, must be the same element. For the three
    // calendar-bearing families it is also what refuses a non-ISO calendar as a bare operand
    // (`column @> ARRAY[@p]`): the ISO pattern formats a value in its own calendar's fields, so an
    // element backed by a Julian 2024-01-01 (ISO 2024-01-14) would otherwise bind, inline and store
    // as ISO 2024-01-01. The sets refuse such an element at construction.
    private static readonly (Type Family, Func<Type, ISetTypeDefinition> Factory)[] SetFamilies =
        [
            // literalText is passed explicitly on every one of these, for the same reason the
            // closed definitions above pass one: the default renders a primitive through
            // IFormattable with a null format, and for NodaTime that is the culture's form —
            // a LocalDate becomes 'Saturday, 15 June 2024', which is not a date literal at all.
            // Instant and LocalTime would survive the default because theirs happen to be ISO;
            // relying on that per type is exactly the trap this argument exists to close.
            // The temporal families truncate to the store's microsecond and write the extremes as
            // infinity, as Npgsql does; a JSON document holds those store values (storeText).
            (typeof(LocalDateSet<>), SetTypeRegistry.Bridged(
                 "date", LocalDatePattern.Iso.PatternText,
                 ParseWith(LocalDatePattern.Iso), LocalDatePattern.Iso.Format,
                 NodaStoreTemporal.Literal, storeText: true, requireRoundTrip: true)),

            (typeof(LocalDateTimeSet<>), SetTypeRegistry.Bridged(
                 "timestamp without time zone", LocalDateTimePattern.ExtendedIso.PatternText,
                 ParseWith(LocalDateTimePattern.ExtendedIso), LocalDateTimePattern.ExtendedIso.Format,
                 NodaStoreTemporal.Literal, NodaStoreTemporal.Truncate, storeText: true, requireRoundTrip: true)),

            (typeof(InstantSet<>), SetTypeRegistry.Bridged(
                 "timestamp with time zone", InstantPattern.ExtendedIso.PatternText,
                 ParseWith(InstantPattern.ExtendedIso), InstantPattern.ExtendedIso.Format,
                 NodaStoreTemporal.Literal, NodaStoreTemporal.Truncate, storeText: true, requireRoundTrip: true)),

            (typeof(LocalTimeSet<>), SetTypeRegistry.Bridged(
                 "time without time zone", LocalTimePattern.ExtendedIso.PatternText,
                 ParseWith(LocalTimePattern.ExtendedIso), LocalTimePattern.ExtendedIso.Format,
                 LocalTimePattern.ExtendedIso.Format, NodaStoreTemporal.Truncate, storeText: true, requireRoundTrip: true)),

            // The one family whose element text form and store text form differ: the element
            // speaks 2024-06 and the column holds 2024-06-01. formatPrimitive therefore feeds
            // the element its own granularity back, while literalText renders the date.
            //
            // In a JSON document it is written as those dates too (storeText) — its own literal says
            // {2024-06}, which a query cannot cast to date[] — and read back through LocalDateSet.
            //
            // Its element wraps the YearMonth, so an element's IStoredValueRebuild is handed the month (#488).
            //
            // The dates are written as LocalDateSet<> writes them: the first month starts on
            // LocalDate.MinIsoValue, which Npgsql binds as -infinity, so a constant and a document say
            // -infinity too. The plain ISO date there was a date PostgreSQL refuses (#701).
            (typeof(YearMonthSet<>), SetTypeRegistry.BridgedVia<LocalDate, YearMonth>(
                 "date", YearMonthPattern.Iso.PatternText,
                 static text => YearMonthPattern.Iso.Parse(text).GetValueOrThrow().OnDayOfMonth(1),
                 static date => YearMonthPattern.Iso.Format(YearMonthOf(date)),
                 YearMonthOf,
                 NodaStoreTemporal.Literal,
                 storeText: true,
                 parseStoreText: static text => LocalDateSet.Parse(text, null).Values,
                 requireRoundTrip: true))
        ];

    /// <summary>
    /// A pattern as the bridge's parse leg. <c>GetValueOrThrow</c> raises
    /// <c>UnparsableValueException</c>, which derives from <see cref="FormatException"/> — the
    /// exception the bridge translates into the message naming the wrapper text-form contract.
    /// </summary>
    private static Func<string, T> ParseWith<T>(IPattern<T> pattern)
        => text => pattern.Parse(text).GetValueOrThrow();

    private static YearMonth YearMonthOf(LocalDate date)
        => date.Day == 1
               ? date.ToYearMonth()
               : throw new InvalidOperationException(
                     $"A YearMonthSet<T> column must hold first-of-month dates; got {LocalDatePattern.Iso.Format(date)}. "
                   + "The stored array is corrupt for this mapping.");

    /// <summary>
    /// Enables mapping of the CodoMetis.ValueRanges NodaTime range types to the PostgreSQL
    /// range and multirange types — <c>LocalDateRange</c> to <c>daterange</c>,
    /// <c>LocalDateTimeRange</c> to <c>tsrange</c>, <c>InstantRange</c> to <c>tstzrange</c>,
    /// and their range set counterparts to the
    /// corresponding multiranges — as well as the NodaTime value set types to native arrays
    /// (<c>LocalDateSet</c> to <c>date[]</c>, <c>InstantSet</c> to <c>timestamptz[]</c>,
    /// <c>YearMonthSet</c> to a month-aligned <c>date[]</c>, …) — including LINQ translation
    /// of the full range and set algebra:
    /// <code>
    /// options.UseNpgsql(connectionString, npgsql => npgsql.UseValueRangesNodaTime());
    /// </code>
    /// This implies both <c>UseNodaTime()</c> (the Npgsql NodaTime plugin, which maps the
    /// element types) and <c>UseValueRanges()</c> (the base plugin for the BCL-based range
    /// types) — neither needs to be called separately.
    /// </summary>
    /// <remarks>
    /// When the application builds its own <c>NpgsqlDataSource</c> instead of letting EF
    /// create one, <c>UseNodaTime()</c> must also be called on that data source builder —
    /// the same requirement Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime documents.
    /// </remarks>
    /// <param name="optionsBuilder">The Npgsql options builder.</param>
    /// <returns>The same options builder, for chaining.</returns>
    public static NpgsqlDbContextOptionsBuilder UseValueRangesNodaTime(this NpgsqlDbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        foreach (var definition in Definitions)
            RangeTypeRegistry.Register(definition);

        foreach (var definition in SetDefinitions)
            SetTypeRegistry.Register(definition);

        foreach (var (family, factory) in SetFamilies)
            SetTypeRegistry.RegisterFamily(family, factory);

        SetTypeRegistry.RegisterRangeBridgeExtensions(typeof(NodaTimeValueSetRangeExtensions));

        // A part read at a stored infinity answers as memory does (#940): the extremes Npgsql stores as infinities, and the
        // finite value each stands for, where PostgreSQL reaches it (the first values, -9998, are below its 4713 BC) ...
        StoredInfinity.Register(typeof(LocalDate), "date",
            new StoredInfinity.Extreme(LocalDate.MinIsoValue, null, Exact: false),
            new StoredInfinity.Extreme(LocalDate.MaxIsoValue, "9999-12-31", Exact: true));
        StoredInfinity.Register(typeof(LocalDateTime), "timestamp without time zone",
            new StoredInfinity.Extreme(LocalDateTime.MinIsoValue, null, Exact: false),
            new StoredInfinity.Extreme(LocalDateTime.MaxIsoValue, "9999-12-31 23:59:59.999999", Exact: false));
        StoredInfinity.Register(typeof(Instant), "timestamp with time zone",
            new StoredInfinity.Extreme(Instant.MinValue, null, Exact: false),
            new StoredInfinity.Extreme(Instant.MaxValue, "9999-12-31 23:59:59.999999+00", Exact: false));

        // ... and an answer as a constant at the store's resolution: LocalDateTime.MaxIsoValue's TimeOfDay is
        // 23:59:59.999999999, which a time literal would round to 24:00. One before 4713 BC is no constant at all, such as the
        // first LocalDate at nine o'clock (#1081).
        const int firstYear = -4711;
        StoredInfinityPart.RegisterStoreValue<LocalTime>(NodaStoreTemporal.Truncate);
        StoredInfinityPart.RegisterStoreValue<LocalDate>(static value => value, static value => value.Year >= firstYear);
        StoredInfinityPart.RegisterStoreValue<LocalDateTime>(NodaStoreTemporal.Truncate, static value => value.Year >= firstYear);
        StoredInfinityPart.RegisterStoreValue<Instant>(NodaStoreTemporal.Truncate, static value => value.InUtc().Year >= firstYear);
        StoredInfinityPart.RegisterStoreValue<ZonedDateTime>(static value => value, static value => value.Year >= firstYear);
        StoredInfinityPart.RegisterStoreValue<OffsetDateTime>(static value => value, static value => value.Year >= firstYear);

        // Npgsql's InUtc() and ToInstant() are the value itself.
        StoredInfinityPart.RegisterView<Instant, ZonedDateTime>(static value => value.InUtc());

        // A Period in SQL counts days only, and a time on NodaTime's first date is before 4713 BC: in memory, as in 10.7.0 (#1081).
        foreach (var subtraction in typeof(LocalDate).GetMethods().Where(m => m.Name is "op_Subtraction" or nameof(LocalDate.Minus) && m.ReturnType == typeof(Period)))
            DatePartInMemory.Register(subtraction, DatePartInMemory.Kind.ZoneOrPeriod);
        DatePartInMemory.Register(typeof(LocalDate).GetMethod(nameof(LocalDate.At), [typeof(LocalTime)])!, DatePartInMemory.Kind.BeyondTheStore);
        DatePartInMemory.Register(typeof(LocalDate).GetMethod("op_Addition", [typeof(LocalDate), typeof(LocalTime)])!, DatePartInMemory.Kind.BeyondTheStore);

        // What a value converter on an operand's column is asked to read (#1012). A YearMonth keeps the first of a month only.
        // As for the BCL's types, 400 nanoseconds, which PostgreSQL rounds away in text, and the extremes, which a range or
        // set stores as infinity; without the conversions the first of them is a year PostgreSQL does not have (#1073).
        var tiny = Duration.FromNanoseconds(400);
        ConvertedElement.RegisterSamples<LocalDate>([new(2026, 1, 1), new(2026, 3, 1), new(2024, 2, 29), LocalDate.MaxIsoValue, .. Lowest(LocalDate.MinIsoValue)]);
        ConvertedElement.RegisterSamples<LocalDateTime>(
            [new(2026, 1, 1, 1, 2, 3), new(2026, 7, 1, 13, 30), new(2026, 7, 1, 13, 30, 5, 250), new LocalDateTime(2026, 7, 1, 13, 30, 5, 250).PlusNanoseconds(400), LocalDateTime.MaxIsoValue, .. Lowest(LocalDateTime.MinIsoValue)]);
        ConvertedElement.RegisterSamples(Duration.FromHours(1), Duration.FromSeconds(90), Duration.FromMilliseconds(1250));
        ConvertedElement.RegisterSamples(new LocalTime(1, 2, 3), new LocalTime(13, 30), new LocalTime(13, 30, 5, 250), new LocalTime(13, 30, 5, 250).PlusNanoseconds(400));
        var later = Instant.FromUtc(2026, 7, 1, 13, 30, 5) + Duration.FromMilliseconds(250);
        ConvertedElement.RegisterSamples<Instant>([Instant.FromUtc(2026, 1, 1, 1, 2, 3), Instant.FromUtc(2026, 7, 1, 13, 30), later, later + tiny, Instant.MaxValue, .. Lowest(Instant.MinValue)]);

        // What each is stored as beside the BCL's types, which a converter may use in its place. The lowest is before the
        // BCL's first year, and is infinity as that year's first day is.
        ConvertedElement.RegisterPlain<LocalDate>(value => value == LocalDate.MinIsoValue ? DateOnly.MinValue : value.ToDateOnly());
        ConvertedElement.RegisterPlain<LocalDateTime>(value => value == LocalDateTime.MinIsoValue ? DateTime.MinValue : value.ToDateTimeUnspecified());
        ConvertedElement.RegisterPlain<LocalTime>(value => value.ToTimeOnly());
        ConvertedElement.RegisterPlain<Instant>(value => value == Instant.MinValue ? DateTimeOffset.MinValue : value.ToDateTimeOffset());
        ConvertedElement.RegisterPlain<OffsetDateTime>(value => value.ToDateTimeOffset());
        ConvertedElement.RegisterPlain<ZonedDateTime>(value => value.ToDateTimeOffset());
        ConvertedElement.RegisterPlain<Duration>(value => value.ToTimeSpan());

        return optionsBuilder.UseNodaTime().UseValueRanges();

        static T[] Lowest<T>(T value) => StoreTemporal.InfinityConversions ? [value] : [];
    }
}
