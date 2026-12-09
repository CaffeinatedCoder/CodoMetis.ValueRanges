using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// With Npgsql's infinity conversions on, the series behind a range's <c>Values()</c> lists the last date,
/// <see cref="DateOnly.MaxValue"/>, as the stored <c>infinity</c> (#730, <c>docs/efcore.md#what-runs-where</c>). <c>==</c>
/// against the date agrees with memory, since Npgsql writes <see cref="DateOnly.MaxValue"/> as <c>infinity</c> too. A lambda
/// that reads a member of the date does not: the day, month, weekday and day of the year of <c>infinity</c> are NULL, so the
/// comparison is, and its <c>Year</c>, <c>date_part('year', …)::int</c>, is <c>Infinity</c> cast to <c>integer</c>, which fails
/// the query (22003). This holds the documented difference, so a change to it is seen.
/// </summary>
[TestClass]
public sealed class ValuesSentinelMemberTests
{
    /// <summary>A database of its own: the sweeps write rows to the same question tables.</summary>
    private const string Database = "valueranges_values_sentinel_members";

    private static readonly DateRange LastDays = DateRange.CreateFinite(new DateOnly(9999, 12, 20), DateOnly.MaxValue);

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        await QuestionDbContext.EnsureDatabase(Database);
        if (ContainerLifecycle.ConnectionString is null) return;

        await using var write = new QuestionDbContext(Database);
        write.Add(new QuestionRow<DateRange> { Id = 1, Value = LastDays });
        await write.SaveChangesAsync();
    }

    [TestMethod]
    public async Task AMemberOfTheLastDate_ReadsNothingInTheDatabase_WhereEqualityAgrees()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);
        var row = db.Set<QuestionRow<DateRange>>().Where(r => r.Id == 1);

        Assert.AreEqual(1, LastDays.Values().Count(d => d.Day == 31), "memory: 9999-12-31 is the 31st");
        Assert.AreEqual(0, await row.Select(r => r.Value!.Values().Count(d => d.Day == 31)).SingleAsync(), "the database: infinity has no day");

        Assert.AreEqual(2, LastDays.Values().Count(d => d.DayOfWeek == DayOfWeek.Friday), "memory: the 24th and the 31st are Fridays");
        Assert.AreEqual(1, await row.Select(r => r.Value!.Values().Count(d => d.DayOfWeek == DayOfWeek.Friday)).SingleAsync(), "the database: infinity has no weekday");

        Assert.AreEqual(12, LastDays.Values().Count(d => d.Month == 12), "memory: all twelve days are in December");
        Assert.AreEqual(11, await row.Select(r => r.Value!.Values().Count(d => d.Month == 12)).SingleAsync(), "the database: infinity has no month");

        Assert.AreEqual(1, LastDays.Values().Count(d => d.DayOfYear == 365), "memory: 9999 is not a leap year, so the 31st is day 365");
        Assert.AreEqual(0, await row.Select(r => r.Value!.Values().Count(d => d.DayOfYear == 365)).SingleAsync(), "the database: infinity has no day of the year");

        Assert.IsTrue(await row.Select(r => r.Value!.Values().Any(d => d == DateOnly.MaxValue)).SingleAsync(), "== against the last date agrees");
    }

    [TestMethod]
    public async Task TheYearOfTheLastDate_FailsTheQuery()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);
        var row = db.Set<QuestionRow<DateRange>>().Where(r => r.Id == 1);

        Assert.AreEqual(12, LastDays.Values().Count(d => d.Year == 9999), "memory: every day is in 9999");

        var thrown = await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(
            () => row.Select(r => r.Value!.Values().Count(d => d.Year == 9999)).SingleAsync());
        Assert.AreEqual("22003", thrown.SqlState, "date_part('year', infinity) is Infinity, which ::int cannot hold");
    }
}
