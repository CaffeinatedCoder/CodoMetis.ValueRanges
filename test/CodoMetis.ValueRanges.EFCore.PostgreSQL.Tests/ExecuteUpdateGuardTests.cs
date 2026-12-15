using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

public sealed class UpdateRow
{
    public int Id { get; set; }
    public StringSet Codes { get; set; } = StringSet.Empty;
    public StringSet? MaybeCodes { get; set; }
    public DateTimeRange Window { get; set; } = DateTimeRange.Empty;
    public DateTimeRange? MaybeWindow { get; set; }
    public DateRangeSet Closed { get; set; } = DateRangeSet.Empty;
    public DateRangeSet? MaybeClosed { get; set; }
    public UpdateDoc Doc { get; set; } = new();
    public UpdateDoc? MaybeDoc { get; set; }
}

public sealed class UpdateDoc
{
    public StringSet Tags { get; set; } = StringSet.Empty;
    public StringSet? MaybeTags { get; set; }

    /// <summary>A value set a value converter stores as text of its own (#1025).</summary>
    public StringSet ConvTags { get; set; } = StringSet.Empty;

    /// <summary>A type of the consumer's that a value converter stores through the library's set mapping (#1025).</summary>
    public UpdateTagList ListedTags { get; set; } = new(StringSet.Empty);

    public DateTimeRange Period { get; set; } = DateTimeRange.Empty;
    public DateTimeRange Other { get; set; } = DateTimeRange.Empty;
    public DateTimeRange? MaybePeriod { get; set; }
    public DateRangeSet Blocks { get; set; } = DateRangeSet.Empty;
    public DateRangeSet? MaybeBlocks { get; set; }
    public Float64Range Ratio { get; set; } = Float64Range.Empty;
    public Float64Range? MaybeRatio { get; set; }
    public Float64RangeSet Ratios { get; set; } = Float64RangeSet.Empty;
    public Float64RangeSet? MaybeRatios { get; set; }
    public UpdateNested Nested { get; set; } = new();
    public UpdateNested? MaybeNested { get; set; }
}

/// <summary>A type of the consumer's that wraps a value set, stored through a value converter to the set.</summary>
public sealed record UpdateTagList(StringSet Tags);

public sealed class UpdateNested
{
    public StringSet Flags { get; set; } = StringSet.Empty;
    public DateTimeRange Span { get; set; } = DateTimeRange.Empty;
    public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
}

public sealed class UpdateTestContext(params IInterceptor[] interceptors) : DbContext
{
    public DbSet<UpdateRow> Rows => Set<UpdateRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            "Host=localhost;Database=valueranges_tests;Username=postgres",
            npgsql => npgsql.UseValueRanges()).AddInterceptors(interceptors);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.Entity<UpdateRow>().ComplexProperty(r => r.Doc, doc =>
        {
            doc.ToJson();
            doc.ComplexProperty(d => d.Nested);
            doc.ComplexProperty(d => d.MaybeNested);
            doc.Property(d => d.ConvTags).HasConversion(v => "T" + v.ToString(), t => StringSet.Parse(t.Substring(1), null));
            doc.Property(d => d.ListedTags).HasConversion(v => v.Tags, t => new UpdateTagList(t));
        });
        modelBuilder.Entity<UpdateRow>().ComplexProperty(r => r.MaybeDoc, doc =>
        {
            doc.ToJson();
            doc.ComplexProperty(d => d.Nested);
            doc.ComplexProperty(d => d.MaybeNested);
        });
    }
}

/// <summary>
/// <c>ExecuteUpdate</c> setting a value set inside a JSON column is refused while the command is built —
/// no database needed, the refusal comes before a connection. What stays allowed is exercised against a
/// live server in <c>ExecuteUpdateJsonTests</c> (integration).
/// </summary>
/// <remarks>
/// EF Core writes such a setter with <c>jsonb_set(doc, path, to_jsonb(@p))</c>, binding the set's
/// PostgreSQL array: the document then holds a JSON array where the reader expects the set's literal
/// string, the update reports success, and the row no longer loads.
/// </remarks>
[TestClass]
public sealed class ExecuteUpdateGuardTests
{
    [TestMethod]
    public void AValueSetInsideAJsonColumn_IsRefused()
    {
        using var context = new UpdateTestContext();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, StringSet.From("a"))));

        StringAssert.Contains(refusal.Message, "'Doc.Tags'");
        StringAssert.Contains(refusal.Message, "SaveChanges");
    }

    [TestMethod]
    public void AValueSetInANestedComplexTypeOfAJsonColumn_IsRefused()
    {
        using var context = new UpdateTestContext();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Nested.Flags, StringSet.From("a"))));

        StringAssert.Contains(refusal.Message, "'Doc.Nested.Flags'");
    }

    /// <summary>
    /// A value set a value converter stores as text of its own is written as that text, which <c>to_jsonb</c> writes as
    /// a JSON string, the form the document holds: a setter of it is not refused, whatever its value is (#1025). The
    /// refusal is for the set's PostgreSQL array, which its own mapping binds; the plain set beside it stays refused.
    /// </summary>
    [TestMethod]
    public void AValueSetAConverterStoresAsText_InsideAJsonColumn_IsNotRefused_WhereAPlainOneIs()
    {
        var tags = StringSet.From("a");
        foreach (var (name, update) in new (string, Action<UpdateTestContext>)[]
                 {
                     ("a parameter", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.ConvTags, tags))),
                     ("a scalar subquery", c => c.Rows.ExecuteUpdate(
                         s => s.SetProperty(r => r.Doc.ConvTags, r => c.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.ConvTags).First() ?? StringSet.Empty)))
                 })
        {
            using var context = new UpdateTestContext(new StopBeforeTheCommand());
            StringAssert.StartsWith(Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name).Message, "UPDATE", name);
        }

        using var plain = new UpdateTestContext(new StopBeforeTheCommand());
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => plain.Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Tags, r => plain.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.Tags).First() ?? StringSet.Empty)));
        StringAssert.Contains(refusal.Message, "'Doc.Tags' inside a JSON column.");
        StringAssert.Contains(refusal.Message, ArrayReason);
    }

    /// <summary>
    /// A type of the consumer's whose value converter goes through the library's set mapping is written as the set's
    /// array, which <c>to_jsonb</c> turns into a JSON array where the document holds the set's literal: it is refused as
    /// a set is, although its CLR type is not one (#1025). A parameter of it is not asked here: EF Core 11 fails to
    /// serialize it before any SQL is built (<c>InvalidCastException</c>, <c>string[]</c> to <c>StringSet</c>).
    /// </summary>
    [TestMethod]
    public void ATypeAConverterStoresThroughASetMapping_InsideAJsonColumn_IsRefused()
    {
        var listed = new UpdateTagList(StringSet.From("a"));
        foreach (var (name, update) in new (string, Action<UpdateTestContext>)[]
                 {
                     ("a scalar subquery", c => c.Rows.ExecuteUpdate(
                         s => s.SetProperty(r => r.Doc.ListedTags, r => c.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.ListedTags).First() ?? listed)))
                 })
        {
            using var context = new UpdateTestContext(new StopBeforeTheCommand());
            var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name);
            StringAssert.Contains(refusal.Message, "'Doc.ListedTags' inside a JSON column.", name);
            StringAssert.Contains(refusal.Message, ArrayReason, name);
        }
    }

    // -- Null gets its own message (#57, #327); what PostgreSQL does with each is measured in ExecuteUpdateJsonTests --
    //
    // Until 10.0.0 a value that may be null on some row was refused for a second reason, "writes NULL as
    // the whole document": jsonb_set returned NULL for a NULL value. Npgsql 11 writes such a value through
    // jsonb_set_lax, or coalesces it to JSON null, so the null outcome is right and only the JSON array is
    // refused (#289).

    private const string ArrayReason = "stores a JSON array";
    private const string NullReason  = "the property is not nullable";

    // Since 11.0.0 a null is a typed NULL (#327), which jsonb_set_lax writes as JSON null: on a nullable property it
    // runs (ExecuteUpdateJsonTests, #72), and on one that is not nullable it is refused, as the row would not load.

    [TestMethod]
    public void ANullConstant_IntoAValueSetThatIsNotNullable_IsRefused()
        => AssertNullRefusal("'Doc.Tags'", () => new UpdateTestContext().Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, (StringSet)null!)));

    [TestMethod]
    public void ANullParameter_IntoAValueSetThatIsNotNullable_IsRefused()
    {
        StringSet none = null!;
        AssertNullRefusal("'Doc.Tags'", () => new UpdateTestContext().Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, none)));
    }

    /// <summary>The path is followed through the nested complex type to the property it names.</summary>
    [TestMethod]
    public void ANull_IntoANestedValueSetThatIsNotNullable_IsRefused()
        => AssertNullRefusal("'Doc.Nested.Flags'", () => new UpdateTestContext().Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Nested.Flags, (StringSet)null!)));

    [TestMethod]
    public void ANull_IntoARangeThatIsNotNullable_IsRefused()
        => AssertNullRefusal("'Doc.Period'", () => new UpdateTestContext().Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, (DateTimeRange)null!)));

    /// <summary>
    /// A NULL behind a conditional is written on the rows where the condition holds, so it is refused as a NULL
    /// constant is (#732): it wrote JSON null into the required property, and the row no longer loaded.
    /// </summary>
    [TestMethod]
    public void ANullBranch_IntoARangeThatIsNotNullable_IsRefused()
    {
        AssertNullRefusal("'Doc.Period'", () => new UpdateTestContext().Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? null! : r.Doc.Period)));
        AssertNullRefusal("'Doc.Period'", () => new UpdateTestContext().Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? r.Doc.Period : null!)));
    }

    /// <summary>
    /// A null into a nullable property is sent as <c>'null'::jsonb</c>, not as the typed <c>NULL</c> the mapping writes:
    /// PostgreSQL's <c>jsonb_set_lax</c> fails on a constant <c>NULL</c> from the second row on (#800,
    /// <c>ExecuteUpdateJsonTests</c> runs it over several rows).
    /// </summary>
    [TestMethod]
    public void ANull_IntoANullableProperty_IsWrittenAsTheJsonNullLiteral()
    {
        StringSet?     noTags   = null;
        DateTimeRange? noPeriod = null;

        foreach (var update in new Action<UpdateTestContext>[]
                 {
                     c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeTags, (StringSet?)null)),
                     c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeTags, noTags)),
                     c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybePeriod, (DateTimeRange?)null)),
                     c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybePeriod, noPeriod)),
                     c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeBlocks, (DateRangeSet?)null))
                 })
        {
            using var context = new UpdateTestContext(new StopBeforeTheCommand());
            var sql = Assert.ThrowsExactly<InvalidOperationException>(() => update(context)).Message;

            StringAssert.StartsWith(sql, "UPDATE");
            StringAssert.Contains(sql, "'null'::jsonb)");
            Assert.IsFalse(sql.Contains("to_jsonb(NULL"), sql);
        }
    }

    /// <summary>A conditional with no NULL branch writes a value on every row, and is not refused.</summary>
    [TestMethod]
    public void AConditionalWithoutANullBranch_IntoARange_IsNotRefused()
    {
        var some = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => new UpdateTestContext(new StopBeforeTheCommand()).Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? some : r.Doc.Period)));
        StringAssert.StartsWith(refusal.Message, "UPDATE");
    }

    /// <summary>
    /// A value the model does not prove non-null, a nullable column, a nullable property of the document or a subquery
    /// that may find no row, is NULL on some rows, where it writes JSON null into the required property (#787). The
    /// update succeeded and the row no longer loaded.
    /// </summary>
    [TestMethod]
    public void AValueThatMayBeNull_IntoARangeOrRangeSetThatIsNotNullable_IsRefused()
    {
        var some = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
        var updates = new (string Name, string Property, Action<UpdateTestContext> Update)[]
        {
            ("nullable column", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeWindow!))),
            ("nullable column, range set", "'Doc.Blocks'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Blocks, r => r.MaybeClosed!))),
            ("nullable property of the document", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.MaybePeriod!))),
            ("nullable property of the document, range set", "'Doc.Blocks'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Blocks, r => r.Doc.MaybeBlocks!))),
            // A float range copied so is behind the float guard's test, CASE WHEN … THEN to_jsonb(<raise>) ELSE r."Doc" ->
            // 'MaybeRatio' END, as a date range is behind the last-day test; main wrote JSON null and the row no longer
            // loaded (#939).
            ("nullable property of the document, float range", "'Doc.Ratio'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Ratio, r => r.Doc.MaybeRatio!))),
            ("nullable property of the document, float range set", "'Doc.Ratios'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Ratios, r => r.Doc.MaybeRatios!))),
            ("subquery", "'Doc.Period'", c => c.Rows.ExecuteUpdate(
                s => s.SetProperty(r => r.Doc.Period, r => c.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Window).FirstOrDefault()!))),
            ("nullable column in a branch", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? r.MaybeWindow! : r.Window))),
            ("operator over a nullable column", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Window.Intersect(r.MaybeWindow!)))),
            ("COALESCE of two nullable values", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => (r.MaybeWindow ?? r.Doc.MaybePeriod)!))),
            ("null test of another value", "'Doc.Period'", c => c.Rows.ExecuteUpdate(
                s => s.SetProperty(r => r.Doc.Period, r => r.Doc.MaybePeriod == null ? some : r.MaybeWindow!))),
            // A required property read through a nullable complex type or out of a nullable JSON column leads nowhere
            // on the rows where that is null (#792).
            ("required property of a nullable complex type", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.MaybeNested!.Span))),
            ("required property of a nullable complex type, range set", "'Doc.Blocks'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Blocks, r => r.Doc.MaybeNested!.Days))),
            ("required property of a nullable JSON column", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeDoc!.Period))),
            ("required property of a nullable JSON column, range set", "'Doc.Blocks'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Blocks, r => r.MaybeDoc!.Blocks))),
            ("nested property of a nullable JSON column", "'Doc.Nested.Span'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Nested.Span, r => r.MaybeDoc!.Nested.Span))),
            ("nullable complex type of a nullable JSON column", "'Doc.Period'", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeDoc!.MaybeNested!.Span))),
            // A value set a converter stores as text is written as that text, not refused as an array (#1025), so a NULL of it
            // is refused as one of a range is.
            ("subquery, a value set a converter stores as text", "'Doc.ConvTags'", c => c.Rows.ExecuteUpdate(
                s => s.SetProperty(r => r.Doc.ConvTags, r => c.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.ConvTags).FirstOrDefault()!)))
        };

        var failures = new List<string>();
        foreach (var (name, property, update) in updates)
        {
            using var context = new UpdateTestContext(new StopBeforeTheCommand());
            var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name);

            if (!refusal.Message.Contains(property + " inside a JSON column to null") || !refusal.Message.Contains(NullReason) || !refusal.Message.Contains("??"))
                failures.Add($"{name}: {refusal.Message}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// What the model proves non-null still runs: a required column or property, a value behind <c>??</c> or a null
    /// test of itself, and any of the refused values written into a nullable property.
    /// </summary>
    [TestMethod]
    public void AValueTheModelProvesNonNull_OrANullablePropertyAsTheTarget_IsNotRefused()
    {
        var some = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
        var updates = new (string Name, Action<UpdateTestContext> Update)[]
        {
            ("required column", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Window))),
            ("required column, range set", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Blocks, r => r.Closed))),
            ("required property of the document", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.Other))),
            ("operator over required values", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Window.Intersect(r.Doc.Other).Intersect(some)))),
            ("nullable column behind ??", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeWindow ?? DateTimeRange.Empty))),
            ("nullable property behind ?? a column", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.MaybePeriod ?? r.Window))),
            ("nullable column behind its own null test", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeWindow == null ? some : r.MaybeWindow))),
            ("nullable column behind its own not-null test", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeWindow != null ? r.MaybeWindow : some))),
            ("nullable column into a nullable property", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybePeriod, r => r.MaybeWindow))),
            ("nullable property into a nullable property, range set", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeBlocks, r => r.MaybeClosed))),
            ("required property of a required complex type", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.Nested.Span))),
            ("required property of a nullable complex type behind ??", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.Doc.MaybeNested!.Span ?? some))),
            ("required property of a nullable JSON column behind ??", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Period, r => r.MaybeDoc!.Period ?? some))),
            ("required property of a nullable complex type into a nullable property", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybePeriod, r => r.Doc.MaybeNested!.Span))),
            ("a property of a nullable JSON column set from a required one", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.MaybeDoc!.Period, r => r.Doc.Period)))
        };

        var failures = new List<string>();
        foreach (var (name, update) in updates)
        {
            using var context = new UpdateTestContext(new StopBeforeTheCommand());
            var stopped = Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name);
            if (!stopped.Message.StartsWith("UPDATE", StringComparison.Ordinal)) failures.Add($"{name}: {stopped.Message}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void AConditionalWithANullBranch_IsRefusedForTheJsonArrayOnly()
    {
        var some = StringSet.From("a");
        AssertMaybeNullRefusal(() => new UpdateTestContext().Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.MaybeTags, r => r.Id > 0 ? null : some)));
    }

    [TestMethod]
    public void ANullableColumn_IsRefusedForTheJsonArrayOnly()
        => AssertMaybeNullRefusal(() => new UpdateTestContext().Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.MaybeTags, r => r.MaybeCodes)));

    [TestMethod]
    public void ARequiredColumn_IsRefusedForTheJsonArrayOnly()
    {
        using var context = new UpdateTestContext();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, r => r.Codes)));

        StringAssert.Contains(refusal.Message, ArrayReason);
        Assert.IsFalse(refusal.Message.Contains(NullReason), refusal.Message);
    }

    /// <summary>Stops a command that got past the guards before it reaches a connection, with its SQL as the message.</summary>
    private sealed class StopBeforeTheCommand : DbCommandInterceptor
    {
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
            => throw new InvalidOperationException(result.CommandText);
    }

    private static void AssertNullRefusal(string property, Action update)
    {
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(update);

        StringAssert.Contains(refusal.Message, property + " inside a JSON column to null");
        StringAssert.Contains(refusal.Message, NullReason);
        Assert.IsFalse(refusal.Message.Contains(ArrayReason), refusal.Message);
    }

    private static void AssertMaybeNullRefusal(Action update)
    {
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(update);

        StringAssert.Contains(refusal.Message, "'Doc.MaybeTags' inside a JSON column.");
        StringAssert.Contains(refusal.Message, ArrayReason);
        Assert.IsFalse(refusal.Message.Contains(NullReason), refusal.Message);
    }
}
