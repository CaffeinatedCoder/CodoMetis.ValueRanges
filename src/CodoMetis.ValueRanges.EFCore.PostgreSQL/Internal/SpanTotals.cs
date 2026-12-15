namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// How a span type's <c>Total*</c> members are computed in memory, so SQL can compute them the same way over a
/// <c>Length</c> (#967): <see cref="TimeSpan"/> here, NodaTime's <c>Duration</c> in the satellite.
/// </summary>
/// <remarks>
/// Npgsql translates <see cref="TimeSpan.TotalDays"/> as <c>date_part('epoch', x) / 86400.0</c>: the seconds rounded to
/// a <c>double</c> and then divided, two roundings where .NET has one, so the last bit differs for about one length
/// in six (measured, #967). The members listed here are computed from the length's exact microseconds instead,
/// <c>pg_catalog.extract('epoch', x)</c>, which is a <c>numeric</c> since PostgreSQL 14, in the same
/// <c>double</c> operations memory performs, which PostgreSQL rounds as .NET does.
/// </remarks>
/// <param name="ClrType">The span type the members are declared on.</param>
/// <param name="Members">The members and how each is computed.</param>
internal sealed record SpanTotals(Type ClrType, IReadOnlyList<SpanTotal> Members)
{
    /// <summary>
    /// <see cref="TimeSpan"/>: <c>(double)Ticks / TicksPerX</c> for each <c>Total*</c> member that Npgsql translates,
    /// which is what .NET computes (measured over two million lengths, #967).
    /// </summary>
    public static SpanTotals TimeSpan { get; } = new(
        typeof(TimeSpan),
        [
            new(nameof(System.TimeSpan.TotalDays), SpanTotalKind.Ticks, System.TimeSpan.TicksPerDay, 0),
            new(nameof(System.TimeSpan.TotalHours), SpanTotalKind.Ticks, System.TimeSpan.TicksPerHour, 0),
            new(nameof(System.TimeSpan.TotalMinutes), SpanTotalKind.Ticks, System.TimeSpan.TicksPerMinute, 0),
            new(nameof(System.TimeSpan.TotalSeconds), SpanTotalKind.Ticks, System.TimeSpan.TicksPerSecond, 0),
            new(nameof(System.TimeSpan.TotalMilliseconds), SpanTotalKind.Ticks, System.TimeSpan.TicksPerMillisecond, 0)
        ]);

    /// <summary>The member named <paramref name="name"/>, or <see langword="null"/> where it is not listed.</summary>
    public SpanTotal? Find(string name) => Members.FirstOrDefault(member => member.Member == name);
}

/// <summary>One <c>Total*</c> member of a span type.</summary>
/// <param name="Member">The member's name.</param>
/// <param name="Kind">The formula.</param>
/// <param name="A">For <see cref="SpanTotalKind.Ticks"/> the divisor of the ticks; for <see cref="SpanTotalKind.DaysAndNanoseconds"/> the factor of the days.</param>
/// <param name="B">For <see cref="SpanTotalKind.DaysAndNanoseconds"/> the divisor of the nanoseconds of the day; unused otherwise.</param>
internal sealed record SpanTotal(string Member, SpanTotalKind Kind, double A, double B);

/// <summary>The formulas a span type computes its totals with.</summary>
internal enum SpanTotalKind
{
    /// <summary><c>(double)ticks / A</c>, as <see cref="TimeSpan"/> does.</summary>
    Ticks,

    /// <summary>
    /// <c>days * A + nanosecondOfDay / B</c>, each in <see cref="double"/>, with the days rounded down and the
    /// nanosecond of the day never negative, as NodaTime's <c>Duration</c> does.
    /// </summary>
    DaysAndNanoseconds
}
