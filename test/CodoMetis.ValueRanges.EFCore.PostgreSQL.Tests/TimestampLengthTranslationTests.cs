using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>Length</c> on <see cref="DateTimeRange"/> and <see cref="DateTimeOffsetRange"/> runs as SQL (#684): the
/// interval between the bounds, zero for the empty range, and NULL where a bound loads as the value standing for
/// an infinity, tested on the bound itself because <c>lower_inf</c> and <c>upper_inf</c> are false at
/// <c>infinity</c>. That the server's answers are memory's is <c>TimestampLengthParityTests</c>' (integration) to
/// show; the NodaTime <c>InstantRange</c> is <c>NodaQueryTranslationTests</c>'.
/// </summary>
[TestClass]
public sealed class TimestampLengthTranslationTests
{
    private const string LocalLength =
        """
        CASE
            WHEN isempty(b."LocalTime") THEN INTERVAL '00:00:00'
            WHEN lower(b."LocalTime") >= TIMESTAMP '0001-01-01T00:00:00.0000010' AND isfinite(upper(b."LocalTime")) THEN upper(b."LocalTime") - lower(b."LocalTime")
        END
        """;

    private const string InstantLength =
        """
        CASE
            WHEN isempty(b."InstantTime") THEN INTERVAL '00:00:00'
            WHEN lower(b."InstantTime") >= TIMESTAMPTZ '0001-01-01T00:00:00.0000010+00:00' AND isfinite(upper(b."InstantTime")) THEN upper(b."InstantTime") - lower(b."InstantTime")
        END
        """;

    [TestMethod]
    public void DateTimeRangeLength_InAProjection_IsTheIntervalBetweenFiniteBounds()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Select(b => b.LocalTime.Length).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"SELECT {LocalLength}"));
    }

    [TestMethod]
    public void DateTimeOffsetRangeLength_InAProjection_IsTheIntervalBetweenFiniteBounds()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Select(b => b.InstantTime.Length).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"SELECT {InstantLength}"));
    }

    [TestMethod]
    public void TimestampLength_InAFilter_IsComparedAsAnInterval()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.LocalTime.Length > TimeSpan.FromHours(8) && b.InstantTime.Length <= TimeSpan.FromDays(2))
                         .Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {LocalLength} > INTERVAL '08:00:00' AND {InstantLength} <= INTERVAL '2 00:00:00'"));
    }

    [TestMethod]
    public void TimestampLength_InANullTest_TestsTheInterval()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.LocalTime.Length == null || b.InstantTime.Length != null).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {LocalLength} IS NULL OR {InstantLength} IS NOT NULL"));
    }

    [TestMethod]
    public void TimestampLength_InAnOrdering_OrdersByTheInterval()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.OrderBy(b => b.LocalTime.Length).ThenByDescending(b => b.InstantTime.Length).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {LocalLength}, {InstantLength} DESC"));
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
