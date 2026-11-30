using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A shape EF Core 11 gives a query before the plugin sees it, held here without a database so a
/// revert of the fix fails on <c>ToQueryString</c> alone. <c>EfCore11RetargetTests</c> (integration)
/// runs the same against a live server. <c>NULLIF</c> is not one: EF Core 10 writes it too, and its
/// test is in <c>SetQueryTranslationTests</c> beside the other server-side <c>Union</c> shapes, where
/// <c>release/10.x</c> has it (#314).
/// </summary>
[TestClass]
public sealed class EfCore11ShapeTests
{
    private static readonly DateOnly Day = new(2024, 6, 15);

    private static string Sql(Func<TestDbContext, IQueryable<Booking>> query)
    {
        using var db = new TestDbContext();
        return query(db).ToQueryString();
    }

    /// <summary>
    /// EF Core 11 rewrites every <c>Contains</c> on an <see cref="IReadOnlyCollection{T}"/> into
    /// <c>Queryable.Contains</c> over the element type, which for a <see cref="CodoMetis.ValueRanges.Core.IRangeSet{TRange,T}"/> is
    /// the range; the operand of <c>Contains(T)</c> and <c>Contains(RangeSet)</c> is not one, and the
    /// rewrite threw <see cref="ArgumentException"/> inside EF Core (#287). The interceptor hands the
    /// three overloads over as static calls, which translate to <c>@&gt;</c> as before.
    /// </summary>
    [TestMethod]
    public void RangeSetContains_EveryOverload_TranslatesToContainment_NotEfCoresCollectionContains()
    {
        var other = DateRangeSet.From([DateRange.CreateFinite(Day, Day.AddDays(2))]);

        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.BlockedDays.Contains(Day))),      "b.\"BlockedDays\" @> DATE '2024-06-15'");
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.BlockedDays.Contains(b.Period))), "b.\"BlockedDays\" @> b.\"Period\"");
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.BlockedDays.Contains(other))),    "b.\"BlockedDays\" @> @other");
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => other.Contains(b.Period))),         "@other @> b.\"Period\"");
    }
}
