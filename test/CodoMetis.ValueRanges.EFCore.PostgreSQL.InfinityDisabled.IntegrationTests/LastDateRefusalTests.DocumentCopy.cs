using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

// An ExecuteUpdate that copies a whole JSON document, or a complex property or collection inside one, tests every date
// range and range set the target's model puts there (#920), wherever it sits and whatever shape EF Core gives the
// copied value: a nested complex property renamed in JSON, an item after valid ones, a part copied through two setters
// of one column, a column declared json, and a whole column filled from a part of another. A document the library
// wrote, which ends inclusively on the last day and loads, is copied byte for byte; one that holds a range past the
// last day fails with 22P02 naming the property's type and quoting that range alone, and the row stays as it was.
public sealed partial class LastDateRefusalTests
{
    // Each test's own rows in last_date_document_copy: the first copies into the third.
    private const int CopiesThatRun        = 100;
    private const int CopiesThatAreRefused = 200;
    private const int CopiesReach          = 600;
    private const int CopiesOfConverted    = 700;

    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPartThatLoads_Runs_AndCopiesItAsItIs()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesThatRun);
        var third = fixture.Third;
        var one   = DateCopySource(1);

        foreach (var (name, update, whole, check) in new (string, Func<Task<int>>, string?, Action<DateCopyRow>)[]
                 {
                     ("Doc = other.Doc", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)), "\"Doc\"",
                      row => Same(one.Doc, row.Doc)),
                     ("JDoc = other.JDoc, a json column", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc)), "\"JDoc\"",
                      row => Same(one.JDoc, row.JDoc)),
                     ("Doc = other.Outer.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner)), "\"Outer\" -> 'Inner'",
                      row => Same(one.Outer.Inner, row.Doc)),
                     ("Doc.Inner = other.Doc.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner)), null,
                      row => Assert.AreEqual(one.Doc.Inner.Day, row.Doc.Inner.Day)),
                     ("Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), null,
                      row => CollectionAssert.AreEqual(one.Doc.Items.Select(i => i.Day).ToList(), row.Doc.Items.Select(i => i.Day).ToList())),
                     ("Doc = other.Doc, then Doc.Day = other.Doc.Day, merged into one jsonb_set", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day)), "\"Doc\"",
                      row => Same(one.Doc, row.Doc)),
                     ("Doc = other.Outer.Inner, then Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), null,
                      row => { Assert.AreEqual(one.Outer.Inner.Inner.Day, row.Doc.Inner.Day); CollectionAssert.AreEqual(one.Doc.Items.Select(i => i.Day).ToList(), row.Doc.Items.Select(i => i.Day).ToList()); }),
                     ("Doc.Items = other.Maybe.Items, a part that may be null", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), null,
                      row => CollectionAssert.AreEqual(one.Maybe!.Items.Select(i => i.Day).ToList(), row.Doc.Items.Select(i => i.Day).ToList()))
                 })
        {
            await fixture.Restore();
            Assert.AreEqual(1, await update(), name);

            if (whole is not null)
                Assert.AreEqual(await fixture.Text(1, whole), await fixture.Text(3, name.StartsWith("JDoc", StringComparison.Ordinal) ? "\"JDoc\"" : "\"Doc\""), $"{name}: not copied byte for byte");

            await using var read = new DateCopyContext();
            check(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3)));
        }

        static void Same(DateCopyBody expected, DateCopyBody actual)
        {
            Assert.AreEqual(expected.Day, actual.Day);
            Assert.AreEqual(expected.Days, actual.Days);
            Assert.AreEqual(expected.Month, actual.Month);
            CollectionAssert.AreEqual(expected.Items.Select(i => i.Day).ToList(), actual.Items.Select(i => i.Day).ToList());
            Assert.AreEqual(expected.Inner.Day, actual.Inner.Day);
        }
    }

    /// <summary>
    /// A date range or range set a value converter stores as text of its own, ISO 8601's basic form behind a letter
    /// (<c>R[20260102,99991231]</c>), copied as one property: the document holds the converter's text, which loads, and
    /// no range literal, so the copy runs and writes that text as it is (#1007). The other side is the table, or a
    /// <c>GroupBy</c>, which EF Core 11 reads through two derived tables whose columns carry no model (#1024).
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesOnePropertyAConverterStoresAsText_Runs_AndCopiesItsTextAsItIs()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesOfConverted);
        var one = DateCopySource(1);

        foreach (var (form, third) in new[] { ("over a join", fixture.Third), ("from a GroupBy", fixture.ThirdFromGroups) })
        foreach (var (property, key, update, check) in new (string, string, Func<Task<int>>, Action<DateCopyRow>)[]
                 {
                     ("Doc.Conv = other.Doc.Conv", "Conv", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv)),
                      row => Assert.AreEqual(one.Doc.Conv, row.Doc.Conv)),
                     ("Doc.ConvDays = other.Doc.ConvDays", "ConvDays", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvDays, x => x.O.Doc.ConvDays)),
                      row => Assert.AreEqual(one.Doc.ConvDays, row.Doc.ConvDays))
                 })
        {
            var name = $"{property} {form}";
            await fixture.Restore();
            Assert.AreEqual(1, await update(), name);

            var text = string.Concat("\"Doc\" ->> '", key, "'");
            Assert.AreEqual(await fixture.Text(1, text), await fixture.Text(3, text), $"{name}: not copied as it is");
            await using var read = new DateCopyContext();
            check(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3)));
        }
    }

    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPartWithOneRangePastTheLastDay_Fails_NamingItsTypeAndQuotingIt()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesThatAreRefused);
        var third = fixture.Third;
        Func<Task<int>> whole = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc));
        Func<Task<int>> json  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc));
        Func<Task<int>> outer = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner));
        Func<Task<int>> items = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> inner = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner));
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));
        Func<Task<int>> merged      = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day));
        Func<Task<int>> mergedOuter = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day));
        Func<Task<int>> outerItems  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> two   = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));

        const string past = "[2026-01-01,10000-01-01)";
        foreach (var (name, column, keys, element, type, update) in new (string, string, string[], string, string, Func<Task<int>>)[]
                 {
                     ("Doc, the Day", "Doc", ["Day"], past, "DateRange", whole),
                     ("Doc, the Days", "Doc", ["Days"], "{[2026-01-01,2026-01-03),[2026-02-01,10000-01-01)}", "DateRangeSet", whole),
                     ("Doc, the Month", "Doc", ["Month"], "[2026-01-01,infinity)", "YearMonthRange", whole),
                     ("Doc, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", whole),
                     ("Doc, the nested in.d", "Doc", ["in", "d"], past, "DateRange", whole),
                     ("JDoc (json), the third item", "JDoc", ["Items", "2", "Day"], past, "DateRange", json),
                     ("Doc = other.Outer.Inner, its third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", outer),
                     ("Doc.Items = other.Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", items),
                     ("Doc.Inner = other.Doc.Inner, its renamed d", "Doc", ["in", "d"], past, "DateRange", inner),
                     ("Doc.Day, then Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", two),
                     ("Doc = other.Doc, then Doc.Day, the base's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", merged),
                     ("Doc = other.Outer.Inner, then Doc.Day, the base's third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", mergedOuter),
                     ("Doc = other.Outer.Inner, then Doc.Items, the copied part's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", outerItems),
                     ("Doc.Items = other.Maybe.Items, a part that may be null, the third item", "Maybe", ["Items", "2", "Day"], past, "DateRange", maybe)
                 })
        {
            await fixture.Restore();
            await fixture.Poison(column, keys, element);
            var before = await fixture.Text(3, "\"Doc\"::text || \"JDoc\"::text");

            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            Assert.AreEqual(
                $"malformed range literal: \"{type} cannot reach past the last day or before the first with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {element}\"",
                raised.MessageText,
                name);

            Assert.AreEqual(before, await fixture.Text(3, "\"Doc\"::text || \"JDoc\"::text"), $"{name}: row 3 changed");
            await using var read = new DateCopyContext();
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
        }
    }

    /// <summary>
    /// Every setter form a JSON document copy is tested in, with a range past the last day in each part of the source
    /// row, under each state of the rows that may keep a write from reaching row 3 (#1002): the statement is refused
    /// exactly where the row it would leave does not load, and where a merged setter's base holds the range in the part
    /// the second setter writes over, which the guard tests as part of the base, whole, as it tests a part setter's value
    /// whole where a later setter writes over a part of it.
    /// </summary>
    /// <remarks>
    /// The reference is the statement itself, run with a finite marker where the range goes, which every guard
    /// passes: the JSON functions do not look at the text, so the statement with the range and no guard leaves that
    /// row with the range where the marker is. The refusal is owed where the marker reached row 3, that row loads, and
    /// it does not load with the range in its place. Where the marker row does not load, the statement breaks the row
    /// whatever the value, and the cell is not asked.
    /// </remarks>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheWriteReachesTheRow()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesReach);
        var third = fixture.Third;
        const string marker = "[2031-07-17,2031-07-20)";
        const string past   = "[2026-01-01,10000-01-01)";
        var one   = fixture.Id(1).ToString(CultureInfo.InvariantCulture);
        var three = fixture.Id(3).ToString(CultureInfo.InvariantCulture);

        var forms = new (string Name, Func<Task<int>> Update)[]
        {
            ("Maybe = other.Maybe", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe))),
            ("Maybe.Items = other.Maybe.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Items, x => x.O.Maybe!.Items))),
            ("Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep))),
            ("Maybe = other.Maybe, then Maybe.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Items, x => x.O.Doc.Items))),
            ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Doc.Inner.Deep))),
            // A chain whose earlier setter writes beside the parent, which the reach test looks past, and one whose
            // earlier setter writes the parent itself, which decides it.
            ("Maybe.Items = other.Maybe.Items, then Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Items, x => x.O.Maybe!.Items).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep))),
            ("Maybe.Inner = other.Doc.Inner, then Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Inner, x => x.O.Doc.Inner).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep)))
        };

        // Where in row 1 the range sits; Inner is renamed "in" in JSON.
        var places = new (string Name, string Column, string[] Keys)[]
        {
            ("other.Maybe.Items[2]", "Maybe", ["Items", "2", "Day"]),
            ("other.Maybe.Day", "Maybe", ["Day"]),
            ("other.Maybe.Inner.Deep", "Maybe", ["in", "Deep", "Day"]),
            ("other.Doc.Items[2]", "Doc", ["Items", "2", "Day"]),
            ("other.Doc.Inner.Deep", "Doc", ["in", "Deep", "Day"])
        };

        // What keeps a write from reaching row 3: row 3 holds the target, row 1 the source and a merged setter's base.
        // EF Core 11 writes a renamed parent under its JSON name, so the 10.x line's state of a row that holds it under
        // the other name only is not here.
        var states = new (string Name, string Sql)[]
        {
            ("none", ""),
            ("row 3's Maybe NULL", $"""UPDATE last_date_document_copy SET "Maybe" = NULL WHERE "Id" = {three}"""),
            ("row 1's Maybe NULL", $"""UPDATE last_date_document_copy SET "Maybe" = NULL WHERE "Id" = {one}"""),
            ("row 3's Maybe a JSON null", $"""UPDATE last_date_document_copy SET "Maybe" = 'null' WHERE "Id" = {three}"""),
            ("row 1's Maybe a JSON null", $"""UPDATE last_date_document_copy SET "Maybe" = 'null' WHERE "Id" = {one}"""),
            ("row 1's copied parts a JSON null",
             $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"Items": null}' || jsonb_build_object('in', "Maybe" -> 'in' || '{"Deep": null}'), "Doc" = "Doc" || '{"Items": null}' || jsonb_build_object('in', "Doc" -> 'in' || '{"Deep": null}') WHERE "Id" = {{one}}"""),
            ("row 3's Maybe without the parent", $"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'in' WHERE "Id" = {three}"""),
            ("row 1's Maybe without the parent", $"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'in' WHERE "Id" = {one}"""),
            ("row 3's parent a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": null}' WHERE "Id" = {{three}}"""),
            ("row 1's parent a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": null}' WHERE "Id" = {{one}}"""),
            ("row 3's parent a string", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": "x"}' WHERE "Id" = {{three}}"""),
            ("row 1's parent a string", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": "x"}' WHERE "Id" = {{one}}""")
        };

        var cells = new List<string>();
        var (asked, owed, wholeBase, notAsked) = (0, 0, 0, 0);
        foreach (var form in forms)
        foreach (var place in places)
        foreach (var state in states)
        {
            var name = $"{form.Name}; past the last day in {place.Name}; {state.Name}";

            // The reference: the marker where the range goes.
            await Prepare(marker);
            var reference = await Outcome(form.Update);
            var reached   = reference == "ran" && await fixture.Text(3, $"strpos(\"Maybe\"::text, '{marker}') > 0") == "true";
            if (reference == "ran" && !await Loads())
            {
                notAsked++;
                continue;
            }

            var breaks = false;
            if (reached)
            {
                await fixture.Sql($"UPDATE last_date_document_copy SET \"Maybe\" = replace(\"Maybe\"::text, '{marker}', '{past}')::jsonb WHERE \"Id\" = {three}");
                breaks = !await Loads();
            }

            await Prepare(past);

            // A merged setter's base is tested whole, the part the second setter writes over included, so the range
            // there is refused wherever the base holds it, although it never reaches the row.
            var overwritten = (form.Name, place.Name) is ("Maybe = other.Maybe, then Maybe.Items = other.Doc.Items", "other.Maybe.Items[2]")
                                                       or ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", "other.Maybe.Inner.Deep");
            var inBase = overwritten && await fixture.Text(1, string.Concat("coalesce(\"Maybe\" #>> '{{", string.Join(",", place.Keys), "}}' = '", past, "', false)")) == "true";

            // A part setter's value is tested whole where it reaches the row, the part a later setter writes over included.
            if (form.Name == "Maybe.Inner = other.Doc.Inner, then Maybe.Inner.Deep = other.Maybe.Inner.Deep" && place.Name == "other.Doc.Inner.Deep")
                inBase = await fixture.Text(3, "coalesce(jsonb_typeof(\"Maybe\"), '') = 'object'") == "true"
                      && await fixture.Text(1, string.Concat("coalesce(\"Doc\" #>> '{{", string.Join(",", place.Keys), "}}' = '", past, "', false)")) == "true";

            var actual = await Outcome(form.Update);
            asked++;
            var expected = reference != "ran" ? "an error" : breaks || inBase ? "refused" : "ran";
            if (breaks) owed++;
            if (inBase) wholeBase++;
            var agrees = expected switch
            {
                "an error" => actual != "ran",
                _          => actual == expected
            };
            if (!agrees)
                cells.Add($"{name}: {actual}, where {(inBase ? "a value tested whole holds it in the part written over" : expected == "refused" ? "the row would not load" : expected == "ran" ? "the row loads" : $"the row is not written ({reference})")}");

            async Task Prepare(string text)
            {
                await fixture.Restore();
                await fixture.Poison(place.Column, place.Keys, text);
                if (state.Sql.Length > 0) await fixture.Sql(state.Sql);
            }
        }

        Console.WriteLine($"Reach sweep: {asked} cells asked, {owed} owed a refusal, {wholeBase} refused as tested whole, {notAsked} not asked");
        Assert.IsTrue(owed > 0 && wholeBase > 0 && asked - owed - wholeBase > 0, $"the sweep asked {asked} cells, {owed} of them owed a refusal, {wholeBase} refused by the base");
        Assert.AreEqual(0, cells.Count, string.Join(Environment.NewLine, [$"{cells.Count} of {asked} cells ({owed} owed a refusal, {wholeBase} refused by the base, {notAsked} not asked):", .. cells]));

        async Task<string> Outcome(Func<Task<int>> update)
        {
            try
            {
                await update();
                return "ran";
            }
            catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation && raised.MessageText.Contains("cannot reach past the last day or before the first with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store", StringComparison.Ordinal))
            {
                return "refused";
            }
            catch (PostgresException raised)
            {
                return $"failed ({raised.SqlState}: {raised.MessageText})";
            }
        }

        async Task<bool> Loads()
        {
            try
            {
                await using var read = new DateCopyContext();
                await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private sealed class DateCopyFixture : IAsyncDisposable
    {
        private readonly int _first;
        private readonly DateCopyContext _context = new();
        private List<string> _saved = [];

        private DateCopyFixture(int first) => _first = first;

        public static async Task<DateCopyFixture> Create(int first)
        {
            ContainerLifecycle.RequireDatabase();
            await DateCopyContext.EnsureTable();
            var fixture = new DateCopyFixture(first);
            await using (var seed = new DateCopyContext())
            {
                await seed.Rows.Where(r => r.Id > first && r.Id <= first + 3).ExecuteDeleteAsync();
                for (var n = 1; n <= 3; n++)
                {
                    var row = DateCopySource(n);
                    row.Id = fixture.Id(n);
                    seed.Rows.Add(row);
                }

                await seed.SaveChangesAsync();
            }

            var saved = string.Concat(
                "SELECT format('UPDATE last_date_document_copy SET \"Doc\" = %L, \"JDoc\" = %L, \"Outer\" = %L, \"Maybe\" = %L WHERE \"Id\" = %s', \"Doc\", \"JDoc\", \"Outer\", \"Maybe\", \"Id\") AS \"Value\" ",
                "FROM last_date_document_copy WHERE \"Id\" > ", first.ToString(CultureInfo.InvariantCulture), " AND \"Id\" <= ", (first + 3).ToString(CultureInfo.InvariantCulture));
            fixture._saved = await fixture._context.Database.SqlQueryRaw<string>(saved).ToListAsync();
            return fixture;
        }

        public int Id(int n) => _first + n;

        /// <summary>The third row, which copies from the first.</summary>
        public IQueryable<DateCopyPair> Third
            => _context.Rows.Where(r => r.Id == Id(3)).Join(_context.Rows.Where(o => o.Id == Id(1)), r => 1, o => 1, (r, o) => new DateCopyPair { R = r, O = o });

        /// <summary>
        /// The third row, copying from the first through a <c>GroupBy</c>, which EF Core 11 reads through two derived
        /// tables (#1024).
        /// </summary>
        public IQueryable<DateCopyPair> ThirdFromGroups
            => _context.Rows.Where(r => r.Id == Id(3))
                       .Join(_context.Rows.Where(o => o.Id == Id(1)).GroupBy(o => o.Id).Select(g => g.OrderBy(o => o.Id).First()), r => 1, o => 1, (r, o) => new DateCopyPair { R = r, O = o });

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await Sql(statement);
        }

        /// <summary>Runs <paramref name="statement"/> as it is written, braces included.</summary>
        public Task<int> Sql(string statement)
            => _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        /// <summary>Another tool writes <paramref name="text"/> at <paramref name="keys"/> of the first row's column.</summary>
        public Task Poison(string column, string[] keys, string text)
        {
            // The column name is one of the model's own; the keys and the text are parameters.
            var statement = string.Concat(
                "UPDATE last_date_document_copy SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, to_jsonb(CAST({1} AS text))) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = ", Id(1).ToString(CultureInfo.InvariantCulture));
            return _context.Database.ExecuteSqlRawAsync(statement, keys, text);
        }

        public Task<string> Text(int n, string expression)
        {
            var query = string.Concat("SELECT (", expression, ")::text AS \"Value\" FROM last_date_document_copy WHERE \"Id\" = ", Id(n).ToString(CultureInfo.InvariantCulture));
            return _context.Database.SqlQueryRaw<string>(query).SingleAsync();
        }

        public ValueTask DisposeAsync() => _context.DisposeAsync();
    }

    /// <summary>A document the library wrote, ending inclusively on the last day where a range may, which loads.</summary>
    private static DateCopyRow DateCopySource(int n) => new()
    {
        Doc   = DateCopyDocument(n),
        JDoc  = DateCopyDocument(n),
        Outer = new DateCopyOuter { Inner = DateCopyDocument(n + 10) },
        Maybe = DateCopyDocument(n + 20)
    };

    private static DateCopyBody DateCopyDocument(int n) => new()
    {
        Day   = DateRange.CreateFinite(Start.AddDays(n), DateOnly.MaxValue, true, true),
        Days  = DateRangeSet.From([DateRange.CreateFinite(Start, Start.AddDays(n), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)]),
        Month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)),
        Items =
        [
            new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n), true, true) },
            new DateCopyItem { Day = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true) },
            new DateCopyItem { Day = DateRange.CreateUnboundedEnd(Start, true) }
        ],
        Inner = new DateCopyInner { Day = DateRange.CreateFinite(Start.AddDays(-n), DateOnly.MaxValue, true, true), Deep = new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n + 2), true, true) } },
        Conv  = DateRange.CreateFinite(Start.AddDays(n), DateOnly.MaxValue, true, true),
        ConvDays = DateRangeSet.From([DateRange.CreateFinite(Start, Start.AddDays(n), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)])
    };

    /// <summary>A range's literal in ISO 8601's basic form behind a letter, <c>R[20260102,99991231]</c>: a converter's text of its own.</summary>
    private static string BasicText(string literal) => "R" + literal.Replace("-", "", StringComparison.Ordinal);

    /// <summary>The literal <see cref="BasicText"/> wrote.</summary>
    private static string FromBasicText(string text)
        => System.Text.RegularExpressions.Regex.Replace(text[1..], "([0-9]{4})([0-9]{2})([0-9]{2})", "$1-$2-$3");

    public sealed class DateCopyRow
    {
        public int Id { get; set; }
        public DateCopyBody Doc { get; set; } = new();
        public DateCopyBody JDoc { get; set; } = new();
        public DateCopyOuter Outer { get; set; } = new();

        /// <summary>A JSON column that may be null: Npgsql writes a part copied from it with <c>jsonb_set_lax</c>.</summary>
        public DateCopyBody? Maybe { get; set; }
    }

    public sealed class DateCopyOuter
    {
        public DateCopyBody Inner { get; set; } = new();
    }

    public sealed class DateCopyBody
    {
        public DateRange Day { get; set; } = DateRange.Empty;
        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public List<DateCopyItem> Items { get; set; } = [];
        public DateCopyInner Inner { get; set; } = new();

        /// <summary>A date range a value converter stores as text of its own (<see cref="BasicText"/>, #1007).</summary>
        public DateRange Conv { get; set; } = DateRange.Empty;

        /// <summary>A date range set a value converter stores as text of its own (<see cref="BasicText"/>, #1007).</summary>
        public DateRangeSet ConvDays { get; set; } = DateRangeSet.Empty;
    }

    public sealed class DateCopyInner
    {
        public DateRange Day { get; set; } = DateRange.Empty;

        /// <summary>A complex property under a renamed one: a part two keys deep, <c>'{in,Deep}'</c>.</summary>
        public DateCopyItem Deep { get; set; } = new();
    }

    public sealed class DateCopyItem
    {
        public DateRange Day { get; set; } = DateRange.Empty;
    }

    public sealed class DateCopyPair
    {
        public DateCopyRow R { get; set; } = null!;
        public DateCopyRow O { get; set; } = null!;
    }

    private sealed class DateCopyContext : DbContext
    {
        public DbSet<DateCopyRow> Rows => Set<DateCopyRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new DateCopyContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS last_date_document_copy (\"Id\" integer PRIMARY KEY, \"Doc\" jsonb NOT NULL, \"JDoc\" json NOT NULL, \"Outer\" jsonb NOT NULL, \"Maybe\" jsonb)");
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<DateCopyRow>(row =>
            {
                row.ToTable("last_date_document_copy");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => { doc.ToJson(); Body(doc); });
                row.ComplexProperty(r => r.JDoc, doc => { doc.ToJson().HasColumnType("json"); Body(doc); });
                row.ComplexProperty(r => r.Outer, outer => { outer.ToJson(); outer.ComplexProperty(o => o.Inner, Body); });
                row.ComplexProperty(r => r.Maybe, maybe => { maybe.ToJson(); Body(maybe); });

                // The nested complex property and its range are renamed in JSON, so a path made from the CLR names misses them.
                static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<DateCopyBody> body)
                {
                    body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.Day).HasJsonPropertyName("d"); inner.ComplexProperty(i => i.Deep); });
                    body.Property(b => b.Conv).HasConversion(v => BasicText(v.ToString()), t => DateRange.Parse(FromBasicText(t), null));
                    body.Property(b => b.ConvDays).HasConversion(v => BasicText(v.ToString()), t => DateRangeSet.Parse(FromBasicText(t), null));
                }
            });
    }
}
