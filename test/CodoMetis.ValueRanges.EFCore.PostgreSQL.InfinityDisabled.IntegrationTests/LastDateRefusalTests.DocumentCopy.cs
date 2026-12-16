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
//
// EF Core 10 cannot read a complex type stored in a column declared json (No coercion operator is defined between
// types 'JsonTypePlaceholder' and 'MemoryStream'), so the rows are read through a context that leaves JDoc out, and
// JDoc is compared as text. Npgsql's provider reads it from 10.0.4 on.
//
// EF Core 10.0.0 writes a complex property or collection renamed in JSON under its JSON name ("in", "sp") and reads it,
// and copies it in ExecuteUpdate, under its CLR name ("Inner", "Spans"); from 10.0.1 on it uses the JSON name throughout
// (dotnet/efcore#37009). The rows here hold each renamed part under both names, as a document another tool wrote may,
// so every copy loads on either; the sweep at the end poisons one name at a time and holds the guard to the one EF Core
// reads.
public sealed partial class LastDateRefusalTests
{
    // Each test's own rows in last_date_document_copy: the first copies into the third.
    private const int CopiesThatRun        = 100;
    private const int CopiesThatAreRefused = 200;
    private const int CopiesOverwritten    = 300;
    private const int CopiesVersioned      = 400;
    private const int CopiesRenamed        = 500;
    private const int CopiesReach          = 600;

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
                      _ => { }),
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

            await using var read = new DateCopyReadContext();
            check(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3)));
        }

        void Same(DateCopyBody expected, DateCopyBody actual)
        {
            Assert.AreEqual(expected.Day, actual.Day);
            Assert.AreEqual(expected.Days, actual.Days);
            Assert.AreEqual(expected.Month, actual.Month);
            CollectionAssert.AreEqual(expected.Items.Select(i => i.Day).ToList(), actual.Items.Select(i => i.Day).ToList());
            Assert.AreEqual(expected.Inner.Day, actual.Inner.Day);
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
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));
        Func<Task<int>> outerPart = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Outer.Inner, x => x.O.Outer.Inner));
        Func<Task<int>> merged      = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day));
        Func<Task<int>> mergedOuter = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day));
        Func<Task<int>> outerItems  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> two   = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));

        const string past = "[2026-01-01,10000-01-01)";
        foreach (var (name, column, keys, element, type, update) in new (string, string, string[], string, string, Func<Task<int>>)[]
                 {
                     ("Doc, the Day", "Doc", ["Day"], past, "DateRange", whole),
                     ("Doc, the Days", "Doc", ["Days"], "{[2026-01-01,2026-01-03),[2026-02-01,10000-01-01)}", "RangeSet<DateRange, DateOnly>", whole),
                     ("Doc, the Month", "Doc", ["Month"], "[2026-01-01,infinity)", "YearMonthRange", whole),
                     ("Doc, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", whole),
                     ("JDoc (json), the third item", "JDoc", ["Items", "2", "Day"], past, "DateRange", json),
                     ("Doc = other.Outer.Inner, its third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", outer),
                     ("Doc.Items = other.Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", items),
                     ("Doc.Day, then Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", two),
                     ("Doc = other.Doc, then Doc.Day, the base's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", merged),
                     ("Doc = other.Outer.Inner, then Doc.Day, the base's third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", mergedOuter),
                     ("Doc = other.Outer.Inner, then Doc.Items, the copied part's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", outerItems),
                     ("Doc.Items = other.Maybe.Items, a part that may be null, the third item", "Maybe", ["Items", "2", "Day"], past, "DateRange", maybe),
                     ("Outer.Inner = other.Outer.Inner, its third item (a part under a key the root does not have)", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", outerPart)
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
            await using var read = new DateCopyReadContext();
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
        }
    }

    /// <summary>
    /// A whole-document setter merged with a part setter of the same column, <c>jsonb_set(o."Outer" -&gt; 'Inner',
    /// '{Items}', …)</c>: the base's own items never reach the row, so a range past the last day in them is not tested
    /// and the statement runs, as it did in 10.7.0, and the row loads (#979). One elsewhere in the base is refused.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatMergesAWholeDocumentWithAPartSetter_LeavesThePartWrittenOverUntested()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesOverwritten);
        var third = fixture.Third;
        var one   = DateCopySource(1);
        const string past = "[2026-01-01,10000-01-01)";

        foreach (var (name, column, keys, update, items, written) in new (string, string, string[], Func<Task<int>>, List<DateCopyItem>, Func<DateCopyRow, List<DateCopyItem>>)[]
                 {
                     ("Doc = other.Outer.Inner, then Doc.Items = other.Doc.Items", "Outer", ["Inner", "Items", "2", "Day"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), one.Doc.Items, row => row.Doc.Items),
                     ("Doc = other.Doc, then Doc.Items = other.Maybe.Items", "Doc", ["Items", "2", "Day"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), one.Maybe!.Items, row => row.Doc.Items),
                     // A path of two keys, '{Inner,Items}': the part left untested is the one under both, not all of Inner.
                     ("Outer = other.Outer, then Outer.Inner.Items = other.Doc.Items", "Outer", ["Inner", "Items", "2", "Day"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Outer, x => x.O.Outer).SetProperty(x => x.R.Outer.Inner.Items, x => x.O.Doc.Items)), one.Doc.Items, row => row.Outer.Inner.Items)
                 })
        {
            await fixture.Restore();
            await fixture.Poison(column, keys, past);
            Assert.AreEqual(1, await update(), name);

            await using (var read = new DateCopyReadContext())
            {
                var row = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
                CollectionAssert.AreEqual(items.Select(i => i.Day).ToList(), written(row).Select(i => i.Day).ToList(), name);
            }

            // The base's own Day is written, and is refused.
            await fixture.Restore();
            await fixture.Poison(column, [.. keys.TakeWhile(key => key != "Items"), "Day"], past);
            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}, the base's Day: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, $"DateRange cannot reach past the last day or before the first with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {past}", name);
        }
    }

    /// <summary>
    /// A part of a JSON column that may be null, copied on a context that names its server version: Npgsql's provider
    /// writes it with <c>jsonb_set_lax</c> from 10.0.3 on, and with <c>jsonb_set</c> before, and the copy is tested
    /// either way (#979).
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAPartThatMayBeNull_WithTheServerVersionSet_IsTested()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesVersioned);
        await using var versioned = new DateCopyVersionedContext();
        var third = versioned.Rows.Where(r => r.Id == fixture.Id(3)).Join(versioned.Rows.Where(o => o.Id == fixture.Id(1)), r => 1, o => 1, (r, o) => new DateCopyPair { R = r, O = o });
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));
        const string past = "[2026-01-01,10000-01-01)";

        await fixture.Restore();
        Assert.AreEqual(1, await maybe(), "a range that loads");
        await using (var read = new DateCopyReadContext())
            CollectionAssert.AreEqual(DateCopySource(1).Maybe!.Items.Select(i => i.Day).ToList(), (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3))).Doc.Items.Select(i => i.Day).ToList());

        await fixture.Restore();
        await fixture.Poison("Maybe", ["Items", "2", "Day"], past);
        var raised = await Assert.ThrowsAsync<PostgresException>(maybe, "past the last day: the statement ran");
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, $"DateRange cannot reach past the last day or before the first with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {past}");
        await using (var read = new DateCopyReadContext())
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
    }

    /// <summary>
    /// A complex property and a complex collection renamed in JSON, each holding a range past the last day under one of
    /// its two names, copied whole, as a part, merged with a setter of another part, and merged with a setter of that
    /// part (#987). The statement is refused exactly where the row would not load: where the range is under the name
    /// the EF Core under test reads, the CLR name on 10.0.0 and the JSON name from 10.0.1 on. Under the other name it
    /// runs, and the row loads.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesARenamedPart_IsRefusedExactlyUnderTheNameEfCoreReads()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesRenamed);
        Assert.AreEqual(
            RenamedComplexProperties.EfCoreReadsTheJsonName, fixture.ReadsRenamedComplexProperties,
            $"EF Core {RenamedComplexProperties.EfCoreVersion} reads a renamed complex property under the other name than dotnet/efcore#37009 says");
        var third = fixture.Third;
        var cells = new List<string>();
        const string past = "[2026-01-01,10000-01-01)";

        foreach (var (target, clr, json, leaf) in new[] { ("a complex property", "Inner", "in", new[] { "d" }), ("a complex collection", "Spans", "sp", ["0", "Day"]) })
        foreach (var (copy, update) in new (string, Func<Task<int>>)[]
                 {
                     ("whole", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc))),
                     ("part", clr == "Inner"
                         ? () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner))
                         : () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Spans, x => x.O.Doc.Spans))),
                     ("merged with another part", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Day, x => x.O.Doc.Day))),
                     ("merged with this part", clr == "Inner"
                         ? () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner))
                         : () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Spans, x => x.O.Doc.Spans)))
                 })
        foreach (var (under, key) in new[] { ("CLR", clr), ("JSON", json) })
        {
            var name  = $"{target}, a range past the last day under its {under} name, copied {copy}";
            string[] keys = [key, .. leaf];
            var read  = (key == json) == fixture.ReadsRenamedComplexProperties;
            await fixture.Restore();
            await fixture.Poison("Doc", keys, past);
            var before = await fixture.Text(3, "\"Doc\"::text");

            if (read)
            {
                try
                {
                    await update();
                    cells.Add($"{name}: the statement ran");
                    continue;
                }
                catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation)
                {
                    Assert.AreEqual($"malformed range literal: \"DateRange cannot reach past the last day or before the first with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {past}\"", raised.MessageText, name);
                }

                Assert.AreEqual(before, await fixture.Text(3, "\"Doc\"::text"), $"{name}: row 3 changed");

                // The refusal is owed: the range under that name, in row 3, keeps the row from loading.
                await fixture.Poison("Doc", keys, past, 3);
                await using var poisoned = new DateCopyReadContext();
                await Assert.ThrowsAsync<Exception>(() => poisoned.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3)), $"{name}: a row holding it loads, so the refusal is not owed");
            }
            else
            {
                try
                {
                    Assert.AreEqual(1, await update(), name);
                }
                catch (PostgresException raised)
                {
                    cells.Add($"{name}: refused ({raised.SqlState}), where the row would load");
                    continue;
                }

                // A whole copy carries the range along under the name EF Core does not read, and the row loads.
                if (copy != "part")
                    Assert.AreEqual(past, await fixture.Text(3, string.Concat("\"Doc\" #>> '{{", string.Join(",", keys), "}}'")), $"{name}: the range was not copied");
                await using var context = new DateCopyReadContext();
                await context.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
            }
        }

        Assert.AreEqual(0, cells.Count, string.Join(Environment.NewLine, ["", .. cells]));
    }

    /// <summary>
    /// Every setter form a JSON document copy is tested in, with a range past the last day in each part of the source row, under
    /// each state of the rows that may keep a write from reaching row 3 (#992): the statement is refused exactly where
    /// the row it would leave does not load.
    /// </summary>
    /// <remarks>
    /// The reference is the statement itself, run with a finite marker where the range goes, which every guard
    /// passes: the JSON functions do not look at the text, so the statement with the range and no guard leaves
    /// that row with the range where the marker is. The refusal is owed where the marker reached row 3, that row
    /// loads, and it does not load with the range in its place. Where the marker row does not load, the statement
    /// breaks the row whatever the value, and the cell is not asked. On EF Core 10.0.0 a part two keys deep is written
    /// at the parent's CLR name, which a row EF Core 10.0.0 wrote does not have, so nothing reaches the row there.
    /// </remarks>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheWriteReachesTheRow()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesReach);
        var third = fixture.Third;
        const string marker = "[2031-07-17,2031-07-20)";
        const string past   = "[2026-01-01,10000-01-01)";

        var forms = new (string Name, Func<Task<int>> Update)[]
        {
            ("Maybe = other.Maybe", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe))),
            ("Maybe.Items = other.Maybe.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Items, x => x.O.Maybe!.Items))),
            ("Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep))),
            ("Maybe = other.Maybe, then Maybe.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Items, x => x.O.Doc.Items))),
            ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Doc.Inner.Deep)))
        };

        // Where in row 1 the range sits, each renamed part under both its names.
        var places = new (string Name, string Column, string[][] Keys)[]
        {
            ("other.Maybe.Items[2]", "Maybe", [["Items", "2", "Day"]]),
            ("other.Maybe.Day", "Maybe", [["Day"]]),
            ("other.Maybe.Inner.Deep", "Maybe", [["in", "Deep", "Day"], ["Inner", "Deep", "Day"]]),
            ("other.Doc.Items[2]", "Doc", [["Items", "2", "Day"]]),
            ("other.Doc.Inner.Deep", "Doc", [["in", "Deep", "Day"], ["Inner", "Deep", "Day"]])
        };

        // What keeps a write from reaching row 3: row 3 holds the target, row 1 the source and a merged setter's base.
        var states = new (string Name, string Sql)[]
        {
            ("none", ""),
            ("row 3's Maybe NULL", $$"""UPDATE last_date_document_copy SET "Maybe" = NULL WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's Maybe NULL", $$"""UPDATE last_date_document_copy SET "Maybe" = NULL WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 3's Maybe a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = 'null' WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's Maybe a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = 'null' WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's copied parts a JSON null",
             $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"Items": null}' || jsonb_build_object('in', "Maybe" -> 'in' || '{"Deep": null}', 'Inner', "Maybe" -> 'Inner' || '{"Deep": null}'), "Doc" = "Doc" || '{"Items": null}' || jsonb_build_object('in', "Doc" -> 'in' || '{"Deep": null}', 'Inner', "Doc" -> 'Inner' || '{"Deep": null}') WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 3's Maybe without the parent", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'in' - 'Inner' WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's Maybe without the parent", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'in' - 'Inner' WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 3's parent a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": null, "Inner": null}' WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's parent a JSON null", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": null, "Inner": null}' WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 3's parent a string", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": "x", "Inner": "x"}' WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's parent a string", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" || '{"in": "x", "Inner": "x"}' WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 3's Maybe as EF Core wrote it, the parent under its JSON name only", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'Inner' WHERE "Id" = {{fixture.Id(3).ToString(CultureInfo.InvariantCulture)}}"""),
            ("row 1's Maybe as EF Core wrote it, the parent under its JSON name only", $$"""UPDATE last_date_document_copy SET "Maybe" = "Maybe" - 'Inner' WHERE "Id" = {{fixture.Id(1).ToString(CultureInfo.InvariantCulture)}}""")
        };

        var cells = new List<string>();
        var (asked, owed, notAsked) = (0, 0, 0);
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
                await fixture.Sql($"UPDATE last_date_document_copy SET \"Maybe\" = replace(\"Maybe\"::text, '{marker}', '{past}')::jsonb WHERE \"Id\" = {fixture.Id(3).ToString(CultureInfo.InvariantCulture)}");
                breaks = !await Loads();
            }

            // EF Core 10.0.0 writes the part two keys deep under the parent's CLR name, which row 3 lacks here.
            if (form.Name.StartsWith("Maybe.Inner.Deep", StringComparison.Ordinal) && place.Name == "other.Maybe.Inner.Deep" && state.Name.StartsWith("row 3's Maybe as EF Core wrote it", StringComparison.Ordinal))
                Assert.AreEqual(fixture.ReadsRenamedComplexProperties, reached, $"{name}: on EF Core {RenamedComplexProperties.EfCoreVersion} the part should {(fixture.ReadsRenamedComplexProperties ? "" : "not ")}reach the row");

            await Prepare(past);
            var actual = await Outcome(form.Update);
            asked++;
            var expected = reference != "ran" ? "an error" : breaks ? "refused" : "ran";
            if (expected == "refused") owed++;
            var agrees = expected switch
            {
                "an error" => actual != "ran",
                _          => actual == expected
            };
            if (!agrees) cells.Add($"{name}: {actual}, where the row {(expected == "refused" ? "would not load" : expected == "ran" ? "loads" : $"is not written ({reference})")}");

            async Task Prepare(string text)
            {
                await fixture.Restore();
                foreach (var keys in place.Keys) await fixture.Poison(place.Column, keys, text);
                if (state.Sql.Length > 0) await fixture.Sql(state.Sql);
            }
        }

        Assert.IsTrue(owed > 0 && asked - owed > 0, $"the sweep asked {asked} cells, {owed} of them owed a refusal");
        Assert.AreEqual(0, cells.Count, string.Join(Environment.NewLine, [$"{cells.Count} of {asked} cells ({owed} owed a refusal, {notAsked} not asked):", .. cells]));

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
                await using var read = new DateCopyReadContext();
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

            await using (var read = new DateCopyReadContext())
                fixture.ReadsRenamedComplexProperties = (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(1))).Doc.Inner is { } inner && inner.Day == DateCopySource(1).Doc.Inner.Day;

            // Each renamed part under its CLR name too, as another tool may write it: EF Core 10.0.0 reads that one.
            await fixture._context.Database.ExecuteSqlRawAsync(string.Concat(
                """
                UPDATE last_date_document_copy SET
                    "Doc"   = "Doc" || jsonb_build_object('Inner', "Doc" -> 'in', 'Spans', "Doc" -> 'sp'),
                    "JDoc"  = CAST(CAST("JDoc" AS jsonb) || jsonb_build_object('Inner', CAST("JDoc" AS jsonb) -> 'in', 'Spans', CAST("JDoc" AS jsonb) -> 'sp') AS json),
                    "Outer" = jsonb_set("Outer", '{{Inner}}', ("Outer" -> 'Inner') || jsonb_build_object('Inner', "Outer" #> '{{Inner,in}}', 'Spans', "Outer" #> '{{Inner,sp}}')),
                    "Maybe" = "Maybe" || jsonb_build_object('Inner', "Maybe" -> 'in', 'Spans', "Maybe" -> 'sp')
                """,
                " WHERE \"Id\" > ", first.ToString(CultureInfo.InvariantCulture), " AND \"Id\" <= ", (first + 3).ToString(CultureInfo.InvariantCulture)));

            var saved = string.Concat(
                "SELECT format('UPDATE last_date_document_copy SET \"Doc\" = %L, \"JDoc\" = %L, \"Outer\" = %L, \"Maybe\" = %L WHERE \"Id\" = %s', \"Doc\", \"JDoc\", \"Outer\", \"Maybe\", \"Id\") AS \"Value\" ",
                "FROM last_date_document_copy WHERE \"Id\" > ", first.ToString(CultureInfo.InvariantCulture), " AND \"Id\" <= ", (first + 3).ToString(CultureInfo.InvariantCulture));
            fixture._saved = await fixture._context.Database.SqlQueryRaw<string>(saved).ToListAsync();
            return fixture;
        }

        /// <summary>
        /// Whether the EF Core under test reads a complex property renamed in JSON under its JSON name, as 10.0.1 and later
        /// do, measured on a row EF Core wrote, before the CLR names are added.
        /// </summary>
        public bool ReadsRenamedComplexProperties { get; private set; }

        public int Id(int n) => _first + n;

        /// <summary>The third row, which copies from the first.</summary>
        public IQueryable<DateCopyPair> Third
            => _context.Rows.Where(r => r.Id == Id(3)).Join(_context.Rows.Where(o => o.Id == Id(1)), r => 1, o => 1, (r, o) => new DateCopyPair { R = r, O = o });

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await Sql(statement);
        }

        /// <summary>Runs <paramref name="statement"/> as it is written, braces included.</summary>
        public Task<int> Sql(string statement)
            => _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        /// <summary>Another tool writes <paramref name="text"/> at <paramref name="keys"/> of row <paramref name="n"/>'s column.</summary>
        public Task Poison(string column, string[] keys, string text, int n = 1)
        {
            // The column name is one of the model's own; the keys and the text are parameters.
            var statement = string.Concat(
                "UPDATE last_date_document_copy SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, to_jsonb(CAST({1} AS text))) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = ", Id(n).ToString(CultureInfo.InvariantCulture));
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
        Days  = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(n), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)]),
        Month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)),
        Items =
        [
            new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n), true, true) },
            new DateCopyItem { Day = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true) },
            new DateCopyItem { Day = DateRange.CreateUnboundedEnd(Start, true) }
        ],
        Inner = new DateCopyInner { Day = DateRange.CreateFinite(Start.AddDays(-n), DateOnly.MaxValue, true, true), Deep = new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n + 2), true, true) } },
        Spans = [new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n + 1), true, true) }]
    };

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
        public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
        public YearMonthRange Month { get; set; } = YearMonthRange.Empty;
        public List<DateCopyItem> Items { get; set; } = [];
        public DateCopyInner Inner { get; set; } = new();

        /// <summary>A complex collection renamed in JSON.</summary>
        public List<DateCopyItem> Spans { get; set; } = [];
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

    private class DateCopyContext : DbContext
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
            => optionsBuilder.UseNpgsql(
                ContainerLifecycle.ConnectionString!,
                npgsql =>
                {
                    npgsql.UseValueRangesNodaTime();
                    if (this is DateCopyVersionedContext) npgsql.SetPostgresVersion(16, 0);
                });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<DateCopyRow>(row =>
            {
                row.ToTable("last_date_document_copy");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc => { doc.ToJson(); Body(doc); });
                if (this is DateCopyReadContext) row.Ignore(r => r.JDoc);
                else row.ComplexProperty(r => r.JDoc, doc => { doc.ToJson().HasColumnType("json"); Body(doc); });
                row.ComplexProperty(r => r.Outer, outer => { outer.ToJson(); outer.ComplexProperty(o => o.Inner, Body); });
                row.ComplexProperty(r => r.Maybe, maybe => { maybe.ToJson(); Body(maybe); });

                // The nested complex property, its range and a complex collection are renamed in JSON.
                static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<DateCopyBody> body)
                {
                    body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.Day).HasJsonPropertyName("d"); inner.ComplexProperty(i => i.Deep); });
                    body.ComplexCollection(b => b.Spans, spans => spans.HasJsonPropertyName("sp"));
                }
            });
    }

    /// <summary>
    /// The name EF Core reads a complex property renamed in JSON under: its CLR name on EF Core 10.0.0, and its JSON
    /// name from 10.0.1 on (dotnet/efcore#37009), unless the app sets that fix's switch back.
    /// </summary>
    private static class RenamedComplexProperties
    {
        /// <summary>The EF Core Relational version the test host resolved, as <c>major.minor.patch</c>.</summary>
        public static Version EfCoreVersion { get; } = Version.Parse(
            (typeof(Microsoft.EntityFrameworkCore.Query.SqlExpressions.SelectExpression).Assembly
                 .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                 .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion).Split('+', '-')[0]);

        public static bool EfCoreReadsTheJsonName
            => EfCoreVersion >= new Version(10, 0, 1)
            && !(AppContext.TryGetSwitch("Microsoft.EntityFrameworkCore.Issue37009", out var legacy) && legacy);
    }

    /// <summary><see cref="DateCopyContext"/> without JDoc, a type of its own so that EF Core caches its model apart.</summary>
    private sealed class DateCopyReadContext : DateCopyContext;

    /// <summary><see cref="DateCopyContext"/> naming PostgreSQL 16 as its server, on which Npgsql writes <c>jsonb_set_lax</c>.</summary>
    private sealed class DateCopyVersionedContext : DateCopyContext;
}
