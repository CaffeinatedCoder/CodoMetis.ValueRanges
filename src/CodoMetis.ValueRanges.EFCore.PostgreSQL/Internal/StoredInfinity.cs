namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// The temporal values Npgsql stores as <c>-infinity</c> / <c>infinity</c> while its infinity conversions are on, with
/// the finite value of the store type each stands for, for the CLR types this library reads out of its ranges, range sets
/// and value sets (#940).
/// </summary>
/// <remarks>
/// <para>
/// A stored infinity stands for a known value: <see cref="DateOnly.MaxValue"/> is 9999-12-31. Its <see cref="Extreme.Text"/>
/// is that value as the store type holds it, at the store's resolution (<see cref="DateTime.MaxValue"/> as
/// <c>9999-12-31 23:59:59.999999</c>), or <see langword="null"/> where the store type does not reach it (NodaTime's first
/// values, -9998, are below PostgreSQL's 4713 BC). <see cref="Extreme.Exact"/> says whether the text is the extreme itself,
/// so that a finite value equal to it is the extreme, as memory reads it: <c>9999-12-31</c> is <see cref="DateOnly.MaxValue"/>,
/// <c>9999-12-31 23:59:59.999999</c> is not <see cref="DateTime.MaxValue"/>, and <c>0001-01-01</c> is not
/// <c>LocalDate.MinIsoValue</c>.
/// </para>
/// <para>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set no extreme is an infinity (<see cref="Extremes.Infinity"/> is
/// <see langword="false"/>), and the stand-ins are the stored extremes: they still bound the domain a step is held in.
/// </para>
/// </remarks>
internal static class StoredInfinity
{
    /// <summary>One extreme: the CLR value Npgsql stores as an infinity, and the finite value of the store type it stands for.</summary>
    internal sealed record Extreme(object Value, string? Text, bool Exact);

    /// <summary>
    /// Both extremes of a CLR type stored as one store type. <paramref name="Infinity"/> says whether Npgsql stores them as
    /// infinities in this process; without, they are stored as their finite stand-ins, which bound the domain all the same.
    /// </summary>
    internal sealed record Extremes(Type ClrType, string StoreType, Extreme Min, Extreme Max, bool Infinity);

    private static readonly Lock RegistrationLock = new();

    private static volatile Extremes[] Registered = [];

    static StoredInfinity()
    {
        Register(typeof(DateOnly), "date",
            new Extreme(DateOnly.MinValue, "0001-01-01", Exact: true),
            new Extreme(DateOnly.MaxValue, "9999-12-31", Exact: true));
        Register(typeof(DateTime), "timestamp without time zone",
            new Extreme(DateTime.MinValue, "0001-01-01 00:00:00", Exact: true),
            new Extreme(DateTime.MaxValue, "9999-12-31 23:59:59.999999", Exact: false));
        // A DateTime of a timestamptz is UTC, and a constant of one is written only as that (#1081).
        Register(typeof(DateTime), "timestamp with time zone",
            new Extreme(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), "0001-01-01 00:00:00+00", Exact: true),
            new Extreme(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), "9999-12-31 23:59:59.999999+00", Exact: false));
        Register(typeof(DateTimeOffset), "timestamp with time zone",
            new Extreme(DateTimeOffset.MinValue, "0001-01-01 00:00:00+00", Exact: true),
            new Extreme(DateTimeOffset.MaxValue, "9999-12-31 23:59:59.999999+00", Exact: false));
    }

    /// <summary>Registers the extremes of <paramref name="clrType"/> stored as <paramref name="storeType"/>.</summary>
    internal static void Register(Type clrType, string storeType, Extreme min, Extreme max)
    {
        lock (RegistrationLock)
        {
            if (Registered.Any(e => e.ClrType == clrType && e.StoreType == storeType)) return;
            Registered = [.. Registered, new Extremes(clrType, storeType, min, max, StoreTemporal.InfinityConversions)];
        }
    }

    /// <summary>
    /// The extremes of <paramref name="clrType"/>, stored as <paramref name="storeType"/>, or as the first store type
    /// registered for it when <paramref name="storeType"/> is <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// A precision is no other type: <c>timestamp(3) with time zone</c> has the extremes of
    /// <c>timestamp with time zone</c>. Read by its whole name it matched nothing, and the caller's fallback took a
    /// <see cref="DateTime"/>'s first store type, <c>timestamp without time zone</c>, for it (#1105).
    /// </remarks>
    internal static Extremes? For(Type clrType, string? storeType = null)
    {
        var name = WithoutPrecision(storeType);
        return Registered.FirstOrDefault(e => e.ClrType == clrType && (name is null || e.StoreType == name));
    }

    /// <summary><paramref name="storeType"/> without a precision in parentheses, <c>timestamp(3) with time zone</c> as <c>timestamp with time zone</c>.</summary>
    internal static string? WithoutPrecision(string? storeType)
        => storeType is not null && storeType.IndexOf('(', StringComparison.Ordinal) is var open and >= 0 && storeType.IndexOf(')', open) is var close and > 0
               ? string.Concat(storeType.AsSpan(0, open).TrimEnd(), storeType.AsSpan(close + 1))
               : storeType;
}
