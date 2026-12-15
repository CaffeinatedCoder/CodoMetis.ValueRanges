namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// How a timestamp or date range's <c>Length</c>, the time, the days or the months elapsed between its bounds, is
/// measured in SQL (#684, #689, #691): <c>upper(x) - lower(x)</c>, or the months between them, NULL where a bound loads
/// as one that stands for an infinity, which memory does not measure to (#662, #664).
/// </summary>
/// <remarks>
/// <para>
/// <c>lower_inf</c> and <c>upper_inf</c> are false at an <c>infinity</c> bound, so the test is on the bound
/// itself. A timestamp upper bound loads as the maximum only when it is <c>infinity</c>, which <c>isfinite</c> tells:
/// a stored timestamp holds a microsecond, so no finite one is <see cref="DateTime.MaxValue"/> or its NodaTime
/// counterpart. A lower bound loads as the minimum at <c>-infinity</c>, and for <see cref="DateTime"/> and
/// <see cref="DateTimeOffset"/> also at the finite <c>0001-01-01 00:00:00</c>, which is
/// <see cref="DateTime.MinValue"/> itself, and which is what Npgsql writes for it with
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> set. So for those two the lower bound must reach
/// <see cref="FirstMeasured"/>, the next microsecond, which <c>-infinity</c> does not either.
/// </para>
/// <para>
/// A <c>daterange</c> is canonical <c>[)</c>, and memory reads more of its bounds as infinities: a start on
/// 0001-01-01 or 0001-01-02 (<c>(-infinity,x)</c> loads as the latter, #664) and a closed end on 9999-12-30 or
/// 9999-12-31 (<c>[x,infinity)</c> loads as the former, #117). So a <see cref="DateOnly"/> lower bound must reach
/// 0001-01-03, and the exclusive upper bound of either date type must not pass <see cref="LastMeasured"/>,
/// 9999-12-30, which <c>infinity</c> and the finite 9999-12-31 both do. The limit is the day before
/// <see cref="DateOnly.MaxValue"/> because the maximum itself is written as <c>infinity</c> in a query.
/// </para>
/// <para>
/// A month range is stored as a month-aligned <c>daterange</c> (#691), so it counts months with <see cref="InMonths"/>,
/// and its limits are months: <see cref="LastMeasured"/> is the month whose first day is the highest exclusive upper
/// bound measured to, 9999-12, which leaves out <c>infinity</c> and a finite 10000-01-01 alike.
/// </para>
/// <para>
/// A range's upper bound is never below its lower one, so an <c>infinity</c> lower bound has an <c>infinity</c>
/// upper one, and a lower bound below the minimum leaves nothing to load.
/// </para>
/// </remarks>
/// <param name="ResultClrType">What <c>Length</c> answers, without <see cref="Nullable{T}"/>: <see cref="TimeSpan"/>, NodaTime's <c>Duration</c>, or <see cref="int"/> days.</param>
/// <param name="FirstMeasured">
/// The lowest lower bound a range is measured from, typed as the range's element, or <see langword="null"/> where every
/// finite lower bound is (an <c>Instant</c> or a <c>LocalDate</c>, whose minimum is below PostgreSQL's 4714 BC).
/// </param>
/// <param name="LastMeasured">
/// The highest upper bound, as stored, a range is measured to, typed as the range's element, or
/// <see langword="null"/> where every finite upper bound is (the timestamp types).
/// </param>
/// <param name="InMonths">
/// The range is a month-aligned <c>daterange</c> and its <c>Length</c> counts months, not days (a
/// <c>YearMonthRange</c>, #691); a row whose bounds are not first days of a month measures NULL, since memory refuses
/// to load it.
/// </param>
/// <param name="Totals">
/// For a length that is a span, a <see cref="TimeSpan"/> or a <c>Duration</c>: how memory computes its <c>Total*</c>
/// members, which SQL then computes the same way over the length (#967). <see langword="null"/> for a count of days or
/// months.
/// </param>
internal sealed record ElapsedLength(Type ResultClrType, object? FirstMeasured, object? LastMeasured = null, bool InMonths = false, SpanTotals? Totals = null);
