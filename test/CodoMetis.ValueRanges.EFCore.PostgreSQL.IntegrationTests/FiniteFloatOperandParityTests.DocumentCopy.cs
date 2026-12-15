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
                      row => Same(one.JDoc, row.JDoc)),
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

        static void Same(CopyBody expected, CopyBody actual)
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
        Func<Task<int>> inner = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Inner, x => x.O.Doc.Inner));
        Func<Task<int>> maybe = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items));
        Func<Task<int>> merged      = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range));
        Func<Task<int>> mergedOuter = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range));
        Func<Task<int>> outerItems  = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Outer.Inner).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));
        Func<Task<int>> two   = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range).SetProperty(x => x.R.Doc.Items, x => x.O.Doc.Items));

        foreach (var (name, column, keys, element, type, update) in new (string, string, string[], string, string, Func<Task<int>>)[]
                 {
                     ("Doc, the Range", "Doc", ["Range"], "[0,NaN]", "Float64Range", whole),
                     ("Doc, the Bands", "Doc", ["Bands"], "{[0,1],[2,Infinity]}", "Float64RangeSet", whole),
                     ("Doc, the Set alone", "Doc", ["Set"], "{1,NaN}", "Float64Set", whole),
                     ("Doc, the third item", "Doc", ["Items", "2", "Range"], "[-Infinity,0]", "Float64Range", whole),
                     ("Doc, the nested in.r", "Doc", ["in", "r"], "[0,NaN]", "Float64Range", whole),
                     ("JDoc (json), the third item", "JDoc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", json),
                     ("JDoc (json), the Set alone", "JDoc", ["Set"], "{1,Infinity}", "Float64Set", json),
                     ("Doc = other.Outer.Inner, its third item", "Outer", ["Inner", "Items", "2", "Range"], "[0,NaN]", "Float64Range", outer),
                     ("Doc.Items = other.Doc.Items, the third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", items),
                     ("Doc.Inner = other.Doc.Inner, its renamed r", "Doc", ["in", "r"], "[0,NaN]", "Float64Range", inner),
                     ("Doc.Range, then Doc.Items, the third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", two),
                     ("Doc = other.Doc, then Doc.Range, the base's third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", merged),
                     ("Doc = other.Outer.Inner, then Doc.Range, the base's third item", "Outer", ["Inner", "Items", "2", "Range"], "[0,NaN]", "Float64Range", mergedOuter),
                     ("Doc = other.Outer.Inner, then Doc.Items, the copied part's third item", "Doc", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", outerItems),
                     ("Doc.Items = other.Maybe.Items, a part that may be null, the third item", "Maybe", ["Items", "2", "Range"], "[0,NaN]", "Float64Range", maybe)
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
    /// The family of #972: every float text another tool can store in a JSON document × where it sits × how a setter
    /// copies it. The reference is the source row: a copy is refused exactly where a fresh read of row 1 fails, and runs
    /// where it loads, leaving row 3 holding what row 1 loads.
    /// </summary>
    /// <remarks>
    /// The texts are those <c>float8in</c> and <c>float4in</c> refuse (overflow, underflow to zero, a word) and those
    /// they read and the library does not (<c>NaN</c>, the infinities, C's hexadecimal form), beside texts both read
    /// (a subnormal, a number above <c>real</c>'s range in a <c>double</c>), measured on PostgreSQL 16. A number family
    /// other than the floats is not tested by these guards, so it is not in the grid.
    /// </remarks>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheSourceDoesNotLoad()
    {
        await using var fixture = await Fixture.Create("float_document_copy_grid");
        var third  = fixture.Third;
        var groups = fixture.ThirdFromGroups;
        var target = fixture.Rows.Where(r => r.Id == 3);
        var first  = fixture.Rows.Where(o => o.Id == 1);

        string[] doubles = ["NaN", "Infinity", "-Infinity", "1E+400", "-1E+400", "1e-400", "0x1p4", "abc", "5e-324", "1e+39"];
        string[] singles = ["NaN", "Infinity", "1e39", "-1e39", "1e-46", "0x10", "abc", "1e-45", "3.4e+38"];

        // Elements that are not text in the template: a string the library refuses whatever its numbers (a NULL or a second
        // dimension in a set), and JSON that is no string at all, which only a nullable property may hold as null.
        string[] notAString   = ["null", "[0, 1]", "5", "{}"];
        string[] setForms     = ["\"{1,NULL}\"", "\"{1,null}\"", "\"{{1,2}}\"", "null", "[1, 2]"];

        var placements = new (string Name, string[] Keys, string Template, string Type, string[] Texts, (string, Func<Task<int>>, Func<CopyRow, object?>)[] Parts, string[] Raw)[]
        {
            ("a Float64Range bound", ["Range"], "[0,{0}]", "Float64Range", doubles,
             [("Doc.Range = other.Doc.Range", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Range, x => x.O.Doc.Range)), r => r.Doc.Range)], notAString),
            ("a Float64RangeSet member", ["Bands"], "{{[0,1],[2,{0}]}}", "Float64RangeSet", doubles,
             [("Doc.Bands = other.Doc.Bands", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Bands, x => x.O.Doc.Bands)), r => r.Doc.Bands)], ["null", "[1, 2]"]),
            ("a Float64Set element", ["Set"], "{{1,{0}}}", "Float64Set", doubles,
             [("Doc.Set = other.Doc.Set", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Set, x => x.O.Doc.Set)), r => r.Doc.Set)], setForms),
            ("a nested, renamed Float64Range", ["in", "r"], "[0,{0}]", "Float64Range", doubles,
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
             ["null", "[0, 1]"]),

            // A float range, range set and set a value converter stores as its own text, behind a letter: the document holds
            // the converter's text there, which loads, and no float literal, so no copy of it is refused (#972, #1007). The
            // other side is the table, or a GroupBy, which EF Core 11 reads through two derived tables whose columns carry no
            // model (#1024). From a scalar subquery the value is the converter's text, which to_jsonb writes as a JSON string:
            // the set too, which the value set guard refused by its CLR type (#1025).
            ("a Float64Range converted to text", ["Conv"], "R[0,{0})", "Float64Range", ["1.5"],
             [("Doc.Conv = other.Doc.Conv", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv)), r => r.Doc.Conv),
              ("Doc.Conv = other.Doc.Conv, from a GroupBy", () => groups.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Conv, x => x.O.Doc.Conv)), r => r.Doc.Conv),
              ("Doc.Conv = other.Doc.Conv, from a scalar subquery", () => target.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Conv, r => first.Select(o => o.Doc.Conv).First() ?? Float64Range.Empty)), r => r.Doc.Conv)], []),
            ("a Float64RangeSet converted to text", ["ConvBands"], "B{{[0,1),[2,{0})}}", "Float64RangeSet", ["2.5"],
             [("Doc.ConvBands = other.Doc.ConvBands", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvBands, x => x.O.Doc.ConvBands)), r => r.Doc.ConvBands),
              ("Doc.ConvBands = other.Doc.ConvBands, from a GroupBy", () => groups.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvBands, x => x.O.Doc.ConvBands)), r => r.Doc.ConvBands),
              ("Doc.ConvBands = other.Doc.ConvBands, from a scalar subquery", () => target.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvBands, r => first.Select(o => o.Doc.ConvBands).First() ?? Float64RangeSet.Empty)), r => r.Doc.ConvBands)], []),
            ("a Float64Set converted to text", ["ConvSet"], "S{{1,{0}}}", "Float64Set", ["2.5"],
             [("Doc.ConvSet = other.Doc.ConvSet", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvSet, x => x.O.Doc.ConvSet)), r => r.Doc.ConvSet),
              ("Doc.ConvSet = other.Doc.ConvSet, from a GroupBy", () => groups.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.ConvSet, x => x.O.Doc.ConvSet)), r => r.Doc.ConvSet),
              ("Doc.ConvSet = other.Doc.ConvSet, from a scalar subquery", () => target.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.ConvSet, r => first.Select(o => o.Doc.ConvSet).First() ?? Float64Set.Empty)), r => r.Doc.ConvSet)], [])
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
                ("JDoc = other.JDoc (json)", "JDoc", placement.Keys, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.JDoc, x => x.O.JDoc)), r => r.JDoc, r => r.JDoc),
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
                await fixture.Restore();
                await fixture.PoisonJson(form.Column, form.Keys, json);

                // What loads is established by loading it: a fresh read of the source row.
                CopyRow? source;
                await using (var read = fixture.Context())
                {
                    try { source = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 1); }
                    catch (Exception) { source = null; }
                }

                var expected = source is null ? "refused" : "ran; row 3 loads as row 1's";
                string outcome;
                try
                {
                    await form.Update();
                    await using var read = fixture.Context();
                    CopyRow? written;
                    try { written = await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3); }
                    catch (Exception) { written = null; }
                    outcome = written is null ? "ran; row 3 does not load"
                            : source is not null && Json(form.From(source)) == Json(form.Into(written)) ? "ran; row 3 loads as row 1's"
                            : "ran; row 3 loads something else";

                    // A copy that runs writes the text it copies, as it is.
                    var into = form.Name.StartsWith("JDoc", StringComparison.Ordinal) ? "JDoc" : "Doc";
                    if (outcome == "ran; row 3 loads as row 1's"
                     && await fixture.Text(1, string.Concat("\"", form.Column, "\"::jsonb #>> '{{", string.Join(",", form.Keys), "}}'")) is var copied
                     && await fixture.Text(3, string.Concat("\"", into, "\"::jsonb #>> '{{", string.Join(",", placement.Keys), "}}'")) is var held
                     && copied != held)
                        outcome = $"ran; row 3 holds {held} where row 1 holds {copied}";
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
                catch (InvalidOperationException refused)
                {
                    outcome = $"refused before it ran: {refused.Message[..Math.Min(80, refused.Message.Length)]}";
                }

                if (outcome != expected)
                    failures.Add($"{form.Name} | {placement.Name} | {element} | {outcome} | expected {expected}");
            }
        }

        Console.WriteLine($"Float document copy grid: {statements} statements, {failures.Count} disagreements");
        Assert.IsEmpty(failures, $"{failures.Count} of {statements} copies:\n{string.Join("\n", failures)}");

        static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);
    }

    /// <summary>
    /// Every setter form a JSON document copy is tested in, with a <c>NaN</c> in each part of the source row, under
    /// each state of the rows that may keep a write from reaching row 3 (#1002): the statement is refused exactly where
    /// the row it would leave does not load, and where a merged setter's base holds the <c>NaN</c> in the part the
    /// second setter writes over, which the guard tests as part of the base, whole, as it tests a part setter's value
    /// whole where a later setter writes over a part of it.
    /// </summary>
    /// <remarks>
    /// The reference is the statement itself, run with a finite marker where the <c>NaN</c> goes, which every guard
    /// passes: the JSON functions do not look at the text, so the statement with the <c>NaN</c> and no guard leaves
    /// that row with the <c>NaN</c> where the marker is. The refusal is owed where the marker reached row 3, that row
    /// loads, and it does not load with the <c>NaN</c> in its place. Where the marker row does not load, the statement
    /// breaks the row whatever the value, and the cell is not asked.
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
            ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe, x => x.O.Maybe).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Doc.Inner.Deep))),
            // A chain whose earlier setter writes beside the parent, which the reach test looks past, and one whose
            // earlier setter writes the parent itself, which decides it.
            ("Maybe.Items = other.Maybe.Items, then Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Items, x => x.O.Maybe!.Items).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep))),
            ("Maybe.Inner = other.Doc.Inner, then Maybe.Inner.Deep = other.Maybe.Inner.Deep", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Maybe!.Inner, x => x.O.Doc.Inner).SetProperty(x => x.R.Maybe!.Inner.Deep, x => x.O.Maybe!.Inner.Deep)))
        };

        // Where in row 1 the NaN sits; Inner is renamed "in" in JSON.
        var places = new (string Name, string Column, string[] Keys)[]
        {
            ("other.Maybe.Items[2]", "Maybe", ["Items", "2", "Range"]),
            ("other.Maybe.Range", "Maybe", ["Range"]),
            ("other.Maybe.Inner.Deep", "Maybe", ["in", "Deep", "Range"]),
            ("other.Doc.Items[2]", "Doc", ["Items", "2", "Range"]),
            ("other.Doc.Inner.Deep", "Doc", ["in", "Deep", "Range"])
        };

        // What keeps a write from reaching row 3: row 3 holds the target, row 1 the source and a merged setter's base.
        // EF Core 11 writes a renamed parent under its JSON name, so the 10.x line's state of a row that holds it under
        // the other name only is not here.
        var states = new (string Name, string Sql)[]
        {
            ("none", ""),
            ("row 3's Maybe NULL", """UPDATE "CopyRows" SET "Maybe" = NULL WHERE "Id" = 3"""),
            ("row 1's Maybe NULL", """UPDATE "CopyRows" SET "Maybe" = NULL WHERE "Id" = 1"""),
            ("row 3's Maybe a JSON null", """UPDATE "CopyRows" SET "Maybe" = 'null' WHERE "Id" = 3"""),
            ("row 1's Maybe a JSON null", """UPDATE "CopyRows" SET "Maybe" = 'null' WHERE "Id" = 1"""),
            ("row 1's copied parts a JSON null",
             """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"Items": null}' || jsonb_build_object('in', "Maybe" -> 'in' || '{"Deep": null}'), "Doc" = "Doc" || '{"Items": null}' || jsonb_build_object('in', "Doc" -> 'in' || '{"Deep": null}') WHERE "Id" = 1"""),
            ("row 3's Maybe without the parent", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'in' WHERE "Id" = 3"""),
            ("row 1's Maybe without the parent", """UPDATE "CopyRows" SET "Maybe" = "Maybe" - 'in' WHERE "Id" = 1"""),
            ("row 3's parent a JSON null", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": null}' WHERE "Id" = 3"""),
            ("row 1's parent a JSON null", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": null}' WHERE "Id" = 1"""),
            ("row 3's parent a string", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": "x"}' WHERE "Id" = 3"""),
            ("row 1's parent a string", """UPDATE "CopyRows" SET "Maybe" = "Maybe" || '{"in": "x"}' WHERE "Id" = 1""")
        };

        var cells = new List<string>();
        var (asked, owed, wholeBase, notAsked) = (0, 0, 0, 0);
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

            await Prepare(nan);

            // A merged setter's base is tested whole, the part the second setter writes over included, so the NaN there
            // is refused wherever the base holds it, although it never reaches the row.
            var overwritten = (form.Name, place.Name) is ("Maybe = other.Maybe, then Maybe.Items = other.Doc.Items", "other.Maybe.Items[2]")
                                                       or ("Maybe = other.Maybe, then Maybe.Inner.Deep = other.Doc.Inner.Deep", "other.Maybe.Inner.Deep");
            var inBase = overwritten && await fixture.Text(1, string.Concat("coalesce(\"Maybe\" #>> '{{", string.Join(",", place.Keys), "}}' = '", nan, "', false)")) == "true";

            // A part setter's value is tested whole where it reaches the row, the part a later setter writes over included.
            if (form.Name == "Maybe.Inner = other.Doc.Inner, then Maybe.Inner.Deep = other.Maybe.Inner.Deep" && place.Name == "other.Doc.Inner.Deep")
                inBase = await fixture.Text(3, "coalesce(jsonb_typeof(\"Maybe\"), '') = 'object'") == "true"
                      && await fixture.Text(1, string.Concat("coalesce(\"Doc\" #>> '{{", string.Join(",", place.Keys), "}}' = '", nan, "', false)")) == "true";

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
            await using (var seed = fixture.Context())
            {
                await seed.Database.EnsureCreatedAsync();
                for (var id = 1; id <= 3; id++) seed.Rows.Add(CopySource(id));
                await seed.SaveChangesAsync();
            }

            fixture._saved = await fixture._context.Database
                                           .SqlQueryRaw<string>("""SELECT format('UPDATE "CopyRows" SET "Doc" = %L, "JDoc" = %L, "Outer" = %L, "Maybe" = %L WHERE "Id" = %s', "Doc", "JDoc", "Outer", "Maybe", "Id") AS "Value" FROM "CopyRows" """)
                                           .ToListAsync();
            return fixture;
        }

        public CopyContext Context() => new(_connectionString);

        /// <summary>Row 3, which copies from row 1.</summary>
        public IQueryable<CopyPair> Third
            => _context.Rows.Join(_context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 3);

        /// <summary>The rows, for a setter that reads another row through a scalar subquery.</summary>
        public IQueryable<CopyRow> Rows => _context.Rows;

        /// <summary>Row 3, which copies from row 1 through a <c>GroupBy</c>, which EF Core 11 reads through two derived tables (#1024).</summary>
        public IQueryable<CopyPair> ThirdFromGroups
            => _context.Rows.Join(_context.Rows.GroupBy(o => o.Id).Select(g => g.OrderBy(o => o.Id).First()), r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o })
                       .Where(x => x.R.Id == 3);

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await Sql(statement);
        }

        /// <summary>Runs <paramref name="statement"/> as it is written, braces included.</summary>
        public Task<int> Sql(string statement)
            => _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));

        /// <summary>Another tool writes <paramref name="text"/> at <paramref name="keys"/> of row 1's column.</summary>
        public Task Poison(string column, string[] keys, string text)
        {
            // The column name is one of the model's own; the keys and the text are parameters.
            var statement = string.Concat(
                "UPDATE \"CopyRows\" SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, to_jsonb(CAST({1} AS text))) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = 1");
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
        Bands = Float64RangeSet.From([Float64Range.CreateFinite(id, id + 1)]),
        Set   = Float64Set.From([id, 7.0]),
        Small    = Float32Range.CreateFinite(id, id + 1, true, true),
        SmallSet = Float32Set.From([id, 7f]),
        MaybeRange = id == 2 ? null : Float64Range.CreateFinite(-id, 0),
        Conv     = Float64Range.CreateFinite(id, id + 1),
        ConvBands = Float64RangeSet.From([Float64Range.CreateFinite(id, id + 1)]),
        ConvSet  = Float64Set.From([id, 7.0]),
        Items =
        [
            new CopyItem { Range = Float64Range.CreateFinite(id, id + 1, true, true), Small = Float32Range.CreateFinite(id, id + 1) },
            new CopyItem { Range = Float64Range.CreateFinite(0, 1), Small = Float32Range.CreateFinite(0, 1) },
            new CopyItem { Range = Float64Range.CreateFinite(1, 2), Small = Float32Range.CreateFinite(1, 2) }
        ],
        Inner = new CopyInner { R = Float64Range.CreateFinite(-id, id), Deep = new CopyItem { Range = Float64Range.CreateFinite(id, id + 3), Small = Float32Range.CreateFinite(id, id + 3) } },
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
        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;
        public Float64Set Set { get; set; } = Float64Set.Empty;
        public Float32Range Small { get; set; } = Float32Range.Empty;
        public Float32Set SmallSet { get; set; } = Float32Set.Empty;

        /// <summary>A float range that may be null: a JSON null there loads.</summary>
        public Float64Range? MaybeRange { get; set; }

        /// <summary>A float range a value converter stores as its own text: the document holds no float range there (#972).</summary>
        public Float64Range Conv { get; set; } = Float64Range.Empty;

        /// <summary>A float range set a value converter stores as its own text (#1007).</summary>
        public Float64RangeSet ConvBands { get; set; } = Float64RangeSet.Empty;

        /// <summary>A float set a value converter stores as its own text (#1007).</summary>
        public Float64Set ConvSet { get; set; } = Float64Set.Empty;
        public List<CopyItem> Items { get; set; } = [];
        public CopyInner Inner { get; set; } = new();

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

    private sealed class CopyContext(string connectionString) : DbContext
    {
        public DbSet<CopyRow> Rows => Set<CopyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");
            var rows = modelBuilder.Entity<CopyRow>();
            rows.ToTable("CopyRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => { doc.ToJson(); Body(doc); });
            rows.ComplexProperty(r => r.JDoc, doc => { doc.ToJson().HasColumnType("json"); Body(doc); });
            rows.ComplexProperty(r => r.Outer, outer => { outer.ToJson(); outer.ComplexProperty(o => o.Inner, Body); });
            rows.ComplexProperty(r => r.Maybe, maybe => { maybe.ToJson(); Body(maybe); });

            // The nested complex property and its range are renamed in JSON, so a path made from the CLR names misses them.
            static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<CopyBody> body)
            {
                body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.R).HasJsonPropertyName("r"); inner.ComplexProperty(i => i.Deep); });
                body.Property(b => b.Conv).HasConversion(v => "R" + v.ToString(), v => Float64Range.Parse(v.Substring(1), null));
                body.Property(b => b.ConvBands).HasConversion(v => "B" + v.ToString(), v => Float64RangeSet.Parse(v.Substring(1), null));
                body.Property(b => b.ConvSet).HasConversion(v => "S" + v.ToString(), v => Float64Set.Parse(v.Substring(1), null));
            }
        }
    }
}
