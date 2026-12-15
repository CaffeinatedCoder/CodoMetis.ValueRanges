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
// EF Core before 10.0.4 writes a complex property renamed in JSON under its JSON name ("in") and reads it, and copies
// it in ExecuteUpdate, under its CLR name ("Inner"): it loads as null, and Doc.Inner = other.Doc.Inner sets the column
// to NULL (23502). The guard looks under the JSON name, as EF Core does from 10.0.4 on; the cases that go through the
// renamed property are left out where the EF Core under test does not read it back.
public sealed partial class LastDateRefusalTests
{
    // Each test's own rows in last_date_document_copy: the first copies into the third.
    private const int CopiesThatRun        = 100;
    private const int CopiesThatAreRefused = 200;
    private const int CopiesOverwritten    = 300;
    private const int CopiesVersioned      = 400;

    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesADocumentOrPartThatLoads_Runs_AndCopiesItAsItIs()
    {
        await using var fixture = await DateCopyFixture.Create(CopiesThatRun);
        var third = fixture.Third;
        var one   = DateCopySource(1);
        var renames = fixture.ReadsRenamedComplexProperties;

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
                      row => { if (renames) Assert.AreEqual(one.Outer.Inner.Inner.Day, row.Doc.Inner.Day); CollectionAssert.AreEqual(one.Doc.Items.Select(i => i.Day).ToList(), row.Doc.Items.Select(i => i.Day).ToList()); }),
                     ("Doc.Items = other.Maybe.Items, a part that may be null", () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Items, x => x.O.Maybe!.Items)), null,
                      row => CollectionAssert.AreEqual(one.Maybe!.Items.Select(i => i.Day).ToList(), row.Doc.Items.Select(i => i.Day).ToList()))
                 })
        {
            if (!renames && name.StartsWith("Doc.Inner", StringComparison.Ordinal)) continue;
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
            if (renames) Assert.AreEqual(expected.Inner.Day, actual.Inner.Day);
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
                     ("Doc, the nested in.d", "Doc", ["in", "d"], past, "DateRange", whole),
                     ("JDoc (json), the third item", "JDoc", ["Items", "2", "Day"], past, "DateRange", json),
                     ("Doc = other.Outer.Inner, its third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", outer),
                     ("Doc.Items = other.Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", items),
                     ("Doc.Inner = other.Doc.Inner, its renamed d", "Doc", ["in", "d"], past, "DateRange", inner),
                     ("Doc.Day, then Doc.Items, the third item", "Doc", ["Items", "2", "Day"], past, "DateRange", two),
                     ("Doc = other.Doc, then Doc.Day, the base's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", merged),
                     ("Doc = other.Outer.Inner, then Doc.Day, the base's third item", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", mergedOuter),
                     ("Doc = other.Outer.Inner, then Doc.Items, the copied part's third item", "Doc", ["Items", "2", "Day"], past, "DateRange", outerItems),
                     ("Doc.Items = other.Maybe.Items, a part that may be null, the third item", "Maybe", ["Items", "2", "Day"], past, "DateRange", maybe),
                     ("Outer.Inner = other.Outer.Inner, its third item (a part under a key the root does not have)", "Outer", ["Inner", "Items", "2", "Day"], past, "DateRange", outerPart)
                 })
        {
            if (!fixture.ReadsRenamedComplexProperties && name.StartsWith("Doc.Inner", StringComparison.Ordinal)) continue;
            await fixture.Restore();
            await fixture.Poison(column, keys, element);
            var before = await fixture.Text(3, "\"Doc\"::text || \"JDoc\"::text");

            var raised = await Assert.ThrowsAsync<PostgresException>(update, $"{name}: the statement ran");
            Assert.AreEqual(PostgresErrorCodes.InvalidTextRepresentation, raised.SqlState, name);
            Assert.AreEqual(
                $"malformed range literal: \"{type} cannot reach past the last day with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {element}\"",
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
            StringAssert.Contains(raised.MessageText, $"DateRange cannot reach past the last day with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {past}", name);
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
        StringAssert.Contains(raised.MessageText, $"DateRange cannot reach past the last day with Npgsql.DisableDateTimeInfinityConversions set; ExecuteUpdate would store {past}");
        await using (var read = new DateCopyReadContext())
            await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(3));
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
            await using (var read = new DateCopyReadContext())
                fixture.ReadsRenamedComplexProperties = (await read.Rows.AsNoTracking().SingleAsync(r => r.Id == fixture.Id(1))).Doc.Inner is { } inner && inner.Day == DateCopySource(1).Doc.Inner.Day;
            return fixture;
        }

        /// <summary>Whether the EF Core under test reads a complex property renamed in JSON back, as 10.0.4 and later do.</summary>
        public bool ReadsRenamedComplexProperties { get; private set; }

        public int Id(int n) => _first + n;

        /// <summary>The third row, which copies from the first.</summary>
        public IQueryable<DateCopyPair> Third
            => _context.Rows.Where(r => r.Id == Id(3)).Join(_context.Rows.Where(o => o.Id == Id(1)), r => 1, o => 1, (r, o) => new DateCopyPair { R = r, O = o });

        public async Task Restore()
        {
            foreach (var statement in _saved)
                await _context.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
        }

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
        Days  = RangeSet<DateRange, DateOnly>.From([DateRange.CreateFinite(Start, Start.AddDays(n), true, true), DateRange.CreateFinite(new DateOnly(2030, 1, 1), DateOnly.MaxValue, true, true)]),
        Month = YearMonthRange.CreateFinite(MonthStart, new YearMonth(9999, 12)),
        Items =
        [
            new DateCopyItem { Day = DateRange.CreateFinite(Start, Start.AddDays(n), true, true) },
            new DateCopyItem { Day = DateRange.CreateFinite(Start, DateOnly.MaxValue, true, true) },
            new DateCopyItem { Day = DateRange.CreateUnboundedEnd(Start, true) }
        ],
        Inner = new DateCopyInner { Day = DateRange.CreateFinite(Start.AddDays(-n), DateOnly.MaxValue, true, true) }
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
    }

    public sealed class DateCopyInner
    {
        public DateRange Day { get; set; } = DateRange.Empty;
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

                // The nested complex property and its range are renamed in JSON, so a path made from the CLR names misses them.
                static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<DateCopyBody> body)
                    => body.ComplexProperty(b => b.Inner, inner => { inner.HasJsonPropertyName("in"); inner.Property(i => i.Day).HasJsonPropertyName("d"); });
            });
    }

    /// <summary><see cref="DateCopyContext"/> without JDoc, a type of its own so that EF Core caches its model apart.</summary>
    private sealed class DateCopyReadContext : DateCopyContext;

    /// <summary><see cref="DateCopyContext"/> naming PostgreSQL 16 as its server, on which Npgsql writes <c>jsonb_set_lax</c>.</summary>
    private sealed class DateCopyVersionedContext : DateCopyContext;
}
