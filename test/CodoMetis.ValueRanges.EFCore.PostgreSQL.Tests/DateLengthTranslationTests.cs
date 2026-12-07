using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>Length</c> on <see cref="DateRange"/> runs as SQL (#689): the days between the bounds of the canonical
/// <c>[)</c> form, 0 for the empty range, and NULL where a bound loads as one that stands for an infinity, tested on
/// the bound itself because <c>lower_inf</c> and <c>upper_inf</c> are false at <c>infinity</c>: a start on 0001-01-01
/// or 0001-01-02 and an exclusive end past 9999-12-30. That the server's answers are memory's is
/// <c>DateLengthParityTests</c>' (integration) to show; the NodaTime <c>LocalDateRange</c> is
/// <c>NodaLengthTranslationTests</c>'.
/// </summary>
[TestClass]
public sealed class DateLengthTranslationTests
{
    private const string PeriodLength =
        """
        CASE
            WHEN isempty(b."Period") THEN 0
            WHEN lower(b."Period") >= DATE '0001-01-03' AND upper(b."Period") <= DATE '9999-12-30' THEN upper(b."Period") - lower(b."Period")
        END
        """;

    [TestMethod]
    public void DateRangeLength_InAProjection_IsTheDaysBetweenMeasuredBounds()
    {
        using var context = new TestDbContext();

        var query = context.Bookings.Select(b => b.Period.Length);

        Assert.AreEqual(typeof(int?), query.ElementType);
        StringAssert.Contains(Normalize(query.ToQueryString()), Normalize($"SELECT {PeriodLength}"));
    }

    [TestMethod]
    public void DateRangeLength_InAFilter_IsComparedAsAnInteger()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.Period.Length > 3 && b.Period.Length <= 31).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {PeriodLength} > 3 AND {PeriodLength} <= 31"));
    }

    [TestMethod]
    public void DateRangeLength_InANullTest_TestsTheCount()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.Where(b => b.Period.Length == null).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {PeriodLength} IS NULL"));
    }

    [TestMethod]
    public void DateRangeLength_InAnOrdering_OrdersByTheCount()
    {
        using var context = new TestDbContext();

        var sql = context.Bookings.OrderByDescending(b => b.Period.Length).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"ORDER BY {PeriodLength} DESC"));
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
