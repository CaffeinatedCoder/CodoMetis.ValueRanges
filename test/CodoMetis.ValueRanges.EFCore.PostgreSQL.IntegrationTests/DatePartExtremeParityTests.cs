using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// With Npgsql's infinity conversions on, a part of a temporal value read out of a type of this library answers as memory
/// does at the extremes the server stores as <c>-infinity</c> / <c>infinity</c>, and away from them (#940): every property
/// and translated arithmetic of every temporal element type, read from a range's bounds and <c>Clamp</c>, a range set's
/// bounds, a value set's elements and a range's <c>Values()</c>. The grid is <see cref="DatePartExtremeGrid"/>; a plain
/// column of each element type runs beside it as the control, and shows Npgsql's own answers, which this does not change.
/// </summary>
[TestClass]
public sealed class DatePartExtremeParityTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EveryPartOfEverySite_AnswersAsInMemory_AtBothExtremes()
    {
        ContainerLifecycle.RequireServer();
        Assert.IsTrue(DatePartExtremeGrid.InfinityConversions, "this project runs with Npgsql's infinity conversions on");

        var outcome = await DatePartExtremeGrid.Run(ContainerLifecycle.ServerConnectionString!, "valueranges_date_part_extremes");
        outcome.Write(TestContext);

        Assert.IsEmpty(outcome.NotWritten, "rows not written:\n" + string.Join('\n', outcome.NotWritten));
        Assert.IsGreaterThan(3000, outcome.Asked, "too few questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeParityTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartOfEverySite_AnswersAsInMemory_AtBothExtremes));
    }

    /// <summary>
    /// The same parts with something between the place and the part (#1011): a projection, <c>??</c>, <c>?:</c>, a subquery or a
    /// derived table. A plain column through the same carriers keeps Npgsql's own SQL, also beside a bound.
    /// </summary>
    [TestMethod]
    public async Task EveryPartThroughEveryCarrier_AnswersAsInMemory_AtBothExtremes()
    {
        ContainerLifecycle.RequireServer();

        var outcome = await DatePartCarrierGrid.Run(ContainerLifecycle.ServerConnectionString!, "valueranges_date_part_carriers");
        outcome.Write(TestContext);

        Assert.IsEmpty(outcome.NotWritten, "rows not written:\n" + string.Join('\n', outcome.NotWritten));
        Assert.IsGreaterThan(10000, outcome.Asked, "too few questions were asked");
        Assert.IsGreaterThan(1000, outcome.ControlAsked, "too few control questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeParityTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartThroughEveryCarrier_AnswersAsInMemory_AtBothExtremes), rowPrefix: "| ");
    }

    /// <summary>
    /// The last day of the month and of the calendar page a bound is on, the largest parts a query is likely to ask of one:
    /// below the size at which a part is left as Npgsql writes it, and memory's answer.
    /// </summary>
    [TestMethod]
    public async Task TheEndOfACalendarPage_ReadFromABound_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireServer();
        const string database = "valueranges_date_part_calendar_page";
        await CarrierDbContext.EnsureDatabase(ContainerLifecycle.ServerConnectionString!, database);
        await using var db = new CarrierDbContext(ContainerLifecycle.ServerConnectionString!, database);

        var first = new DateOnly(2026, 1, 5);
        db.AddRange(Enumerable.Range(1, 24).Select(i => new CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>>
        {
            Id = i, Range = DateRange.CreateFinite(first, first.AddDays(17 * i), true, true)
        }));
        await db.SaveChangesAsync();

        var rows = db.Set<CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>>>().AsNoTracking().OrderBy(r => r.Id);
        var page = rows.Select(r => r.Range!.UpperBound()!.Value.AddDays(1 - r.Range!.UpperBound()!.Value.Day).AddMonths(1).AddDays(-1)
                                     .AddDays(6 - (int)r.Range!.UpperBound()!.Value.AddDays(1 - r.Range!.UpperBound()!.Value.Day).AddMonths(1).AddDays(-1).DayOfWeek).Day);
        var month = rows.Select(r => r.Range!.UpperBound()!.Value.AddDays(1 - r.Range!.UpperBound()!.Value.Day).AddMonths(1).AddDays(-1).Day);
        StringAssert.Contains(month.ToQueryString(), "isfinite(");
        StringAssert.Contains(page.ToQueryString(), "isfinite(");
        CollectionAssert.AreEqual((await rows.ToListAsync()).Select(r => DateTime.DaysInMonth(r.Range!.UpperBound()!.Value.Year, r.Range!.UpperBound()!.Value.Month)).ToList(), await month.ToListAsync());

        var expected = (await rows.ToListAsync()).Select(r =>
        {
            var day  = r.Range!.UpperBound()!.Value;
            var last = day.AddDays(1 - day.Day).AddMonths(1).AddDays(-1);
            return last.AddDays(6 - (int)last.DayOfWeek).Day;
        }).ToList();

        CollectionAssert.AreEqual(expected, await page.ToListAsync());
    }

    /// <summary>A step by a value that is NULL is NULL, also where a later step holds the value in the domain.</summary>
    [TestMethod]
    public async Task AStepByANullArgument_IsNull()
    {
        ContainerLifecycle.RequireServer();
        await DatePartCarrierGrid.NullArguments(ContainerLifecycle.ServerConnectionString!, "valueranges_date_part_null_steps");
    }

    /// <summary>A <c>DELETE</c> finds the rows memory finds, directly and through a subquery.</summary>
    [TestMethod]
    public async Task ADelete_ByAPartOfABound_TakesTheRowsMemoryTakes()
    {
        ContainerLifecycle.RequireServer();
        const string database = "valueranges_date_part_delete";
        await CarrierDbContext.EnsureDatabase(ContainerLifecycle.ServerConnectionString!, database);
        await using var db = new CarrierDbContext(ContainerLifecycle.ServerConnectionString!, database);

        var first = new DateOnly(2026, 1, 5);
        DateOnly[] ends = [DateOnly.MaxValue, new(2026, 12, 3), new(2026, 6, 1), DateOnly.MaxValue];
        db.AddRange(ends.Select((end, i) => new CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>> { Id = i + 1, Range = DateRange.CreateFinite(first, end, true, true) }));
        await db.SaveChangesAsync();

        var rows = db.Set<CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>>>();
        foreach (var delete in new[]
                 {
                     rows.Where(r => r.Range!.UpperBound()!.Value.Month == 12),
                     rows.Where(r => rows.Select(o => new { o.Id, End = o.Range!.UpperBound() }).Distinct().Any(o => o.Id == r.Id && o.End!.Value.Month == 12))
                 })
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.AreEqual(3, await delete.ExecuteDeleteAsync());
            Assert.AreEqual(3, await rows.Select(r => r.Id).SingleAsync());
        }
    }
}
