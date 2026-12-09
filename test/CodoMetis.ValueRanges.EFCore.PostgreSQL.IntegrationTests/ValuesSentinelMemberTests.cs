using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// With Npgsql's infinity conversions on, the series behind a range's <c>Values()</c> lists the last date,
/// <see cref="DateOnly.MaxValue"/>, as the stored <c>infinity</c> (#730, <c>docs/efcore.md#what-runs-where</c>). <c>==</c>
/// against the date agrees with memory, since Npgsql writes <see cref="DateOnly.MaxValue"/> as <c>infinity</c> too. A lambda
/// that reads a member of the date does not: <c>infinity</c> has no day, month, year or weekday, so the comparison is NULL.
/// This holds the documented difference, so a change to it is seen.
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

        Assert.IsTrue(await row.Select(r => r.Value!.Values().Any(d => d == DateOnly.MaxValue)).SingleAsync(), "== against the last date agrees");
    }
}
