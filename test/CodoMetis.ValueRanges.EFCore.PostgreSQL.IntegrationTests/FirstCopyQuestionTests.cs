using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question over a set whose equal values can read differently, a <see cref="DecimalSet"/>'s <c>1.0</c> and
/// <c>1.00</c> or a <see cref="Float64Set"/>'s <c>-0</c> and <c>0</c>, sees the first copy of each value only, which is
/// the one the set loads (#743). The rows are written as another tool would, with both copies.
/// </summary>
[TestClass]
public sealed class FirstCopyQuestionTests
{
    /// <summary>A database of its own: the sweeps write rows to the same question tables.</summary>
    private const string Database = "valueranges_first_copy_questions";

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        await QuestionDbContext.EnsureDatabase(Database);
        if (ContainerLifecycle.ConnectionString is null) return;

        await using var write = new QuestionDbContext(Database);
        var (decimals, floats) = (QuestionDbContext.Table(typeof(DecimalSet)), QuestionDbContext.Table(typeof(Float64Set)));
        // The table names are the question tables' own, not input; ExecuteSqlRaw reads {{ and }} as braces.
#pragma warning disable EF1003
        await write.Database.ExecuteSqlRawAsync("INSERT INTO \"" + decimals + "\" (\"Id\", \"Value\") VALUES (1, '{{1.0,1.00}}'), (2, '{{1.00,1.0,2}}')");
        await write.Database.ExecuteSqlRawAsync("INSERT INTO \"" + floats + "\" (\"Id\", \"Value\") VALUES (1, '{{-0,0}}'), (2, '{{0,-0}}')");
#pragma warning restore EF1003
    }

    [TestMethod]
    public async Task ADecimalSetsQuestion_SeesTheFirstCopy()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);
        var rows   = db.Set<QuestionRow<DecimalSet>>().OrderBy(r => r.Id);
        var loaded = await rows.Select(r => r.Value!).ToListAsync();

        Assert.AreEqual("1.0|1.00,2", string.Join('|', loaded.Select(s => string.Join(',', s.Values.Select(Text)))), "the rows load with their first copies");
        CollectionAssert.AreEqual(
            loaded.Select(s => s.Values.Any(v => Text(v) == "1.00")).ToList(),
            await rows.Select(r => r.Value!.Values.Any(v => v.ToString() == "1.00")).ToListAsync(),
            "Any");
        CollectionAssert.AreEqual(
            loaded.Select(s => s.Values.Count(v => Text(v) == "1.0")).ToList(),
            await rows.Select(r => r.Value!.Values.Count(v => v.ToString() == "1.0")).ToListAsync(),
            "Count");
        CollectionAssert.AreEqual(
            loaded.Select(s => s.Values.All(v => Text(v) != "1.0")).ToList(),
            await rows.Select(r => r.Value!.Values.All(v => v.ToString() != "1.0")).ToListAsync(),
            "All");
    }

    [TestMethod]
    public async Task AFloatSetsQuestion_SeesTheFirstCopy()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);
        var rows   = db.Set<QuestionRow<Float64Set>>().OrderBy(r => r.Id);
        var loaded = await rows.Select(r => r.Value!).ToListAsync();

        CollectionAssert.AreEqual(
            loaded.Select(s => s.Values.Any(v => v.ToString(CultureInfo.InvariantCulture) == "-0")).ToList(),
            await rows.Select(r => r.Value!.Values.Any(v => v.ToString() == "-0")).ToListAsync(),
            "-0 is the first copy in the first row only");
    }

    /// <summary>A value as PostgreSQL's <c>::text</c> writes it: memory's <c>ToString()</c> follows the current culture.</summary>
    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
