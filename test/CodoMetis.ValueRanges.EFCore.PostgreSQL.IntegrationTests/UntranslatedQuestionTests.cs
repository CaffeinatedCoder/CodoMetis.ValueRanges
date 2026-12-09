using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question asked of a set's elements in a final <c>Select</c> whose lambda can't run as SQL throws the plugin's
/// <see cref="InvalidOperationException"/>, which names what to write instead (<c>docs/migration.md</c>, "Check
/// questions about a set's elements in a final Select"), for every source the question translates over.
/// </summary>
/// <remarks>
/// Over a range's <c>Values()</c>, <c>Values(step)</c> and <c>Split(step)</c> it threw EF Core's own "No coercion
/// operator is defined between types 'Int32Range' and 'SeriesOf`2[…]'" (#729): EF Core evaluated the untranslated
/// question in memory over the range column read as the marker type the rewriter had given the set.
/// </remarks>
[TestClass]
public sealed class UntranslatedQuestionTests
{
    internal static bool Odd(int value) => value % 2 != 0;

    internal static bool Odd(Int32Range piece) => piece.Values().Count() % 2 != 0;

    public static IEnumerable<object[]> Questions()
    {
        yield return ["value set Values", (Expression<Func<QuestionRow, bool>>)(r => r.Codes.Values.Any(v => Odd(v)))];
        yield return ["range set", (Expression<Func<QuestionRow, bool>>)(r => r.Blocks.Any(b => Odd(b)))];
        yield return ["Values()", (Expression<Func<QuestionRow, bool>>)(r => r.Seats.Values().Any(v => Odd(v)))];
        yield return ["Values() Count", (Expression<Func<QuestionRow, bool>>)(r => r.Seats.Values().Count(v => Odd(v)) > 1)];
        yield return ["Values(step)", (Expression<Func<QuestionRow, bool>>)(r => r.Seats.Values(2).All(v => Odd(v)))];
        yield return ["Split(step)", (Expression<Func<QuestionRow, bool>>)(r => r.Seats.Split(2).Any(p => Odd(p)))];
        yield return ["Values() after Where", (Expression<Func<QuestionRow, bool>>)(r => r.Seats.Values().Where(v => v > 1).Any(v => Odd(v)))];
    }

    [TestMethod]
    [DynamicData(nameof(Questions))]
    public async Task AQuestionWhoseLambdaCannotRunAsSql_ThrowsThePluginsMessage(string name, Expression<Func<QuestionRow, bool>> question)
    {
        ContainerLifecycle.RequireDatabase();
        await QuestionContext.EnsureTable();

        await using var db = new QuestionContext();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Select(question).ToListAsync(), name);
        StringAssert.Contains(error.Message, "could not be translated to SQL", $"{name}: {error}");
        StringAssert.Contains(error.Message, "AsEnumerable()", $"{name}: {error}");
    }

    /// <summary>
    /// The way out the message names: select the set and ask the question once the rows are loaded. <c>ToArray()</c>
    /// before the operator, which the message named until #729, fails: EF Core can't run a lambda in memory inside a query.
    /// </summary>
    [TestMethod]
    public async Task SelectingTheSet_AndAskingAfterLoading_AnswersInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        await QuestionContext.EnsureTable();

        await using var db = new QuestionContext();
        var loaded = (await db.Rows.Where(r => r.Id == 1).Select(r => new { r.Codes, r.Blocks, r.Seats }).ToListAsync()).Single();
        Assert.AreEqual(2, loaded.Codes.Values.Count(v => Odd(v)));   // 1 and 3
        Assert.IsFalse(loaded.Blocks.Any(b => Odd(b)));               // [1,3): two values
        Assert.AreEqual(2, loaded.Seats.Values().Count(v => Odd(v))); // [1,5): 1 and 3
        Assert.AreEqual(0, loaded.Seats.Split(2).Count(p => Odd(p))); // [1,3) and [3,5)

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Select(r => r.Codes.Values.ToArray().Count(v => Odd(v))).ToListAsync());
        StringAssert.Contains(error.Message, "could not be translated");
    }

    public sealed class QuestionRow
    {
        public int Id { get; set; }
        public Int32Range Seats { get; set; } = Int32Range.Empty;
        public Int32Set Codes { get; set; } = Int32Set.Empty;
        public Int32RangeSet Blocks { get; set; } = Int32RangeSet.Empty;
    }

    private sealed class QuestionContext : DbContext
    {
        public DbSet<QuestionRow> Rows => Set<QuestionRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new QuestionContext();
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS untranslated_questions (\"Id\" integer PRIMARY KEY, \"Seats\" int4range NOT NULL, "
              + "\"Codes\" integer[] NOT NULL, \"Blocks\" int4multirange NOT NULL)");
            if (!await context.Rows.AnyAsync())
            {
                context.Rows.Add(new QuestionRow
                {
                    Id     = 1,
                    Seats  = Int32Range.CreateFinite(1, 5, endInclusive: false),
                    Codes  = Int32Set.From(1, 2, 3),
                    Blocks = Int32RangeSet.From([Int32Range.CreateFinite(1, 3, endInclusive: false)])
                });
                await context.SaveChangesAsync();
            }
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<QuestionRow>(row =>
            {
                row.ToTable("untranslated_questions");
                row.Property(r => r.Id).ValueGeneratedNever();
            });
    }
}
