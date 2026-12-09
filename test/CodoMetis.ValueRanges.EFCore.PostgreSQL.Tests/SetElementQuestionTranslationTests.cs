using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A question asked of a value set's elements runs as SQL (#95): <c>Any</c>, <c>All</c> and <c>Count</c> over
/// <c>Values</c>, after any <c>Where</c> and <c>Select</c>, become a subquery over <c>unnest</c> built after EF
/// Core's alias pass (<c>SetElementSubquery</c>). That the server's answers are memory's is
/// <c>SetElementQuestionParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class SetElementQuestionTranslationTests
{
    [TestMethod]
    public void Any_IsAnExistsOverUnnest_WithTheLambdaAsItsFilter()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Values.Any(t => t.StartsWith("urgent-"))).Select(b => b.Id));

        StringAssert.Contains(sql, Normalize(
            """
            WHERE EXISTS (
                SELECT 1
                FROM unnest(b."Tags") AS ve0(x)
                WHERE ve0.x IS NOT NULL AND ve0.x LIKE 'urgent-%')
            """));
    }

    [TestMethod]
    public void Any_WithoutAPredicate_AsksWhetherThereIsAnElement()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Codes.Values.Any()).Select(b => b.Id));

        StringAssert.Contains(sql, Normalize(
            """
            WHERE EXISTS (
                SELECT 1
                FROM unnest(b."Codes") AS ve0(x)
                WHERE ve0.x IS NOT NULL)
            """));
    }

    [TestMethod]
    public void All_IsNoCounterexample_AndFalseOverANullSet()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.MaybeCodes!.Values.All(c => c < 100)).Select(b => b.Id));

        StringAssert.Contains(sql, Normalize(
            """
            WHERE b."MaybeCodes" IS NOT NULL AND NOT EXISTS (
                SELECT 1
                FROM unnest(b."MaybeCodes") AS ve0(x)
                WHERE ve0.x IS NOT NULL AND ve0.x >= 100)
            """));
    }

    [TestMethod]
    public void Any_OverANullableSet_IsFalseOverNull()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.MaybeCodes!.Values.Any(c => c > 1)).Select(b => b.Id));

        StringAssert.Contains(sql, Normalize("WHERE b.\"MaybeCodes\" IS NOT NULL AND EXISTS ("));
    }

    [TestMethod]
    public void Count_WithAPredicate_CountsTheMatchingElements()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Codes.Values.Count(c => c > 0)));

        StringAssert.Contains(sql, Normalize(
            """
            SELECT (
                SELECT count(DISTINCT ve0.x)::int
                FROM unnest(b."Codes") AS ve0(x)
                WHERE ve0.x IS NOT NULL AND ve0.x > 0)
            FROM "Bookings" AS b
            """));
    }

    [TestMethod]
    public void Count_OfANullableSet_IsNullWhenTheColumnIs()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.MaybeCodes!.Values.Count(c => c > 0)));

        StringAssert.Contains(sql, Normalize(
            """
            SELECT CASE
                WHEN b."MaybeCodes" IS NULL THEN NULL
                ELSE (
                    SELECT count(DISTINCT ve0.x)::int
                    FROM unnest(b."MaybeCodes") AS ve0(x)
                    WHERE ve0.x IS NOT NULL AND ve0.x > 0)
            END
            """));
    }

    [TestMethod]
    public void LongCount_ReadsTheCountAsTheBigintItIs()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Codes.Values.LongCount(c => c > 0)));

        StringAssert.Contains(sql, "SELECT count(DISTINCT ve0.x) FROM unnest(b.\"Codes\") AS ve0(x)");
        Assert.DoesNotContain("::int", sql, "an integer cast overflows past 2,147,483,647 elements, where LongCount answers (#739)");
    }

    [TestMethod]
    public void WhereAndSelect_FoldIntoTheQuestion()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Values.Where(t => t != "x").Select(t => t.Length).Count(n => n > 3) == 1)
                                       .Select(b => b.Id));

        StringAssert.Contains(sql, Normalize(
            """
            WHERE (
                SELECT count(DISTINCT ve0.x)::int
                FROM unnest(b."Tags") AS ve0(x)
                WHERE ve0.x IS NOT NULL AND ve0.x <> 'x' AND length(ve0.x)::int > 3) = 1
            """));
    }

    [TestMethod]
    public void AQuestionInsideAQuestion_NamesEachSetsOwnElement()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Values.Any(t => b.Codes.Values.Any(c => c == t.Length))).Select(b => b.Id));

        StringAssert.Contains(sql, Normalize(
            """
            WHERE EXISTS (
                SELECT 1
                FROM unnest(b."Tags") AS ve0(x)
                WHERE ve0.x IS NOT NULL AND EXISTS (
                    SELECT 1
                    FROM unnest(b."Codes") AS ve1(x)
                    WHERE ve1.x IS NOT NULL AND ve1.x = length(ve0.x)::int))
            """));
    }

    [TestMethod]
    public void AWrapperElement_ComparesAsItsPrimitive()
    {
        var key = TestKey.Parse("tenant.read", null);
        var sql = Sql(db => db.Bookings.Where(b => b.Permissions.Values.Any(p => p == key)).Select(b => b.Id));

        StringAssert.Contains(sql, "FROM unnest(b.\"Permissions\") AS ve0(x) WHERE ve0.x IS NOT NULL AND ve0.x = @");
        StringAssert.Contains(sql, "='tenant.read'");
    }

    [TestMethod]
    public void AnElementComparedWithAColumn_IsCorrelated()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.BlackoutDays.Values.Any(d => d == b.Day)).Select(b => b.Id));

        StringAssert.Contains(sql, "WHERE ve0.x IS NOT NULL AND ve0.x = b.\"Day\")");
    }

    [TestMethod]
    public void AnOrderDependentOperator_IsLeftToMemory()
    {
        using var context = new TestDbContext();

        // First reads the stored order, which is canonical only for rows this library wrote: not rewritten,
        // so a filter over it fails translation as before.
        Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Bookings.Where(b => b.Codes.Values.First() == 1).ToQueryString());
    }

    [TestMethod]
    public void AQuestionEFCoreCannotTranslateWhole_FailsNamingTheWayOut()
    {
        using var context = new TestDbContext();

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Bookings.Select(b => b.Tags.Values.Any(t => InMemoryOnly(t))).ToQueryString());

        StringAssert.Contains(thrown.Message, "AsEnumerable()");
    }

    private static bool InMemoryOnly(string tag) => tag.GetHashCode() % 2 == 0;

    [TestMethod]
    public void AQuestionOverADecimalSet_IsAskedOfTheFirstCopyOfEachValue()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Rates.Values.Any(v => v.ToString() == "1.00")).Select(b => b.Id));

        StringAssert.Contains(
            sql,
            "FROM unnest(ARRAY(( SELECT DISTINCT ON (vd1.x) vd1.x FROM unnest(b.\"Rates\") WITH ORDINALITY AS vd1(x) WHERE vd1.x IS NOT NULL ORDER BY vd1.x, vd1.ordinality))) AS ve0(x)",
            "{1.0,1.00} loads as {1.0}: a predicate that sees the scale must not match the second copy (#743)");
    }

    [TestMethod]
    public void AQuestionOverAnIntegerSet_ReadsTheArrayAsStored()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Codes.Values.Any(c => c > 3)).Select(b => b.Id));

        StringAssert.Contains(sql, "FROM unnest(b.\"Codes\") AS ve0(x)", "equal integers read alike, so the first copy is any copy");
    }

    [TestMethod]
    public void AQuestionOverALetsValue_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Codes.Values.Any(c => c > 3)).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let codes = b.Codes.Values
                               where codes.Any(c => c > 3)
                               select b.Id);

        Assert.AreEqual(direct, named, "query syntax's let names the question's source, which EF Core puts back only after the rewrite (#741)");
    }

    [TestMethod]
    public void AQuestionOverARangesSplitNamedWithLet_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Seats.Split(2).Count() > 1).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let pieces = b.Seats.Split(2)
                               where pieces.Count() > 1
                               select b.Id);

        Assert.AreEqual(direct, named, "a let of a range's pieces (#741)");
    }

    [TestMethod]
    public void AQuestionAfterTwoLets_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Codes.Values.Where(c => c > 3).Count() > 1).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let codes = b.Codes.Values
                               let large = codes.Where(c => c > 3)
                               where large.Count() > 1
                               select b.Id);

        Assert.AreEqual(direct, named, "a let reading an earlier let, through two projections (#741)");
    }

    [TestMethod]
    public void AQuestionOverALetAfterAnotherWhere_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Id > 0).Where(b => b.Codes.Values.Any(c => c > 3)).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let codes = b.Codes.Values
                               where b.Id > 0
                               where codes.Any(c => c > 3)
                               select b.Id);

        Assert.AreEqual(direct, named, "a where between the let and the question hands on each element unchanged (#741)");
    }

    [TestMethod]
    public void AQuestionOverALetAfterAnOrderBy_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.OrderBy(b => b.Id).Where(b => b.Codes.Values.Any(c => c > 3)).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let codes = b.Codes.Values
                               orderby b.Id
                               where codes.Any(c => c > 3)
                               select b.Id);

        Assert.AreEqual(direct, named, "an orderby between the let and the question (#741)");
    }

    [TestMethod]
    public void AQuestionOverALetOfARangesValuesAfterAnotherWhere_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Id > 0).Where(b => b.Seats.Values().All(x => x > 0)).Select(b => b.Id));
        var named  = Sql(db => from b in db.Bookings
                               let v = b.Seats.Values()
                               where b.Id > 0
                               where v.All(x => x > 0)
                               select b.Id);

        Assert.AreEqual(direct, named, "a let of a range's values, read after another where (#741)");
    }

    [TestMethod]
    public void AQuestionOverAProjectedMemberAfterTake_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Take(5).Where(b => b.Codes.Values.Any(c => c > 3)).Select(b => b.Id));
        var named  = Sql(db => db.Bookings.Select(b => new { b, codes = b.Codes.Values })
                                 .Take(5)
                                 .Where(t => t.codes.Any(c => c > 3))
                                 .Select(t => t.b.Id));

        Assert.AreEqual(direct, named, "method syntax's projection, read after a Take (#741)");
    }

    [TestMethod]
    public void ACountOverALetInTheSelect_IsTheDirectQuestion()
    {
        var direct = Sql(db => db.Bookings.Where(b => b.Id > 0).Select(b => b.Codes.Values.Count(c => c > 3)));
        var named  = Sql(db => from b in db.Bookings
                               let codes = b.Codes.Values
                               where b.Id > 0
                               select codes.Count(c => c > 3));

        Assert.AreEqual(direct, named, "a let read in the final select after a where (#741)");
    }

    private static string Sql<T>(Func<TestDbContext, IQueryable<T>> query)
    {
        using var context = new TestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
