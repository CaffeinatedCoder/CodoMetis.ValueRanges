using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// Verifies LINQ-to-SQL translation of the value set algebra via
/// <see cref="EntityFrameworkQueryableExtensions.ToQueryString"/>. Static set operands are
/// inlined by EF as constants and rendered as <c>ARRAY[...]::type</c> literals; captured
/// locals become parameters. Both paths are covered per operator.
/// </summary>
[TestClass]
public sealed class SetQueryTranslationTests
{
    private static readonly StringSet Wanted = StringSet.From("a", "b");

    private static readonly TestKey ReadKey = TestKey.Parse("users.read", CultureInfo.InvariantCulture);

    private static string Sql(Func<TestDbContext, IQueryable<object?>> query)
    {
        using var context = new TestDbContext();
        return query(context).ToQueryString();
    }

    // -------------------------------------------------------------------------
    // Contains — always @>, so a GIN index can serve it
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Contains_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Contains("x")));
        StringAssert.Contains(sql, "b.\"Tags\" @> ARRAY['x']::text[]");
    }

    [TestMethod]
    public void Contains_Parameter()
    {
        var tag = "x";
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Contains(tag)));
        StringAssert.Contains(sql, "b.\"Tags\" @> ARRAY[@");
    }

    [TestMethod]
    public void Contains_Column()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Contains(b.Tag)));
        StringAssert.Contains(sql, "b.\"Tags\" @> ARRAY[b.\"Tag\"]::text[]");
    }

    [TestMethod]
    public void Contains_Int32Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Codes.Contains(42)));
        StringAssert.Contains(sql, "b.\"Codes\" @> ARRAY[42]::integer[]");
    }

    [TestMethod]
    public void Contains_DateConstant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.BlackoutDays.Contains(new DateOnly(2024, 6, 15))));
        StringAssert.Contains(sql, "b.\"BlackoutDays\" @> ARRAY[DATE '2024-06-15']::date[]");
    }

    // -------------------------------------------------------------------------
    // Wrapper elements bind as the primitive store type
    // -------------------------------------------------------------------------

    [TestMethod]
    public void WrapperContains_Parameter_BindsAsText()
    {
        var key = TestKey.Parse("users.read", CultureInfo.InvariantCulture);
        var sql = Sql(db => db.Bookings.Where(b => b.Permissions.Contains(key)));
        StringAssert.Contains(sql, "b.\"Permissions\" @> ARRAY[@");
    }

    [TestMethod]
    public void WrapperContains_Constant_RendersBackingText()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Permissions.Contains(ReadKey)));
        StringAssert.Contains(sql, "b.\"Permissions\" @> ARRAY['users.read']::text[]");
    }

    // -------------------------------------------------------------------------
    // Set-operand comparisons
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Overlaps_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Overlaps(Wanted)));
        StringAssert.Contains(sql, "b.\"Tags\" && ARRAY['a','b']::text[]");
    }

    [TestMethod]
    public void Overlaps_Parameter()
    {
        var other = StringSet.From("a");
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Overlaps(other)));
        StringAssert.Contains(sql, "b.\"Tags\" && @");
    }

    [TestMethod]
    public void IsSubsetOf_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsSubsetOf(Wanted)));
        StringAssert.Contains(sql, "b.\"Tags\" <@ ARRAY['a','b']::text[]");
    }

    [TestMethod]
    public void IsSupersetOf_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsSupersetOf(Wanted)));
        StringAssert.Contains(sql, "b.\"Tags\" @> ARRAY['a','b']::text[]");
    }

    [TestMethod]
    public void IsSubsetOf_Parameter()
    {
        var other = StringSet.From("a", "b", "c");
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsSubsetOf(other)));
        StringAssert.Contains(sql, "b.\"Tags\" <@ @");
    }

    // -------------------------------------------------------------------------
    // Proper containment — the operator paired with its negated converse, so both
    // halves stay multiplicity-insensitive (`<>` would not be)
    // -------------------------------------------------------------------------

    [TestMethod]
    public void IsProperSubsetOf_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsProperSubsetOf(Wanted)));
        StringAssert.Contains(
            sql, "b.\"Tags\" <@ ARRAY['a','b']::text[] AND NOT (b.\"Tags\" @> ARRAY['a','b']::text[])");
    }

    [TestMethod]
    public void IsProperSupersetOf_Constant()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsProperSupersetOf(Wanted)));
        StringAssert.Contains(
            sql, "b.\"Tags\" @> ARRAY['a','b']::text[] AND NOT (b.\"Tags\" <@ ARRAY['a','b']::text[])");
    }

    // -------------------------------------------------------------------------
    // Remove — array_remove, which preserves canonical form
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Remove_TranslatesToArrayRemove()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Remove("x").IsEmpty));
        StringAssert.Contains(sql, "array_remove(b.\"Tags\", 'x')");
    }

    [TestMethod]
    public void Remove_Count_StaysTranslated()
    {
        // The contrast with Union: array_remove keeps the array canonical, so cardinality
        // over it is correct and the Count guard must not refuse it.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Remove("x").Count > 1));
        StringAssert.Contains(sql, "cardinality(array_remove(b.\"Tags\", 'x')) > 1");
    }

    [TestMethod]
    public void Add_OnText_IsAConcatenation_WhereOrderAndRepeatsDontCount()
    {
        // IsEmpty ignores order and repeats, so Add gets the bare concatenation there; under == or Count
        // it is the canonical subquery, sorted by the elements' UTF-8 bytes (#479).
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.Tags.Add("x").IsEmpty)),
                              "cardinality(array_cat(b.\"Tags\", ARRAY['x']::text[])) = 0");
    }

    // -------------------------------------------------------------------------
    // Cardinality
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Count_TranslatesToCardinality()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Count > 2));
        StringAssert.Contains(sql, "cardinality(b.\"Tags\") > 2");
    }

    [TestMethod]
    public void IsEmpty_TranslatesToCardinalityZero()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.IsEmpty));
        StringAssert.Contains(sql, "cardinality(b.\"Tags\") = 0");
    }

    [TestMethod]
    public void Count_Select()
    {
        var sql = Sql(db => db.Bookings.Select(b => (object?)b.Tags.Count));
        StringAssert.Contains(sql, "cardinality(b.\"Tags\")");
    }

    // -------------------------------------------------------------------------
    // Union on text — canonical in SQL since 11.0.0, sorted by the elements' UTF-8 bytes (#479)
    // -------------------------------------------------------------------------

    /// <summary>The canonical form of <c>b.Tags.Union(Wanted)</c>, on one line.</summary>
    private const string CanonicalUnion =
        "ARRAY(( SELECT DISTINCT ON (convert_to(vr0.x, 'UTF8')) vr0.x "
      + "FROM unnest(array_cat(b.\"Tags\", ARRAY['a','b']::text[])) WITH ORDINALITY AS vr0(x) "
      + "WHERE vr0.x IS NOT NULL ORDER BY convert_to(vr0.x, 'UTF8'), vr0.ordinality))";

    /// <summary>The SQL with every run of white space as one space, so a pin does not depend on EF Core's indentation.</summary>
    private static string Flat(string sql) => System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ");

    [TestMethod]
    public void Union_InPredicate()
    {
        // Containment ignores order and repeats, so the cheaper concatenation is enough for it.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Contains("x")));
        StringAssert.Contains(sql, "array_cat(b.\"Tags\", ARRAY['a','b']::text[]) @> ARRAY['x']::text[]");
    }

    [TestMethod]
    public void Union_Equality_ComparesTheCanonicalArray()
    {
        // Array equality sees order and repeats, so the union is built sorted and deduplicated. Until
        // 11.0.0 PostgreSQL could not sort text as a string set does, and == was written as mutual
        // containment over an unsorted concatenation (#485); by code point it can (#479).
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted) == Wanted))), $"{CanonicalUnion} = ARRAY['a','b']::text[]");
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted) != Wanted))), $"{CanonicalUnion} <> ARRAY['a','b']::text[]");
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Equals(Wanted)))), $"{CanonicalUnion} = ARRAY['a','b']::text[]");

        // array_remove keeps a sorted, deduplicated array sorted and deduplicated.
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Remove("x") == Wanted))),
                              $"array_remove({CanonicalUnion}, 'x') = ARRAY['a','b']::text[]");
    }

    /// <summary>
    /// EF Core, 10 and later, writes <c>a == b ? null : a</c> as <c>NULLIF(a, b)</c> — shown on a plain
    /// column first, so the test is about that shape — which compares the two with <c>=</c>. Over a server-side text <c>Union</c> both operands are canonical arrays since 11.0.0
    /// (#479), so the <c>NULLIF</c> stays; until then the guard rewrote it to mutual containment (#485).
    /// </summary>
    [TestMethod]
    public void NullIf_OverAServerSideUnion_ComparesCanonicalArrays()
    {
        var operand = StringSet.From("a", "b");
        var target  = StringSet.From("a", "b", "c");

        using var db = new TestDbContext();
        StringAssert.Contains(db.Bookings.Select(b => b.Id == 5 ? (int?)null : b.Id).ToQueryString(), "NULLIF(");

        var sql = db.Bookings.Select(b => b.Tags.Union(operand) == target ? null : b.Tags.Union(operand)).ToQueryString();

        StringAssert.Contains(sql, "NULLIF(ARRAY((");
        StringAssert.Contains(sql, "SELECT DISTINCT ON (convert_to(vr0.x, 'UTF8')) vr0.x");
        StringAssert.Contains(sql, "FROM unnest(array_cat(b.\"Tags\", @operand)) WITH ORDINALITY AS vr0(x)");
        StringAssert.Contains(sql, ", @target)");
    }

    [TestMethod]
    public void Union_EqualityAndCount_InAProjection_RunAsSql()
    {
        // A projection that compares or counts is not read as a set, so it gets the canonical form too.
        // UnionCanonicalityTests runs both against a server.
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Select(b => (object?)(b.Tags.Union(Wanted) == Wanted)))),
                              $"{CanonicalUnion} = ARRAY['a','b']::text[]");
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Select(b => (object?)b.Tags.Union(Wanted).Count))),
                              $"cardinality({CanonicalUnion})");
    }

    [TestMethod]
    public void Equality_WithoutAUnion_StillTranslates()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Tags == Wanted));
        StringAssert.Contains(sql, "ARRAY['a','b']::text[]");
    }

    [TestMethod]
    public void Union_InsensitivePredicates_TakeTheConcatenation()
    {
        // The operators that ignore order and repeats get the bare concatenation, which costs a
        // fifteenth of the canonical subquery.
        foreach (var sql in new[]
                 {
                     Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).IsSupersetOf(Wanted))),
                     Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Overlaps(Wanted))),
                     Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).IsProperSubsetOf(Wanted)))
                 })
        {
            StringAssert.Contains(sql, "array_cat");
            Assert.DoesNotContain("DISTINCT ON", sql);
        }
    }

    [TestMethod]
    public void Union_Count_CountsTheCanonicalArray()
    {
        // A concatenation would count a shared element twice; the canonical array holds it once.
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Count > 2))),
                              $"cardinality({CanonicalUnion}) > 2");
    }

    [TestMethod]
    public void Union_Remove_Count_CountsTheCanonicalArray()
    {
        // Against live PostgreSQL, {a,c}.Union({a,b}).Remove("x") once counted 4 where memory holds
        // {a,b,c}, 3: array_remove kept the concatenation a concatenation.
        StringAssert.Contains(Flat(Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Remove("x").Count > 2))),
                              $"cardinality(array_remove({CanonicalUnion}, 'x')) > 2");
    }

    [TestMethod]
    public void Remove_Count_OnACanonicalOperand_StillTranslates()
    {
        // The refusal must not overreach: array_remove over a column preserves canonical form,
        // so cardinality is exact.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Remove("x").Count > 2));
        StringAssert.Contains(sql, "cardinality(array_remove(b.\"Tags\", 'x')) > 2");
    }

    [TestMethod]
    public void Union_Remove_IsEmpty_StaysTranslated()
    {
        // Still duplicate-insensitive: the result is empty exactly when every element of both
        // sides was removed.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).Remove("x").IsEmpty));
        StringAssert.Contains(sql, "cardinality(array_remove(array_cat(b.\"Tags\", ARRAY['a','b']::text[]), 'x')) = 0");
    }

    [TestMethod]
    public void Union_IsEmpty_StaysTranslated()
    {
        // A concatenation is empty exactly when both sides are, so duplicates cannot affect it.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Union(Wanted).IsEmpty));
        StringAssert.Contains(sql, "cardinality(array_cat(b.\"Tags\", ARRAY['a','b']::text[])) = 0");
    }

    [TestMethod]
    public void Count_OnAPlainColumn_StillTranslates()
    {
        // The Union guard keys off array_cat, so an ordinary set column is unaffected.
        var sql = Sql(db => db.Bookings.Where(b => b.Tags.Count > 2));
        StringAssert.Contains(sql, "cardinality(b.\"Tags\") > 2");
    }

    // -------------------------------------------------------------------------
    // Equality — translated by EF itself; assumes canonical writers (documented)
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Equality_Parameter()
    {
        var other = StringSet.From("a");
        var sql = Sql(db => db.Bookings.Where(b => b.Tags == other));
        StringAssert.Contains(sql, "b.\"Tags\" = @");
    }

    // -------------------------------------------------------------------------
    // Intersect and Except on text: a filter of the left array, left unsorted (#485)
    // -------------------------------------------------------------------------

    [TestMethod]
    public void Intersect_OnText_FiltersTheLeftArray()
    {
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.Tags.Intersect(Wanted).IsEmpty)),
                              "WHERE vr0.x IS NOT NULL AND ARRAY['a','b']::text[] @> ARRAY[vr0.x]::text[]))) = 0");
    }

    [TestMethod]
    public void Except_OnText_FiltersTheLeftArray()
    {
        StringAssert.Contains(Sql(db => db.Bookings.Where(b => b.Tags.Except(Wanted).IsEmpty)),
                              "WHERE vr0.x IS NOT NULL AND NOT (ARRAY['a','b']::text[] @> ARRAY[vr0.x]::text[])))) = 0");
    }
}
