using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

// An ExecuteUpdate that copies a whole JSON document, or a complex property or collection inside one, tests every
// float range, range set and set the target's model puts there (#920), wherever it sits and whatever shape EF Core
// gives the copied value.
//
// Row 3 copies from row 1 over a join. Each case either runs and leaves a row that loads, or fails with 22P02 naming
// the property's type and quoting the one element that holds a NaN or an infinity, and leaves row 3 as it was. The
// cases are the ones a review's seeds left unseen: a Float64Set alone holding the NaN, an item after valid ones, a
// nested complex property renamed in JSON, a part copied through two setters of one column, a column declared json,
// and a whole column filled from a part of another.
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
public sealed partial class FiniteFloatOperandParityTests
{
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAFiniteDocumentOrPart_Runs_AndTheRowLoadsAsTheCopiedOne()
    {
        await using var fixture = await Fixture.Create("float_document_copy_runs");
        var third = fixture.Third;

        var one = CopySource(1);
        foreach (var (name, update, whole, check) in new (string, Func<Task<int>>, string?, Action<CopyRow>)[]
                 {
                     ("Doc = other.Doc", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)), "\"Doc\"",
                      row => Same(one.Doc, row.Doc)),
                     ("JDoc = other.JDoc, a json column", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc)), "\"JDoc\"",
                      _ => { }),
                     ("Doc = other.Outer.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner)), "\"Outer\" -> 'Inner'",
                      row => Same(one.Outer.Inner, row.Doc)),
                     ("Doc.Inner = other.Doc.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner)), null,
                      row => Assert.AreEqual(one.Doc.Inner.R, row.Doc.Inner.R)),
                     ("Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), null,
                      row => CollectionAssert.AreEqual(one.Doc.Items.Select(i => i.Range).ToList(), row.Doc.Items.Select(i => i.Range).ToList())),
                     ("Doc = other.Doc, then Doc.Range = other.Doc.Range, merged into one jsonb_set", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range)), "\"Doc\"",
                      row => Same(one.Doc, row.Doc)),
                     ("Doc = other.Outer.Inner, then Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), null,
                      row => { Assert.AreEqual(one.Outer.Inner.Inner.R, row.Doc.Inner.R); CollectionAssert.AreEqual(one.Doc.Items.Select(i => i.Range).ToList(), row.Doc.Items.Select(i => i.Range).ToList()); }),
                     ("Doc.Items = other.Maybe.Items, a part that may be null", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), null,
                      row => CollectionAssert.AreEqual(one.Maybe!.Items.Select(i => i.Range).ToList(), row.Doc.Items.Select(i => i.Range).ToList())),
                     ("Doc.Range, then Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), null,
                      row => { Assert.AreEqual(one.Doc.Range, row.Doc.Range); Assert.AreEqual(one.Doc.Items[2].Range, row.Doc.Items[2].Range); })
                 })
        {
            await fixture.Restore();
            Assert.AreEqual(1, await update(), name);

            // A whole copy is the other row's text as it is, byte for byte, json included.
            if (whole is not null)
                Assert.AreEqual(await fixture.Text(1, whole), await fixture.Text(3, name.StartsWith("JDoc", StringComparison.Ordinal) ? "\"JDoc\"" : "\"Doc\""), $"{name}: not copied byte for byte");

            await using var read = fixture.Context();
            check(await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3));
        }

        void Same(CopyBody expected, CopyBody actual)
        {
            Assert.AreEqual(expected.Range, actual.Range);
            Assert.AreEqual(expected.Bands, actual.Bands);
            Assert.AreEqual(expected.Set, actual.Set);
            CollectionAssert.AreEqual(expected.Items.Select(i => i.Range).ToList(), actual.Items.Select(i => i.Range).ToList());
            Assert.AreEqual(expected.Inner.R, actual.Inner.R);
            Assert.AreEqual(expected.Note, actual.Note);
            Assert.AreEqual(expected.Small, actual.Small);
            Assert.AreEqual(expected.SmallSet, actual.SmallSet);
            Assert.AreEqual(expected.MaybeRange, actual.MaybeRange);
            Assert.AreEqual(expected.Conv, actual.Conv);
            Assert.AreEqual(expected.ConvBands, actual.ConvBands);
            Assert.AreEqual(expected.ConvSet, actual.ConvSet);
        }
    }

    /// <summary>
    /// One element holds a <c>NaN</c> or an infinity; everything else in the copied document is finite. The message
    /// names that element's type and quotes it alone.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPartWithOneElementNotFinite_Fails_NamingItsTypeAndQuotingIt()
    {
        await using var fixture = await Fixture.Create("float_document_copy_refused");
        var third = fixture.Third;
        Func<Task<int>> whole = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc));
        Func<Task<int>> json  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc));
        Func<Task<int>> outer = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner));
        Func<Task<int>> items = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));
        Func<Task<int>> outerPart = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Outer.Inner, x => x.O.Outer.Inner));
        Func<Task<int>> merged      = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range));
        Func<Task<int>> mergedOuter = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range));
        Func<Task<int>> outerItems  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> two   = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));

        foreach (var (name, column, keys, element, type, update) in new (string, string, string[], string, string, Func<Task<int>>)[]
                 {
                     ("Doc, the Range", "Doc", ["Range"], "[0,NaN]", "Float64Range", whole),
                     ("Doc, the Bands", "Doc", ["Bands"], "{[0,1],[2,Infinity]}", "RangeSet<Float64Range, Double>", whole),
                     ("Doc, the Set alone", "Doc", ["Set"], "{1,NaN}", "Float64Set", whole),
                     ("Doc, the third item", "Doc", ["Items", "2", "Range"], "[-Infinity,0]", "Float64Range", whole),
                     ("JDoc (json), the third item", "JDoc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", json),
                     ("JDoc (json), the Set alone", "JDoc", ["Set"], "{1,Infinity}", "Float64Set", json),
                     ("Doc = other.Outer.Inner, its third item", "Outer", ["Inner", "Items", "2", "Range"], "[0,NaN]", "Float64Range", outer),
                     ("Doc.Items = other.Doc.Items, the third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", items),
                     ("Doc.Range, then Doc.Items, the third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", two),
                     ("Doc = other.Doc, then Doc.Range, the base's third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", merged),
                     ("Doc = other.Outer.Inner, then Doc.Range, the base's third item", "Outer", ["Inner", "Items", "2", "Range"], "[0,NaN]", "Float64Range", mergedOuter),
                     ("Doc = other.Outer.Inner, then Doc.Items, the copied part's third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", outerItems),
                     ("Doc.Items = other.Maybe.Items, a part that may be null, the third item", "Maybe", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", maybe),
                     ("Outer.Inner = other.Outer.Inner, its third item (a part under a key the root does not have)", "Outer", ["Inner", "Items", "2", "Range"], "[0,NaN]", "Float64Range", outerPart)
                 })
        {
            await fixture.Restore();
            await fixture.Poison(column, keys, element);
            var before = await fixture.Text(3, "\"Doc\"::text || \"JDoc\"::text");

            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            Assert.AreEqual(
                $"invalid input syntax for type double precision: \"{type} holds finite numbers only; ExecuteUpdate would store {element}\"",
                raised.MessageText,
                name);

            Assert.AreEqual(before, await fixture.Text(3, "\"Doc\"::text || \"JDoc\"::text"), $"{name}: row 3 changed");
            await using var read = fixture.Context();
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
        }
    }

    /// <summary>
    /// A whole-document setter merged with a part setter of the same column, <c>jsonb_set(o."Outer" -&gt; 'Inner',
    /// '{Items}', …)</c>: the base's own items never reach the row, so a <c>NaN</c> in them is not tested and the
    /// statement runs, as it did in 10.7.0, and the row loads (#979). A <c>NaN</c> elsewhere in the base is refused.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatMergesAWholeDocumentWithAPartSetter_LeavesThePartWrittenOverUntested()
    {
        await using var fixture = await Fixture.Create("float_document_copy_overwritten");
        var third = fixture.Third;
        var one   = CopySource(1);

        foreach (var (name, column, keys, update, items, written) in new (string, string, string[], Func<Task<int>>, List<CopyItem>, Func<CopyRow, List<CopyItem>>)[]
                 {
                     ("Doc = other.Outer.Inner, then Doc.Items = other.Doc.Items", "Outer", ["Inner", "Items", "2", "Range"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), one.Doc.Items, row => row.Doc.Items),
                     ("Doc = other.Doc, then Doc.Items = other.Maybe.Items", "Doc", ["Items", "2", "Range"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), one.Maybe!.Items, row => row.Doc.Items),
                     // A path of two keys, '{Inner,Items}': the part left untested is the one under both, not all of Inner.
                     ("Outer = other.Outer, then Outer.Inner.Items = other.Doc.Items", "Outer", ["Inner", "Items", "2", "Range"],
                      () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Outer, x => x.O.Outer).SetProperty(x => x.R.Outer.Inner.Items, x => x.O.Doc.Items)), one.Doc.Items, row => row.Outer.Inner.Items)
                 })
        {
            await fixture.Restore();
            await fixture.Poison(column, keys, "[0,NaN]");
            Assert.AreEqual(1, await update(), name);

            await using (var read = fixture.Context())
            {
                var row = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
                CollectionAssert.AreEqual(items.Select(i => i.Range).ToList(), written(row).Select(i => i.Range).ToList(), name);
            }

            // The base's own Range is written, and is refused.
            await fixture.Restore();
            await fixture.Poison(column, [.. keys.TakeWhile(key => key != "Items"), "Range"], "[0,NaN]");
            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}, the base's Range: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            StringAssert.Contains(raised.MessageText, "Float64Range holds finite numbers only; ExecuteUpdate would store [0,NaN]", name);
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
        await using var fixture = await Fixture.Create("float_document_copy_versioned");
        await using var versioned = new CopyVersionedContext(fixture.ConnectionString);
        var third = versioned.Rows.Join(versioned.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 3);
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));

        await fixture.Restore();
        Assert.AreEqual(1, await maybe(), "finite");
        await using (var read = fixture.Context())
            CollectionAssert.AreEqual(CopySource(1).Maybe!.Items.Select(i => i.Range).ToList(), (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3)).Doc.Items.Select(i => i.Range).ToList());

        await fixture.Restore();
        await fixture.Poison("Maybe", ["Items", "2", "Range"], "[0,NaN]");
        var raised = await Assert.ThrowsAsync<PostgresException>(maybe, "NaN: the statement ran");
        Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState);
        StringAssert.Contains(raised.MessageText, "Float64Range holds finite numbers only; ExecuteUpdate would store [0,NaN]");
        await using (var read = fixture.Context())
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
    }

    /// <summary>
    /// A complex property and a complex collection renamed in JSON, each holding a <c>NaN</c> under one of its two
    /// names, copied whole, as a part, merged with a setter of another part, and merged with a setter of that part
    /// (#987). The statement is refused exactly where the row would not load: where the <c>NaN</c> is under the name
    /// the EF Core under test reads, the CLR name on 10.0.0 and the JSON name from 10.0.1 on. Under the other name it
    /// runs, and the row loads.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesARenamedPart_IsRefusedExactlyUnderTheNameEfCoreReads()
    {
        await using var fixture = await Fixture.Create("float_document_copy_renamed");
        Assert.AreEqual(
            RenamedComplexProperties.EfCoreReadsTheJsonName, fixture.ReadsRenamedComplexProperties,
            $"EF Core {RenamedComplexProperties.EfCoreVersion} reads a renamed complex property under the other name than dotnet/efcore#37009 says");
        var third = fixture.Third;
        var cells = new List<string>();

        foreach (var (target, clr, json, leaf) in new[] { ("a complex property", "Inner", "in", new[] { "r" }), ("a complex collection", "Spans", "sp", ["0", "Range"]) })
        foreach (var (copy, update) in new (string, Func<Task<int>>)[]
                 {
                     ("whole", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc))),
                     ("part", clr == "Inner"
                         ? () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner))
                         : () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Spans, x => x.O.Doc.Spans))),
                     ("merged with another part", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range))),
                     ("merged with this part", clr == "Inner"
                         ? () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner))
                         : () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Spans, x => x.O.Doc.Spans)))
                 })
        foreach (var (under, key) in new[] { ("CLR", clr), ("JSON", json) })
        {
            var name  = $"{target}, a NaN under its {under} name, copied {copy}";
            string[] keys = [key, .. leaf];
            var read  = (key == json) == fixture.ReadsRenamedComplexProperties;
            await fixture.Restore();
            await fixture.Poison("Doc", keys, "[0,NaN]");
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
                    Assert.AreEqual("invalid input syntax for type double precision: \"Float64Range holds finite numbers only; ExecuteUpdate would store [0,NaN]\"", raised.MessageText, name);
                }

                Assert.AreEqual(before, await fixture.Text(3, "\"Doc\"::text"), $"{name}: row 3 changed");

                // The refusal is owed: the value under that name, in row 3, keeps the row from loading.
                await fixture.Poison("Doc", keys, "[0,NaN]", 3);
                await using var poisoned = fixture.Context();
                await Assert.ThrowsAsync<Exception>(() => poisoned.Rows.AsNoTracking().SingleAsync(r => r.Id == 3), $"{name}: a row holding it loads, so the refusal is not owed");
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

                // A whole copy carries the NaN along under the name EF Core does not read, and the row loads.
                if (copy != "part")
                    Assert.AreEqual("[0,NaN]", await fixture.Text(3, string.Concat("\"Doc\" #>> '{{", string.Join(",", keys), "}}'")), $"{name}: the NaN was not copied");
                await using var context = fixture.Context();
                await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
            }
        }

        Assert.AreEqual(0, cells.Count, string.Join(Environment.NewLine, ["", .. cells]));
    }

    /// <summary>
    /// Every setter form a JSON document copy is tested in, with a <c>NaN</c> in each part of the source row, under
    /// each state of the rows that may keep a write from reaching row 3 (#992): the statement is refused exactly where
    /// the row it would leave does not load.
    /// </summary>
    /// <remarks>
    /// The reference is the statement itself, run with a finite marker where the <c>NaN</c> goes, which every guard
    /// passes: the JSON functions do not look at the text, so the statement with the <c>NaN</c> and no guard leaves
    /// that row with the <c>NaN</c> where the marker is. The refusal is owed where the marker reached row 3, that row
    /// loads, and it does not load with the <c>NaN</c> in its place. Where the marker row does not load, the statement
    /// breaks the row whatever the value, and the cell is not asked. On EF Core 10.0.0 a part two keys deep is written
    /// at the parent's CLR name, which a row EF Core 10.0.0 wrote does not have, so nothing reaches the row there.
    /// </remarks>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheWriteReachesTheRow()
    {
        await using var fixture = await Fixture.Create("float_document_copy_reach");
        var third = fixture.Third;
        const string marker = "[0,424242.5]";
        const string nan    = "[0,NaN]";

        var forms = new (string Name, Func<Task<int>> Update)[]
        {
            ("Maybe = other.Maybe", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe))),
            ("Maybe.Items = other.Maybe.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Items, x => x.O.Maybe!.Items))),
            ("Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep))),
            ("Maybe = other.Maybe, then Maybe.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Items, x => x.O.Doc.Items))),
            ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Doc.Inner.Deep)))
        };

        // Where in row 1 the NaN sits, each renamed part under both its names.
        var places = new (string Name, string Column, string[][] Keys)[]
        {
            ("other.Maybe.Items[2]", "Maybe", [["Items", "2", "Range"]]),
            ("other.Maybe.Range", "Maybe", [["Range"]]),
            ("other.Maybe.Inner.Deep", "Maybe", [["in", "Deep", "Range"], ["Inner", "Deep", "Range"]]),
            ("other.Doc.Items[2]", "Doc", [["Items", "2", "Range"]]),
            ("other.Doc.Inner.Deep", "Doc", [["in", "Deep", "Range"], ["Inner", "Deep", "Range"]])
        };

        // What keeps a write from reaching row 3: row 3 holds the target, row 1 the source and a merged setter's base.
        var states = new (string Name, string Sql)[]
        {
            ("none", ""),
            ("row 3's Maybe NULL", """UPDATE "CopyRows" SET "Maybe" = NULL WHERE "Id" = 3"""),
            ("row 1's Maybe NULL", """UPDATE "CopyRows" SET "Maybe" = NULL WHERE "Id" = 1"""),
            ("row 3's Maybe a JSON null", """UPDATE "CopyRows" SET "Maybe" = 'null' WHERE "Id" = 3"""),
            ("row 1's Maybe a JSON null", """UPDATE "CopyRows" SET "Maybe" = 'null' WHERE "Id" = 1"""),
            ("row 1's copied parts a JSON null",
             """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"Items": null}' || jsonb_build_object('in', "Maybe" -> 'in' || '{"Deep": null}', 'Inner', "Maybe" -> 'Inner' || '{"Deep": null}'), "Doc" = "Doc" || '{"Items": null}' || jsonb_build_object('in', "Doc" -> 'in' || '{"Deep": null}', 'Inner', "Doc" -> 'Inner' || '{"Deep": null}') WHERE "Id" = 1"""),
            ("row 3's Maybe without the parent", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'in' - 'Inner' WHERE "Id" = 3"""),
            ("row 1's Maybe without the parent", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'in' - 'Inner' WHERE "Id" = 1"""),
            ("row 3's parent a JSON null", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": null, "Inner": null}' WHERE "Id" = 3"""),
            ("row 1's parent a JSON null", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": null, "Inner": null}' WHERE "Id" = 1"""),
            ("row 3's parent a string", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": "x", "Inner": "x"}' WHERE "Id" = 3"""),
            ("row 1's parent a string", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": "x", "Inner": "x"}' WHERE "Id" = 1"""),
            ("row 3's Maybe as EF Core wrote it, the parent under its JSON name only", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'Inner' WHERE "Id" = 3"""),
            ("row 1's Maybe as EF Core wrote it, the parent under its JSON name only", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'Inner' WHERE "Id" = 1""")
        };

        var cells = new List<string>();
        var (asked, owed, notAsked) = (0, 0, 0);
        foreach (var form in forms)
        foreach (var place in places)
        foreach (var state in states)
        {
            var name = $"{form.Name}; NaN in {place.Name}; {state.Name}";

            // The reference: the marker where the NaN goes.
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
                await fixture.Sql($"UPDATE \"CopyRows\" SET \"Maybe\" = replace(\"Maybe\"::text, '{marker}', '{nan}')::jsonb WHERE \"Id\" = 3");
                breaks = !await Loads();
            }

            // EF Core 10.0.0 writes the part two keys deep under the parent's CLR name, which row 3 lacks here.
            if (form.Name.StartsWith("Maybe.Inner.Deep", StringComparison.Ordinal) && place.Name == "other.Maybe.Inner.Deep" && state.Name.StartsWith("row 3's Maybe as EF Core wrote it", StringComparison.Ordinal))
                Assert.AreEqual(fixture.ReadsRenamedComplexProperties, reached, $"{name}: on EF Core {RenamedComplexProperties.EfCoreVersion} the part should {(fixture.ReadsRenamedComplexProperties ? "" : "not ")}reach the row");

            await Prepare(nan);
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
            catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation && raised.MessageText.Contains("holds finite numbers only; ExecuteUpdate would store", StringComparison.Ordinal))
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
                await using var read = fixture.Context();
                await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// The family of #972: every float text another tool can store in a JSON document × where it sits × how a setter
    /// copies it. The reference is the source row: a copy is refused exactly where a fresh read of row 1 fails, and runs
    /// where it loads, leaving row 3 holding what row 1 loads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The texts are those <c>float8in</c> and <c>float4in</c> refuse (overflow, underflow to zero, a word) and those
    /// they read and the library does not (<c>NaN</c>, the infinities, C's hexadecimal form), beside texts both read
    /// (a subnormal, a number above <c>real</c>'s range in a <c>double</c>), measured on PostgreSQL 16, and elements that
    /// are no string at all. A number family other than the floats is not tested by these guards, so it is not in the
    /// grid.
    /// </para>
    /// <para>
    /// EF Core 10 cannot read the complex type of the column declared <c>json</c> (see the top of this file), so for
    /// <c>JDoc</c> the reference is the same element in <c>Doc</c>, which has the same model, and a copy that ran is held to
    /// row 1's text, byte for byte. The renamed complex property is poisoned under each of its two names: the fresh read
    /// says which one the EF Core under test reads (the CLR name on 10.0.0, the JSON name from 10.0.1 on), and the grid
    /// fails if a non-finite value under that name loads, or one under the other name does not.
    /// </para>
    /// </remarks>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheSourceDoesNotLoad()
    {
        await using var fixture = await Fixture.Create("float_document_copy_grid");
        Assert.AreEqual(
            RenamedComplexProperties.EfCoreReadsTheJsonName, fixture.ReadsRenamedComplexProperties,
            $"EF Core {RenamedComplexProperties.EfCoreVersion} reads a renamed complex property under the other name than dotnet/efcore#37009 says");
        var third = fixture.Third;
        var (readName, unreadName) = fixture.ReadsRenamedComplexProperties ? ("in", "Inner") : ("Inner", "in");

        string[] doubles = ["NaN", "Infinity", "-Infinity", "1E+400", "-1E+400", "1e-400", "0x1p4", "abc", "5e-324", "1e+39"];
        string[] singles = ["NaN", "Infinity", "1e39", "-1e39", "1e-46", "0x10", "abc", "1e-45", "3.4e+38"];

        // Elements that are not text in the template: a string the library refuses whatever its numbers (a NULL or a second
        // dimension in a set), and JSON that is no string at all, which only a nullable property may hold as null.
        string[] notAString   = ["null", "[0, 1]", "5", "{}"];
        string[] setForms     = ["\"{1,NULL}\"", "\"{1,null}\"", "\"{{1,2}}\"", "null", "[1, 2]"];
        const string bands    = "RangeSet<Float64Range, Double>";

        var placements = new (string Name, string[] Keys, string Template, string Type, string[] Texts, (string, Func<Task<int>>, Func<CopyRow, object?>)[] Parts, string[] Raw)[]
        {
            ("a Float64Range bound", ["Range"], "[0,{0}]", "Float64Range", doubles,
             [("Doc.Range = other.Doc.Range", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range)), r => r.Doc.Range)], notAString),
            ("a RangeSet<Float64Range, double> member", ["Bands"], "{{[0,1],[2,{0}]}}", bands, doubles,
             [("Doc.Bands = other.Doc.Bands", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Bands, x => x.O.Doc.Bands)), r => r.Doc.Bands)], ["null", "[1, 2]"]),
            ("a Float64Set element", ["Set"], "{{1,{0}}}", "Float64Set", doubles,
             [("Doc.Set = other.Doc.Set", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Set, x => x.O.Doc.Set)), r => r.Doc.Set)], setForms),
            ($"a nested, renamed Float64Range under the name EF Core reads, '{readName}'", [readName, "r"], "[0,{0}]", "Float64Range", doubles,
             [("Doc.Inner = other.Doc.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner)), r => r.Doc.Inner),
              ("Doc.Inner.R = other.Doc.Inner.R", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner.R, x => x.O.Doc.Inner.R)), r => r.Doc.Inner.R)], ["null"]),
            ($"a nested, renamed Float64Range under the name EF Core does not read, '{unreadName}'", [unreadName, "r"], "[0,{0}]", "Float64Range", ["NaN", "1E+400", "0x1p4"],
             [("Doc.Inner = other.Doc.Inner", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner)), r => r.Doc.Inner),
              ("Doc.Inner.R = other.Doc.Inner.R", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner.R, x => x.O.Doc.Inner.R)), r => r.Doc.Inner.R)], ["null"]),
            ("a collection item's Float64Range", ["Items", "2", "Range"], "[0,{0}]", "Float64Range", doubles,
             [("Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), r => r.Doc.Items)], ["null", "[0, 1]"]),
            ("a Float32Range bound", ["Small"], "[0,{0}]", "Float32Range", singles,
             [("Doc.Small = other.Doc.Small", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Small, x => x.O.Doc.Small)), r => r.Doc.Small)], ["null", "5"]),
            ("a Float32Set element", ["SmallSet"], "{{1,{0}}}", "Float32Set", singles,
             [("Doc.SmallSet = other.Doc.SmallSet", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.SmallSet, x => x.O.Doc.SmallSet)), r => r.Doc.SmallSet)], ["\"{1,NULL}\"", "\"{{1,2}}\""]),
            ("a collection item's Float32Range", ["Items", "2", "Small"], "[0,{0}]", "Float32Range", singles,
             [("Doc.Items = other.Doc.Items", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items)), r => r.Doc.Items)], ["null"]),
            ("a nullable Float64Range", ["MaybeRange"], "[0,{0}]", "Float64Range", ["NaN", "1E+400", "0x1p4", "1"],
             [("Doc.MaybeRange = other.Doc.MaybeRange", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.MaybeRange, x => x.O.Doc.MaybeRange)), r => r.Doc.MaybeRange)],
             ["null", "[0, 1]"])
        };

        var failures = new List<string>();
        var statements = 0;
        foreach (var placement in placements)
        foreach (var (element, json) in placement.Texts
                     .Select(text => string.Format(System.Globalization.CultureInfo.InvariantCulture, placement.Template, text))
                     .Select(text => (text, System.Text.Json.JsonSerializer.Serialize(text)))
                     .Concat(placement.Raw.Select(raw => (raw.StartsWith('"') ? System.Text.Json.JsonSerializer.Deserialize<string>(raw)! : raw, raw))))
        {
            // Each form: the column another tool writes into, the keys there, the copy, and what it copies from row 1 into row 3.
            var forms = new List<(string Name, string Column, string[] Keys, Func<Task<int>> Update, Func<CopyRow, object?> From, Func<CopyRow, object?> Into)>
            {
                ("Doc = other.Doc", "Doc", placement.Keys, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc)), r => r.Doc, r => r.Doc),
                ("JDoc = other.JDoc (json)", "JDoc", placement.Keys, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc)), r => r.Doc, r => r.Doc),
                ("Doc = other.Outer.Inner", "Outer", ["Inner", .. placement.Keys], () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner)), r => r.Outer.Inner, r => r.Doc),
                ("Doc = other.Doc, then Doc.Range = other.Doc.Range (merged)", "Doc", placement.Keys,
                 () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range)), r => r.Doc, r => r.Doc)
            };
            foreach (var (name, update, part) in placement.Parts)
                forms.Add((name, "Doc", placement.Keys, update, part, part));
            if (placement.Keys[0] == "Items")
                forms.Add(("Doc.Items = other.Maybe.Items", "Maybe", placement.Keys, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), r => r.Maybe!.Items, r => r.Doc.Items));

            foreach (var form in forms)
            {
                statements++;

                // What loads is established by loading it: a fresh read of the source row, with the element in Doc for JDoc.
                await fixture.Restore();
                await fixture.PoisonJson(form.Column == "JDoc" ? "Doc" : form.Column, form.Keys, json);
                CopyRow? source;
                await using (var read = fixture.Context())
                {
                    try { source = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 1); }
                    catch (Exception) { source = null; }
                }

                if (placement.Keys[0] == readName && element == "[0,NaN]" && source is not null)
                    failures.Add($"{placement.Name} | {element}: the source loads, so EF Core does not read the name the grid says it reads");
                if (placement.Keys[0] == unreadName && source is null)
                    failures.Add($"{placement.Name} | {element}: the source does not load, so EF Core reads the name the grid says it does not");

                if (form.Column == "JDoc")
                {
                    await fixture.Restore();
                    await fixture.PoisonJson("JDoc", form.Keys, json);
                }

                var expected = source is null ? "refused" : "ran; row 3 loads as row 1's";
                string outcome;
                try
                {
                    await form.Update();
                    if (form.Column == "JDoc")
                    {
                        // Row 3's json document is row 1's text; it loads where the same element in Doc loads.
                        outcome = await fixture.Text(1, "\"JDoc\"") != await fixture.Text(3, "\"JDoc\"") ? "ran; row 3 holds something else"
                                : source is null ? "ran; row 3 does not load"
                                : "ran; row 3 loads as row 1's";
                    }
                    else
                    {
                        await using var read = fixture.Context();
                        CopyRow? written;
                        try { written = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3); }
                        catch (Exception) { written = null; }
                        outcome = written is null ? "ran; row 3 does not load"
                                : source is not null && Json(form.From(source)) == Json(form.Into(written)) ? "ran; row 3 loads as row 1's"
                                : "ran; row 3 loads something else";
                    }
                }
                catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation
                                                    && raised.MessageText == $"invalid input syntax for type double precision: \"{placement.Type} holds finite numbers only; ExecuteUpdate would store {element}\"")
                {
                    outcome = "refused";
                }
                catch (PostgresException raised)
                {
                    outcome = $"refused otherwise: {raised.SqlState} {raised.MessageText}";
                }
                catch (Exception raised)
                {
                    outcome = $"failed: {raised.GetType().Name} {raised.Message.Split('\n')[0]}";
                }

                if (outcome != expected)
                    failures.Add($"{form.Name} | {placement.Name} | {element} | {outcome} | expected {expected}");
            }
        }

        // A float range, range set and set a value converter stores as its own text: the document holds no float range
        // there, and copying the property alone runs, stores the source's text and loads, as in 10.7.0 (#1005, #1007).
        // Row 3 copies from row 1 through each row source EF Core 10 translates for it: the other side of a join, which
        // EF Core copies as JSON, and a scalar subquery, which it reads as the converter's text. A derived table carries no
        // model on its columns, so the guard follows each to the table column it projects. EF Core 10 translates no
        // ExecuteUpdate whose other side is a Concat or Union of rows, a GroupBy, a LeftJoin or a SelectMany, so a set
        // operation is reached through the property projected in a scalar subquery; Distinct does not run over these rows,
        // whose JDoc is json, which has no equality operator (42883). A Float64Set from a scalar subquery is left out: the
        // value set guard refuses to_jsonb of a value set inside a JSON column by its CLR type, converter or not, as 10.7.0
        // did.
        var rows = fixture.Rows;
        var converted = new (string Form, Func<string, Task<int>> Copy)[]
        {
            ("over a join", key => ConvertedCopy(rows, rows, key)),
            ("through a filtered subquery", key => ConvertedCopy(rows, rows.Where(o => o.Id == 1), key)),
            ("through a subquery of a subquery", key => ConvertedCopy(rows, rows.OrderBy(o => o.Id).Take(5).Where(o => o.Id < 3), key)),
            ("from a scalar subquery", key => ConvertedScalar(rows, rows.Where(o => o.Id == 1), rows.Where(o => o.Id > 3), key)),
            ("from a scalar subquery of a subquery", key => ConvertedScalar(rows, rows.OrderBy(o => o.Id).Take(5).Where(o => o.Id == 1), rows.Where(o => o.Id > 3), key)),
            ("from a Concat of the property, in a scalar subquery", key => ConvertedScalar(rows, rows.Where(o => o.Id == 1), rows.Where(o => o.Id > 3), key, concatenated: true))
        };

        foreach (var (form, copy) in converted)
        foreach (var (key, type) in new[] { ("Conv", "a Float64Range"), ("ConvBands", "a range set"), ("ConvSet", "a Float64Set") })
        {
            if (key == "ConvSet" && form.StartsWith("from a", StringComparison.Ordinal)) continue;
            var name = $"Doc.{key} = other.Doc.{key} {form}, {type} converted to text";
            statements++;
            await fixture.Restore();
            string outcome;
            try
            {
                await copy(key);
                await using var read = fixture.Context();
                var written = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
                outcome = await fixture.Text(1, $"\"Doc\" -> '{key}'") == await fixture.Text(3, $"\"Doc\" -> '{key}'") ? "ran; row 3 loads as row 1's" : "ran; row 3 holds other text";
            }
            catch (Exception raised)
            {
                outcome = $"failed: {raised.GetType().Name} {raised.Message.Split('\n')[0]}";
            }

            if (outcome != "ran; row 3 loads as row 1's")
                failures.Add($"{name} | the source's own text | {outcome} | expected ran; row 3 loads as row 1's");
        }

        // The control: a Float64Range without a converter that holds a NaN is still refused, through every form.
        foreach (var (form, copy) in converted)
        {
            statements++;
            await fixture.Restore();
            await fixture.PoisonJson("Doc", ["Range"], "\"[0,NaN]\"");
            string outcome;
            try
            {
                await copy("Range");
                outcome = "ran";
            }
            catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation
                                                && raised.MessageText.Contains("Float64Range holds finite numbers only; ExecuteUpdate would store", StringComparison.Ordinal))
            {
                outcome = "refused";
            }
            catch (Exception raised)
            {
                outcome = $"failed: {raised.GetType().Name} {raised.Message.Split('\n')[0]}";
            }

            if (outcome != "refused")
                failures.Add($"Doc.Range = other.Doc.Range {form} | [0,NaN] | {outcome} | expected refused");
        }

        Console.WriteLine($"Float document copy grid: {statements} statements, {failures.Count} disagreements");
        Assert.IsEmpty(failures, $"{failures.Count} of {statements} copies:\n{string.Join("\n", failures)}");

        static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);
    }

    /// <summary>
    /// Row 3 copies the converted property <paramref name="key"/> from row 1 among <paramref name="others"/>, over a join;
    /// any other key copies <c>Doc.Range</c>, which has no converter.
    /// </summary>
    private static Task<int> ConvertedCopy(IQueryable<CopyRow> rows, IQueryable<CopyRow> others, string key)
    {
        var third = rows.Join(others, r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 3);
        return key switch
        {
            "Conv"      => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv)),
            "ConvBands" => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvBands, x => x.O.Doc.ConvBands)),
            "ConvSet"   => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvSet, x => x.O.Doc.ConvSet)),
            _           => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range))
        };
    }

    /// <summary>
    /// Row 3 copies the converted property <paramref name="key"/> of the first row of <paramref name="source"/>, read in a
    /// scalar subquery, or of <paramref name="source"/> and then <paramref name="rest"/> projected through a Concat; any
    /// other key copies <c>Doc.Range</c>, which has no converter.
    /// </summary>
    private static Task<int> ConvertedScalar(IQueryable<CopyRow> rows, IQueryable<CopyRow> source, IQueryable<CopyRow> rest, string key, bool concatenated = false)
    {
        var third = rows.Where(r => r.Id == 3);
        return (key, concatenated) switch
        {
            ("Conv", false)      => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Conv, r => source.Select(o => o.Doc.Conv).First() ?? Float64Range.Empty)),
            ("Conv", true)       => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Conv, r => source.Select(o => o.Doc.Conv).Concat(rest.Select(o => o.Doc.Conv)).First() ?? Float64Range.Empty)),
            ("ConvBands", false) => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvBands, r => source.Select(o => o.Doc.ConvBands).First() ?? RangeSet<Float64Range, double>.Empty)),
            ("ConvBands", true)  => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvBands, r => source.Select(o => o.Doc.ConvBands).Concat(rest.Select(o => o.Doc.ConvBands)).First() ?? RangeSet<Float64Range, double>.Empty)),
            ("ConvSet", false)   => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvSet, r => source.Select(o => o.Doc.ConvSet).First() ?? Float64Set.Empty)),
            ("ConvSet", true)    => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvSet, r => source.Select(o => o.Doc.ConvSet).Concat(rest.Select(o => o.Doc.ConvSet)).First() ?? Float64Set.Empty)),
            (_, false)           => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Range, r => source.Select(o => o.Doc.Range).First() ?? Float64Range.Empty)),
            (_, true)            => third.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Range, r => source.Select(o => o.Doc.Range).Concat(rest.Select(o => o.Doc.Range)).First() ?? Float64Range.Empty))
        };
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _connectionString;
        private readonly CopyContext _context;
        private List<string> _saved = [];

        private Fixture(string connectionString)
        {
            _connectionString = connectionString;
            _context = new CopyContext(connectionString);
        }

        public static async Task<Fixture> Create(string prefix)
        {
            ContainerLifecycle.RequireServer();
            var fixture = new Fixture(await CompositionDatabase.Create(prefix));
            await using (var seed = new CopyContext(fixture._connectionString))
            {
                await seed.Database.EnsureCreatedAsync();
                for (var id = 1; id <= 3; id++) seed.Rows.Add(CopySource(id));
                await seed.SaveChangesAsync();
            }

            await using (var read = fixture.Context())
                fixture.ReadsRenamedComplexProperties = (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 1)).Doc.Inner is { } inner && inner.R == CopySource(1).Doc.Inner.R;

            // Each renamed part under its CLR name too, as another tool may write it: EF Core 10.0.0 reads that one.
            await fixture._context.Database.ExecuteSqlRawAsync(
                """
                UPDATE "CopyRows" SET
                    "Doc"   = "Doc" || jsonb_build_object('Inner', "Doc" -> 'in', 'Spans', "Doc" -> 'sp'),
                    "JDoc"  = CAST(CAST("JDoc" AS jsonb) || jsonb_build_object('Inner', CAST("JDoc" AS jsonb) -> 'in', 'Spans', CAST("JDoc" AS jsonb) -> 'sp') AS json),
                    "Outer" = jsonb_set("Outer", '{{Inner}}', ("Outer" -> 'Inner') || jsonb_build_object('Inner', "Outer" #> '{{Inner,in}}', 'Spans', "Outer" #> '{{Inner,sp}}')),
                    "Maybe" = "Maybe" || jsonb_build_object('Inner', "Maybe" -> 'in', 'Spans', "Maybe" -> 'sp')
                """);

            fixture._saved = await fixture._context.Database
                                           .SqlQueryRaw<string>("""SELECT format('UPDATE "CopyRows" SET "Doc" = %L, "JDoc" = %L, "Outer" = %L, "Maybe" = %L WHERE "Id" = %s', "Doc", "JDoc", "Outer", "Maybe", "Id") AS "Value" FROM "CopyRows" """)
                                           .ToListAsync();
            return fixture;
        }

        /// <summary>
        /// Whether the EF Core under test reads a complex property renamed in JSON under its JSON name, as 10.0.1 and later
        /// do, measured on a row EF Core wrote, before the CLR names are added.
        /// </summary>
        public bool ReadsRenamedComplexProperties { get; private set; }

        public string ConnectionString => _connectionString;

        /// <summary>A context to read rows with: it leaves out JDoc, which EF Core 10 cannot read.</summary>
        public CopyContext Context() => new CopyReadContext(_connectionString);

        /// <summary>The rows, for a copy through another row source than <see cref="Third"/>'s.</summary>
        public IQueryable<CopyRow> Rows => _context.Rows;

        /// <summary>Row 3, which copies from row 1.</summary>
        public IQueryable<CopyPair> Third
            => _context.Rows.Join(_context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 3);

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await Sql(statement);
        }

        /// <summary>Runs <paramref name="statement"/> as it is written, braces included.</summary>
        public Task<int> Sql(string statement)
            => _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        /// <summary>Another tool writes <paramref name="text"/> at <paramref name="keys"/> of row <paramref name="id"/>'s column.</summary>
        public Task Poison(string column, string[] keys, string text, int id = 1)
        {
            // The column name is one of the model's own; the keys and the text are parameters.
            var statement = string.Concat(
                "UPDATE \"CopyRows\" SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, to_jsonb(CAST({1} AS text))) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = ", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return _context.Database.ExecuteSqlRawAsync(statement, keys, text);
        }

        /// <summary>Another tool writes the JSON <paramref name="json"/>, whatever it is, at <paramref name="keys"/> of row 1's column.</summary>
        public Task PoisonJson(string column, string[] keys, string json)
        {
            var statement = string.Concat(
                "UPDATE \"CopyRows\" SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, CAST({1} AS jsonb)) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = 1");
            return _context.Database.ExecuteSqlRawAsync(statement, keys, json);
        }

        public Task<string> Text(int id, string expression)
        {
            var query = string.Concat("SELECT (", expression, ")::text AS \"Value\" FROM \"CopyRows\" WHERE \"Id\" = ", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return _context.Database.SqlQueryRaw<string>(query).SingleAsync();
        }

        public ValueTask DisposeAsync() => _context.DisposeAsync();
    }

    private static CopyRow CopySource(int id) => new()
    {
        Id    = id,
        Doc   = Body(id),
        JDoc  = Body(id),
        Outer = new CopyOuter { Inner = Body(id + 10) },
        Maybe = Body(id + 20)
    };

    private static CopyBody Body(int id) => new()
    {
        Range = Float64Range.CreateFinite(id, id + 1, true, true),
        Bands = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(id, id + 1)]),
        Set   = Float64Set.From([id, 7.0]),
        Small    = Float32Range.CreateFinite(id, id + 1, true, true),
        SmallSet = Float32Set.From([id, 7f]),
        MaybeRange = id == 2 ? null : Float64Range.CreateFinite(-id, 0),
        Conv     = Float64Range.CreateFinite(id, id + 1),
        ConvBands = RangeSet<Float64Range, double>.From([Float64Range.CreateFinite(id, id + 1), Float64Range.CreateFinite(id + 2, id + 3)]),
        ConvSet  = Float64Set.From([id, 1.5]),
        Items =
        [
            new CopyItem { Range = Float64Range.CreateFinite(id, id + 1, true, true), Small = Float32Range.CreateFinite(id, id + 1) },
            new CopyItem { Range = Float64Range.CreateFinite(0, 1), Small = Float32Range.CreateFinite(0, 1) },
            new CopyItem { Range = Float64Range.CreateFinite(1, 2), Small = Float32Range.CreateFinite(1, 2) }
        ],
        Inner = new CopyInner { R = Float64Range.CreateFinite(-id, id), Deep = new CopyItem { Range = Float64Range.CreateFinite(id, id + 3) } },
        Spans = [new CopyItem { Range = Float64Range.CreateFinite(id, id + 2) }],
        Note  = $"NaN and Infinity are words in {id}"
    };

    public sealed class CopyRow
    {
        public int Id { get; set; }
        public CopyBody Doc { get; set; } = new();
        public CopyBody JDoc { get; set; } = new();
        public CopyOuter Outer { get; set; } = new();

        /// <summary>A JSON column that may be null: Npgsql writes a part copied from it with <c>jsonb_set_lax</c>.</summary>
        public CopyBody? Maybe { get; set; }
    }

    public sealed class CopyOuter
    {
        public CopyBody Inner { get; set; } = new();
    }

    public sealed class CopyBody
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;
        public RangeSet<Float64Range, double> Bands { get; set; } = RangeSet<Float64Range, double>.Empty;
        public Float64Set Set { get; set; } = Float64Set.Empty;
        public Float32Range Small { get; set; } = Float32Range.Empty;
        public Float32Set SmallSet { get; set; } = Float32Set.Empty;

        /// <summary>A float range that may be null: a JSON null there loads.</summary>
        public Float64Range? MaybeRange { get; set; }

        /// <summary>A float range a value converter stores as its own text: the document holds no float range there (#972).</summary>
        public Float64Range Conv { get; set; } = Float64Range.Empty;

        /// <summary>A float range set a value converter stores as its own text.</summary>
        public RangeSet<Float64Range, double> ConvBands { get; set; } = RangeSet<Float64Range, double>.Empty;

        /// <summary>A float set a value converter stores as its own text.</summary>
        public Float64Set ConvSet { get; set; } = Float64Set.Empty;
        public List<CopyItem> Items { get; set; } = [];
        public CopyInner Inner { get; set; } = new();

        /// <summary>A complex collection renamed in JSON.</summary>
        public List<CopyItem> Spans { get; set; } = [];

        /// <summary>A string, which may spell NaN or Infinity and is no float.</summary>
        public string Note { get; set; } = "";
    }

    public sealed class CopyInner
    {
        public Float64Range R { get; set; } = Float64Range.Empty;

        /// <summary>A complex property under a renamed one: a part two keys deep, <c>'{in,Deep}'</c>.</summary>
        public CopyItem Deep { get; set; } = new();
    }

    public sealed class CopyItem
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;
        public Float32Range Small { get; set; } = Float32Range.Empty;
    }

    public sealed class CopyPair
    {
        public CopyRow R { get; set; } = null!;
        public CopyRow O { get; set; } = null!;
    }

    private class CopyContext(string connectionString) : DbContext
    {
        public DbSet<CopyRow> Rows => Set<CopyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql =>
                {
                    npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                    if (this is CopyVersionedContext) npgsql.SetPostgresVersion(16, 0);
                });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");
            var rows = modelBuilder.Entity<CopyRow>();
            rows.ToTable("CopyRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => { doc.ToJson(); Body(doc); });
            if (this is CopyReadContext) rows.Ignore(r => r.JDoc);
            else rows.ComplexProperty(r => r.JDoc, doc => { doc.ToJson().HasColumnType("json"); Body(doc); });
            rows.ComplexProperty(r => r.Outer, outer => { outer.ToJson(); outer.ComplexProperty(o => o.Inner, Body); });
            rows.ComplexProperty(r => r.Maybe, maybe => { maybe.ToJson(); Body(maybe); });

            // The nested complex property, its range and a complex collection are renamed in JSON.
            static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<CopyBody> body)
            {
                body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.R).HasJsonPropertyName("r"); inner.ComplexProperty(i => i.Deep); });
                body.ComplexCollection(b => b.Spans, spans => spans.HasJsonPropertyName("sp"));
                body.Property(b => b.Conv).HasConversion(v => "R" + v.ToString(), v => Float64Range.Parse(v.Substring(1), null));
                body.Property(b => b.ConvBands).HasConversion(v => "B" + v.ToString(), v => RangeSet<Float64Range, double>.Parse(v.Substring(1), null));
                body.Property(b => b.ConvSet).HasConversion(v => "S" + v.ToString(), v => Float64Set.Parse(v.Substring(1), null));
            }
        }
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

    /// <summary><see cref="CopyContext"/> without JDoc, a type of its own so that EF Core caches its model apart.</summary>
    private sealed class CopyReadContext(string connectionString) : CopyContext(connectionString);

    /// <summary><see cref="CopyContext"/> naming PostgreSQL 16 as its server, on which Npgsql writes <c>jsonb_set_lax</c>.</summary>
    private sealed class CopyVersionedContext(string connectionString) : CopyContext(connectionString);
}
