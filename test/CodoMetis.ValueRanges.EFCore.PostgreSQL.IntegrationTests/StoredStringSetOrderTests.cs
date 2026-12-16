using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A string set 10.x stored, in a <c>text[]</c> column and inside a JSON column, and the two statements
/// <c>docs/migration.md#rewrite-stored-string-sets-that-are-in-the-old-order</c> gives to rewrite it
/// (#479, #580). The statements are read from the guide, so what runs here is what a reader copies.
/// </summary>
/// <remarks>
/// <para>
/// Until 11.0.0 a string set sorted by UTF-16 code unit, which puts a character at or above U+10000
/// before one from U+E000 to U+FFFF. A row from then holds <c>{a,😀,｡}</c>, and 11.0.0 writes
/// <c>{a,｡,😀}</c>. Loading sorts the set, so memory never sees the difference. The database does:
/// <c>=</c> compares arrays element by element, in a column and in a literal cast out of a document
/// alike. The guide said a set inside a JSON column needed no update, which holds for loading only.
/// </para>
/// <para>
/// Each test has a database of its own, because the statements run over the whole table.
/// </para>
/// </remarks>
[TestClass]
public sealed class StoredStringSetOrderTests
{
    private const string Section = "### Rewrite stored string sets that are in the old order";

    // U+FF61 sorts after U+1F600 by UTF-16 code unit and before it by code point.
    private const string OldOrderLiteral = "{a,\U0001F600,｡}";
    private static readonly StringSet TheSet = StringSet.From("a", "\U0001F600", "｡");

    // Elements PostgreSQL quotes in its own output, which the rewrite must hand back readable.
    private static readonly StringSet Awkward = StringSet.From("", " a", "b c", "NULL", "x,y", "{z}", "q\"r", "s\\t");

    [TestMethod]
    public async Task ATextArrayColumn_InTheOldOrder_IsRewrittenByTheGuidesStatement()
    {
        var connectionString = await Seeded();
        await using var db = new OrderContext(connectionString);

        Assert.AreEqual(TheSet, (await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == 1)).Tags, "Loading sorts the set.");
        Assert.AreEqual(0, await db.Bookings.CountAsync(b => b.Id == 1 && b.Tags == TheSet), "== against the old-order row, before the rewrite.");
        Assert.AreEqual(1, await db.Bookings.CountAsync(b => b.Id == 1 && b.Tags.Contains("｡")), "Contains does not depend on the order.");

        Assert.AreEqual(1, await db.Database.ExecuteSqlRawAsync(Escaped(GuideStatements()[0])), "The statement touches only the row whose order changes.");

        Assert.AreEqual(1, await db.Bookings.CountAsync(b => b.Id == 1 && b.Tags == TheSet), "== after the rewrite.");
        Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(Escaped(GuideStatements()[0])), "A second run finds nothing.");
        await AssertRowsLoadAsStored(db);
    }

    [TestMethod]
    public async Task AStringSetInAJsonColumn_InTheOldOrder_IsRewrittenByTheGuidesStatement()
    {
        var connectionString = await Seeded();
        await using var db = new OrderContext(connectionString);
        var others = await Documents(connectionString, "\"Id\" <> 1");

        Assert.AreEqual(TheSet, (await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == 1)).Doc.Tags, "Loading sorts the set.");
        Assert.AreEqual(0, await db.Bookings.CountAsync(b => b.Id == 1 && b.Doc.Tags == TheSet), "== against the old-order document, before the rewrite.");
        Assert.AreEqual(1, await db.Bookings.CountAsync(b => b.Id == 1 && b.Doc.Tags.Contains("｡")), "Contains does not depend on the order.");

        Assert.AreEqual(1, await db.Database.ExecuteSqlRawAsync(Escaped(GuideStatements()[1])), "The statement touches only the document whose order changes.");

        Assert.AreEqual(1, await db.Bookings.CountAsync(b => b.Id == 1 && b.Doc.Tags == TheSet), "== after the rewrite.");
        Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(Escaped(GuideStatements()[1])), "A second run finds nothing.");
        CollectionAssert.AreEqual(others, await Documents(connectionString, "\"Id\" <> 1"), "Another document changed.");

        // The nested property is still in the old order: the statement names one path.
        Assert.AreEqual(0, await db.Bookings.CountAsync(b => b.Id == 1 && b.Doc.Inner.Tags == TheSet), "== against the nested set, before its rewrite.");
        var nested = GuideStatements()[1].Replace("'{Tags}'", "'{Inner,Tags}'");
        Assert.AreEqual(1, await db.Database.ExecuteSqlRawAsync(Escaped(nested)), "The nested path touches only the document whose order changes.");
        Assert.AreEqual(1, await db.Bookings.CountAsync(b => b.Id == 1 && b.Doc.Inner.Tags == TheSet), "== against the nested set, after its rewrite.");

        await AssertRowsLoadAsStored(db);
    }

    [TestMethod]
    public async Task AStringSetInAJsonCollection_InTheOldOrder_IsRewrittenByTheGuidesCollectionStatement_AndNotByTheDocumentStatement()
    {
        var connectionString = await Seeded();
        await using var db = new OrderContext(connectionString);
        var others = await Scalar(connectionString, "SELECT string_agg(doc::text, ';' ORDER BY \"Id\") FROM collection_bookings WHERE \"Id\" <> 1");

        Assert.AreEqual(OldOrderLiteral, await Scalar(connectionString, "SELECT doc -> 0 ->> 'Tags' FROM collection_bookings WHERE \"Id\" = 1"), "The element as 10.x stored it.");
        Assert.AreEqual(TheSet, (await db.CollectionBookings.AsNoTracking().SingleAsync(b => b.Id == 1)).Items[0].Tags, "Loading sorts the set.");

        // The path of the document statement finds nothing in an array, as the guide says.
        Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(Escaped(GuideStatements()[1].Replace("bookings", "collection_bookings"))), "The document statement over a collection.");
        Assert.AreEqual(OldOrderLiteral, await Scalar(connectionString, "SELECT doc -> 0 ->> 'Tags' FROM collection_bookings WHERE \"Id\" = 1"), "Still in the old order.");

        var statement = Escaped(GuideStatements()[2].Replace("bookings", "collection_bookings"));
        Assert.AreEqual(1, await db.Database.ExecuteSqlRawAsync(statement), "The statement touches only the document with an element in the old order.");
        Assert.AreEqual(TheSet.ToString(), await Scalar(connectionString, "SELECT doc -> 0 ->> 'Tags' FROM collection_bookings WHERE \"Id\" = 1"), "The element, rewritten.");
        Assert.AreEqual(0, await db.Database.ExecuteSqlRawAsync(statement), "A second run finds nothing.");
        Assert.AreEqual(others, await Scalar(connectionString, "SELECT string_agg(doc::text, ';' ORDER BY \"Id\") FROM collection_bookings WHERE \"Id\" <> 1"), "Another document changed.");

        var rows = await db.CollectionBookings.AsNoTracking().OrderBy(b => b.Id).ToListAsync();
        CollectionAssert.AreEqual(new[] { TheSet, TheSet, StringSet.Empty }, rows[0].Items.Select(i => i.Tags).ToArray(), "Row 1 keeps its elements, in order.");
        CollectionAssert.AreEqual(new[] { Awkward, TheSet }, rows[1].Items.Select(i => i.Tags).ToArray(), "Row 2.");
        Assert.IsEmpty(rows[2].Items, "Row 3, an empty collection.");
    }

    [TestMethod]
    public async Task SavingTheEntity_RewritesTheSet_OnlyWhereTheGuideSaysSo()
    {
        var connectionString = await Seeded();

        await using (var db = new OrderContext(connectionString))
        {
            var booking = await db.Bookings.SingleAsync(b => b.Id == 1);
            booking.Note = "changed";
            booking.Doc.Note = "changed";
            await db.SaveChangesAsync();

            var owned = await db.OwnedBookings.SingleAsync(b => b.Id == 1);
            owned.Doc.Note = "changed";
            await db.SaveChangesAsync();
        }

        var column   = await Scalar(connectionString, "SELECT tags::text FROM bookings WHERE \"Id\" = 1");
        var complex  = await Scalar(connectionString, "SELECT doc #>> '{Tags}' FROM bookings WHERE \"Id\" = 1");
        var ownedDoc = await Scalar(connectionString, "SELECT doc #>> '{Tags}' FROM owned_bookings WHERE \"Id\" = 1");

        // A complex-type document is written whole, from the loaded and so sorted set. The column and
        // the owned document are not written: the loaded set equals the stored one.
        Assert.AreEqual(TheSet.ToString(), complex, "The complex-type document, after a change to another of its properties.");
        Assert.AreEqual(OldOrderLiteral, column, "The text[] column, after a change to another column.");
        Assert.AreEqual(OldOrderLiteral, ownedDoc, "The owned document, after a change to another of its properties.");
    }

    private static async Task AssertRowsLoadAsStored(OrderContext db)
    {
        var rows = await db.Bookings.AsNoTracking().OrderBy(b => b.Id).ToListAsync();
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, rows.Select(r => r.Id).ToArray());

        StringSet[] expected = [TheSet, TheSet, Awkward, StringSet.Empty];
        for (var index = 0; index < rows.Count; index++)
        {
            Assert.AreEqual(expected[index], rows[index].Tags, $"row {rows[index].Id}: the column");
            Assert.AreEqual(expected[index], rows[index].Doc.Tags, $"row {rows[index].Id}: the document");
            Assert.AreEqual(expected[index], rows[index].Doc.Inner.Tags, $"row {rows[index].Id}: the nested document");
        }

        Assert.IsNull(rows[2].Doc.MaybeTags);
    }

    /// <summary>
    /// Four rows: 1 as 10.x stored it, 2 the same set as 11.0.0 stores it, 3 a set of elements that need
    /// quoting and a <c>null</c> set beside it, 4 empty sets.
    /// </summary>
    private static async Task<string> Seeded()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("stored_string_set_order");

        await using var db = new OrderContext(connectionString);
        await db.Database.EnsureCreatedAsync();

        StringSet[] sets = [TheSet, TheSet, Awkward, StringSet.Empty];
        for (var index = 0; index < sets.Length; index++)
        {
            db.Bookings.Add(new Booking { Id = index + 1, Tags = sets[index], Doc = new Document { Tags = sets[index], MaybeTags = index == 2 ? null : sets[index], Inner = new Inner { Tags = sets[index] } } });
            db.OwnedBookings.Add(new OwnedBooking { Id = index + 1, Doc = new OwnedDocument { Tags = sets[index] } });
        }

        db.CollectionBookings.Add(new CollectionBooking { Id = 1, Items = [new Element { Tags = TheSet }, new Element { Tags = TheSet }, new Element { Tags = StringSet.Empty }] });
        db.CollectionBookings.Add(new CollectionBooking { Id = 2, Items = [new Element { Tags = Awkward }, new Element { Tags = TheSet }] });
        db.CollectionBookings.Add(new CollectionBooking { Id = 3, Items = [] });

        await db.SaveChangesAsync();

        // Element 0 of collection row 1 as 10.x wrote it.
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE collection_bookings SET doc = jsonb_set(doc, '{{0,Tags}}', to_jsonb(@p0::text)) WHERE \"Id\" = 1",
            OldOrderLiteral);

        // Row 1 as 10.x wrote it.
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE bookings SET tags = @p0::text[],
                   doc = jsonb_set(jsonb_set(jsonb_set(doc, '{{Tags}}', to_jsonb(@p0::text)), '{{MaybeTags}}', to_jsonb(@p0::text)), '{{Inner,Tags}}', to_jsonb(@p0::text))
            WHERE "Id" = 1;
            UPDATE owned_bookings SET doc = jsonb_set(doc, '{{Tags}}', to_jsonb(@p0::text)) WHERE "Id" = 1;
            """,
            OldOrderLiteral);

        return connectionString;
    }

    /// <summary>The <c>sql</c> blocks of the guide's section, in order: the column's statement, the document's, then the collection's.</summary>
    private static List<string> GuideStatements()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "migration.md"));
        var start = guide.IndexOf(Section, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"docs/migration.md has no '{Section}'.");
        var end   = guide.IndexOf("\n### ", start + Section.Length, StringComparison.Ordinal);
        var body  = guide[start..(end < 0 ? guide.Length : end)];

        var statements = new List<string>();
        for (var open = body.IndexOf("```sql\n", StringComparison.Ordinal); open >= 0; open = body.IndexOf("```sql\n", open + 1, StringComparison.Ordinal))
        {
            var from = open + "```sql\n".Length;
            statements.Add(body[from..body.IndexOf("```", from, StringComparison.Ordinal)]);
        }

        Assert.HasCount(3, statements, "The section should give one statement for a text[] column, one for a JSON document and one for a JSON collection.");
        return statements;
    }

    /// <summary><c>ExecuteSqlRaw</c> reads braces as format items.</summary>
    private static string Escaped(string sql) => sql.Replace("{", "{{").Replace("}", "}}");

    private static async Task<List<string>> Documents(string connectionString, string where)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT doc::text FROM bookings WHERE {where} ORDER BY \"Id\"", connection);
        await using var reader  = await command.ExecuteReaderAsync();
        var documents = new List<string>();
        while (await reader.ReadAsync()) documents.Add(reader.GetString(0));
        return documents;
    }

    private static async Task<string?> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodoMetis.ValueRanges.slnx"))) return directory;
        throw new InvalidOperationException("No CodoMetis.ValueRanges.slnx above the test assembly.");
    }

    private sealed class Booking
    {
        public int Id { get; set; }
        public string Note { get; set; } = "";
        public StringSet Tags { get; set; } = StringSet.Empty;
        public Document Doc { get; set; } = new();
    }

    private sealed class Document
    {
        public string Note { get; set; } = "";
        public StringSet Tags { get; set; } = StringSet.Empty;
        public StringSet? MaybeTags { get; set; }
        public Inner Inner { get; set; } = new();
    }

    private sealed class Inner
    {
        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    private sealed class CollectionBooking
    {
        public int Id { get; set; }
        public List<Element> Items { get; set; } = [];
    }

    private sealed class Element
    {
        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    private sealed class OwnedBooking
    {
        public int Id { get; set; }
        public OwnedDocument Doc { get; set; } = new();
    }

    private sealed class OwnedDocument
    {
        public string Note { get; set; } = "";
        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    private sealed class OrderContext(string connectionString) : DbContext
    {
        public DbSet<Booking> Bookings => Set<Booking>();

        public DbSet<OwnedBooking> OwnedBookings => Set<OwnedBooking>();

        public DbSet<CollectionBooking> CollectionBookings => Set<CollectionBooking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        // The names the guide's statements use: bookings, tags, doc, Tags.
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Booking>(booking =>
            {
                booking.ToTable("bookings");
                booking.Property(b => b.Id).ValueGeneratedNever();
                booking.Property(b => b.Tags).HasColumnName("tags");
                booking.ComplexProperty(b => b.Doc, doc =>
                {
                    doc.ToJson("doc");
                    doc.ComplexProperty(d => d.Inner);
                });
            });

            modelBuilder.Entity<CollectionBooking>(booking =>
            {
                booking.ToTable("collection_bookings");
                booking.Property(b => b.Id).ValueGeneratedNever();
                booking.ComplexCollection(b => b.Items, items => items.ToJson("doc"));
            });

            modelBuilder.Entity<OwnedBooking>(booking =>
            {
                booking.ToTable("owned_bookings");
                booking.Property(b => b.Id).ValueGeneratedNever();
                booking.OwnsOne(b => b.Doc, doc => doc.ToJson("doc"));
            });
        }
    }
}
