using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question over a value set's <c>Values</c> or a range's <c>Split(step)</c> named with query syntax's <c>let</c> runs
/// as SQL and answers as the direct question does (#741): EF Core puts a <c>let</c>'s value back in its place only after
/// the plugin's rewrite has run, so the rewrite reads it through the anonymous projection itself.
/// </summary>
[TestClass]
public sealed class LetQuestionTests
{
    /// <summary>A database of its own: the sweeps write rows to the same question tables.</summary>
    private const string Database = "valueranges_let_questions";

    private static readonly Int32Set[] Codes = [Int32Set.From([1, 2]), Int32Set.From([2, 5, 9]), Int32Set.Empty];

    private static readonly Int32Range[] Seats = [Int32Range.CreateFinite(1, 3), Int32Range.CreateFinite(1, 10), Int32Range.CreateFinite(4, 5)];

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        await QuestionDbContext.EnsureDatabase(Database);
        if (ContainerLifecycle.ConnectionString is null) return;

        await using var write = new QuestionDbContext(Database);
        write.AddRange(Codes.Select((c, i) => new QuestionRow<Int32Set> { Id = i + 1, Value = c }));
        write.AddRange(Seats.Select((s, i) => new QuestionRow<Int32Range> { Id = i + 1, Value = s }));
        await write.SaveChangesAsync();
    }

    [TestMethod]
    public async Task ALetOfAValueSetsValues_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);

        var answered = await (from r in db.Set<QuestionRow<Int32Set>>()
                              let codes = r.Value!.Values
                              where codes.Any(c => c > 3)
                              orderby r.Id
                              select r.Id).ToListAsync();

        CollectionAssert.AreEqual(Codes.Select((c, i) => (c, i)).Where(t => t.c.Values.Any(c => c > 3)).Select(t => t.i + 1).ToList(), answered);
    }

    [TestMethod]
    public async Task ALetOfARangesPieces_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);

        var answered = await (from r in db.Set<QuestionRow<Int32Range>>()
                              let pieces = r.Value!.Split(2)
                              let wide = pieces.Where(p => p.Length == 2)
                              where wide.Count() > 1
                              orderby r.Id
                              select r.Id).ToListAsync();

        CollectionAssert.AreEqual(
            Seats.Select((s, i) => (s, i)).Where(t => t.s.Split(2).Count(p => p.Length == 2) > 1).Select(t => t.i + 1).ToList(), answered);
    }

    [TestMethod]
    public async Task ALetReadAfterAnotherWhereAndInTheSelect_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        await using var db = new QuestionDbContext(Database);

        var answered = await (from r in db.Set<QuestionRow<Int32Set>>()
                              let codes = r.Value!.Values
                              where r.Id > 1
                              orderby r.Id
                              where codes.All(c => c > 1)
                              select codes.Count(c => c > 3)).ToListAsync();

        CollectionAssert.AreEqual(
            Codes.Select((c, i) => (c, i)).Where(t => t.i + 1 > 1 && t.c.Values.All(c => c > 1)).Select(t => t.c.Values.Count(c => c > 3)).ToList(),
            answered, "a where and an orderby between the let and the question hand on each row unchanged (#741)");
    }
}
