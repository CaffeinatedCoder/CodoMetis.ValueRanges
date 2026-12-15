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

        /// <summary>Row 3, which copies from row 1.</summary>
        public IQueryable<CopyPair> Third
            => _context.Rows.Join(_context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new CopyPair { R = r, O = o }).Where(x => x.R.Id == 3);

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
        }

        /// <summary>Another tool writes <paramref name="text"/> at <paramref name="keys"/> of row <paramref name="id"/>'s column.</summary>
        public Task Poison(string column, string[] keys, string text, int id = 1)
        {
            // The column name is one of the model's own; the keys and the text are parameters.
            var statement = string.Concat(
                "UPDATE \"CopyRows\" SET \"", column, "\" = CAST(jsonb_set(CAST(\"", column, "\" AS jsonb), {0}, to_jsonb(CAST({1} AS text))) AS ",
                column == "JDoc" ? "json" : "jsonb", ") WHERE \"Id\" = ", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return _context.Database.ExecuteSqlRawAsync(statement, keys, text);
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
        Items =
        [
            new CopyItem { Range = Float64Range.CreateFinite(id, id + 1, true, true) },
            new CopyItem { Range = Float64Range.CreateFinite(0, 1) },
            new CopyItem { Range = Float64Range.CreateFinite(1, 2) }
        ],
        Inner = new CopyInner { R = Float64Range.CreateFinite(-id, id) },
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
    }

    public sealed class CopyItem
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;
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
                body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.R).HasJsonPropertyName("r"); });
                body.ComplexCollection(b => b.Spans, spans => spans.HasJsonPropertyName("sp"));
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
