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
    public RangeSet<DateRange, DateOnly> Closed { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
    public RangeSet<DateRange, DateOnly>? MaybeClosed { get; set; }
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
    public RangeSet<DateRange, DateOnly> Blocks { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
    public RangeSet<DateRange, DateOnly>? MaybeBlocks { get; set; }
    public Float64Range Ratio { get; set; } = Float64Range.Empty;
    public Float64Range? MaybeRatio { get; set; }
    public RangeSet<Float64Range, double> Ratios { get; set; } = RangeSet<Float64Range, double>.Empty;
    public RangeSet<Float64Range, double>? MaybeRatios { get; set; }
    public UpdateNested Nested { get; set; } = new();
    public UpdateNested? MaybeNested { get; set; }
}

/// <summary>A type of the consumer's that wraps a value set, stored through a value converter to the set.</summary>
public sealed record UpdateTagList(StringSet Tags);

public sealed class UpdateNested
{
    public StringSet Flags { get; set; } = StringSet.Empty;
    public DateTimeRange Span { get; set; } = DateTimeRange.Empty;
    public RangeSet<DateRange, DateOnly> Days { get; set; } = RangeSet<DateRange, DateOnly>.Empty;
}

/// <param name="postgresMajor">The PostgreSQL version Npgsql is told it targets; unset when omitted.</param>
/// <param name="interceptors">Interceptors for a test that reads the command a setter got past the guard with.</param>
public sealed class UpdateTestContext(int? postgresMajor = null, params IInterceptor[] interceptors) : DbContext
{
    public DbSet<UpdateRow> Rows => Set<UpdateRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            "Host=localhost;Database=valueranges_tests;Username=postgres",
            npgsql =>
            {
                npgsql.UseValueRanges();
                if (postgresMajor is { } major) npgsql.SetPostgresVersion(major, 0);
            }).AddInterceptors(interceptors);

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
/// <para>
/// EF Core writes such a setter with <c>jsonb_set(doc, path, to_jsonb(@p))</c>, binding the set's
/// PostgreSQL array: the document then holds a JSON array where the reader expects the set's literal
/// string, the update reports success, and the row no longer loads.
/// </para>
/// <para>
/// Every test runs once per shape Npgsql writes the setter in, and the refusal must name the property
/// path in both (#303). With the version unset (<c>null</c>), which Npgsql EF 10 takes for PostgreSQL 14,
/// every 10.x patch writes <c>jsonb_set</c>; Npgsql EF 10.0.3 wraps a value that may be null in
/// <c>COALESCE(…, 'null'::jsonb)</c>. With PostgreSQL 16 configured (<c>16</c>), Npgsql EF 10.0.3 writes
/// <c>jsonb_set_lax</c> (npgsql/efcore.pg#3855) — but 10.0.0–10.0.2 still write <c>jsonb_set</c>, so on
/// the 10.0.2 floor this repository pins, the second leg repeats the first. It exercises
/// <c>jsonb_set_lax</c> only where the test host resolves Npgsql EF 10.0.3 or later.
/// </para>
/// </remarks>
[TestClass]
public sealed class ExecuteUpdateGuardTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AValueSetInsideAJsonColumn_IsRefused(int? postgresMajor)
    {
        using var context = new UpdateTestContext(postgresMajor);

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, StringSet.From("a"))));

        StringAssert.Contains(refusal.Message, "'Doc.Tags'");
        StringAssert.Contains(refusal.Message, "SaveChanges");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AValueSetInANestedComplexTypeOfAJsonColumn_IsRefused(int? postgresMajor)
    {
        using var context = new UpdateTestContext(postgresMajor);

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
    [DataRow(null)]
    [DataRow(16)]
    public void AValueSetAConverterStoresAsText_InsideAJsonColumn_IsNotRefused_WhereAPlainOneIs(int? postgresMajor)
    {
        var tags = StringSet.From("a");
        foreach (var (name, update) in new (string, Action<UpdateTestContext>)[]
                 {
                     ("a parameter", c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.ConvTags, tags))),
                     ("a scalar subquery", c => c.Rows.ExecuteUpdate(
                         s => s.SetProperty(r => r.Doc.ConvTags, r => c.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.ConvTags).First() ?? StringSet.Empty)))
                 })
        {
            using var context = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());
            StringAssert.StartsWith(Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name).Message, "UPDATE", name);
        }

        using var plain = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => plain.Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Tags, r => plain.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.Tags).First() ?? StringSet.Empty)));
        StringAssert.Contains(refusal.Message, "'Doc.Tags' inside a JSON column.");
        StringAssert.Contains(refusal.Message, ArrayReason);
    }

    /// <summary>
    /// A type of the consumer's whose value converter goes through the library's set mapping is written as the set's
    /// array, which <c>to_jsonb</c> turns into a JSON array where the document holds the set's literal: it is refused as
    /// a set is, although its CLR type is not one (#1025). A parameter of it is not asked here: EF Core fails to
    /// serialize it before any SQL is built.
    /// </summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ATypeAConverterStoresThroughASetMapping_InsideAJsonColumn_IsRefused(int? postgresMajor)
    {
        var listed = new UpdateTagList(StringSet.From("a"));
        using var context = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => context.Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.ListedTags, r => context.Rows.Where(o => o.Id == r.Id + 1).Select(o => o.Doc.ListedTags).First() ?? listed)));
        StringAssert.Contains(refusal.Message, "'Doc.ListedTags' inside a JSON column.");
        StringAssert.Contains(refusal.Message, ArrayReason);
    }

    // -- Null gets its own message (#57); what PostgreSQL does with each is measured in ExecuteUpdateJsonTests --
    //
    // Until 10.1.0 a value that may be null on some row was refused for a second reason, "writes NULL as
    // the whole document": jsonb_set returns NULL for a NULL value. That holds before Npgsql EF 10.0.3 only,
    // which writes such a value through jsonb_set_lax or coalesces it to JSON null, so only the JSON array
    // is refused (#303).

    private const string ArrayReason = "stores a JSON array";
    private const string NullReason  = "cannot type the untyped NULL (42804)";

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ANullConstant_IsRefusedForWhatNullDoes(int? postgresMajor)
        => AssertNullRefusal(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeTags, (StringSet?)null)));

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ANullParameter_IsRefusedForWhatNullDoes(int? postgresMajor)
    {
        StringSet? none = null;
        AssertNullRefusal(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.MaybeTags, none)));
    }

    /// <summary>
    /// A value the model does not prove non-null, a nullable column, a nullable property of the document or a subquery
    /// that may find no row, is NULL on some rows, where it writes JSON null into the required property (#787). The
    /// update succeeded and the row no longer loaded.
    /// </summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AValueThatMayBeNull_IntoARangeOrRangeSetThatIsNotNullable_IsRefused(int? postgresMajor)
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
            using var context = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());
            var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name);

            if (!refusal.Message.Contains(property + " inside a JSON column to null") || !refusal.Message.Contains("the property is not nullable") || !refusal.Message.Contains("??"))
                failures.Add($"{name}: {refusal.Message}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// What the model proves non-null still runs: a required column or property, a value behind <c>??</c> or a null
    /// test of itself, and any of the refused values written into a nullable property.
    /// </summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AValueTheModelProvesNonNull_OrANullablePropertyAsTheTarget_IsNotRefused(int? postgresMajor)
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
            using var context = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());
            var stopped = Assert.ThrowsExactly<InvalidOperationException>(() => update(context), name);
            if (!stopped.Message.StartsWith("UPDATE", StringComparison.Ordinal)) failures.Add($"{name}: {stopped.Message}");
        }

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AConditionalWithANullBranch_IsRefusedForTheJsonArrayOnly(int? postgresMajor)
    {
        var some = StringSet.From("a");
        AssertMaybeNullRefusal(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.MaybeTags, r => r.Id > 0 ? null : some)));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ANullableColumn_IsRefusedForTheJsonArrayOnly(int? postgresMajor)
        => AssertMaybeNullRefusal(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.MaybeTags, r => r.MaybeCodes)));

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ARequiredColumn_IsRefusedForTheJsonArrayOnly(int? postgresMajor)
    {
        using var context = new UpdateTestContext(postgresMajor);

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Tags, r => r.Codes)));

        StringAssert.Contains(refusal.Message, ArrayReason);
        Assert.IsFalse(refusal.Message.Contains(NullReason), refusal.Message);
    }

    // -- A range that is not nullable: a NULL behind a condition is refused (#774, the port of #732) --
    //
    // A NULL constant into a range fails in Npgsql (42804). Behind a conditional the NULL is typed, so Npgsql EF
    // 10.0.3 and later write JSON null on the rows where the condition holds, into a property the row then reads
    // a value from.

    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ANullBranch_IntoARangeThatIsNotNullable_IsRefused(int? postgresMajor)
    {
        AssertNullIntoRequired(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? null! : r.Doc.Period)));
        AssertNullIntoRequired(() => new UpdateTestContext(postgresMajor).Rows.ExecuteUpdate(
            s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? r.Doc.Period : null!)));
    }

    /// <summary>A conditional with no NULL branch writes a value on every row, and is not refused.</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void AConditionalWithoutANullBranch_IntoARange_IsNotRefused(int? postgresMajor)
    {
        var some = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
        AssertReachesTheCommand(postgresMajor, s => s.SetProperty(r => r.Doc.Period, r => r.Id > 0 ? some : r.Doc.Period));
    }

    /// <summary>A nullable range takes the NULL: JSON null is what the property holds for it.</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(16)]
    public void ANullBranch_IntoARangeThatIsNullable_IsNotRefused(int? postgresMajor)
        => AssertReachesTheCommand(postgresMajor, s => s.SetProperty(r => r.Doc.MaybePeriod, r => r.Id > 0 ? null : r.Doc.MaybePeriod));

    private static void AssertNullIntoRequired(Action update)
    {
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(update);

        StringAssert.Contains(refusal.Message, "'Doc.Period' inside a JSON column to null");
        StringAssert.Contains(refusal.Message, "is not nullable");
    }

    private static void AssertReachesTheCommand(
        int? postgresMajor, Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<UpdateRow>> setters)
    {
        using var context = new UpdateTestContext(postgresMajor, new StopBeforeTheCommand());

        var stopped = Assert.ThrowsExactly<InvalidOperationException>(() => context.Rows.ExecuteUpdate(setters));
        StringAssert.StartsWith(stopped.Message, "UPDATE");
    }

    /// <summary>Stops a command that got past the guards before it reaches a connection, with its SQL as the message.</summary>
    private sealed class StopBeforeTheCommand : DbCommandInterceptor
    {
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
            => throw new InvalidOperationException(result.CommandText);
    }

    private static void AssertNullRefusal(Action update)
    {
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(update);

        StringAssert.Contains(refusal.Message, "'Doc.MaybeTags' inside a JSON column to null");
        StringAssert.Contains(refusal.Message, NullReason);
        StringAssert.Contains(refusal.Message, "SaveChanges, which writes JSON null");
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
