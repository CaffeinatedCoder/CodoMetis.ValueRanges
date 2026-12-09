using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// For a time or timestamp type whose <c>Split</c> steps by a span (<see cref="TimeSpan"/>, NodaTime's <c>Duration</c>),
/// how a question asked of its pieces binds the step (#652): as a whole number of the span's own units, so that SQL
/// sees what memory steps by, sub-microsecond parts included.
/// </summary>
/// <remarks>
/// Npgsql sends a <see cref="TimeSpan"/> as an <c>interval</c>, which holds microseconds, and drops the rest without
/// an error: a step of 1.5 µs would cut every piece at a different place from memory. Bound through
/// <see cref="Units"/> the step stays exact, and a step that is not a whole number of microseconds raises in the
/// database, where PostgreSQL could not hold memory's boundaries. An <c>interval</c> would also carry days, which a
/// <c>timestamptz</c> adds in the session's time zone, one hour short across a change to summer time, where memory
/// adds 24 hours.
/// </remarks>
/// <param name="Units">From the step type to its units: ticks for a <see cref="TimeSpan"/>, nanoseconds for a <c>Duration</c>.</param>
/// <param name="UnitsPerMicrosecond">How many of those make a microsecond: 10 ticks, 1,000 nanoseconds.</param>
/// <param name="FirstValueInDatabase">
/// Whether PostgreSQL has a timestamp for the value memory loads <c>-infinity</c> as: 0001-01-01 for
/// <see cref="DateTime"/> and <see cref="DateTimeOffset"/>, while NodaTime's <c>Instant.MinValue</c> is in 9998 BC,
/// before PostgreSQL's first timestamp.
/// </param>
internal sealed record SplitStep(ValueConverter Units, int UnitsPerMicrosecond, bool FirstValueInDatabase)
{
    /// <summary>A <see cref="TimeSpan"/> step, bound as its ticks.</summary>
    public static SplitStep Ticks(bool firstValueInDatabase)
        => new(new ValueConverter<TimeSpan, long>(step => step.Ticks, ticks => TimeSpan.FromTicks(ticks)), 10, firstValueInDatabase);
}
