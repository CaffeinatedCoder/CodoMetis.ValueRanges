using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

public sealed class UpdateGuardRow
{
    public int Id { get; set; }
    public UpdateGuardDoc Doc { get; set; } = new();
    public UpdateGuardDoc Plain { get; set; } = new();
}

public sealed class UpdateGuardDoc
{
    public StringSet Tags { get; set; } = StringSet.Empty;
    public UpdateGuardInner Inner { get; set; } = new();
}

public sealed class UpdateGuardInner
{
    public StringSet Tags { get; set; } = StringSet.Empty;
}

public sealed class UpdateGuardNote
{
    public int Id { get; set; }
    public int RowId { get; set; }
}

/// <summary>
/// <c>ExecuteUpdate</c> inside a JSON column: what is allowed works and reads back, and the value set
/// setter is refused before it can write a document that no longer loads.
/// </summary>
/// <remarks>
/// A range setter is written by the server with <c>to_jsonb</c>, so the document then holds
/// PostgreSQL's own range output — quoted, space-separated, with the session's short offsets
/// (<c>+00</c>) — rather than the plugin's form. Reading that back is the strict temporal parser's
/// job, which is why the temporal ranges are here.
/// </remarks>
[TestClass]
public sealed class ExecuteUpdateJsonTests
{
    private static async Task<JsonDocumentRow> Seed(int id)
    {
        await using (var write = new IntegrationDbContext())
        {
            write.JsonDocuments.Add(new JsonDocumentRow { Id = id });
            await write.SaveChangesAsync();
        }

        await using var read = new IntegrationDbContext();
        return await read.JsonDocuments.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    private static async Task<JsonDocument> Reload(int id)
    {
        await using var read = new IntegrationDbContext();
        return (await read.JsonDocuments.AsNoTracking().SingleAsync(r => r.Id == id)).Doc;
    }

    [TestMethod]
    public async Task Ranges_SetInsideTheDocument_ReadBack()
    {
        ContainerLifecycle.RequireDatabase();
        await Seed(9601);

        var seats   = Int32Range.CreateFinite(100, 200);
        var wall    = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1, 9, 30, 0).AddTicks(1_234_560), new DateTime(2026, 1, 1, 17, 0, 0));
        var instant = DateTimeOffsetRange.CreateFinite(
            new DateTimeOffset(2026, 1, 1, 9, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 1, 17, 0, 0, TimeSpan.Zero));
        var window  = InstantRange.CreateFinite(Instant.FromUtc(2026, 1, 1, 9, 30), Instant.FromUtc(2026, 1, 1, 17, 0));
        var blocks  = DateRangeSet.From(DateRange.CreateFinite(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31)));

        await using (var update = new IntegrationDbContext())
        {
            await update.JsonDocuments.Where(r => r.Id == 9601).ExecuteUpdateAsync(s => s
               .SetProperty(r => r.Doc.Seats, seats)
               .SetProperty(r => r.Doc.WallClock, wall)
               .SetProperty(r => r.Doc.Instants, instant)
               .SetProperty(r => r.Doc.NodaWindow, window)
               .SetProperty(r => r.Doc.Blocks, blocks));
        }

        var doc = await Reload(9601);
        Assert.AreEqual(seats, doc.Seats);
        Assert.AreEqual(wall, doc.WallClock);
        Assert.AreEqual(instant, doc.Instants);
        Assert.AreEqual(window, doc.NodaWindow);
        Assert.AreEqual(blocks, doc.Blocks);
    }

    [TestMethod]
    public async Task AValueSetInsideTheDocument_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        var seeded = await Seed(9602);

        await using (var update = new IntegrationDbContext())
        {
            var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => update.JsonDocuments.Where(r => r.Id == 9602)
                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Tags, StringSet.From("c"))));
            StringAssert.Contains(refusal.Message, "'Doc.Tags'");
            StringAssert.Contains(refusal.Message, "JSON array");
            Assert.IsFalse(refusal.Message.Contains("writes NULL as the whole document"), refusal.Message);
        }

        Assert.AreEqual(seeded.Doc.Tags, (await Reload(9602)).Tags);
    }

    // -- Null: written as JSON null (#72) --
    //
    // Until 11.0.0 a constant null and a null parameter both reached the server as jsonb_set_lax("Doc",
    // '{MaybeTags}', to_jsonb(NULL)) - the provider inlines a null parameter - and failed with 42804, the
    // untyped NULL, so the guard refused them (#57). The plugin's mappings now write a typed NULL (#327), and
    // jsonb_set_lax writes JSON null for it: the property is null afterwards and the row loads, as after
    // SaveChanges. A value that may be null on some rows still has a non-null branch that writes the JSON
    // array, which is what the refusal below is for.

    [TestMethod]
    public async Task ANullValueSetInsideTheDocument_IsWrittenAsJsonNull_ByAConstantOrAParameter()
    {
        ContainerLifecycle.RequireDatabase();

        StringSet? none = null;
        await AssertWritesNull(9641, s => s.SetProperty(r => r.Doc.MaybeTags, none));
        await AssertWritesNull(9642, s => s.SetProperty(r => r.Doc.MaybeTags, (StringSet?)null));

        static async Task AssertWritesNull(int id, Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<JsonDocumentRow>> setter)
        {
            await SeedWithMaybeTags(id);
            await using (var update = new IntegrationDbContext())
                Assert.AreEqual(1, await update.JsonDocuments.Where(r => r.Id == id).ExecuteUpdateAsync(setter));

            Assert.IsNull((await Reload(id)).MaybeTags);
        }
    }

    /// <summary>
    /// The same null over several rows: PostgreSQL's <c>jsonb_set_lax</c> fails on a constant <c>NULL</c> value from
    /// the second row on (XX000 on 18, and a segmentation fault was seen on 16), so the null is written as
    /// <c>'null'::jsonb</c> (#800). One row, as above, never showed it.
    /// </summary>
    [TestMethod]
    public async Task ANullInsideTheDocument_IsWrittenAsJsonNull_OverSeveralRows()
    {
        ContainerLifecycle.RequireDatabase();

        const int first = 9900, count = 40;
        await using (var write = new IntegrationDbContext())
        {
            for (var id = first; id < first + count; id++)
                write.JsonDocuments.Add(new JsonDocumentRow
                {
                    Id = id,
                    Doc = new JsonDocument
                    {
                        MaybeTags   = StringSet.From(Enumerable.Range(0, id - first + 1).Select(i => $"tag-{i}")),
                        MaybeSeats  = Int32Range.CreateFinite(1, id),
                        MaybeBlocks = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1).AddDays(id - first))]),
                        Tags        = StringSet.From("kept")
                    }
                });
            await write.SaveChangesAsync();
        }

        StringSet?    noTags   = null;
        Int32Range?   noSeats  = null;
        DateRangeSet? noBlocks = null;

        await using (var update = new IntegrationDbContext())
        {
            var rows = update.JsonDocuments.Where(r => r.Id >= first && r.Id < first + count);
            Assert.AreEqual(count, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeTags, noTags)));
            Assert.AreEqual(count, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeSeats, (Int32Range?)null)));
            Assert.AreEqual(count, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeBlocks, noBlocks)));
            Assert.AreEqual(count, await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeSeats, noSeats).SetProperty(r => r.Doc.MaybeTags, (StringSet?)null)));
        }

        await using var read = new IntegrationDbContext();
        var loaded = await read.JsonDocuments.AsNoTracking().Where(r => r.Id >= first && r.Id < first + count).ToListAsync();
        Assert.AreEqual(count, loaded.Count);
        foreach (var row in loaded)
        {
            Assert.IsNull(row.Doc.MaybeTags, $"{row.Id}");
            Assert.IsNull(row.Doc.MaybeSeats, $"{row.Id}");
            Assert.IsNull(row.Doc.MaybeBlocks, $"{row.Id}");
            Assert.AreEqual(StringSet.From("kept"), row.Doc.Tags, $"{row.Id}");
        }
    }

    [TestMethod]
    public async Task AValueSetThatMayBeNull_IsRefusedForTheJsonArray_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedWithMaybeTags(9643);

        var some = StringSet.From("p");
        await using (var update = new IntegrationDbContext())
        {
            var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => update.JsonDocuments.Where(r => r.Id == 9643)
                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeTags, r => r.Id > 0 ? null : some)));
            StringAssert.Contains(refusal.Message, "'Doc.MaybeTags' inside a JSON column.");
            StringAssert.Contains(refusal.Message, "JSON array");
            Assert.IsFalse(refusal.Message.Contains("whole document"), refusal.Message);
        }

        Assert.AreEqual(MaybeSeeded, (await Reload(9643)).MaybeTags);
    }

    /// <summary>The two ways the null refusal names, run against the server.</summary>
    [TestMethod]
    public async Task ANullValueSetInsideTheDocument_IsWrittenBySaveChanges_OrByTheWholeDocument()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedWithMaybeTags(9644);
        await SeedWithMaybeTags(9645);

        await using (var tracked = new IntegrationDbContext())
        {
            var row = await tracked.JsonDocuments.SingleAsync(r => r.Id == 9644);
            row.Doc.MaybeTags = null;
            await tracked.SaveChangesAsync();
        }

        var cleared = await Reload(9645);
        cleared.MaybeTags = null;
        await using (var update = new IntegrationDbContext())
            await update.JsonDocuments.Where(r => r.Id == 9645).ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc, cleared));

        await using var read = new IntegrationDbContext();
        foreach (var id in new[] { 9644, 9645 })
        {
            var doc = (await read.JsonDocuments.AsNoTracking().SingleAsync(r => r.Id == id)).Doc;
            Assert.IsNull(doc.MaybeTags, $"row {id}");
            Assert.AreEqual(StringSet.From("kept"), doc.Tags, $"row {id}");
        }

        Assert.AreEqual(2, await read.JsonDocuments.CountAsync(r => (r.Id == 9644 || r.Id == 9645) && r.Doc.MaybeTags == null));
    }

    private static readonly StringSet MaybeSeeded = StringSet.From("seed");

    private static async Task SeedWithMaybeTags(int id)
    {
        await using var write = new IntegrationDbContext();
        write.JsonDocuments.Add(new JsonDocumentRow { Id = id, Doc = new JsonDocument { MaybeTags = MaybeSeeded, Tags = StringSet.From("kept") } });
        await write.SaveChangesAsync();
    }

    [TestMethod]
    public async Task TheWholeDocument_AndANativeSetColumn_AreStillUpdatable()
    {
        ContainerLifecycle.RequireDatabase();
        await Seed(9603);

        var replacement = new JsonDocument { Tags = StringSet.From("x", "y"), Seats = Int32Range.CreateFinite(1, 2) };
        await using (var update = new IntegrationDbContext())
            await update.JsonDocuments.Where(r => r.Id == 9603).ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc, replacement));

        var doc = await Reload(9603);
        Assert.AreEqual(replacement.Tags, doc.Tags);
        Assert.AreEqual(replacement.Seats, doc.Seats);

        await using (var write = new IntegrationDbContext())
        {
            write.Reservations.Add(new Reservation { Id = 9604 });
            await write.SaveChangesAsync();
        }

        var permissions = StringSet<TestKey>.From(TestKey.Parse("users.read", null));
        await using (var update = new IntegrationDbContext())
            await update.Reservations.Where(r => r.Id == 9604).ExecuteUpdateAsync(s => s.SetProperty(r => r.Permissions, permissions));

        await using var read = new IntegrationDbContext();
        Assert.AreEqual(permissions, (await read.Reservations.AsNoTracking().SingleAsync(r => r.Id == 9604)).Permissions);
    }

    /// <summary>
    /// <c>docs/efcore.md#inside-a-json-column</c>: setting a range, range set or value set inside the document to
    /// <c>null</c> with <c>ExecuteUpdate</c> writes JSON null where the property is nullable, as <c>SaveChanges</c>
    /// does, and the row loads it as <c>null</c>. Where it is not nullable the guard refuses it, since the row would no
    /// longer load (#327, #72). Until 11.0.0 every family failed: a range with <c>42804</c> on its untyped NULL, and a
    /// value set refused for it.
    /// </summary>
    private static readonly Int32Range          Seats   = Int32Range.CreateFinite(1, 5);
    private static readonly DateTimeOffsetRange Window  = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
    private static readonly DateRangeSet        Blocks  = DateRangeSet.From(DateRange.CreateFinite(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 5)));
    private static readonly YearMonthRange      Billing = YearMonthRange.CreateFinite(new NodaTime.YearMonth(2026, 1), new NodaTime.YearMonth(2026, 3));
    private static readonly StringSet           Tags    = StringSet.From("a");

    [TestMethod]
    public async Task SettingAPropertyInsideTheDocumentToNull_WritesJsonNull_WhereThePropertyIsNullable()
    {
        ContainerLifecycle.RequireDatabase();

        var outcomes = new List<string>();
        await Attempt(9631, "nullable range",              "succeeded", s => s.SetProperty(r => r.Doc.MaybeSeats, (Int32Range?)null), doc => doc.MaybeSeats is null);
        await Attempt(9632, "nullable temporal range",     "succeeded", s => s.SetProperty(r => r.Doc.MaybeWindow, (DateTimeOffsetRange?)null), doc => doc.MaybeWindow is null);
        await Attempt(9635, "nullable range set",          "succeeded", s => s.SetProperty(r => r.Doc.MaybeBlocks, (DateRangeSet?)null), doc => doc.MaybeBlocks is null);
        await Attempt(9633, "range set, not nullable",     "refused",   s => s.SetProperty(r => r.Doc.Blocks, (DateRangeSet)null!), doc => doc.Blocks.Equals(Blocks));
        await Attempt(9636, "range, not nullable",         "refused",   s => s.SetProperty(r => r.Doc.Seats, (Int32Range)null!), doc => doc.Seats.Equals(Seats));
        await Attempt(9637, "NodaTime range, not nullable", "refused",  s => s.SetProperty(r => r.Doc.Billing, (YearMonthRange)null!), doc => doc.Billing.Equals(Billing));
        // Behind a conditional, the NULL is written on the rows where the condition holds (#732).
        var other = Int32Range.CreateFinite(2, 6);
        await Attempt(9651, "range, null branch, not nullable",     "refused",   s => s.SetProperty(r => r.Doc.Seats, r => r.Id > 0 ? null! : r.Doc.Seats), doc => doc.Seats.Equals(Seats));
        await Attempt(9652, "range set, null branch, not nullable", "refused",   s => s.SetProperty(r => r.Doc.Blocks, r => r.Id > 0 ? r.Doc.Blocks : null!), doc => doc.Blocks.Equals(Blocks));
        await Attempt(9653, "nullable range, null branch",          "succeeded", s => s.SetProperty(r => r.Doc.MaybeSeats, r => r.Id > 0 ? null : r.Doc.MaybeSeats), doc => doc.MaybeSeats is null);
        await Attempt(9654, "range, conditional without null",      "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => r.Id > 0 ? other : r.Doc.Seats), doc => doc.Seats.Equals(other));
        // A value the model does not prove non-null is NULL on this row: a nullable column, and a nullable property of
        // the same document, which is copied as it is stored (#787). Each wrote JSON null and the row no longer loaded.
        await Attempt(9661, "range, nullable column, not nullable",       "refused",   s => s.SetProperty(r => r.Doc.Seats, r => r.MaybeSeatsColumn!), doc => doc.Seats.Equals(Seats));
        await Attempt(9662, "range set, nullable column, not nullable",   "refused",   s => s.SetProperty(r => r.Doc.Blocks, r => r.MaybeBlocksColumn!), doc => doc.Blocks.Equals(Blocks));
        await Attempt(9663, "range, nullable sibling, not nullable",      "refused",   s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybeSeats!), doc => doc.Seats.Equals(Seats), doc => doc.MaybeSeats = null);
        await Attempt(9664, "range set, nullable sibling, not nullable",  "refused",   s => s.SetProperty(r => r.Doc.Blocks, r => r.Doc.MaybeBlocks!), doc => doc.Blocks.Equals(Blocks), doc => doc.MaybeBlocks = null);
        await Attempt(9665, "value set, nullable sibling, not nullable",  "refused",   s => s.SetProperty(r => r.Doc.Tags, r => r.Doc.MaybeTags!), doc => doc.Tags.Equals(Tags), doc => doc.MaybeTags = null);
        await Attempt(9666, "nullable range, nullable column",            "succeeded", s => s.SetProperty(r => r.Doc.MaybeSeats, r => r.MaybeSeatsColumn), doc => doc.MaybeSeats is null);
        await Attempt(9667, "nullable range set, nullable column",        "succeeded", s => s.SetProperty(r => r.Doc.MaybeBlocks, r => r.MaybeBlocksColumn), doc => doc.MaybeBlocks is null);
        await Attempt(9668, "range, nullable column behind ??",           "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => r.MaybeSeatsColumn ?? other), doc => doc.Seats.Equals(other));
        await Attempt(9669, "range, nullable sibling behind ??",          "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybeSeats ?? other), doc => doc.Seats.Equals(other), doc => doc.MaybeSeats = null);
        await Attempt(9670, "range, nullable sibling holding a value",    "refused",   s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybeSeats!), doc => doc.Seats.Equals(Seats), doc => doc.MaybeSeats = other);
        // A required property of a nullable complex type leads nowhere where that is null, and the copy wrote JSON
        // null (#792). Where the complex type holds a value the update is refused all the same: the check reads the model.
        await Attempt(9671, "range, required property of a null complex type",     "refused",   s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybePart!.Seats), doc => doc.Seats.Equals(Seats));
        await Attempt(9672, "range set, required property of a null complex type", "refused",   s => s.SetProperty(r => r.Doc.Blocks, r => r.Doc.MaybePart!.Blocks), doc => doc.Blocks.Equals(Blocks));
        await Attempt(9673, "range, required property of a complex type holding a value", "refused", s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybePart!.Seats), doc => doc.Seats.Equals(Seats),
                      doc => doc.MaybePart = new JsonDocumentPart { Seats = other });
        await Attempt(9674, "range, required property of a null complex type behind ??", "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.MaybePart!.Seats ?? other), doc => doc.Seats.Equals(other));
        await Attempt(9675, "nullable range, required property of a null complex type",  "succeeded", s => s.SetProperty(r => r.Doc.MaybeSeats, r => r.Doc.MaybePart!.Seats), doc => doc.MaybeSeats is null);
        // An absent bound is a NULL argument of the range constructor, not a NULL range (#843).
        await Attempt(9676, "open-ended range over a column",             "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => Int32Range.CreateUnboundedEnd(r.Id, true)), doc => doc.Seats.Equals(Int32Range.CreateUnboundedEnd(9676, true)));
        await Attempt(9677, "operator over an open-ended range",          "succeeded", s => s.SetProperty(r => r.Doc.Seats, r => r.Doc.Seats.Merge(Int32Range.CreateUnboundedStart(r.Id, true))), doc => doc.Seats.Equals(Int32Range.CreateUnboundedStart(9677, true)));
        await Attempt(9634, "nullable value set",          "succeeded", s => s.SetProperty(r => r.Doc.MaybeTags, (StringSet?)null), doc => doc.MaybeTags is null);
        await Attempt(9638, "value set, not nullable",     "refused",   s => s.SetProperty(r => r.Doc.Tags, (StringSet)null!), doc => doc.Tags.Equals(Tags));

        Assert.AreEqual(0, outcomes.Count, "Unexpected outcomes:\n" + string.Join("\n", outcomes));

        async Task Attempt(
            int    id,
            string family,
            string expected,
            Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<JsonDocumentRow>> setter,
            Func<JsonDocument, bool> afterwards,
            Action<JsonDocument>? arrange = null)
        {
            await Seed(id);
            await using (var fill = new IntegrationDbContext())
            {
                // Every property the attempts set holds a value first, so a null afterwards is the update's.
                var row = await fill.JsonDocuments.SingleAsync(r => r.Id == id);
                row.Doc = new JsonDocument
                {
                    MaybeSeats = Seats, MaybeWindow = Window, MaybeBlocks = Blocks, MaybeTags = Tags,
                    Seats      = Seats, Blocks      = Blocks, Billing     = Billing, Tags     = Tags
                };
                arrange?.Invoke(row.Doc);
                await fill.SaveChangesAsync();
            }

            string actual;
            await using (var update = new IntegrationDbContext())
            {
                try
                {
                    await update.JsonDocuments.Where(r => r.Id == id).ExecuteUpdateAsync(setter);
                    actual = "succeeded";
                }
                catch (PostgresException raised)
                {
                    actual = raised.SqlState;
                }
                catch (InvalidOperationException refusal) when (refusal.Message.Contains("inside a JSON column"))
                {
                    actual = "refused";
                }
            }

            if (actual != expected) outcomes.Add($"  {family}: {actual}, expected {expected}");
            try
            {
                if (!afterwards(await Reload(id))) outcomes.Add($"  {family}: the row loads, but not with the value expected after '{actual}'");
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or System.Text.Json.JsonException or NullReferenceException)
            {
                outcomes.Add($"  {family}: the row no longer loads after '{actual}': {e.GetType().Name}");
            }
        }
    }

    // -- The refusal keys off what the UPDATE writes, not off how the setter names the property --
    //
    // Until 9.0.0 the refusal matched the setter lambda: a parameter of an entity type followed by a
    // plain member chain. A join and EF.Property reached the same jsonb_set(…, to_jsonb(@p)) without
    // being refused, and the row was corrupted. The refusal now reads the translated setter itself.

    private static readonly StringSet Seeded = StringSet.From("seed");

    private static async Task SeedGuardRow(int id)
    {
        await using var write = new IntegrationDbContext();
        write.UpdateGuardRows.Add(new UpdateGuardRow
        {
            Id    = id,
            Doc   = new UpdateGuardDoc { Tags = Seeded, Inner = new UpdateGuardInner { Tags = Seeded } },
            Plain = new UpdateGuardDoc { Tags = Seeded, Inner = new UpdateGuardInner { Tags = Seeded } }
        });
        write.UpdateGuardNotes.Add(new UpdateGuardNote { Id = id, RowId = id });
        await write.SaveChangesAsync();
    }

    /// <summary>Loads the row in full — that this still works is the assertion that matters.</summary>
    private static async Task<UpdateGuardRow> ReloadGuardRow(int id)
    {
        await using var read = new IntegrationDbContext();
        return await read.UpdateGuardRows.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    private static async Task AssertRefusedAndIntact(int id, Func<IntegrationDbContext, Task> update, string path)
    {
        await using (var context = new IntegrationDbContext())
        {
            var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => update(context));
            StringAssert.Contains(refusal.Message, $"'{path}'");
            StringAssert.Contains(refusal.Message, "to_jsonb");
        }

        var row = await ReloadGuardRow(id);
        Assert.AreEqual(Seeded, row.Doc.Tags);
        Assert.AreEqual(Seeded, row.Doc.Inner.Tags);
    }

    [TestMethod]
    public async Task AValueSetReachedThroughAJoin_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9611);

        await AssertRefusedAndIntact(9611, context => context.UpdateGuardRows
           .Join(context.UpdateGuardNotes, r => r.Id, n => n.RowId, (r, n) => new { r, n })
           .Where(x => x.r.Id == 9611)
           .ExecuteUpdateAsync(s => s.SetProperty(x => x.r.Doc.Tags, StringSet.From("joined"))), "Doc.Tags");
    }

    [TestMethod]
    public async Task AValueSetNamedThroughEFProperty_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9612);

        await AssertRefusedAndIntact(9612, context => context.UpdateGuardRows
           .Where(r => r.Id == 9612)
           .ExecuteUpdateAsync(s => s.SetProperty(r => EF.Property<StringSet>(r.Doc, "Tags"), StringSet.From("named"))), "Doc.Tags");
    }

    [TestMethod]
    public async Task ANestedValueSetInsideTheDocument_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9613);

        await AssertRefusedAndIntact(9613, context => context.UpdateGuardRows
           .Where(r => r.Id == 9613)
           .ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Inner.Tags, StringSet.From("nested"))), "Doc.Inner.Tags");
    }

    [TestMethod]
    public async Task AComputedValueSetSetter_IsRefused_AndTheRowStillLoads()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9614);

        // A column rather than a parameter: to_jsonb of the native array, the same JSON array.
        await AssertRefusedAndIntact(9614, context => context.UpdateGuardRows
           .Where(r => r.Id == 9614)
           .ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Tags, r => r.Plain.Tags)), "Doc.Tags");
    }

    [TestMethod]
    public async Task AWholeComplexPropertyContainingASet_IsStillUpdatable()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9615);

        // EF serializes a complex value itself, through the plugin's JSON writer — the set arrives as
        // its literal string, which is what the document holds.
        var inner = new UpdateGuardInner { Tags = StringSet.From("b", "a") };
        await using (var update = new IntegrationDbContext())
            await update.UpdateGuardRows.Where(r => r.Id == 9615).ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Inner, inner));

        var row = await ReloadGuardRow(9615);
        Assert.AreEqual(StringSet.From("a", "b"), row.Doc.Inner.Tags);
        Assert.AreEqual(Seeded, row.Doc.Tags);

        await using var query = new IntegrationDbContext();
        Assert.AreEqual(1, await query.UpdateGuardRows.CountAsync(r => r.Id == 9615 && r.Doc.Inner.Tags.Contains("b")));
    }

    [TestMethod]
    public async Task TheSameComplexTypeOutsideAJsonColumn_IsStillUpdatable()
    {
        ContainerLifecycle.RequireDatabase();
        await SeedGuardRow(9616);

        // UpdateGuardDoc is also mapped inside the document. A refusal resolved by CLR type would take
        // these setters with it; one reading the translated setter sees plain array columns.
        var tags = StringSet.From("y", "x");
        await using (var update = new IntegrationDbContext())
        {
            await update.UpdateGuardRows.Where(r => r.Id == 9616).ExecuteUpdateAsync(s => s
               .SetProperty(r => r.Plain.Tags, tags)
               .SetProperty(r => r.Plain.Inner.Tags, r => r.Plain.Tags.Remove("seed")));
        }

        var row = await ReloadGuardRow(9616);
        Assert.AreEqual(tags, row.Plain.Tags);
        Assert.AreEqual(StringSet.Empty, row.Plain.Inner.Tags);
        Assert.AreEqual(Seeded, row.Doc.Tags);
    }
}
