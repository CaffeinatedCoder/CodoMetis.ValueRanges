using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Arithmetic over a <see cref="TimeSpan"/> length (#967): a <c>Total*</c> member is computed from the length's exact
/// microseconds, and a query that multiplies or divides the length throws before any SQL is written. That the server's
/// answers are memory's is the integration project's <c>LengthArithmeticParityTests</c> to show.
/// </summary>
[TestClass]
public sealed class LengthArithmeticTranslationTests
{
    [TestMethod]
    public void TotalHoursOfALength_IsComputedFromItsExactMicroseconds()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.LocalTime.Length!.Value.TotalHours > 8).Select(b => b.Id));

        StringAssert.Contains(sql, "CAST(pg_catalog.extract('epoch', CASE WHEN isempty(b.\"LocalTime\")");
        StringAssert.Contains(sql, "* 1000000.0 * 10.0 AS double precision) / 36000000000.0 > 8.0");
        Assert.DoesNotContain("date_part('epoch'", sql, "Npgsql's translation rounds twice");
    }

    [TestMethod]
    public void TotalDaysOfALengthPlusASpan_IsComputedFromItsExactMicroseconds()
    {
        var sql = Sql(db => db.Bookings.Select(b => (b.OpeningHours.Length!.Value + TimeSpan.FromHours(1)).TotalDays));

        StringAssert.Contains(sql, "CAST(pg_catalog.extract('epoch', CASE WHEN isempty(b.\"OpeningHours\")");
        StringAssert.Contains(sql, "/ 864000000000.0");
        Assert.DoesNotContain("date_part('epoch'", sql);
    }

    [TestMethod]
    public void TotalSecondsOfALengthProjectedBySubquery_IsComputedFromItsExactMicroseconds()
    {
        var sql = Sql(db => db.Bookings.Select(b => new { b.Id, Length = b.InstantTime.Length }).Distinct()
                              .Select(x => x.Length!.Value.TotalSeconds));

        StringAssert.Contains(sql, "pg_catalog.extract('epoch', b0.\"Length\")");
        Assert.DoesNotContain("date_part('epoch'", sql);
    }

    [TestMethod]
    [DataRow("/ column", DisplayName = "divided by a column")]
    [DataRow("* column", DisplayName = "multiplied by a column")]
    [DataRow("column *", DisplayName = "a column times it")]
    [DataRow("/ captured", DisplayName = "divided by a captured value")]
    [DataRow("/ span", DisplayName = "divided by a span")]
    [DataRow("sum / column", DisplayName = "a sum divided by a column")]
    [DataRow("case / column", DisplayName = "behind a CASE, in the second branch")]
    [DataRow("subquery / column", DisplayName = "through a subquery's column")]
    public void ALengthScaled_Throws_SayingToScaleInMemory(string form)
    {
        var half = 0.5;
        var exception = Assert.Throws<InvalidOperationException>(() => Sql<TimeSpan>(form switch
        {
            "/ column"          => db => db.Bookings.Select(b => b.LocalTime.Length!.Value / b.Id),
            "* column"          => db => db.Bookings.Where(b => b.InstantTime.Length!.Value * b.Id > TimeSpan.FromHours(1)).Select(b => TimeSpan.Zero),
            "column *"          => db => db.Bookings.Where(b => b.Id * b.OpeningHours.Length!.Value > TimeSpan.FromHours(1)).Select(b => TimeSpan.Zero),
            "/ captured"        => db => db.Bookings.Select(b => b.LocalTime.Length!.Value * half),
            "/ span"            => db => db.Bookings.Where(b => b.LocalTime.Length!.Value / b.OpeningHours.Length!.Value > 2).Select(b => TimeSpan.Zero),
            "sum / column"      => db => db.Bookings.Select(b => (b.LocalTime.Length!.Value + TimeSpan.FromHours(1)) / b.Id),
            "case / column"     => db => db.Bookings.Select(b => (b.Id > 1 ? TimeSpan.FromHours(1) : b.LocalTime.Length!.Value) / b.Id),
            "subquery / column" => db => db.Bookings.Select(b => new { b.Id, Length = b.LocalTime.Length }).Distinct().Select(x => x.Length!.Value / x.Id),
            _                   => throw new ArgumentOutOfRangeException(nameof(form))
        }));

        StringAssert.Contains(exception.Message, "Range.Length is ");
        StringAssert.Contains(exception.Message, "scale the TimeSpan in memory");
    }

    [TestMethod]
    public void ALengthPlusOrMinusASpan_RunsAsSql()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.LocalTime.Length!.Value - b.OpeningHours.Length!.Value + TimeSpan.FromHours(1)));

        StringAssert.Contains(sql, "+ INTERVAL '01:00:00'");
    }

    private static string Sql<T>(Func<TestDbContext, IQueryable<T>> query)
    {
        using var context = new TestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
