using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// With Npgsql's infinity conversions on (the default), the last day of a value sent is <c>infinity</c>, and a range
/// that ends on it is stored as <c>[x,infinity]</c> and loads. A date the statement computes is not sent: with
/// <c>r.Last</c> = 9999-12-30, <c>DateRange.CreateFinite(r.Start, r.Last.AddDays(1), true, true)</c> is
/// <c>[x,9999-12-31]</c> on the server, which PostgreSQL stores as <c>[x,10000-01-01)</c>, and the row no longer
/// loaded (#939). <c>ExecuteUpdate</c> tests such a range when the statement runs, as it does with the conversions
/// off (<c>LastDateRefusalTests</c> in the InfinityDisabled project), and the statement fails with <c>22P02</c>.
/// </summary>
/// <remarks>
/// <c>LocalDate.PlusDays</c> does not translate, so a <see cref="LocalDateRange"/> reaches the real 9999-12-31 through a
/// date column another writer stored as <c>'9999-12-31'</c> rather than as <c>infinity</c>; the same holds for a
/// <see cref="DateRange"/>. A <see cref="YearMonthRange"/> can't be built in SQL from a column (#934). Everything that
/// loads today is written as before: an end before the last day, an open end, values sent as <c>infinity</c> and a
/// copy of them, and <c>YearMonthSet.ToRangeSet()</c> over 9999-12.
/// </remarks>
[TestClass]
public sealed class LastDateComputedInSqlTests
{
    private static readonly DateOnly  Start     = new(2026, 1, 1);
    private static readonly LocalDate NodaStart = new(2026, 1, 1);

    // The day before the last one, so the statement computes the last day itself (r.Last.AddDays(1)).
    private static readonly DateOnly DayBeforeLast = new(9999, 12, 30);

    // Ids of this class's own table, last_date_computed.
    private const int Refused       = 1;
    private const int Written       = 2;
    private const int CopiedFrom    = 3;
    private const int CopiedInto    = 4;
    private const int StoredByOther = 5;
    private const int PartTarget    = 6;
    private const int PartSource    = 7;
    private const int ConvertedInto = 8;
    private const int ConvertedFrom = 9;

    /// <summary>
    /// A range the statement computes that ends on the last day, or starts after it, fails the statement in a column,
    /// a range set column and a property inside a JSON column, and the row is left as it was and loads.
    /// </summary>
    [TestMethod]
    public async Task ARangeBuiltInSql_PastTheLastDay_FailsWhenTheStatementRuns_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var before = await Seed(Refused);

        // A set whose last range is [infinity,infinity], the value sent for [9999-12-31,9999-12-31]: upper() of the
        // union is infinity, and the range before it still ends past the last day.
        var heldLastDay = DateRangeSet.From([DateRange.CreateFinite(DateOnly.MaxValue, DateOnly.MaxValue, true, true)]);
        await using (var c = new LastDateComputedContext())
            Assert.AreEqual(1, await c.Rows.Where(r => r.Id == Refused).ExecuteUpdateAsync(u => u.SetProperty(r => r.Held, heldLastDay)));
        before.Held = heldLastDay;

        // The real 9999-12-31 in a date column, as a writer other than Npgsql's conversions stores it.
        await using (var c = new LastDateComputedContext())
            await c.Database.ExecuteSqlAsync($"""UPDATE last_date_computed SET "NLast" = '9999-12-31', "Last" = '9999-12-31' WHERE "Id" = {Refused}""");

        await using var context = new LastDateComputedContext();
        var rows = context.Rows.Where(r => r.Id == Refused);
        foreach (var (name, setters) in new (string, Action<UpdateSettersBuilder<LastDateComputedRow>>)[]
                 {
                     ("Day = [Start, Last]", u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Start, r.Last, true, true))),
                     ("Day = [Start, Last - 1 + 1]", u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Start, r.Last.AddDays(-1).AddDays(1), true, true))),
                     ("Day = (Last,)", u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedEnd(r.Last, false))),
                     ("Day = (,Last]", u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedStart(r.Last, true))),
                     ("Days = Days.Union([Start, Last])", u => u.SetProperty(r => r.Days, r => r.Days.Union(DateRange.CreateFinite(r.Start, r.Last, true, true)))),
                     ("Held = Held.Union([Start, Last])", u => u.SetProperty(r => r.Held, r => r.Held.Union(DateRange.CreateFinite(r.Start, r.Last, true, true)))),
                     ("NDay = [NStart, NLast]", u => u.SetProperty(r => r.NDay, r => LocalDateRange.CreateFinite(r.NStart, r.NLast, true, true))),
                     ("NDays = NDays.Union([NStart, NLast])", u => u.SetProperty(r => r.NDays, r => r.NDays.Union(LocalDateRange.CreateFinite(r.NStart, r.NLast, true, true)))),
                     ("Doc.Day = [Start, Last]", u => u.SetProperty(r => r.Doc.Day, r => DateRange.CreateFinite(r.Start, r.Last, true, true))),
                     ("Doc.Days = Days.Union([Start, Last])", u => u.SetProperty(r => r.Doc.Days, r => r.Days.Union(DateRange.CreateFinite(r.Start, r.Last, true, true)))),
                     ("Doc.NDay = [NStart, NLast]", u => u.SetProperty(r => r.Doc.NDay, r => LocalDateRange.CreateFinite(r.NStart, r.NLast, true, true))),
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(() => rows.ExecuteUpdateAsync(setters), name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "cannot reach past the last day", name);
        }

        await using var read = new LastDateComputedContext();
        var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == Refused);
        Assert.AreEqual(DateOnly.MaxValue, loaded.Last, "the real 9999-12-31 loads as the last day");
        AssertRanges(before, loaded, "the row changed");
    }

    /// <summary>
    /// The same statement one day earlier, as the issue wrote it: <c>r.Last.AddDays(1)</c> with <c>r.Last</c> =
    /// 9999-12-30 is the real 9999-12-31. An inclusive end on it fails; an exclusive end on it, an open end that
    /// starts on it and an earlier end are written and load as memory has them.
    /// </summary>
    [TestMethod]
    public async Task ADateComputedOntoTheLastDay_FailsAsAnInclusiveEnd_AndIsWrittenWhereItLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var before = await Seed(Written);

        await using var context = new LastDateComputedContext();
        var rows = context.Rows.Where(r => r.Id == Written);
        foreach (var (name, setters) in new (string, Action<UpdateSettersBuilder<LastDateComputedRow>>)[]
                 {
                     ("Day = [Start, Last + 1]", u => u.SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Start, r.Last.AddDays(1), true, true))),
                     ("Day = (Last + 1,)", u => u.SetProperty(r => r.Day, r => DateRange.CreateUnboundedEnd(r.Last.AddDays(1), false))),
                     ("Doc.Day = [Start, Last + 1]", u => u.SetProperty(r => r.Doc.Day, r => DateRange.CreateFinite(r.Start, r.Last.AddDays(1), true, true))),
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(() => rows.ExecuteUpdateAsync(setters), name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
        }

        await using (var read = new LastDateComputedContext())
            AssertRanges(before, await read.Rows.AsNoTracking().SingleAsync(r => r.Id == Written), "the row changed");

        var last = DateOnly.MaxValue;
        Assert.AreEqual(1, await rows.ExecuteUpdateAsync(u => u
            .SetProperty(r => r.Day, r => DateRange.CreateFinite(r.Start, r.Last.AddDays(1), true, false))
            .SetProperty(r => r.Days, r => r.Days.Union(DateRange.CreateUnboundedEnd(r.Last.AddDays(1), true)))
            .SetProperty(r => r.Doc.Day, r => DateRange.CreateFinite(r.Start, r.Last, true, true))
            .SetProperty(r => r.Doc.Days, r => r.Days.Union(DateRange.CreateFinite(r.Start, r.Last.AddDays(1), true, false)))));

        await using var reread = new LastDateComputedContext();
        var loaded = await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == Written);
        Assert.AreEqual(DateRange.CreateFinite(Start, last, true, false), loaded.Day);
        Assert.AreEqual(before.Days.Union(DateRange.CreateUnboundedEnd(last, true)), loaded.Days);
        Assert.AreEqual(DateRange.CreateFinite(Start, DayBeforeLast, true, true), loaded.Doc.Day);
        Assert.AreEqual(before.Days.Union(DateRange.CreateFinite(Start, last, true, false)), loaded.Doc.Days);
    }

    /// <summary>
    /// What loads today is written as before (#939): the last day sent as <c>infinity</c>, as an inclusive end, an
    /// open end that starts on it and a range set holding it, a union with a column that holds them, a copy of them
    /// into a JSON column and from one JSON document into another, and <c>YearMonthSet.ToRangeSet()</c> over 9999-12.
    /// Each loads equal to memory.
    /// </summary>
    [TestMethod]
    public async Task ValuesSentAsInfinity_AndCopiesOfThem_AreWrittenAsBefore_AndLoad()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var before = await Seed(CopiedFrom);
        await Seed(CopiedInto);

        var last         = DateOnly.MaxValue;
        var toTheLastDay = DateRange.CreateFinite(Start, last, true, true);
        var fromIt       = DateRange.CreateUnboundedEnd(last, true);
        var heldLastDay  = DateRangeSet.From([DateRange.CreateFinite(Start, Start.AddDays(4), true, true), DateRange.CreateFinite(last, last, true, true)]);
        var nodaLast     = LocalDateRange.CreateFinite(NodaStart, LocalDate.MaxIsoValue, true, true);
        var months       = YearMonthSet.From([new YearMonth(2026, 5), new YearMonth(9999, 12)]);

        await using var context = new LastDateComputedContext();
        var source = context.Rows.Where(r => r.Id == CopiedFrom);
        Assert.AreEqual(1, await source.ExecuteUpdateAsync(u => u
            .SetProperty(r => r.Day, toTheLastDay)
            .SetProperty(r => r.Held, heldLastDay)
            .SetProperty(r => r.NDay, nodaLast)
            .SetProperty(r => r.MonthSet, months)
            .SetProperty(r => r.Doc.Day, r => r.Id > 0 ? fromIt : r.Day)
            .SetProperty(r => r.Doc.Days, r => r.Held.Union(toTheLastDay))
            .SetProperty(r => r.Doc.NDay, nodaLast)));
        Assert.AreEqual(1, await source.ExecuteUpdateAsync(u => u
            .SetProperty(r => r.Days, r => r.Held.Union(DateRange.CreateFinite(r.Start, last, true, true)))
            .SetProperty(r => r.NDays, r => r.NDays.Union(r.NDay))
            .SetProperty(r => r.Months, r => r.MonthSet.ToRangeSet())));

        var pairs = context.Rows.Where(r => r.Id == CopiedInto)
                           .Join(context.Rows.Where(o => o.Id == CopiedFrom), r => 1, o => 1, (r, o) => new LastDateComputedPair { R = r, O = o });
        Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(u => u
            .SetProperty(x => x.R.Day, x => x.O.Day)
            .SetProperty(x => x.R.Days, x => x.O.Days.Union(x.O.Held))
            .SetProperty(x => x.R.Held, x => x.O.Held)
            .SetProperty(x => x.R.Doc, x => x.O.Doc)));

        var allOfThem = heldLastDay.Union(toTheLastDay);
        await using var read = new LastDateComputedContext();
        foreach (var id in new[] { CopiedFrom, CopiedInto })
        {
            var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == id);
            Assert.AreEqual(toTheLastDay, loaded.Day, $"{id}: Day");
            Assert.AreEqual(heldLastDay, loaded.Held, $"{id}: Held");
            Assert.AreEqual(allOfThem, loaded.Days, $"{id}: Days");
            Assert.AreEqual(fromIt, loaded.Doc.Day, $"{id}: Doc.Day");
            Assert.AreEqual(allOfThem, loaded.Doc.Days, $"{id}: Doc.Days");
            Assert.AreEqual(nodaLast, loaded.Doc.NDay, $"{id}: Doc.NDay");
        }

        var copied = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == CopiedFrom);
        Assert.AreEqual(nodaLast, copied.NDay);
        Assert.AreEqual(before.NDays.Union(nodaLast), copied.NDays);
        Assert.AreEqual(months.ToRangeSet(), copied.Months);
    }

    /// <summary>
    /// A row another writer stored past the last day doesn't load, and copying its JSON document whole into a row that
    /// loads fails rather than spreading it, as with the conversions off (#920).
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAJsonDocumentPastTheLastDay_Fails_AndTheTargetStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var before = await Seed(StoredByOther);
        await Seed(Refused + 100);

        await using var context = new LastDateComputedContext();
        await context.Database.ExecuteSqlAsync(
            $$"""UPDATE last_date_computed SET "Doc" = jsonb_set("Doc", '{Day}', '"[2026-01-01,10000-01-01)"') WHERE "Id" = {{Refused + 100}}""");

        var pairs = context.Rows.Where(r => r.Id == StoredByOther)
                           .Join(context.Rows.Where(o => o.Id == Refused + 100), r => 1, o => 1, (r, o) => new LastDateComputedPair { R = r, O = o });
        var raised = await Assert.ThrowsAsync<PostgresException>(() => pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc, x => x.O.Doc)));
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, "10000-01-01");

        await using var read = new LastDateComputedContext();
        AssertRanges(before, await read.Rows.AsNoTracking().SingleAsync(r => r.Id == StoredByOther), "the row changed");
    }

    /// <summary>
    /// A date range or range set copied from a property of one JSON document into another, <c>R.Doc.Day = O.Doc.Day</c>,
    /// is written as EF Core reads it, so a document another writer stored past the last day spread its unloadable
    /// text into a row that loaded. The copy fails (<c>22P02</c>) and the target still loads; a copy of text that loads,
    /// the last day as <c>infinity</c>, is written byte for byte.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAJsonPropertyPastTheLastDay_Fails_AndTheTargetStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var before = await Seed(PartTarget);
        await Seed(PartSource);

        await using var context = new LastDateComputedContext();
        await context.Database.ExecuteSqlAsync(
            $$"""UPDATE last_date_computed SET "Doc" = jsonb_set(jsonb_set("Doc", '{Day}', '"[2026-01-01,10000-01-01)"'), '{Days}', '"{[2026-01-01,10000-01-01)}"') WHERE "Id" = {{PartSource}}""");

        var pairs = context.Rows.Where(r => r.Id == PartTarget)
                           .Join(context.Rows.Where(o => o.Id == PartSource), r => 1, o => 1, (r, o) => new LastDateComputedPair { R = r, O = o });
        foreach (var (name, setters) in new (string, Action<UpdateSettersBuilder<LastDateComputedPair>>)[]
                 {
                     ("R.Doc.Day = O.Doc.Day", u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day)),
                     ("R.Doc.Days = O.Doc.Days", u => u.SetProperty(x => x.R.Doc.Days, x => x.O.Doc.Days)),
                 })
        {
            var raised = await Assert.ThrowsAsync<PostgresException>(() => pairs.ExecuteUpdateAsync(setters), name);
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "10000-01-01", name);
        }

        await using (var read = new LastDateComputedContext())
            AssertRanges(before, await read.Rows.AsNoTracking().SingleAsync(r => r.Id == PartTarget), "the row changed");

        // Text that loads is copied as it is.
        await context.Database.ExecuteSqlAsync(
            $$"""UPDATE last_date_computed SET "Doc" = jsonb_set(jsonb_set("Doc", '{Day}', '"[2026-01-01,infinity]"'), '{Days}', '"{[2026-01-01,infinity]}"') WHERE "Id" = {{PartSource}}""");
        Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(u => u.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day).SetProperty(x => x.R.Doc.Days, x => x.O.Doc.Days)));

        await using var reread = new LastDateComputedContext();
        var copied = await reread.Database.SqlQuery<string>($"""SELECT concat("Doc" ->> 'Day', ' ', "Doc" ->> 'Days') AS "Value" FROM last_date_computed WHERE "Id" = {PartTarget}""").SingleAsync();
        Assert.AreEqual("[2026-01-01,infinity] {[2026-01-01,infinity]}", copied);
        var loaded = await reread.Rows.AsNoTracking().SingleAsync(r => r.Id == PartTarget);
        Assert.AreEqual(DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true), loaded.Doc.Day);
        Assert.AreEqual(DateRangeSet.From([DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true)]), loaded.Doc.Days);
    }

    /// <summary>
    /// A date range or range set a value converter stores as text of its own, ISO 8601's basic form behind a letter
    /// (<c>R[20260101,99991231]</c>), copied as one property: the document holds the converter's text, which loads, and
    /// no range literal, so the copy runs and writes that text as it is (#1007). The other side is the table, or a
    /// <c>GroupBy</c>, which EF Core 11 reads through two derived tables whose columns carry no model (#1024).
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAJsonPropertyAConverterStoresAsText_Runs_AndCopiesItsTextAsItIs()
    {
        ContainerLifecycle.RequireDatabase();
        await LastDateComputedContext.EnsureTable();
        var source = await Seed(ConvertedFrom, DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true));

        await using var context = new LastDateComputedContext();
        var into   = context.Rows.Where(r => r.Id == ConvertedInto);
        var others = context.Rows.Where(o => o.Id == ConvertedFrom);
        foreach (var (form, pairs) in new (string, IQueryable<LastDateComputedPair>)[]
                 {
                     ("over a join", into.Join(others, r => 1, o => 1, (r, o) => new LastDateComputedPair { R = r, O = o })),
                     ("from a GroupBy", into.Join(others.GroupBy(o => o.Id).Select(g => g.OrderBy(o => o.Id).First()), r => 1, o => 1, (r, o) => new LastDateComputedPair { R = r, O = o }))
                 })
        foreach (var (property, key, setters, held) in new (string, string, Action<UpdateSettersBuilder<LastDateComputedPair>>, Func<LastDateComputedDocument, object>)[]
                 {
                     ("R.Doc.Conv = O.Doc.Conv", "Conv", u => u.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv), doc => doc.Conv),
                     ("R.Doc.ConvDays = O.Doc.ConvDays", "ConvDays", u => u.SetProperty(x => x.R.Doc.ConvDays, x => x.O.Doc.ConvDays), doc => doc.ConvDays),
                 })
        {
            var name = $"{property} {form}";
            await Seed(ConvertedInto);
            Assert.AreEqual(1, await pairs.ExecuteUpdateAsync(setters), name);
            var copied = await context.Database.SqlQuery<string>(
                $"""SELECT string_agg("Doc" ->> {key}, ' ' ORDER BY "Id") AS "Value" FROM last_date_computed WHERE "Id" IN ({ConvertedInto}, {ConvertedFrom})""").SingleAsync();
            var texts = copied.Split(' ');
            Assert.AreEqual(texts[1], texts[0], $"{name}: not copied as it is");

            await using var read = new LastDateComputedContext();
            var loaded = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == ConvertedInto);
            Assert.AreEqual(held(source.Doc), held(loaded.Doc), name);
        }
    }

    private const string RepairSection = "### End date ranges a statement computes before the last day";

    private static readonly (int Id, string Period, string Blocked, string Doc, DateRange Expected, DateRangeSet ExpectedSet)[] StoredRows =
    [
        // Stored by 10.x for [2026-01-01,9999-12-31] built in SQL, and a set whose last range is the last day sent as infinity.
        (11, "[2026-01-01,10000-01-01)", "{[2026-01-01,2026-01-08),[2026-03-01,10000-01-01),[infinity,infinity]}", "[2026-01-01,10000-01-01)",
         DateRange.CreateFinite(new DateOnly(2026, 1, 1), DateOnly.MaxValue, true, true),
         DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), true, true), DateRange.CreateFinite(new DateOnly(2026, 3, 1), DateOnly.MaxValue, true, true)])),
        // Stored for (9999-12-31,), which memory has as empty.
        (12, "[10000-01-01,)", "{[2026-01-01,2026-01-08),[10000-01-01,)}", "[10000-01-01,)",
         DateRange.Empty, DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), true, true)])),
        // What loads today: the last day sent as infinity, an open end, and the library's own inclusive text.
        (13, "[2026-01-01,infinity]", "{[2026-01-01,2026-01-06),[infinity,infinity]}", "[2026-01-01,infinity]",
         DateRange.CreateFinite(new DateOnly(2026, 1, 1), DateOnly.MaxValue, true, true),
         DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 5), true, true), DateRange.CreateFinite(DateOnly.MaxValue, DateOnly.MaxValue, true, true)])),
        (14, "[infinity,)", "{[2026-01-01,)}", "[2026-01-01,9999-12-31]",
         DateRange.CreateUnboundedEnd(DateOnly.MaxValue, true), DateRangeSet.From([DateRange.CreateUnboundedEnd(new DateOnly(2026, 1, 1), true)])),
        // A set that holds the last day as sent, [infinity,infinity], beside a range past the last day that doesn't hold it.
        (15, "[2026-01-01,2026-01-08)", "{[2026-01-01,2026-01-08),[10000-01-01,10000-01-05),[infinity,infinity]}", "[2026-01-01,2026-01-08)",
         DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), true, true),
         DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7), true, true), DateRange.CreateFinite(DateOnly.MaxValue, DateOnly.MaxValue, true, true)])),
    ];

    /// <summary>
    /// The three statements <c>docs/migration.md#end-date-ranges-a-statement-computes-before-the-last-day</c> gives,
    /// read from the page, rewrite exactly the rows stored past the last day, which don't load, into what memory has;
    /// a second run touches nothing, and a row that loads is left as it was, its document byte for byte.
    /// </summary>
    [TestMethod]
    public async Task RowsStoredPastTheLastDay_AreRewrittenByTheGuidesStatements_AndLoadAsMemoryHasThem()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new RepairContext();
        await db.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS bookings_computed; CREATE TABLE bookings_computed (\"Id\" integer PRIMARY KEY, period daterange NOT NULL, blocked datemultirange NOT NULL, doc jsonb NOT NULL)");
        foreach (var row in StoredRows)
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO bookings_computed VALUES ({row.Id}, {row.Period}::daterange, {row.Blocked}::datemultirange, jsonb_build_object('Period', {row.Doc}::text))");

        foreach (var id in new[] { 11, 12, 15 })
            await Assert.ThrowsAsync<Exception>(() => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id), $"{id} loaded before the repair");
        var untouched = await Documents(db);

        var statements = RepairStatements();
        Assert.AreEqual(2, await db.Database.ExecuteSqlRawAsync(Escaped(statements[0])), "period");
        Assert.AreEqual(3, await db.Database.ExecuteSqlRawAsync(Escaped(statements[1])), "blocked");
        Assert.AreEqual(2, await db.Database.ExecuteSqlRawAsync(Escaped(statements[2])), "doc");
        foreach (var statement in statements)
            Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(Escaped(statement)), "a second run");

        await using var read = new RepairContext();
        foreach (var row in StoredRows)
        {
            var loaded = await read.Bookings.AsNoTracking().SingleAsync(b => b.Id == row.Id);
            Assert.AreEqual(row.Expected, loaded.Period, $"{row.Id}: period");
            Assert.AreEqual(row.ExpectedSet, loaded.Blocked, $"{row.Id}: blocked");
            // Row 14's document holds the library's inclusive text for the last day, not the column's open end.
            var document = row.Id == 14 ? DateRange.CreateFinite(new DateOnly(2026, 1, 1), DateOnly.MaxValue, true, true) : row.Expected;
            Assert.AreEqual(document, loaded.Doc.Period, $"{row.Id}: doc");
        }

        var after = await Documents(read);
        Assert.AreEqual(untouched[13], after[13], "a document that loads changed");
        Assert.AreEqual(untouched[14], after[14], "a document that loads changed");

        static async Task<Dictionary<int, string>> Documents(RepairContext db)
            => (await db.Database.SqlQuery<IdText>($"SELECT \"Id\", doc::text AS \"Text\" FROM bookings_computed").ToListAsync()).ToDictionary(r => r.Id, r => r.Text);
    }

    /// <summary>
    /// The JSON statement of the same section writes its text in the session's <c>DateStyle</c> (#1009): the guide says
    /// to run <c>SET DateStyle = 'ISO';</c> first, and on a connection that was in <c>German, DMY</c> that makes the
    /// difference between a document that loads and one that doesn't.
    /// </summary>
    [TestMethod]
    public async Task TheJsonStatement_WritesIsoText_OnlyAfterTheSetTheGuideNames()
    {
        ContainerLifecycle.RequireDatabase();
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "migration.md"));
        var start = guide.IndexOf(RepairSection, StringComparison.Ordinal);
        var section = guide[start..guide.IndexOf("\n### ", start + RepairSection.Length, StringComparison.Ordinal)];
        StringAssert.Contains(section, "`SET DateStyle = 'ISO';`", "The section names the SET.");

        await using var db = new RepairContext();
        await db.Database.ExecuteSqlRawAsync(
            "DROP TABLE IF EXISTS bookings_datestyle; CREATE TABLE bookings_datestyle (\"Id\" integer PRIMARY KEY, period daterange NOT NULL, blocked datemultirange NOT NULL, doc jsonb NOT NULL)");
        var statement = Escaped(RepairStatements()[2].Replace("bookings_computed", "bookings_datestyle"));

        await db.Database.OpenConnectionAsync();
        try
        {
            async Task<string> RunUnder(string set)
            {
                await db.Database.ExecuteSqlRawAsync("DELETE FROM bookings_datestyle");
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO bookings_datestyle VALUES (11, '[2026-01-01,10000-01-01)', '{{}}', jsonb_build_object('Period', '[2026-01-01,10000-01-01)'::text))");
                await db.Database.ExecuteSqlRawAsync("SET DateStyle = 'German, DMY'");
                if (set.Length > 0) await db.Database.ExecuteSqlRawAsync(set);
                Assert.AreEqual(1, await db.Database.ExecuteSqlRawAsync(statement));
                await db.Database.ExecuteSqlRawAsync("SET DateStyle = 'ISO'");
                return (await db.Database.SqlQuery<string>($"SELECT doc ->> 'Period' AS \"Value\" FROM bookings_datestyle").SingleAsync());
            }

            Assert.AreEqual("[01.01.2026,infinity]", await RunUnder(""), "Without the SET the statement writes the session's German text.");
            Assert.AreEqual("[2026-01-01,infinity]", await RunUnder("SET DateStyle = 'ISO';"), "With the SET it writes ISO text, which loads.");
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public sealed record IdText(int Id, string Text);

    /// <summary>The <c>sql</c> blocks of the guide's section, in order: range column, range set column, a range inside a JSON column.</summary>
    private static List<string> RepairStatements()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "migration.md"));
        var start = guide.IndexOf(RepairSection, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"docs/migration.md has no '{RepairSection}'.");
        var end  = guide.IndexOf("\n### ", start + RepairSection.Length, StringComparison.Ordinal);
        var body = guide[start..(end < 0 ? guide.Length : end)];

        var statements = new List<string>();
        for (var open = body.IndexOf("```sql\n", StringComparison.Ordinal); open >= 0; open = body.IndexOf("```sql\n", open + 1, StringComparison.Ordinal))
        {
            var from = open + "```sql\n".Length;
            statements.Add(body[from..body.IndexOf("```", from, StringComparison.Ordinal)].Replace("bookings", "bookings_computed"));
        }

        Assert.HasCount(3, statements, "The section should give a statement for a range column, a range set column and a range inside a JSON column.");
        return statements;
    }

    /// <summary><c>ExecuteSqlRaw</c> reads braces as format items.</summary>
    private static string Escaped(string sql) => sql.Replace("{", "{{").Replace("}", "}}");

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    public sealed class RepairBooking
    {
        public int Id { get; set; }
        public DateRange Period { get; set; } = DateRange.Empty;
        public DateRangeSet Blocked { get; set; } = DateRangeSet.Empty;
        public RepairDocument Doc { get; set; } = new();
    }

    public sealed class RepairDocument
    {
        public DateRange Period { get; set; } = DateRange.Empty;
    }

    private sealed class RepairContext : DbContext
    {
        public DbSet<RepairBooking> Bookings => Set<RepairBooking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<RepairBooking>(booking =>
            {
                booking.ToTable("bookings_computed");
                booking.Property(b => b.Id).ValueGeneratedNever();
                booking.Property(b => b.Period).HasColumnName("period");
                booking.Property(b => b.Blocked).HasColumnName("blocked");
                booking.ComplexProperty(b => b.Doc, doc => doc.ToJson("doc"));
            });
    }

    private static async Task<LastDateComputedRow> Seed(int id, DateRange? converted = null)
    {
        var row = new LastDateComputedRow
        {
            Id = id, Start = Start, Last = DayBeforeLast, NStart = NodaStart, NLast = new LocalDate(9999, 12, 30),
            Day   = DateRange.CreateFinite(Start, Start.AddDays(6), true, true),
            Days  = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), true, true)]),
            NDay  = LocalDateRange.CreateFinite(NodaStart, NodaStart.PlusDays(6), true, true),
            NDays = LocalDateRangeSet.From([LocalDateRange.CreateFinite(new LocalDate(2025, 1, 1), new LocalDate(2025, 1, 3), true, true)]),
        };
        row.Doc = new LastDateComputedDocument { Day = row.Day, Days = row.Days, NDay = row.NDay };
        if (converted is not null)
        {
            row.Doc.Conv     = converted;
            row.Doc.ConvDays = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), true, true), converted]);
        }

        await using var seed = new LastDateComputedContext();
        await seed.Rows.Where(r => r.Id == id).ExecuteDeleteAsync();
        seed.Rows.Add(row);
        await seed.SaveChangesAsync();
        return row;
    }

    private static void AssertRanges(LastDateComputedRow expected, LastDateComputedRow loaded, string message)
    {
        Assert.AreEqual(expected.Day, loaded.Day, message);
        Assert.AreEqual(expected.Days, loaded.Days, message);
        Assert.AreEqual(expected.Held, loaded.Held, message);
        Assert.AreEqual(expected.NDay, loaded.NDay, message);
        Assert.AreEqual(expected.NDays, loaded.NDays, message);
        Assert.AreEqual(expected.Doc.Day, loaded.Doc.Day, message);
        Assert.AreEqual(expected.Doc.Days, loaded.Doc.Days, message);
        Assert.AreEqual(expected.Doc.NDay, loaded.Doc.NDay, message);
    }

    public sealed class LastDateComputedRow
    {
        public int Id { get; set; }
        public DateOnly Start { get; set; }
        public DateOnly Last { get; set; }
        public LocalDate NStart { get; set; }
        public LocalDate NLast { get; set; }
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
        public DateRangeSet Held { get; set; } = DateRangeSet.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;
        public LocalDateRangeSet NDays { get; set; } = LocalDateRangeSet.Empty;
        public YearMonthRangeSet Months { get; set; } = YearMonthRangeSet.Empty;
        public YearMonthSet MonthSet { get; set; } = YearMonthSet.Empty;
        public LastDateComputedDocument Doc { get; set; } = new();
    }

    public sealed class LastDateComputedDocument
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
        public LocalDateRange NDay { get; set; } = LocalDateRange.Empty;

        /// <summary>A date range a value converter stores as text of its own (<see cref="BasicText"/>, #1007).</summary>
        public DateRange Conv { get; set; } = DateRange.Empty;

        /// <summary>A date range set a value converter stores as text of its own (<see cref="BasicText"/>, #1007).</summary>
        public DateRangeSet ConvDays { get; set; } = DateRangeSet.Empty;
    }

    /// <summary>A range's literal in ISO 8601's basic form behind a letter, <c>R[20260101,99991231]</c>: a converter's text of its own.</summary>
    private static string BasicText(string literal) => "R" + literal.Replace("-", "", StringComparison.Ordinal);

    /// <summary>The literal <see cref="BasicText"/> wrote.</summary>
    private static string FromBasicText(string text)
        => System.Text.RegularExpressions.Regex.Replace(text[1..], "([0-9]{4})([0-9]{2})([0-9]{2})", "$1-$2-$3");

    public sealed class LastDateComputedPair
    {
        public LastDateComputedRow R { get; set; } = null!;
        public LastDateComputedRow O { get; set; } = null!;
    }

    private sealed class LastDateComputedContext : DbContext
    {
        public DbSet<LastDateComputedRow> Rows => Set<LastDateComputedRow>();

        // CREATE TABLE IF NOT EXISTS races with itself when the tests run in parallel, so it runs once.
        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new LastDateComputedContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_computed (\"Id\" integer PRIMARY KEY, \"Start\" date NOT NULL, \"Last\" date NOT NULL, "
              + "\"NStart\" date NOT NULL, \"NLast\" date NOT NULL, \"Day\" daterange NOT NULL, \"Days\" datemultirange NOT NULL, "
              + "\"Held\" datemultirange NOT NULL, \"NDay\" daterange NOT NULL, \"NDays\" datemultirange NOT NULL, "
              + "\"Months\" datemultirange NOT NULL, \"MonthSet\" date[] NOT NULL, \"Doc\" jsonb NOT NULL)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<LastDateComputedRow>(row =>
            {
                row.ToTable("last_date_computed");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Conv).HasConversion(v => BasicText(v.ToString()), t => DateRange.Parse(FromBasicText(t), null));
                    doc.Property(d => d.ConvDays).HasConversion(v => BasicText(v.ToString()), t => DateRangeSet.Parse(FromBasicText(t), null));
                });
            });
    }
}
