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
    /// The same grid in a session whose clock is not UTC's (#1056): the steps of an instant, the arms at the extremes and the
    /// parts after them are read in UTC.
    /// </summary>
    [TestMethod]
    public async Task EveryPartOfEverySite_AnswersAsInMemory_InABerlinSession()
    {
        ContainerLifecycle.RequireServer();

        var outcome = await DatePartExtremeGrid.Run(SessionZoneStepGrid.In(ContainerLifecycle.ServerConnectionString!, "Europe/Berlin"), "valueranges_date_part_extremes_berlin");
        outcome.Write(TestContext);

        Assert.IsGreaterThan(3000, outcome.Asked, "too few questions were asked");
        Candidates.Verdict(nameof(DatePartExtremeParityTests), [.. outcome.Failures], $"{outcome.Failures.Count} of {outcome.Asked} answers differ", shown: 200,
                           method: nameof(EveryPartOfEverySite_AnswersAsInMemory_AtBothExtremes));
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

    /// <summary>
    /// A bound carried by an array the query builds, by a scalar subquery or by the first side of an <c>EXCEPT</c> is still
    /// this library's, so its part answers as memory does at the last value. Each of these reaches a branch of its own in
    /// <c>TemporalOrigin</c>, which the carrier grid does not (review of PR #1070, point 6).
    /// </summary>
    [TestMethod]
    public async Task ABoundThroughAnArrayASubqueryOrAnExcept_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireServer();
        const string database = "valueranges_date_part_origins";
        await CarrierDbContext.EnsureDatabase(ContainerLifecycle.ServerConnectionString!, database);
        await using var db = new CarrierDbContext(ContainerLifecycle.ServerConnectionString!, database);

        var first = new DateOnly(2026, 1, 5);
        DateOnly[] ends = [DateOnly.MaxValue, new(2026, 6, 1), DateOnly.MaxValue, new(2026, 12, 3)];
        db.AddRange(ends.Select((end, i) => new CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>>
        {
            Id = i + 1, Range = DateRange.CreateFinite(first, end, true, true), Day = i == 3 ? DateOnly.MaxValue : new DateOnly(2026, 3, 1),
            Missing = i == 1 ? new DateOnly(2026, 6, 1) : null
        }));
        await db.SaveChangesAsync();

        var rows   = db.Set<CarrierRow<DateOnly, DateRange, RangeSet<DateRange, DateOnly>>>().AsNoTracking();
        var loaded = await rows.OrderBy(r => r.Id).ToListAsync();
        var n      = 0;

        var questions = new (string Name, IQueryable<int> Query, IEnumerable<int> Memory)[]
        {
            ("an array the query builds, Any", rows.Where(r => new[] { r.Range!.UpperBound()!.Value, r.Day }.Any(d => d.Month == 12)).Select(r => r.Id),
             loaded.Where(r => new[] { r.Range!.UpperBound()!.Value, r.Day }.Any(d => d.Month == 12)).Select(r => r.Id)),
            ("an array the query builds, Max", rows.Where(r => new[] { r.Range!.UpperBound()!.Value.AddDays(n), r.Day }.Max().Month == 12).Select(r => r.Id),
             loaded.Where(r => new[] { r.Range!.UpperBound()!.Value.AddDays(n), r.Day }.Max().Month == 12).Select(r => r.Id)),
            ("a scalar subquery", rows.Where(r => rows.Where(o => o.Id == r.Id).Select(o => o.Missing ?? o.Range!.UpperBound()).First()!.Value.Month == 12).Select(r => r.Id),
             loaded.Where(r => (r.Missing ?? r.Range!.UpperBound())!.Value.Month == 12).Select(r => r.Id)),
            ("the first side of an EXCEPT", rows.Select(r => r.Range!.UpperBound()).Except(rows.Select(r => r.Missing)).Where(d => d!.Value.Month == 12).Select(d => d!.Value.Day),
             loaded.Select(r => r.Range!.UpperBound()).Except(loaded.Select(r => r.Missing)).Where(d => d!.Value.Month == 12).Select(d => d!.Value.Day)),
        };

        var failures = new List<string>();
        foreach (var (name, query, memory) in questions)
        {
            string answer;
            try { answer = string.Join(",", (await query.ToListAsync()).Order()); }
            catch (Exception exception) { answer = exception.GetType().Name + ": " + exception.Message.Split('\n')[0]; }
            var expected = string.Join(",", memory.Order());
            if (answer != expected) failures.Add($"{name}: memory [{expected}], database [{answer}]");
        }

        // A plain column stays Npgsql's, which reads no month from the infinity DateOnly.MaxValue is stored as, where the query
        // that carries it reads a bound elsewhere: in the filter of a scalar subquery, or on the second side of an EXCEPT.
        var controls = new (string Name, IQueryable<int> Query, IQueryable<int> Plain)[]
        {
            ("a plain column through a scalar subquery that filters by a bound",
             rows.Where(r => rows.Where(o => o.Id == r.Id && o.Range!.UpperBound() != null).Select(o => o.Day).First().Month == 12).Select(r => r.Id),
             rows.Where(r => rows.Where(o => o.Id == r.Id && o.Flag == 0).Select(o => o.Day).First().Month == 12).Select(r => r.Id)),
            ("a plain column on the first side of an EXCEPT whose second side is a bound",
             rows.Select(r => (DateOnly?)r.Day).Except(rows.Where(r => r.Id == 2).Select(r => r.Range!.UpperBound())).Where(d => d!.Value.Month == 12).Select(d => d!.Value.Day),
             rows.Select(r => (DateOnly?)r.Day).Except(rows.Where(r => r.Id == 2).Select(r => r.Missing)).Where(d => d!.Value.Month == 12).Select(d => d!.Value.Day)),
        };

        foreach (var (name, query, plain) in controls)
        {
            var (answer, expected) = (string.Join(",", (await query.ToListAsync()).Order()), string.Join(",", (await plain.ToListAsync()).Order()));
            if (answer != expected) failures.Add($"{name}: a plain column alone [{expected}], beside a bound [{answer}]");
        }

        Assert.IsEmpty(failures, string.Join('\n', failures));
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
