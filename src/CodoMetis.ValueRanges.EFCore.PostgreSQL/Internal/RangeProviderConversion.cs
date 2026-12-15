using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Storage.Internal.Mapping;
using NpgsqlTypes;

// Npgsql's range and multirange mappings are internal to it (EF1001): they are what tells a multirange from an array of
// ranges, which the same list is written as (#975), and a range over dates from one over timestamps (#976).
#pragma warning disable EF1001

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
    /// The message that refuses a range PostgreSQL would store with a bound past the last date of its type, which no .NET
    /// date type holds, so the row would save and never load again; <see langword="null"/> where it loads
    /// (<see cref="DateRefusal{T}.Reason"/>).
    /// </summary>
    public static string? Refusal<T>(IRange<T> range)
        where T : struct, IComparable<T>, IEquatable<T>
        => DateRefusal<T>.Reason(ToProvider(range, normalizeValue: null)) is { } reason
               ? "The range " + ((IFormattable)range).ToString(null, System.Globalization.CultureInfo.InvariantCulture) + reason
               : null;

    /// <summary>
    /// <see cref="Refusal{T}(IRange{T})"/> for Npgsql's own range type, which a consumer's value converter may write into
    /// the same <c>daterange</c> column (#891).
    /// </summary>
    public static string? Refusal<T>(NpgsqlRange<T> range)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        return DateRefusal<T>.Reason(range) is { } reason ? "The range " + Text(range) + reason : null;

        // NpgsqlRange<T>.ToString formats its bounds with the current culture.
        static string Text(NpgsqlRange<T> range)
            => (range.LowerBoundIsInclusive ? "[" : "(")
             + (range.LowerBoundInfinite ? "" : Bound(range.LowerBound)) + "," + (range.UpperBoundInfinite ? "" : Bound(range.UpperBound))
             + (range.UpperBoundIsInclusive ? "]" : ")");

        static string Bound(T value) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value}");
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
    /// Converts a <see cref="RangeSet{TRange,T}"/> to its multirange provider representation —
    /// an array of <see cref="NpgsqlRange{T}"/> elements.
    /// </summary>
    public static NpgsqlRange<T>[] ToProvider<TRange, T>(RangeSet<TRange, T> set, Func<T, T>? normalizeValue)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => set.Select(range => ToProvider(range, normalizeValue)).ToArray();

    /// <summary>
    /// Converts a multirange read from the database back to a normalized
    /// <see cref="RangeSet{TRange,T}"/>.
    /// </summary>
    public static RangeSet<TRange, T> SetFromProvider<TRange, T>(NpgsqlRange<T>[] value)
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => RangeSet<TRange, T>.From(value.Select(FromProvider<TRange, T>));
}

/// <summary>
/// The rule "a range written into a date column loads again" for a value passed, stated once for both of its ends
/// (#627, #1015). PostgreSQL stores every date range as <c>[a,b)</c>: an inclusive end on the last date becomes the day
/// after it, <c>[x,10000-01-01)</c>, and so does an exclusive start on it, <c>[10000-01-01,)</c>. A value can't pass the
/// first date, since both steps go forward. While Npgsql's infinity conversions are on, the last date is sent as
/// <c>infinity</c> and nothing is stepped past.
/// </summary>
internal static class DateRefusal<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    /// <summary>The last date as Npgsql sends it where it is sent as that date; <see langword="null"/> where no value is refused.</summary>
    internal static T? Last { get; set; }

    /// <summary>The date a value is stored as, for a type finer than a date; <see langword="null"/> where it is one.</summary>
    internal static Func<T, T>? StoredAs { get; set; }

    /// <summary>Why the row would not load, to follow the range's text; <see langword="null"/> where it loads.</summary>
    internal static string? Reason(NpgsqlRange<T> range)
    {
        if (Last is not { } last) return null;

        // Npgsql's constructor makes (x,x] empty, as PostgreSQL does, so it is asked again once the bounds are dates.
        if (StoredAs is { } storedAs && !range.IsEmpty)
            range = new NpgsqlRange<T>(
                range.LowerBoundInfinite ? default : storedAs(range.LowerBound), range.LowerBoundIsInclusive, range.LowerBoundInfinite,
                range.UpperBoundInfinite ? default : storedAs(range.UpperBound), range.UpperBoundIsInclusive, range.UpperBoundInfinite);
        if (range.IsEmpty) return null;

        var sent = StoreTemporal.InfinityConversions ? "That date is not sent as infinity, so " : "With Npgsql.DisableDateTimeInfinityConversions set, ";
        if (!range.UpperBoundInfinite && range.UpperBoundIsInclusive && range.UpperBound.Equals(last))
            return " ends inclusively on the last date its type holds. " + sent
                 + "PostgreSQL stores that end as the day after it, which no .NET date type can read, so the row would save "
                 + "and never load again. End the range exclusively on that date, or leave its end unbounded.";
        if (!range.LowerBoundInfinite && !range.LowerBoundIsInclusive && range.LowerBound.Equals(last))
            return " starts exclusively on the last date its type holds. " + sent
                 + "PostgreSQL stores that start as the day after it, which no .NET date type can read, so the row would save "
                 + "and never load again. Start the range inclusively on that date, or store the empty range.";
        return null;
    }
}

/// <summary>How a column holds the date ranges a mapping writes.</summary>
internal enum DateRangeShape
{
    Range,
    Multirange,
    Array,
    MultirangeArray
}

/// <summary>
/// The date ranges a mapping writes into its column, of which element type and in which shape: what
/// <c>SaveChanges</c> and <c>ExecuteUpdate</c> both decide by, rather than by the value's own type (#867, #891, #919).
/// </summary>
internal readonly record struct HeldDateRanges(Type Element, DateRangeShape Shape)
{
    /// <summary>
    /// What <paramref name="mapping"/> writes for a value of <paramref name="clrType"/>; <see langword="null"/> where that
    /// is not a date range, a list of them in a multirange, or an array of either. A value without a mapping is taken for
    /// its own type.
    /// </summary>
    /// <remarks>
    /// A list of Npgsql's ranges is a multirange only where its mapping is one: Npgsql's multirange mapping, or the
    /// library's range set mappings, which write a list of them and say so with <see cref="IMultirangeStoreMapping"/>. An array
    /// mapping writes the same list into a <c>daterange[]</c> column, which takes no range operator (#975). An
    /// <c>NpgsqlRange&lt;DateTime&gt;</c> is a date range only over the subtype <c>date</c>; on a <c>tsrange</c> it is
    /// not one, and over a domain Npgsql's mapping does not say (#976).
    /// </remarks>
    internal static HeldDateRanges? Of(RelationalTypeMapping? mapping, Type clrType)
    {
        var held = mapping is null ? clrType : mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        held = Nullable.GetUnderlyingType(held) ?? held;

        var found = RangeTypeRegistry.TryGetByClrType(held, out var definition, out var isSet)
                        ? new HeldDateRanges(definition.ElementClrType, isSet ? DateRangeShape.Multirange : DateRangeShape.Range)
                  : Element(held) is { } single ? new HeldDateRanges(single, DateRangeShape.Range)
                  : Item(held) is not { } item ? (HeldDateRanges?)null
                  : RangeTypeRegistry.TryGetByClrType(item, out var items, out var ofSets)
                        ? new HeldDateRanges(items.ElementClrType, ofSets ? DateRangeShape.MultirangeArray : DateRangeShape.Array)
                  : Element(item) is { } listed
                        ? new HeldDateRanges(listed, mapping is NpgsqlMultirangeTypeMapping or IMultirangeStoreMapping ? DateRangeShape.Multirange : DateRangeShape.Array)
                  // A range set is written as a list of Npgsql's ranges, so an array of them is a list of lists.
                  : Item(item) is { } nested && Element(nested) is { } inSets
                        ? new HeldDateRanges(inSets, DateRangeShape.MultirangeArray)
                        : null;

        return found is { } ranges && LastDateRefusal.TestedInSql(ranges.Element) && (ranges.Element != typeof(DateTime) || Subtype(mapping) == "date")
                   ? ranges
                   : null;

        static Type? Element(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(NpgsqlRange<>) ? type.GetGenericArguments()[0] : null;

        static string? Subtype(RelationalTypeMapping? mapping)
            => mapping switch
            {
                NpgsqlRangeTypeMapping range                                  => range.SubtypeMapping?.StoreType,
                NpgsqlMultirangeTypeMapping multirange                        => multirange.SubtypeMapping?.StoreType,
                { ElementTypeMapping: RelationalTypeMapping element }         => Subtype(element),
                _                                                             => null
            };
    }

    /// <summary>What <paramref name="type"/> is a list of; <see langword="null"/> where it is no list.</summary>
    internal static Type? Item(Type type)
        => type.IsArray ? type.GetElementType()
         : type.GetInterfaces().Append(type).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
}

/// <summary>
/// The date types whose ranges a write may not store past what they hold, as checks over a value of any type: a range
/// of that element type, or a set or list of them (#627). Read by <see cref="Query.ValueRangesSaveChangesInterceptor"/>
/// and <see cref="Query.LastDateUpdateRefusal"/>.
/// </summary>
internal static class LastDateRefusal
{
    // The element types a value passed is refused for, and how.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, string?>> s_checks = new();

    // The date types whose ranges an ExecuteUpdate tests when the statement runs, with the conversions on or off (#939),
    // and whether PostgreSQL's dates reach below the type's first one (#1019).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> s_testedInSql = new();

    /// <summary>
    /// Whether a range of <paramref name="elementType"/> passed in is read and may be refused. With the infinity
    /// conversions on, only one of <see cref="DateTime"/> is: every other date type's last date is sent as <c>infinity</c>.
    /// </summary>
    internal static bool Covers(Type elementType) => s_checks.ContainsKey(elementType);

    /// <summary>Whether any date type's ranges are tested when an <c>ExecuteUpdate</c> runs.</summary>
    internal static bool AnyTestedInSql => !s_testedInSql.IsEmpty;

    /// <summary>
    /// Whether an <c>ExecuteUpdate</c> tests a range of <paramref name="elementType"/> the statement computes when it
    /// runs: a <c>date</c> range type, whose last day PostgreSQL stores as the day after it, 10000-01-01, when the day
    /// is a date the statement computes rather than Npgsql's <c>infinity</c> (#939).
    /// </summary>
    internal static bool TestedInSql(Type elementType) => s_testedInSql.ContainsKey(elementType);

    /// <summary>
    /// Whether PostgreSQL, whose dates start in 4714 BC, holds dates before the first one of
    /// <paramref name="elementType"/>, 0001-01-01: <see cref="DateOnly"/> and <see cref="DateTime"/>, not NodaTime's types,
    /// which start in 9999 BC (#1019).
    /// </summary>
    internal static bool StartsInYearOne(Type elementType) => s_testedInSql.TryGetValue(elementType, out var starts) && starts;

    /// <summary>
    /// Tests a range of <typeparamref name="T"/> that an <c>ExecuteUpdate</c> computes in SQL, whether or not Npgsql's
    /// infinity conversions are on; with them off it also refuses a value passed that PostgreSQL would store past
    /// <paramref name="last"/>.
    /// </summary>
    internal static void RegisterDateType<T>(T last, bool startsInYearOne)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        s_testedInSql.TryAdd(typeof(T), startsInYearOne);
        if (!StoreTemporal.InfinityConversions) Register(last);

        // Npgsql also writes an NpgsqlRange<DateTime> into a daterange column, each bound as its date. With the
        // conversions on it sends DateTime.MaxValue as infinity, but any other time on that day as the day (#976).
        if (typeof(T) != typeof(DateOnly)) return;
        s_testedInSql.TryAdd(typeof(DateTime), true);
        DateRefusal<DateTime>.StoredAs = static value => StoreTemporal.InfinityConversions && value == DateTime.MaxValue ? value : value.Date;
        Register(DateTime.MaxValue.Date);
    }

    private static void Register<T>(T last)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        DateRefusal<T>.Last = last;
        s_checks.TryAdd(typeof(T), Refusal<T>);
    }

    /// <summary>The first refusal of a range in <paramref name="value"/>, however deep a set, a list or a list of sets holds it.</summary>
    private static string? Refusal<T>(object? value)
        where T : struct, IComparable<T>, IEquatable<T>
        => value switch
        {
            IRange<T> range                       => RangeProviderConversion.Refusal(range),
            // What the column receives, from the library's mapping or a consumer's value converter (#891).
            NpgsqlRange<T> npgsql                 => RangeProviderConversion.Refusal(npgsql),
            System.Collections.IEnumerable items  => items.Cast<object?>().Select(Refusal<T>).FirstOrDefault(message => message is not null),
            _                                     => null
        };

    /// <summary>
    /// Throws for a value PostgreSQL would store unreadable. <paramref name="mapping"/> writes it, so what is read is the
    /// value its converter makes of it, as <c>SaveChanges</c> and <c>ExecuteUpdate</c> send it (#872, #910).
    /// </summary>
    /// <remarks>
    /// A converter runs here only where it writes a date range that may be refused; an unrelated one is not run a second
    /// time. One that throws is left to throw where EF Core runs it, inside <c>DbUpdateException</c> for
    /// <c>SaveChanges</c>, as it did before this check ran it.
    /// </remarks>
    internal static void Check(object? value, RelationalTypeMapping? mapping)
    {
        if (value is null || HeldDateRanges.Of(mapping, value.GetType()) is not { } held || !s_checks.TryGetValue(held.Element, out var check)) return;

        var written = value;
        if (mapping?.Converter is { } converter)
            try
            {
                written = converter.ConvertToProvider(value);
            }
            catch (Exception)
            {
                return;
            }

        if (written is null || check(written) is not { } message) return;

        // Named as the caller wrote it where that is a range of the library, a month range by its months, and as the range a
        // consumer's converter wrote where it goes through one.
        throw new InvalidOperationException(
            s_checks.Values.Select(own => own(value)).FirstOrDefault(own => own is not null)
         ?? (ThroughTheLibrary(mapping, written) is { } range ? check(range) : null)
         ?? message);
    }

    /// <summary>
    /// The range or range set of the library a consumer's converter goes through, read back from <paramref name="written"/>
    /// through the library's half of the two converters EF Core composed; <see langword="null"/> where it goes through none.
    /// </summary>
    private static object? ThroughTheLibrary(RelationalTypeMapping? mapping, object written)
        => Query.FiniteFloatSql.StoredType(mapping) is { } stored
        && Query.FiniteFloatSql.PassesThrough(mapping!.Converter, stored)
        && RangeTypeRegistry.TryGetByClrType(stored, out var definition, out var isSet)
               ? (isSet ? definition.RangeSetTypeMapping : definition.RangeTypeMapping).Converter?.ConvertFromProvider(written)
               : null;
}
