using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Two shapes EF Core 11 gives a query before the plugin sees it, held here without a database so a
/// revert of either fix fails on <c>ToQueryString</c> alone. <c>EfCore11RetargetTests</c> (integration)
/// runs the same against a live server.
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

    /// <summary>
    /// EF Core 11 writes <c>a == b ? null : a</c> as <c>NULLIF(a, b)</c>, which compares the two with
    /// <c>=</c>. Over a server-side text <c>Union</c> both operands are canonical arrays since 11.0.0
    /// (#479), so the <c>NULLIF</c> stays; until then the guard rewrote it to mutual containment (#485).
    /// </summary>
    [TestMethod]
    public void NullIf_OverAServerSideUnion_ComparesCanonicalArrays()
    {
        var operand = StringSet.From("a", "b");
        var target  = StringSet.From("a", "b", "c");

        using var db = new TestDbContext();
        var sql = db.Bookings.Select(b => b.Tags.Union(operand) == target ? null : b.Tags.Union(operand)).ToQueryString();

        StringAssert.Contains(sql, "NULLIF(ARRAY((");
        StringAssert.Contains(sql, "SELECT DISTINCT ON (convert_to(vr0.x, 'UTF8')) vr0.x");
        StringAssert.Contains(sql, "FROM unnest(array_cat(b.\"Tags\", @operand)) WITH ORDINALITY AS vr0(x)");
        StringAssert.Contains(sql, ", @target)");
    }
}
