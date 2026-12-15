using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The SQL of the reach test a JSON part copy is asked under (#1002), without a database: how it writes the parent's
/// keys. What it answers is held by the integration sweeps
/// (<c>ExecuteUpdate_ThatCopiesADocumentOrPart_IsRefusedExactlyWhereTheWriteReachesTheRow</c>).
/// </summary>
[TestClass]
public sealed class JsonPartReachSqlTests
{
    /// <summary>
    /// A parent whose JSON name needs quoting is written as Npgsql writes it in its own path, a string literal with only
    /// <c>'</c> doubled, which reads the same under every <c>standard_conforming_strings</c> that Npgsql's own does.
    /// </summary>
    [TestMethod]
    public void APartTwoKeysDeep_NamesItsParentAsNpgsqlDoes()
    {
        var sql = Sql(c => c.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Doc.Quoted.Deep, r => r.Src.Quoted.Deep)));

        StringAssert.Contains(sql, "ARRAY['it''s \"q\" \\x','Deep']::text[]");
        StringAssert.Contains(sql, "VARIADIC ARRAY['it''s \"q\" \\x']::text[]");
    }

    private static string Sql(Action<ReachTestContext> update)
    {
        using var context = new ReachTestContext(new StopBeforeTheCommand());
        return Assert.ThrowsExactly<InvalidOperationException>(() => update(context)).Message;
    }

    private sealed class StopBeforeTheCommand : DbCommandInterceptor
    {
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
            => throw new InvalidOperationException(result.CommandText);
    }
}

public sealed class ReachRow
{
    public int Id { get; set; }
    public ReachDoc Doc { get; set; } = new();
    public ReachDoc Src { get; set; } = new();
}

public sealed class ReachDoc
{
    public ReachParent Quoted { get; set; } = new();
}

public sealed class ReachParent
{
    public ReachPart Deep { get; set; } = new();
}

public sealed class ReachPart
{
    public Float64Range Range { get; set; } = Float64Range.Empty;
    public DateRange Day { get; set; } = DateRange.Empty;
}

public sealed class ReachTestContext(params IInterceptor[] interceptors) : DbContext
{
    public DbSet<ReachRow> Rows => Set<ReachRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            "Host=localhost;Database=valueranges_tests;Username=postgres",
            npgsql => npgsql.UseValueRanges()).AddInterceptors(interceptors);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.Entity<ReachRow>().ComplexProperty(r => r.Doc, Body);
        modelBuilder.Entity<ReachRow>().ComplexProperty(r => r.Src, Body);

        static void Body(Microsoft.EntityFrameworkCore.Metadata.Builders.ComplexPropertyBuilder<ReachDoc> doc)
        {
            doc.ToJson();
            doc.ComplexProperty(d => d.Quoted).HasJsonPropertyName("it's \"q\" \\x");
        }
    }
}
