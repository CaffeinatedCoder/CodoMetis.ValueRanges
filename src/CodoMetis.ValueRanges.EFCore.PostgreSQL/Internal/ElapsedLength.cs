namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// How a timestamp range's <c>Length</c>, the time elapsed between its bounds, is measured in SQL (#684): the
/// interval <c>upper(x) - lower(x)</c>, NULL where a bound loads as the value that stands for an infinity, which
/// memory does not measure to (#662).
/// </summary>
/// <remarks>
/// <para>
/// <c>lower_inf</c> and <c>upper_inf</c> are false at an <c>infinity</c> bound, so the test is on the bound
/// itself. An upper bound loads as the maximum only when it is <c>infinity</c>, which <c>isfinite</c> tells: a
/// stored timestamp holds a microsecond, so no finite one is <see cref="DateTime.MaxValue"/> or its NodaTime
/// counterpart. A lower bound loads as the minimum at <c>-infinity</c>, and for <see cref="DateTime"/> and
/// <see cref="DateTimeOffset"/> also at the finite <c>0001-01-01 00:00:00</c>, which is
/// <see cref="DateTime.MinValue"/> itself, and which is what Npgsql writes for it with
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> set. So for those two the lower bound must reach
/// <see cref="FirstMeasured"/>, the next microsecond, which <c>-infinity</c> does not either.
/// </para>
/// <para>
/// A range's upper bound is never below its lower one, so an <c>infinity</c> lower bound has an <c>infinity</c>
/// upper one, and a lower bound below the minimum leaves nothing to load.
/// </para>
/// </remarks>
/// <param name="ResultClrType">What <c>Length</c> answers, without <see cref="Nullable{T}"/>: <see cref="TimeSpan"/>, or NodaTime's <c>Duration</c>.</param>
/// <param name="FirstMeasured">
/// The lowest lower bound a range is measured from, typed as the range's element, or <see langword="null"/> where every
/// finite lower bound is (an <c>Instant</c>, whose minimum is below PostgreSQL's 4714 BC).
/// </param>
internal sealed record ElapsedLength(Type ResultClrType, object? FirstMeasured);
