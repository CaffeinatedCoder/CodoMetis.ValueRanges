using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, a date range whose inclusive end is the
/// last date of its type is refused at the write (#627). PostgreSQL canonicalizes <c>[x, 9999-12-31]</c>
/// to <c>[x, 10000-01-01)</c>, which neither <see cref="DateOnly"/> nor <see cref="LocalDate"/> holds, so
/// the row saved without an error and never loaded again.
/// </summary>
/// <remarks>
/// <see cref="DateRange"/>, <see cref="LocalDateRange"/> and <see cref="YearMonthRange"/> (stored as a
/// <c>daterange</c> ending on the month's last day), each as a range and inside a range set, through
/// <c>SaveChanges</c>. A query is not refused, and the ranges that end exclusively on the last date or are
/// unbounded save and load: they are the way out the message names.
/// </remarks>
[TestClass]
public sealed partial class LastDateRefusalTests
{
    private static readonly DateOnly  Start      = new(2026, 1, 1);
    private static readonly LocalDate NodaStart  = new(2026, 1, 1);
    private static readonly YearMonth MonthStart = new(2026, 1);

    public static IEnumerable<object[]> Refused()
    {
        yield return ["DateRange", (Action<LastDateRow>)(r => r.Day = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true))];
        yield return ["LocalDateRange", (Action<LastDateRow>)(r => r.NDay = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true))];
        yield return ["YearMonthRange", (Action<LastDateRow>)(r => r.Month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)))];
        yield return ["DateRange (,last]", (Action<LastDateRow>)(r => r.Day = DateRange.CreateUnboundedStart(DateOnly.MaxValue, true))];
        yield return ["RangeSet<DateRange, DateOnly>", (Action<LastDateRow>)(r => r.Days = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(3), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)]))];
        yield return ["RangeSet<LocalDateRange, LocalDate>", (Action<LastDateRow>)(r => r.NDays = RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true)]))];
        yield return ["RangeSet<YearMonthRange, YearMonth>", (Action<LastDateRow>)(r => r.Months = RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateFinite(new YearMonth(2026, 5), new YearMonth(9999, 12))]))];
    }

    /// <summary>
    /// The row a <see cref="Refused"/> case uses in a test: <paramref name="block"/> plus ten plus the case's place in
    /// the list. Fixed and unique, so two cases never share a row, nor a case a test's own row below
    /// <paramref name="block"/> + 10 (#865: a hash of the name collided, and differed from run to run).
    /// </summary>
    private static int RowId(int block, string name)
    {
        var index = Refused().Select(row => (string)row[0]).ToList().IndexOf(name);
        if (index < 0) Assert.Fail($"{name} is not a case of Refused()");
        return block + 10 + index;
    }

    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AnInclusiveEndOnTheLastDate_IsRefusedAtSaveChanges_AndNoRowIsWritten(string name, Action<LastDateRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        var id  = RowId(62_700, name);
        var row = new LastDateRow { Id = id };
        set(row);

        await using (var write = new LastDateContext())
        {
            write.Rows.Add(row);
            var refusal = await Assert.ThrowsAsync<Exception>(() => write.SaveChangesAsync());
            var message = (refusal as InvalidOperationException ?? refusal.InnerException as InvalidOperationException)?.Message ?? refusal.ToString();
            StringAssert.Contains(message, "Npgsql.DisableDateTimeInfinityConversions", name);
            StringAssert.Contains(message, "ends inclusively on the last date", name);
        }

        await using var read = new LastDateContext();
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == id), $"{name}: a row was written");
    }

    /// <summary>
    /// A modified entity writes only its modified columns, so a last-date range it holds in a property that isn't being
    /// written is left alone: the row already holds it (#733). Marking that property modified is refused as before.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AnInclusiveEndOnTheLastDate_InAnUnmodifiedProperty_DoesNotStopAnUpdate(string name, Action<LastDateRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        var id = RowId(65_700, name);
        await using (var seed = new LastDateContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        // The refused range sits in an attached entity, as a detached copy holding one would; another column changes.
        var written = name == "LocalDateRange" ? nameof(LastDateRow.Day) : nameof(LastDateRow.NDay);
        var row     = new LastDateRow { Id = id };
        set(row);
        var refusedProperty = typeof(LastDateRow).GetProperties()
                                                 .Single(p => p.Name != nameof(LastDateRow.Id)
                                                           && !Equals(p.GetValue(row), p.GetValue(new LastDateRow())))
                                                 .Name;
        if (written == nameof(LastDateRow.Day)) row.Day = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        else row.NDay = LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true);

        await using (var write = new LastDateContext())
        {
            write.Rows.Attach(row);
            write.Entry(row).Property(written).IsModified = true;
            await write.SaveChangesAsync();

            write.Entry(row).Property(refusedProperty).IsModified = true;
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync(), name);
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name);
        }

        await using var read = new LastDateContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(typeof(LastDateRow).GetProperty(written)!.GetValue(row), typeof(LastDateRow).GetProperty(written)!.GetValue(loaded), $"{name}: the update was not written");
        Assert.AreEqual(typeof(LastDateRow).GetProperty(refusedProperty)!.GetValue(new LastDateRow()),
                        typeof(LastDateRow).GetProperty(refusedProperty)!.GetValue(loaded), $"{name}: the refused range was written");
    }

    /// <summary>
    /// The same rule inside a complex property mapped to columns of the row (#768): a modified entity writes only the
    /// nested properties marked modified, so an untouched last-date range there is left alone, and marking it modified
    /// is refused.
    /// </summary>
    [TestMethod]
    public async Task AnInclusiveEndOnTheLastDate_InAnUnmodifiedComplexProperty_DoesNotStopAnUpdate()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComplexContext.EnsureTable();

        const int id = 65_699;
        await using (var seed = new LastDateComplexContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateComplexRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        var lastDay = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
        var week    = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var row     = new LastDateComplexRow { Id = id, Day = week, Window = new LastDateWindow { Period = lastDay } };

        await using (var write = new LastDateComplexContext())
        {
            write.Rows.Attach(row);
            write.Entry(row).Property(r => r.Day).IsModified = true;
            await write.SaveChangesAsync();

            write.Entry(row).ComplexProperty(r => r.Window).Property(w => w.Period).IsModified = true;
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => write.SaveChangesAsync());
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date");
        }

        await using var read = new LastDateComplexContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(week, loaded.Day, "the update was not written");
        Assert.AreEqual(DateRange.Empty, loaded.Window.Period, "the refused range was written");
    }

    /// <summary>
    /// <c>ExecuteUpdate</c> never passes through the change tracker, so it wrote the row #627 refuses, without an
    /// error (#710). A setter whose value is bound or inlined is refused before the statement runs, and the row is
    /// left as it was.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AnInclusiveEndOnTheLastDate_IsRefusedInExecuteUpdate_AndTheRowIsUnchanged(string name, Action<LastDateRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        var id = RowId(63_700, name);
        await using (var seed = new LastDateContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        var refused = new LastDateRow();
        set(refused);

        foreach (var inlined in new[] { false, true })
        {
            await using var write = new LastDateContext();
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(write.Rows.Where(r => r.Id == id), refused, inlined), $"{name}, inlined: {inlined}");
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", name + ": " + refusal);
        }

        await using var read = new LastDateContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(new LastDateRow { Id = id }.Day, loaded.Day, $"{name}: the row changed");
        Assert.AreEqual(RangeSet<DateRange, DateOnly>.Empty, loaded.Days, $"{name}: the row changed");
    }

    /// <summary>
    /// A setter of a property inside a JSON column hands the range to <c>to_jsonb</c>, which renders it as the server
    /// canonicalized it, so the document held <c>10000-01-01</c> and the row no longer loaded (#731). A value written
    /// through a <c>CASE</c> is refused too, bound or inlined, and the row is left as it was.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Refused))]
    public async Task AnInclusiveEndOnTheLastDate_IsRefusedInsideAJsonColumn_AndBehindACase(string name, Action<LastDateRow> set)
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();

        var id = RowId(64_700, name);
        await using (var seed = new LastDateJsonContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateJsonRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        var refused = new LastDateRow();
        set(refused);

        foreach (var way in new[] { "json", "json inlined", "case", "case inlined" })
        {
            await using var write = new LastDateJsonContext();
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateJson(write.Rows.Where(r => r.Id == id), refused, way), $"{name}, {way}");
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", $"{name}, {way}: {refusal}");
        }

        await using var read = new LastDateJsonContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(DateRange.Empty, loaded.Doc.Day, $"{name}: the row changed");
        Assert.AreEqual(DateRange.Empty, loaded.Day, $"{name}: the row changed");
        Assert.AreEqual(RangeSet<DateRange, DateOnly>.Empty, loaded.Doc.Days, $"{name}: the row changed");
    }

    private static Task<int> UpdateJson(IQueryable<LastDateJsonRow> rows, LastDateRow v, string way) => way switch
    {
        "json" when !v.Day.IsEmpty()           => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, v.Day)),
        "json" when !v.NDay.IsEmpty()          => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDay, v.NDay)),
        "json" when !v.Month.IsEmpty()         => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Month, v.Month)),
        "json" when v.Days.Count > 0           => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, v.Days)),
        "json" when v.NDays.Count > 0          => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDays, v.NDays)),
        "json"                                 => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Months, v.Months)),
        "json inlined" when !v.Day.IsEmpty()   => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, r => EF.Constant(v.Day))),
        "json inlined" when !v.NDay.IsEmpty()  => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDay, r => EF.Constant(v.NDay))),
        "json inlined" when !v.Month.IsEmpty() => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Month, r => EF.Constant(v.Month))),
        "json inlined" when v.Days.Count > 0   => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => EF.Constant(v.Days))),
        "json inlined" when v.NDays.Count > 0  => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.NDays, r => EF.Constant(v.NDays))),
        "json inlined"                         => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Months, r => EF.Constant(v.Months))),
        "case" when !v.Day.IsEmpty()           => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Id > 0 ? v.Day : r.Day)),
        "case" when !v.NDay.IsEmpty()          => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => r.Id > 0 ? v.NDay : r.NDay)),
        "case" when !v.Month.IsEmpty()         => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => r.Id > 0 ? v.Month : r.Month)),
        "case" when v.Days.Count > 0           => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Id > 0 ? v.Days : r.Days)),
        "case" when v.NDays.Count > 0          => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.Id > 0 ? v.NDays : r.NDays)),
        "case"                                 => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, r => r.Id > 0 ? v.Months : r.Months)),
        _ when !v.Day.IsEmpty()                => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Id > 0 ? EF.Constant(v.Day) : r.Day)),
        _ when !v.NDay.IsEmpty()               => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => r.Id > 0 ? EF.Constant(v.NDay) : r.NDay)),
        _ when !v.Month.IsEmpty()              => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => r.Id > 0 ? EF.Constant(v.Month) : r.Month)),
        _ when v.Days.Count > 0                => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Id > 0 ? EF.Constant(v.Days) : r.Days)),
        _ when v.NDays.Count > 0               => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.Id > 0 ? EF.Constant(v.NDays) : r.NDays)),
        _                                      => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, r => r.Id > 0 ? EF.Constant(v.Months) : r.Months)),
    };

    /// <summary>
    /// A range compared in a setter's condition is not written, so it is not refused: only the value the setter
    /// writes is checked.
    /// </summary>
    [TestMethod]
    public async Task AnInclusiveEndOnTheLastDate_InASettersCondition_IsNotRefused()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();

        var last = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
        var day  = DateRange.CreateFinite(Start, Start.AddDays(1), true, true);
        await using var write = new LastDateJsonContext();
        Assert.AreEqual(0, await write.Rows.Where(r => r.Id == 64_699).ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Day == last ? day : r.Day)));
    }

    /// <summary>
    /// The bound value is checked on every execution, not only on the one EF Core compiled the statement for: a
    /// statement that ran with a readable range and is run again with a refused one is refused.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ChecksTheValueOfEveryExecution()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        const int id = 63_699;
        await using (var seed = new LastDateContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        foreach (var (end, refused) in new[] { (DateOnly.MaxValue.AddDays(-1), false), (DateOnly.MaxValue, true), (DateOnly.MaxValue.AddDays(-2), false) })
        {
            var day = DateRange.CreateFinite(Start, end, true, true);
            await using var write = new LastDateContext();
            if (refused)
                await Assert.ThrowsAsync<InvalidOperationException>(() => write.Rows.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, day)));
            else
                Assert.AreEqual(1, await write.Rows.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, day)));
        }

        await using var read = new LastDateContext();
        Assert.AreEqual(DateRange.CreateFinite(Start, DateOnly.MaxValue.AddDays(-2), true, true), (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Day);
    }

    private static Task<int> Update(IQueryable<LastDateRow> rows, LastDateRow value, bool inlined)
    {
        if (!value.Day.IsEmpty())   return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => EF.Constant(value.Day)))       : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, value.Day));
        if (!value.NDay.IsEmpty())  return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => EF.Constant(value.NDay)))     : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, value.NDay));
        if (!value.Month.IsEmpty()) return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => EF.Constant(value.Month)))   : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, value.Month));
        if (value.Days.Count > 0)  return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => EF.Constant(value.Days)))     : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, value.Days));
        if (value.NDays.Count > 0) return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => EF.Constant(value.NDays)))   : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, value.NDays));
        return inlined ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, r => EF.Constant(value.Months))) : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, value.Months));
    }

    /// <summary>
    /// A query is not refused: the server canonicalizes a parameter or a constant as it does the column, so
    /// a comparison with such a range runs and answers. Only a write would leave a row that can't be read.
    /// </summary>
    [TestMethod]
    public async Task AnInclusiveEndOnTheLastDate_InAQuery_IsNotRefused()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        var day   = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
        var month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12));

        await using var read = new LastDateContext();
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == 62_698 && r.Day == day));
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == 62_698 && r.Day == EF.Constant(day)));
        Assert.AreEqual(0, await read.Rows.CountAsync(r => r.Id == 62_698 && r.Month == EF.Constant(month)));
    }

    /// <summary>The ways out the message names: end exclusively on the last date, or leave the end unbounded.</summary>
    [TestMethod]
    public async Task AnExclusiveEndOnTheLastDate_OrNoEnd_SavesAndLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();

        var row = new LastDateRow
        {
            Id    = 62_699,
            Day   = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, false),
            NDay  = LocalDateRange.CreateUnboundedEnd(NodaStart),
            Month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 11)),
            Days  = RangeSet<DateRange, DateOnly>.From([DateRange.CreateUnboundedEnd(Start)])
        };

        await using (var write = new LastDateContext())
        {
            write.Rows.Add(row);
            await write.SaveChangesAsync();
        }

        await using var read = new LastDateContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 62_699);
        Assert.AreEqual(row.Day, loaded.Day);
        Assert.AreEqual(row.NDay, loaded.NDay);
        Assert.AreEqual(row.Month, loaded.Month);
        Assert.AreEqual(row.Days, loaded.Days);
    }

    /// <summary>
    /// The refusal read a list of the places a value may stand in a setter, and let every other place through
    /// (#828): a range read through a subquery, or handed to <c>Union</c>, was written as <c>[x,10000-01-01)</c> and
    /// the row never loaded again. The setter is visited as a whole now, so each of these is refused before the
    /// statement runs, bound and inlined.
    /// </summary>
    [TestMethod]
    public async Task AnInclusiveEndOnTheLastDate_AnywhereInASetter_IsRefused_AndTheRowIsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();
        const int id = 65_701;
        var before = await SeedBuilt(id);

        var day    = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
        var nday   = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true);
        var month  = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12));
        var days   = RangeSet<DateRange, DateOnly>.From([day]);
        var ndays  = RangeSet<LocalDateRange, LocalDate>.From([nday]);
        var months = RangeSet<YearMonthRange, YearMonth>.From([month]);

        await using var c = new LastDateContext();
        var rows = c.Rows.Where(r => r.Id == id);

        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     // Read through a scalar subquery.
                     ("Day = subquery of @day", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => c.Rows.Where(x => x.Id == r.Id).Select(x => day).First()))),
                     ("Day = subquery of the constant", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => c.Rows.Where(x => x.Id == r.Id).Select(x => EF.Constant(day)).First()))),
                     ("NDay = subquery of @nday", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => c.Rows.Where(x => x.Id == r.Id).Select(x => nday).First()))),
                     ("Month = subquery of @month", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Month, r => c.Rows.Where(x => x.Id == r.Id).Select(x => month).First()))),
                     ("Days = subquery of @days", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => c.Rows.Where(x => x.Id == r.Id).Select(x => days).First()))),
                     ("NDays = subquery of @ndays", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => c.Rows.Where(x => x.Id == r.Id).Select(x => ndays).First()))),
                     ("Months = subquery of @months", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, r => c.Rows.Where(x => x.Id == r.Id).Select(x => months).First()))),
                     // An operand of a set operation or a range operation over the column.
                     ("Days = Days.Union(@day)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(day)))),
                     ("Days = Days.Union(the constant)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(EF.Constant(day))))),
                     ("Days = Days.Union(@days)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(days)))),
                     ("NDays = NDays.Union(@nday)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, r => r.NDays.Union(nday)))),
                     ("Months = Months.Union(@month)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Months, r => r.Months.Union(month)))),
                     ("Day = Day.Merge(@day)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Day.Merge(day))))
                 })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(update, name);
            StringAssert.Contains(refusal.Message, "ends inclusively on the last date", $"{name}: {refusal}");
        }

        await AssertUnchanged(id, before);
    }

    /// <summary>
    /// A range the setter builds in SQL holds no constant to read before the statement runs, so the value is tested
    /// where it is written (#828): an inclusive end on the last day fails the statement (<c>22P02</c>) and the row
    /// stays as it was. An exclusive end on that day, an earlier end and an open end are written and load.
    /// </summary>
    [TestMethod]
    public async Task ARangeBuiltInSql_ThatEndsOnTheLastDate_FailsWhenTheStatementRuns_AndTheRowIsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();
        const int id = 65_702;
        var before = await SeedBuilt(id);
        var last = DateOnly.MaxValue;

        await using var c = new LastDateContext();
        var rows = c.Rows.Where(r => r.Id == id);

        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Day = CreateFinite(lower(Day), @last, inclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Day.LowerBound()!.Value, last, true, true)))),
                     ("Day = Id > 0 ? CreateFinite(lower(Day), @last, inclusive) : Day",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => r.Id > 0 ? DateRange.CreateFinite(r.Day.LowerBound()!.Value, last, true, true) : r.Day))),
                     ("Days = Days.Union(CreateFinite(lower(Day), @last, inclusive))",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(DateRange.CreateFinite(r.Day.LowerBound()!.Value, last, true, true)))))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(update, name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
            // The type as C# writes it, not the generic set's RangeSet`2 (release/10.x).
            StringAssert.Contains(raised.MessageText, name.StartsWith("Days", StringComparison.Ordinal) ? "\"RangeSet<DateRange, DateOnly> cannot" : "\"DateRange cannot", name);
        }

        await AssertUnchanged(id, before);

        // What loads is written: an exclusive end on the last day, an earlier end, an open end.
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Day.LowerBound()!.Value, last, true, false))));
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, r => r.Days.Union(DateRange.CreateFinite(r.Day.LowerBound()!.Value, new DateOnly(2030, 1, 1), true, true)))));
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, r => r.NDay).SetProperty(r => r.Month, r => r.Month).SetProperty(r => r.Months, r => r.Months)));

        await using var read = new LastDateContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(DateRange.CreateFinite(Start, last, true, false), loaded.Day);
        Assert.AreEqual(before.Days.Union(DateRange.CreateFinite(Start, new DateOnly(2030, 1, 1), true, true)), loaded.Days);

        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedEnd(r.Day.LowerBound()!.Value))));
        await using var reread = new LastDateContext();
        Assert.AreEqual(DateRange.CreateUnboundedEnd(Start), (await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Day);
    }

    /// <summary>
    /// The same range built in SQL and written into a JSON document: <c>to_jsonb</c> would render
    /// <c>10000-01-01</c> into it, and the row would never load. The range is tested before it is serialized.
    /// </summary>
    [TestMethod]
    public async Task ARangeBuiltInSql_ThatEndsOnTheLastDate_FailsInsideAJsonColumnToo_AndTheRowIsUnchanged()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();
        const int id = 65_703;
        var day  = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var days = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), true, true)]);
        var last = DateOnly.MaxValue;
        // The lower bound has a fallback: a bound that may be NULL into a required property is refused before this.

        await using (var seed = new LastDateJsonContext())
        {
            await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            seed.Rows.Add(new LastDateJsonRow { Id = id, Day = day, Days = days, Doc = new LastDateDocument { Day = day, Days = days } });
            await seed.SaveChangesAsync();
        }

        await using var c = new LastDateJsonContext();
        var rows = c.Rows.Where(r => r.Id == id);

        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Doc.Day = CreateFinite(lower(Day) ?? @start, @last, inclusive)",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, r => DateRange.CreateFinite((r.Day.LowerBound() ?? Start), last, true, true)))),
                     ("Doc.Day = Id > 0 ? CreateFinite(lower(Day) ?? @start, @last, inclusive) : Day",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, r => r.Id > 0 ? DateRange.CreateFinite((r.Day.LowerBound() ?? Start), last, true, true) : r.Day))),
                     ("Doc.Days = Days.Union(CreateFinite(lower(Day) ?? @start, @last, inclusive))",
                      () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => r.Days.Union(DateRange.CreateFinite((r.Day.LowerBound() ?? Start), last, true, true)))))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(update, name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
        }

        await using (var read = new LastDateJsonContext())
        {
            var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
            Assert.AreEqual(day, loaded.Doc.Day, "the document changed");
            Assert.AreEqual(days, loaded.Doc.Days, "the document changed");
        }

        // An exclusive end on the last day and an earlier end are written into the document and load.
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Day, r => DateRange.CreateFinite((r.Day.LowerBound() ?? Start), last, true, false))));
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Doc.Days, r => r.Days.Union(DateRange.CreateFinite((r.Day.LowerBound() ?? Start), new DateOnly(2030, 1, 1), true, true)))));

        await using var reread = new LastDateJsonContext();
        var written = await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(DateRange.CreateFinite(Start, last, true, false), written.Doc.Day);
        Assert.AreEqual(days.Union(DateRange.CreateFinite(Start, new DateOnly(2030, 1, 1), true, true)), written.Doc.Days);
    }

    /// <summary>
    /// A date range held as text through a value converter is text in SQL: the test of the written value compared
    /// <c>upper(text)</c> with a date, and copying finite data failed with <c>42883</c> (#850). It is written as it
    /// is now, and a range held as a <c>daterange</c> through a converter of its own stays tested.
    /// </summary>
    [TestMethod]
    public async Task ARangeHeldAsText_IsWrittenAsItIs_AndOneHeldAsADateRangeThroughAConverterIsTested()
    {
        ContainerLifecycle.RequireDatabase();
        await ConvertedDateContext.EnsureTable();
        const int id = 65_704;
        var draft = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var drafts = RangeSet<DateRange, DateOnly>.From([draft, DateRange.CreateFinite(new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 3), true, true)]);
        var next = DateRange.CreateFinite(Start.AddDays(10), Start.AddDays(12), true, true);

        await using (var seed = new ConvertedDateContext())
        {
            await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
            seed.Rows.Add(new ConvertedDateRow { Id = id, Draft = draft, Final = DateRange.Empty, Drafts = drafts, Finals = RangeSet<DateRange, DateOnly>.Empty, Other = draft, Kept = DateRange.Empty });
            await seed.SaveChangesAsync();
        }

        await using var c = new ConvertedDateContext();
        var rows = c.Rows.Where(r => r.Id == id);
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Final, r => r.Draft).SetProperty(r => r.Finals, r => r.Drafts).SetProperty(r => r.Kept, r => r.Other)));
        await using (var read = new ConvertedDateContext())
        {
            var written = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
            Assert.AreEqual(draft, written.Final);
            Assert.AreEqual(drafts, written.Finals);
            Assert.AreEqual(draft, written.Kept);
        }

        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Final, r => r.Id == id ? next : r.Draft)));
        await using (var read = new ConvertedDateContext())
            Assert.AreEqual(next, (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id)).Final);

        // Another tool stored a range past the last day: copying it through the daterange converter raises.
#pragma warning disable EF1002 // A literal, never input.
        await c.Database.ExecuteSqlRawAsync($"UPDATE last_date_converted SET \"Other\" = daterange('2026-01-01', '10000-01-02') WHERE \"Id\" = {id}");
#pragma warning restore EF1002
        var raised = await Assert.ThrowsAsync<PostgresException>(() => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Kept, r => r.Other)), "Kept = Other: ran");
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, "cannot reach past the last day");
    }

    public sealed class ConvertedDateRow
    {
        public int Id { get; set; }
        public DateRange Draft { get; set; } = DateRange.Empty;
        public DateRange Final { get; set; } = DateRange.Empty;
        public RangeSet<DateRange, DateOnly> Drafts { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<DateRange, DateOnly> Finals { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public DateRange Other { get; set; } = DateRange.Empty;
        public DateRange Kept { get; set; } = DateRange.Empty;
    }

    private sealed class ConvertedDateContext : DbContext
    {
        public DbSet<ConvertedDateRow> Rows => Set<ConvertedDateRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new ConvertedDateContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_converted (\"Id\" integer PRIMARY KEY, \"Draft\" text NOT NULL, \"Final\" text NOT NULL, "
              + "\"Drafts\" text NOT NULL, \"Finals\" text NOT NULL, \"Other\" daterange NOT NULL, \"Kept\" daterange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<ConvertedDateRow>(row =>
            {
                row.ToTable("last_date_converted");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Draft).HasConversion(v => v.ToString(), v => DateRange.Parse(v, null));
                row.Property(r => r.Final).HasConversion(v => v.ToString(), v => DateRange.Parse(v, null));
                row.Property(r => r.Drafts).HasConversion(v => v.ToString(), v => RangeSet<DateRange, DateOnly>.Parse(v, null));
                row.Property(r => r.Finals).HasConversion(v => v.ToString(), v => RangeSet<DateRange, DateOnly>.Parse(v, null));
                row.Property(r => r.Other).HasConversion(v => v, v => v).HasColumnType("daterange");
                row.Property(r => r.Kept).HasConversion(v => v, v => v).HasColumnType("daterange");
            });
    }

    /// <summary>
    /// A type of the consumer's own that a value converter stores as a <c>daterange</c> is a date range in SQL, so a
    /// value <c>ExecuteUpdate</c> writes into it is tested for the last day as such. The lookup went by the CLR type
    /// only (#867).
    /// </summary>
    [TestMethod]
    public async Task AConsumersTypeStoredAsADateRange_IsTestedWhereExecuteUpdateWritesIt()
    {
        ContainerLifecycle.RequireDatabase();
        await CustomDateContext.EnsureTable();
        const int id = 65_705, other = 65_706;
        var window = new Window(Start, Start.AddDays(6));

        await using (var seed = new CustomDateContext())
        {
            await seed.Rows.Where(r => r.Id == id || r.Id == other).ExecuteDeleteAsync();
            seed.Rows.Add(new CustomDateRow { Id = id, Span = window, Copy = window, Held = new Stay(window.Range) });
            seed.Rows.Add(new CustomDateRow { Id = other, Span = window, Copy = window, Held = new Stay(window.Range) });
            await seed.SaveChangesAsync();
        }

        await using var c = new CustomDateContext();
        var rows = c.Rows.Where(r => r.Id == id);

        // A finite copy is written.
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, r => r.Span)));

        // Another tool stored a range past the last day in the other row: copying it raises.
#pragma warning disable EF1002 // A literal, never input.
        await c.Database.ExecuteSqlRawAsync($"UPDATE last_date_custom SET \"Span\" = daterange('2026-01-01', '10000-01-02') WHERE \"Id\" = {other}");
#pragma warning restore EF1002
        var raised = await Assert.ThrowsAsync<PostgresException>(
            () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, r => c.Rows.Where(o => o.Id == other).Select(o => o.Span).First())),
            "Copy = the other row's Span: ran");
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, "cannot reach past the last day");

        // A parameter or constant of the type that ends on the last day is refused before the statement runs, as a
        // DateRange is: the server's 22P02 also says "last day", so the exception's type is what tells them apart (#910).
        var last = new Window(Start, DateOnly.MaxValue);
        var stay = new Stay(DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true));
        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Copy = @last", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, r => last))),
                     ("Copy = r.Id > 0 ? @last : r.Copy", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, r => r.Id > 0 ? last : r.Copy))),
                     ("Copy = EF.Constant(last)", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, r => EF.Constant(last)))),
                     // A type whose converter hands over a DateRange it holds, as in #873's ExecuteUpdate half.
                     ("Held = @stay", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Held, stay)))
                 })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(update, $"{name}: not refused before the statement ran");
            StringAssert.Contains(refused.Message, "ends inclusively on the last date", name);
        }

        await using var read = new CustomDateContext();
        Assert.AreEqual(window, (await read.Rows.AsNoTracking().Where(r => r.Id == id).Select(r => r.Copy).SingleAsync()), "the row changed");
        Assert.AreEqual(new Stay(window.Range), (await read.Rows.AsNoTracking().Where(r => r.Id == id).Select(r => r.Held).SingleAsync()), "the row changed");
    }

    /// <summary>
    /// The refusal before the statement runs quotes the range as the library writes it, ISO dates under any culture: a
    /// range or range set of the library as it is, and a type of the consumer's own converted to one as that range. The
    /// port of #910 read every value through its mapping's converter, so a plain <c>DateRange</c> was quoted as Npgsql's
    /// range, <c>[01/01/2026,12/31/9999]</c>.
    /// </summary>
    [TestMethod]
    public async Task ARefusalBeforeTheStatementRuns_QuotesTheLibrarysLiteral_UnderEveryCulture()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateContext.EnsureTable();
        await CustomDateContext.EnsureTable();
        const int id = 65_707;
        await using (var seed = new LastDateContext())
        {
            if (!await seed.Rows.AnyAsync(r => r.Id == id))
            {
                seed.Rows.Add(new LastDateRow { Id = id });
                await seed.SaveChangesAsync();
            }
        }

        var day   = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);
        var nday  = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true);
        var days  = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(3), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)]);
        var ndays = RangeSet<LocalDateRange, LocalDate>.From([nday]);
        var last  = new Window(Start, DateOnly.MaxValue);
        var stay  = new Stay(day);

        var original = (System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.CurrentUICulture);
        try
        {
            foreach (var culture in new[] { "de-DE", "en-US", "th-TH", "ar-SA" })
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
                await using var c = new LastDateContext();
                await using var custom = new CustomDateContext();
                var rows = c.Rows.Where(r => r.Id == id);
                var customRows = custom.Rows.Where(r => r.Id == id);
                foreach (var (name, quoted, update) in new (string, string, Func<Task<int>>)[]
                         {
                             ("Day = @day", "[2026-01-01,9999-12-31]", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, day))),
                             ("Day = EF.Constant(day)", "[2026-01-01,9999-12-31]", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Day, r => EF.Constant(day)))),
                             ("NDay = @nday", "[2026-01-01,9999-12-31]", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDay, nday))),
                             ("Days = @days", "[2030-01-01,9999-12-31]", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Days, days))),
                             ("NDays = @ndays", "[2026-01-01,9999-12-31]", () => rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.NDays, ndays))),
                             ("Copy = @last, a Window converted to a DateRange", "[2026-01-01,9999-12-31]", () => customRows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Copy, last))),
                             ("Held = @stay, a Stay converted to the DateRange it holds", "[2026-01-01,9999-12-31]", () => customRows.ExecuteUpdateAsync(u => u.SetProperty(r => r.Held, stay)))
                         })
                {
                    var refused = await Assert.ThrowsAsync<InvalidOperationException>(update, $"{culture}, {name}: not refused before the statement ran");
                    StringAssert.Contains(refused.Message, $"The range {quoted} ends inclusively on the last date", $"{culture}, {name}");
                }
            }
        }
        finally
        {
            (System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.CurrentUICulture) = original;
        }
    }

    public sealed record Window(DateOnly From, DateOnly To)
    {
        public DateRange Range => DateRange.CreateFinite(From, To, true, true);
    }

    public sealed record Stay(DateRange Range);

    public sealed class CustomDateRow
    {
        public int Id { get; set; }
        public Window Span { get; set; } = new(default, default);
        public Window Copy { get; set; } = new(default, default);
        public Stay Held { get; set; } = new(DateRange.Empty);
    }

    private sealed class CustomDateContext : DbContext
    {
        public DbSet<CustomDateRow> Rows => Set<CustomDateRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new CustomDateContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_custom (\"Id\" integer PRIMARY KEY, \"Span\" daterange NOT NULL, \"Copy\" daterange NOT NULL, \"Held\" daterange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<CustomDateRow>(row =>
            {
                row.ToTable("last_date_custom");
                row.Property(r => r.Id).ValueGeneratedNever();
                foreach (var window in new System.Linq.Expressions.Expression<Func<CustomDateRow, Window>>[] { r => r.Span, r => r.Copy })
                    row.Property(window)
                       .HasConversion(
                           v => DateRange.CreateFinite(v.From, v.To, true, true),
                           v => new Window(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End))
                       .HasColumnType("daterange");
                row.Property(r => r.Held).HasConversion(s => s.Range, r => new Stay(r)).HasColumnType("daterange");
            });
    }

    /// <summary>
    /// A setter that copies a date range or range set from one JSON property into another is written by EF Core as the
    /// other document's element. No range reached the test, so one past the last day that another tool stored in a
    /// document was copied, and the row no longer loaded (#880). Every case ends with a row that loads.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAJsonPropertyPastTheLastDay_Fails_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();
        const int id = 65_707, other = 65_708;
        var week  = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var weeks = RangeSet<DateRange, DateOnly>.From([week]);
        var later = DateRange.CreateFinite(Start.AddDays(10), Start.AddDays(12), true, true);

        await using (var seed = new LastDateJsonContext())
        {
            await seed.Rows.Where(r => r.Id == id || r.Id == other).ExecuteDeleteAsync();
            seed.Rows.Add(new LastDateJsonRow { Id = id, Day = week, Days = weeks, Doc = new LastDateDocument { Day = week, Days = weeks } });
            seed.Rows.Add(new LastDateJsonRow { Id = other, Day = week, Days = weeks, Doc = new LastDateDocument { Day = later, Days = RangeSet<DateRange, DateOnly>.From([later]) } });
            await seed.SaveChangesAsync();
        }

        await using var c = new LastDateJsonContext();
        var pairs = c.Rows.Where(r => r.Id == id).Join(c.Rows.Where(o => o.Id == other), r => 1, o => 1, (r, o) => new LastDateJsonPair { R = r, O = o });

        // A copy that loads is written.
        Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day).SetProperty(x => x.R.Doc.Days, x => x.O.Doc.Days)));
        await using (var read = new LastDateJsonContext())
        {
            var written = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
            Assert.AreEqual(later, written.Doc.Day);
            Assert.AreEqual(RangeSet<DateRange, DateOnly>.From([later]), written.Doc.Days);
        }

        // Another tool stored a range past the last day in the other row's document: copying it raises.
        await c.Database.ExecuteSqlAsync(
            $$"""UPDATE last_date_json SET "Doc" = jsonb_set(jsonb_set("Doc", '{Day}', to_jsonb('[2026-01-01,10000-01-01)'::text)), '{Days}', to_jsonb('{[2026-01-01,10000-01-01)}'::text)) WHERE "Id" = {{other}}""");
        foreach (var (name, update) in new (string, Func<Task<int>>)[]
                 {
                     ("Doc.Day = other.Doc.Day", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day))),
                     ("Doc.Days = other.Doc.Days", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Days, x => x.O.Doc.Days)))
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}: ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
        }

        await using var reread = new LastDateJsonContext();
        var row = await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(later, row.Doc.Day, "the row changed");
        Assert.AreEqual(RangeSet<DateRange, DateOnly>.From([later]), row.Doc.Days, "the row changed");
    }

    /// <summary>
    /// A document the library wrote, which loads, is copied byte for byte. The first cut of #880 cast the element's text
    /// to a <c>daterange</c> and refused an inclusive <c>9999-12-31]</c>, which the cast reads as <c>10000-01-01)</c>,
    /// and <c>infinity</c>, and failed every copy of a <c>LocalDateRange</c> from <c>LocalDate.MinIsoValue</c> with
    /// <c>22008</c>: the text is looked at before anything is cast (#876).
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesALoadableJsonPropertyEndingOnTheLastDay_WritesItByteForByte()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();
        const int id = 65_697, other = 65_698; // 65_710 on is RowId(65_700, …) on this line
        var week = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var last = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);

        await using (var seed = new LastDateJsonContext())
        {
            await seed.Rows.Where(r => r.Id == id || r.Id == other).ExecuteDeleteAsync();
            seed.Rows.Add(new LastDateJsonRow { Id = id, Day = week, Doc = new LastDateDocument { Day = week } });
            seed.Rows.Add(new LastDateJsonRow
            {
                Id  = other,
                Day = week,
                Doc = new LastDateDocument
                {
                    Day    = last,
                    Days   = RangeSet<DateRange, DateOnly>.From([last]),
                    Month  = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)),
                    Months = RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12))]),
                    NDay   = LocalDateRange.CreateFinite(LocalDate.MinIsoValue, NodaStart.PlusDays(6), true, true)
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var c = new LastDateJsonContext();
        var pairs = c.Rows.Where(r => r.Id == id).Join(c.Rows.Where(o => o.Id == other), r => 1, o => 1, (r, o) => new LastDateJsonPair { R = r, O = o });
        var differences = new List<string>();

        foreach (var (property, copy) in new (string, Func<Task<int>>)[]
                 {
                     ("Day", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day))),
                     ("Days", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Days, x => x.O.Doc.Days))),
                     ("Month", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Month, x => x.O.Doc.Month))),
                     ("Months", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Months, x => x.O.Doc.Months))),
                     ("NDay", () => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.NDay, x => x.O.Doc.NDay))),
                     ("Day, [2026-01-01,infinity] written by another tool", async () =>
                     {
                         await c.Database.ExecuteSqlAsync($$"""UPDATE last_date_json SET "Doc" = jsonb_set("Doc", '{Day}', '"[2026-01-01,infinity]"') WHERE "Id" = {{other}}""");
                         return await pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day));
                     })
                 })
        {
            var name = property.Split(',')[0];
            try { await copy(); }
            catch (Exception error) { differences.Add($"{property}: {error.GetBaseException().Message.Split('\n')[0]}"); continue; }

            var texts = await c.Database.SqlQuery<string>(
                $"SELECT \"Doc\" ->> {name} AS \"Value\" FROM last_date_json WHERE \"Id\" IN ({id}, {other}) ORDER BY \"Id\"").ToListAsync();
            if (texts[0] != texts[1]) differences.Add($"{property}: copied as {texts[0]} from {texts[1]}");

            await using var read = new LastDateJsonContext();
            try { await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id); }
            catch (Exception error) { differences.Add($"{property}: the row no longer loads: {error.GetBaseException().Message.Split('\n')[0]}"); }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// A setter that copies a whole JSON document holding a date range: EF Core writes the other row's column as it is,
    /// and a range past the last day another tool stored in it was copied into a row that no longer loads (#920). A
    /// document the library wrote, which loads, is copied byte for byte; every case ends with a row that loads.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAWholeJsonDocument_RefusesOnePastTheLastDay_AndCopiesOneThatLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateJsonContext.EnsureTable();
        const int id = 65_695, other = 65_696; // 65_710 on is RowId(65_700, …) on this line
        var week = DateRange.CreateFinite(Start, Start.AddDays(6), true, true);
        var last = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true);

        await using (var seed = new LastDateJsonContext())
        {
            await seed.Rows.Where(r => r.Id == id || r.Id == other).ExecuteDeleteAsync();
            seed.Rows.Add(new LastDateJsonRow { Id = id, Day = week, Doc = new LastDateDocument { Day = week } });
            seed.Rows.Add(new LastDateJsonRow
            {
                Id  = other,
                Day = week,
                Doc = new LastDateDocument
                {
                    Day    = last,
                    Days   = RangeSet<DateRange, DateOnly>.From([last]),
                    Month  = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)),
                    Months = RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12))]),
                    NDay   = LocalDateRange.CreateFinite(LocalDate.MinIsoValue, NodaStart.PlusDays(6), true, true)
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var c = new LastDateJsonContext();
        var pairs = c.Rows.Where(r => r.Id == id).Join(c.Rows.Where(o => o.Id == other), r => 1, o => 1, (r, o) => new LastDateJsonPair { R = r, O = o });

        // The library's own document, which loads, and [x,infinity] another tool wrote, which loads too.
        foreach (var (name, before) in new (string, FormattableString?)[]
                 {
                     ("the library's document", null),
                     ("Day = [2026-01-01,infinity]", $$"""UPDATE last_date_json SET "Doc" = jsonb_set("Doc", '{Day}', '"[2026-01-01,infinity]"') WHERE "Id" = {{other}}""")
                 })
        {
            if (before is not null) await c.Database.ExecuteSqlAsync(before);
            Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc, x => x.O.Doc)), name);
            var docs = await c.Database.SqlQuery<string>($"""SELECT "Doc"::text AS "Value" FROM last_date_json WHERE "Id" IN ({id}, {other}) ORDER BY "Id" """).ToListAsync();
            Assert.AreEqual(docs[1], docs[0], $"{name}: not copied byte for byte");
            await using var read = new LastDateJsonContext();
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        }

        // Another tool stored a range past the last day, or a month range ending at an exclusive infinity.
        foreach (var (name, poison) in new (string, FormattableString)[]
                 {
                     ("Day = [2026-01-01,10000-01-01)", $$"""UPDATE last_date_json SET "Doc" = jsonb_set("Doc", '{Day}', '"[2026-01-01,10000-01-01)"') WHERE "Id" = {{other}}"""),
                     ("Month = [2026-01-01,infinity)", $$"""UPDATE last_date_json SET "Doc" = jsonb_set(jsonb_set("Doc", '{Day}', '"[2026-01-01,2026-01-07]"'), '{Month}', '"[2026-01-01,infinity)"') WHERE "Id" = {{other}}""")
                 })
        {
            await c.Database.ExecuteSqlAsync(poison);
            var raised = await Assert.ThrowsAsync<PostgresException>(() => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc, x => x.O.Doc)), $"{name}: ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
            await using var read = new LastDateJsonContext();
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        }
    }

    public sealed class LastDateJsonPair
    {
        public LastDateJsonRow R { get; set; } = null!;
        public LastDateJsonRow O { get; set; } = null!;
    }

    private static async Task<LastDateRow> SeedBuilt(int id)
    {
        var row = new LastDateRow
        {
            Id     = id,
            Day    = DateRange.CreateFinite(Start, Start.AddDays(6), true, true),
            NDay   = LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true),
            Month  = YearMonthRange.CreateFinite(MonthStart, new YearMonth(2026, 3)),
            Days   = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), true, true)]),
            NDays  = RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(2), true, true)]),
            Months = RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateFinite(MonthStart, new YearMonth(2026, 2))])
        };

        await using var seed = new LastDateContext();
        await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        seed.Rows.Add(row);
        await seed.SaveChangesAsync();
        return row;
    }

    private static async Task AssertUnchanged(int id, LastDateRow before)
    {
        await using var read = new LastDateContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.AreEqual(before.Day, loaded.Day, "the row changed");
        Assert.AreEqual(before.NDay, loaded.NDay, "the row changed");
        Assert.AreEqual(before.Month, loaded.Month, "the row changed");
        Assert.AreEqual(before.Days, loaded.Days, "the row changed");
        Assert.AreEqual(before.NDays, loaded.NDays, "the row changed");
        Assert.AreEqual(before.Months, loaded.Months, "the row changed");
    }

    public sealed class LastDateRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public RangeSet<YearMonthRange, YearMonth> Months { get; set; } = RangeSet<YearMonthRange, YearMonth>.Empty;
    }

    public sealed class LastDateJsonRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public RangeSet<YearMonthRange, YearMonth> Months { get; set; } = RangeSet<YearMonthRange, YearMonth>.Empty;
        public LastDateDocument Doc { get; set; } = new();
    }

    public sealed class LastDateDocument
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public RangeSet<LocalDateRange, LocalDate> NDays { get; set; } = RangeSet<LocalDateRange, LocalDate>.Empty;
        public RangeSet<YearMonthRange, YearMonth> Months { get; set; } = RangeSet<YearMonthRange, YearMonth>.Empty;
    }

    private sealed class LastDateJsonContext : DbContext
    {
        public DbSet<LastDateJsonRow> Rows => Set<LastDateJsonRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new LastDateJsonContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_json (\"Id\" integer PRIMARY KEY, \"Day\" daterange NOT NULL, \"NDay\" daterange NOT NULL, "
              + "\"Month\" daterange NOT NULL, \"Days\" datemultirange NOT NULL, \"NDays\" datemultirange NOT NULL, \"Months\" datemultirange NOT NULL, "
              + "\"Doc\" jsonb NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LastDateJsonRow>(row =>
            {
                row.ToTable("last_date_json");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => doc.ToJson());
            });
    }

    public sealed class LastDateComplexRow
    {
        public int Id { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public LastDateWindow Window { get; set; } = new();
    }

    public sealed class LastDateWindow
    {
        public DateRange Period { get; set; } = DateRange.Empty;
    }

    /// <summary>A complex property mapped to columns of the row, not to JSON.</summary>
    private sealed class LastDateComplexContext : DbContext
    {
        public DbSet<LastDateComplexRow> Rows => Set<LastDateComplexRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new LastDateComplexContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_complex (\"Id\" integer PRIMARY KEY, \"Day\" daterange NOT NULL, \"Window_Period\" daterange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LastDateComplexRow>(row =>
            {
                row.ToTable("last_date_complex");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Window);
            });
    }

    private sealed class LastDateContext : DbContext
    {
        public DbSet<LastDateRow> Rows => Set<LastDateRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the rows run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new LastDateContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date (\"Id\" integer PRIMARY KEY, \"Day\" daterange NOT NULL, \"NDay\" daterange NOT NULL, "
              + "\"Month\" daterange NOT NULL, \"Days\" datemultirange NOT NULL, \"NDays\" datemultirange NOT NULL, \"Months\" datemultirange NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LastDateRow>(row =>
            {
                row.ToTable("last_date");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
