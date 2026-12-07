using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// <c>Length</c> on <see cref="InstantRange"/> runs as SQL (#684): the interval between the bounds, typed as a
/// <see cref="Duration"/>, zero for the empty range and NULL where a bound is <c>-infinity</c> or <c>infinity</c>.
/// <see cref="LocalDateTimeRange"/>'s <c>Length</c>, a <see cref="Period"/> in calendar units, stays in memory
/// (#661). That the server's answers are memory's is <c>TimestampLengthParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class NodaLengthTranslationTests
{
    private const string WindowLength =
        """
        CASE
            WHEN isempty(r."Window") THEN INTERVAL '00:00:00'
            WHEN isfinite(lower(r."Window")) AND isfinite(upper(r."Window")) THEN upper(r."Window") - lower(r."Window")
        END
        """;

    [TestMethod]
    public void InstantRangeLength_InAProjection_IsTheIntervalBetweenFiniteBounds_ReadAsADuration()
    {
        using var context = new NodaTestDbContext();

        var query = context.Reservations.Select(r => r.Window.Length);

        Assert.AreEqual(typeof(Duration?), query.ElementType);
        StringAssert.Contains(Normalize(query.ToQueryString()), Normalize($"SELECT {WindowLength}"));
    }

    [TestMethod]
    public void InstantRangeLength_InAFilterAndAnOrdering_IsComparedAsAnInterval()
    {
        using var context = new NodaTestDbContext();

        var sql = context.Reservations.Where(r => r.Window.Length > Duration.FromHours(8)).OrderBy(r => r.Window.Length)
                         .Select(r => r.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {WindowLength} > INTERVAL '08:00:00'"));
        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {WindowLength}"));
    }

    [TestMethod]
    public void LocalDateTimeRangeLength_InAFilter_DoesNotTranslate()
    {
        using var context = new NodaTestDbContext();

        Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Reservations.Where(r => r.WallClockSlot.Length == Period.FromHours(8)).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
