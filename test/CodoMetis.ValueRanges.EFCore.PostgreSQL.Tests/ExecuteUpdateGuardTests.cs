using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

public sealed class UpdateRow
{
    public int Id { get; set; }
    public StringSet Codes { get; set; } = StringSet.Empty;
    public StringSet? MaybeCodes { get; set; }
    public UpdateDoc Doc { get; set; } = new();
}

public sealed class UpdateDoc
{
    public StringSet Tags { get; set; } = StringSet.Empty;
    public StringSet? MaybeTags { get; set; }
    public DateTimeRange Period { get; set; } = DateTimeRange.Empty;
    public UpdateNested Nested { get; set; } = new();
}

public sealed class UpdateNested
{
    public StringSet Flags { get; set; } = StringSet.Empty;
}

public sealed class UpdateTestContext : DbContext
{
    public DbSet<UpdateRow> Rows => Set<UpdateRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            "Host=localhost;Database=valueranges_tests;Username=postgres",
            npgsql => npgsql.UseValueRanges());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<UpdateRow>().ComplexProperty(r => r.Doc, doc =>
        {
            doc.ToJson();
            doc.ComplexProperty(d => d.Nested);
        });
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
