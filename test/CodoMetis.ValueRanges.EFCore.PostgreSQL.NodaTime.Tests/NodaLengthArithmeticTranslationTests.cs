using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// Arithmetic over an <see cref="InstantRange"/> length, a <see cref="Duration"/> (#967): a <c>Total*</c> member is
/// computed as NodaTime computes it, from whole days and the nanosecond of the day, where Npgsql's NodaTime plugin,
/// registered first, would round twice; a query that multiplies or divides the length throws before any SQL is
/// written. That the server's answers are memory's is the integration project's <c>LengthArithmeticParityTests</c>.
/// </summary>
[TestClass]
public sealed class NodaLengthArithmeticTranslationTests
{
    [TestMethod]
    [DataRow("TotalDays", "* 1.0 +")]
    [DataRow("TotalHours", "* 24.0 +")]
    [DataRow("TotalTicks", "* 864000000000.0 +")]
    public void ATotalOfADurationLength_IsComputedFromDaysAndTheNanosecondOfTheDay(string member, string daysTimes)
    {
        using var context = new NodaTestDbContext();
        var sql = Normalize(member switch
        {
            "TotalDays"  => context.Reservations.Select(r => r.Window.Length!.Value.TotalDays).ToQueryString(),
            "TotalHours" => context.Reservations.Select(r => r.Window.Length!.Value.TotalHours).ToQueryString(),
            _            => context.Reservations.Select(r => r.Window.Length!.Value.TotalTicks).ToQueryString()
        });

        StringAssert.Contains(sql, "pg_catalog.extract('epoch', CASE WHEN isempty(r.\"Window\")");
        StringAssert.Contains(sql, daysTimes);
        StringAssert.Contains(sql, "% 86400000000.0");
        Assert.DoesNotContain("date_part('epoch'", sql, "the NodaTime plugin's translation rounds twice");
    }

    [TestMethod]
    public void ADurationLengthScaled_Throws_SayingToScaleInMemory()
    {
        using var context = new NodaTestDbContext();

        var byColumn = Assert.Throws<InvalidOperationException>(() => context.Reservations.Select(r => r.Window.Length!.Value / r.CustomerId).ToQueryString());
        var byLong   = Assert.Throws<InvalidOperationException>(() => context.Reservations.Where(r => r.Window.Length!.Value * (long)r.CustomerId > Duration.FromHours(1)).Select(r => r.Id).ToQueryString());

        StringAssert.Contains(byColumn.Message, "InstantRange.Length is divided in a query");
        StringAssert.Contains(byLong.Message, "InstantRange.Length is multiplied in a query");
        StringAssert.Contains(byLong.Message, "scale the Duration in memory");
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
