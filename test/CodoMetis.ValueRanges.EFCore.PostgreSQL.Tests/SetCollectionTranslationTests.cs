using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A captured collection of value sets — <c>wanted.Contains(b.Tags)</c> — is sent one parameter per
/// set, because a single parameter would be an array of arrays, which PostgreSQL does not have.
/// </summary>
/// <remarks>
/// Up to 9.0.0 Npgsql bound the collection as one array parameter, <c>b."Tags" = ANY (@wanted)</c>,
/// and threw <c>InvalidCastException</c> writing it (<c>String[][]</c>) for every family. The answers
/// are checked against live PostgreSQL in <c>SetCollectionContainsTests</c>; these pin the SQL.
/// </remarks>
[TestClass]
public sealed class SetCollectionTranslationTests
{
    /// <summary>The WHERE clause only — the projection lists every column and drowns the assertion.</summary>
    private static string Where(Func<TestDbContext, IQueryable<Booking>> query)
    {
        using var context = new TestDbContext();
        return WhereOf(query(context));
    }

    private static string WhereOf(IQueryable<Booking> query)
    {
        var sql   = query.ToQueryString();
        var index = sql.IndexOf("WHERE", StringComparison.Ordinal);

        Assert.IsTrue(index >= 0, $"No WHERE clause in the generated SQL:\n{sql}");
        return sql[index..].ReplaceLineEndings(" ");
    }

    [TestMethod]
    public void Contains_OverACapturedList_IsInOverOneParameterPerSet()
    {
        var wanted = new List<StringSet> { StringSet.From("a", "b"), StringSet.From("c") };

        Assert.AreEqual("WHERE b.\"Tags\" IN (@wanted1, @wanted2)", Where(db => db.Bookings.Where(b => wanted.Contains(b.Tags))));
    }

    [TestMethod]
    public void Contains_OverACapturedArray_IsInOverOneParameterPerSet()
    {
        var wanted = new[] { Int32Set.From(1, 2), Int32Set.From(3) };

        Assert.AreEqual("WHERE b.\"Codes\" IN (@wanted1, @wanted2)", Where(db => db.Bookings.Where(b => wanted.Contains(b.Codes))));
    }

    [TestMethod]
    public void Contains_OverACapturedCollectionOfAWrapperArity_IsInOverOneParameterPerSet()
    {
        IEnumerable<StringSet<TestKey>> wanted =
            [StringSet<TestKey>.From([TestKey.Parse("users.read", null)]), StringSet<TestKey>.Empty];

        Assert.AreEqual("WHERE b.\"Permissions\" IN (@wanted1, @wanted2)", Where(db => db.Bookings.Where(b => wanted.Contains(b.Permissions))));
    }

    /// <summary>
    /// <c>ImmutableArray&lt;T&gt;</c> has its own <c>Any</c> and <c>All</c> (<c>ImmutableArrayExtensions</c>), which
    /// EF Core does not translate for any element type, an <c>int</c> included (#553). The guide names the exception
    /// and the way round it; when this test fails because EF Core translates them, take the bullet out.
    /// </summary>
    [TestMethod]
    public void AnyAndAll_OverACapturedImmutableArray_Throw_AndRunAsSqlThroughAsEnumerable()
    {
        ImmutableArray<StringSet> wanted = [StringSet.From("a"), StringSet.From("b")];
        ImmutableArray<int> ids = [1, 2];
        using var context = new TestDbContext();

        foreach (var query in new[]
                 {
                     context.Bookings.Where(b => wanted.Any(w => w.Overlaps(b.Tags))),
                     context.Bookings.Where(b => wanted.All(w => w.Overlaps(b.Tags))),
                     context.Bookings.Where(b => ids.Any(id => id == b.Id))
                 })
        {
            var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => query.ToQueryString());
            StringAssert.Contains(refusal.Message, "could not be translated");
        }

        const string values = "FROM (VALUES (@AsEnumerable1), (@AsEnumerable2)) AS a(\"Value\")";
        StringAssert.Contains(Where(db => db.Bookings.Where(b => wanted.AsEnumerable().Any(w => w.Overlaps(b.Tags)))), values);
        StringAssert.Contains(Where(db => db.Bookings.Where(b => wanted.AsEnumerable().All(w => w.Overlaps(b.Tags)))), values);
        StringAssert.Contains(Where(db => db.Bookings.Where(b => wanted.Count(w => w.Overlaps(b.Tags)) > 0)), "FROM (VALUES (@p1), (@p2)) AS p(\"Value\")");
        Assert.AreEqual("WHERE b.\"Tags\" IN (@wanted1, @wanted2)", Where(db => db.Bookings.Where(b => wanted.Contains(b.Tags))));
    }

    [TestMethod]
    public void NotContains_OverACapturedList_IsNotIn()
    {
        var wanted = new List<GuidSet> { GuidSet.Empty, GuidSet.From(Guid.Empty) };

        Assert.AreEqual("WHERE b.\"Uuids\" NOT IN (@wanted1, @wanted2)", Where(db => db.Bookings.Where(b => !wanted.Contains(b.Uuids))));
    }

    [TestMethod]
    public void Any_OverACapturedList_ReadsTheSetsFromValues()
    {
        var wanted = new List<StringSet> { StringSet.From("a"), StringSet.From("b") };

        Assert.AreEqual(
            "WHERE EXISTS (     SELECT 1     FROM (VALUES (@wanted1), (@wanted2)) AS w(\"Value\")     WHERE w.\"Value\" IS NOT NULL AND w.\"Value\" && b.\"Tags\")",
            Where(db => db.Bookings.Where(b => wanted.Any(w => w.Overlaps(b.Tags)))));
    }

    /// <summary>
    /// An empty captured collection expands to a <c>VALUES</c> with no rows (#137). EF Core 11 reads
    /// no rows for it itself — a table-less <c>SELECT</c> of <c>NULL</c>s under <c>WHERE FALSE</c> — and
    /// the plugin casts each <c>NULL</c> to the column's type, since a bare one is <c>text</c> to
    /// PostgreSQL and fails the operator on it (#290); so <c>Any</c> is <see langword="false"/> and
    /// <c>Count</c> is <c>0</c>.
    /// </summary>
    [TestMethod]
    public void Any_OverAnEmptyCapturedList_ReadsNoRows()
    {
        var wanted = new List<StringSet>();

        Assert.AreEqual(
            "WHERE EXISTS (     SELECT 1     FROM (         SELECT NULL::text[] AS \"Value\"         WHERE FALSE     ) AS w     WHERE w.\"Value\" IS NOT NULL AND w.\"Value\" && b.\"Tags\")",
            Where(db => db.Bookings.Where(b => wanted.Any(w => w.Overlaps(b.Tags)))));
    }

    [TestMethod]
    public void Count_OverAnEmptyCapturedList_ReadsNoRows()
    {
        var wanted = new List<StringSet>();

        StringAssert.Contains(
            Where(db => db.Bookings.Where(b => wanted.Count(w => w.IsSubsetOf(b.Tags)) == 0)),
            "WHERE (     SELECT count(*)::int     FROM (         SELECT NULL::text[] AS \"Value\"         WHERE FALSE     ) AS w     WHERE w.\"Value\" IS NOT NULL AND w.\"Value\" <@ b.\"Tags\") = 0");
    }

    [TestMethod]
    public void Contains_OverEFParameter_IsRefusedWithWhatToWriteInstead()
    {
        var wanted = new List<StringSet> { StringSet.From("a") };
        using var context = new TestDbContext();

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Bookings.Where(b => EF.Parameter(wanted).Contains(b.Tags)).ToQueryString());

        StringAssert.Contains(refusal.Message, "A collection of StringSet cannot be sent as a single parameter ('EF.Parameter')");
        StringAssert.Contains(refusal.Message, "Remove 'EF.Parameter'");
    }

    [TestMethod]
    public void Contains_OverEFConstant_KeepsItsLiterals()
    {
        var wanted = new List<StringSet> { StringSet.From("a", "b"), StringSet.From("c") };

        Assert.AreEqual(
            "WHERE b.\"Tags\" IN (ARRAY['a','b']::text[], ARRAY['c']::text[])",
            Where(db => db.Bookings.Where(b => EF.Constant(wanted).Contains(b.Tags))));
    }

    [TestMethod]
    public void Contains_UnderAContextConfiguredForConstants_KeepsItsLiterals()
    {
        var wanted = new List<StringSet> { StringSet.From("a", "b"), StringSet.From("c") };
        using var context = new ConstantCollectionsContext();

        Assert.AreEqual(
            "WHERE b.\"Tags\" IN (ARRAY['a','b']::text[], ARRAY['c']::text[])",
            WhereOf(context.Bookings.Where(b => wanted.Contains(b.Tags))));
    }

    /// <summary>
    /// Membership among several sets is an <c>IN</c>, which compares arrays as written. Over a server-side
    /// text <c>Union</c> the array is canonical since 11.0.0 (#479), so it translates like any other
    /// family's; until then it was refused. EF Core writes a single candidate as <c>=</c>.
    /// </summary>
    [TestMethod]
    public void Contains_OfAServerSideUnion_ComparesTheCanonicalArray_AmongSeveralAndForOne()
    {
        var several = new List<StringSet> { StringSet.From("a", "b"), StringSet.From("c") };
        var one     = new List<StringSet> { StringSet.From("a", "b") };
        using var context = new TestDbContext();

        foreach (var sql in new[]
                 {
                     context.Bookings.Where(b => several.Contains(b.Tags.Union(b.Tags))).ToQueryString(),
                     context.Bookings.Where(b => one.Contains(b.Tags.Union(b.Tags))).ToQueryString()
                 })
        {
            StringAssert.Contains(sql, "SELECT DISTINCT ON (convert_to(vr0.x, 'UTF8')) vr0.x");
            StringAssert.Contains(sql, "FROM unnest(array_cat(b.\"Tags\", b.\"Tags\")) WITH ORDINALITY AS vr0(x)");
        }
    }

    [TestMethod]
    public void Contains_OverACapturedListOfPrimitives_IsUnchanged()
    {
        // The rewrite is keyed to registered value set types: an ordinary collection still binds as
        // one array parameter.
        var wanted = new List<string> { "a", "b" };

        Assert.AreEqual("WHERE b.\"Tag\" = ANY (@wanted)", Where(db => db.Bookings.Where(b => wanted.Contains(b.Tag))));
    }

    private sealed class ConstantCollectionsContext : DbContext
    {
        public DbSet<Booking> Bookings => Set<Booking>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                "Host=localhost;Database=valueranges_tests;Username=postgres",
                npgsql => npgsql.UseValueRanges().UseParameterizedCollectionMode(ParameterTranslationMode.Constant));
    }
}
