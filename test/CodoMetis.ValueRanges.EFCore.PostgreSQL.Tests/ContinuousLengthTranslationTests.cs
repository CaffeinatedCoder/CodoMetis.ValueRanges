using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>Length</c> on <see cref="TimeRange"/> and <see cref="DecimalRange"/> runs as SQL (#669): the span
/// between the bounds, an <c>interval</c> for a <c>timerange</c>, and for a <c>numrange</c> the difference
/// rounded as <see cref="decimal"/> subtraction rounds it, NULL where that subtraction overflows. That the
/// server's answers are memory's is <c>ContinuousLengthParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class ContinuousLengthTranslationTests
{
    private const string TimeLength =
        """
        CASE
            WHEN isempty(b."OpeningHours") THEN INTERVAL '00:00:00'
            ELSE upper(b."OpeningHours") - lower(b."OpeningHours")
        END
        """;

    /// <summary>The exact difference, which the expression repeats: SQL has no name to give it inside an expression.</summary>
    private const string D = """upper(b."Price") - lower(b."Price")""";

    /// <summary>The digits before the point of the difference.</summary>
    private const string N = $"length(trunc({D})::text)";

    /// <summary>
    /// EF Core folds a <c>CASE</c> in the <c>ELSE</c> of another into it, so the last two arms are the rounding
    /// to one digit fewer: down at a half whose neighbour above is odd, otherwise as <c>round</c> rounds.
    /// </summary>
    private const string DecimalLength =
        $"""
        CASE
            WHEN isempty(b."Price") THEN 0::numeric
            WHEN ({D}) - 0.5 >= 79228162514264337593543950335.0 THEN NULL
            WHEN scale({D}) + {N} <= 28 THEN {D}
            WHEN ({D}) * power(10.0, 29 - {N}) - 0.5 < 79228162514264337593543950335.0 THEN CASE
                WHEN (({D}) * power(10.0, 29 - {N}) + 0.5) % 2.0 = 1.0 THEN trunc({D}, 29 - {N})
                ELSE round({D}, 29 - {N})
            END
            WHEN (({D}) * power(10.0, 28 - {N}) + 0.5) % 2.0 = 1.0 THEN trunc({D}, 28 - {N})
            ELSE round({D}, 28 - {N})
        END
        """;

    [TestMethod]
    public void TimeRangeLength_InAProjection_IsTheIntervalBetweenTheBounds()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Select(b => b.OpeningHours.Length).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"SELECT {TimeLength}"));
    }

    [TestMethod]
    public void TimeRangeLength_InAFilter_IsComparedAsAnInterval()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.OpeningHours.Length > TimeSpan.FromHours(8)).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {TimeLength} > INTERVAL '08:00:00'"));
    }

    [TestMethod]
    public void DecimalRangeLength_InAProjection_IsTheDifferenceRoundedAsDecimalRoundsIt()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Select(b => b.Price.Length).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"SELECT {DecimalLength}"));
    }

    [TestMethod]
    public void DecimalRangeLength_InAFilter_IsComparedAsNumeric()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.Price.Length > 3m).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {DecimalLength} > 3.0"));
    }

    [TestMethod]
    public void ContinuousLength_InANullTest_TestsTheSpan()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.OpeningHours.Length == null || b.Price.Length == null).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {TimeLength} IS NULL OR {DecimalLength} IS NULL"));
    }

    [TestMethod]
    public void ContinuousLength_InAnOrdering_OrdersByTheSpan()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.OrderBy(b => b.OpeningHours.Length).ThenBy(b => b.Price.Length).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {TimeLength}, {DecimalLength}"));
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
