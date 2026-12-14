using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A string set column compares its elements as memory does only under a byte-order collation (#483). Any other
/// collation on a <see cref="StringSet"/> or <see cref="StringSet{TElement}"/> column is rejected when the model is
/// built, and <c>EF.Functions.Collate</c> over a string set when the query is. That a nondeterministic collation
/// answers differently is measured in the issue; that "C" answers as memory does is <c>StringSetCollationIntegrationTests</c>'.
/// </summary>
[TestClass]
public sealed class StringSetCollationTests
{
    [TestMethod]
    public void AStringSetColumn_WithACollationThatMayNotCompareBytes_IsRejectedWhenTheModelIsBuilt()
    {
        using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Tags).UseCollation("case_insensitive"));

        var e = Assert.ThrowsExactly<InvalidOperationException>(() => _ = context.Model);

        StringAssert.Contains(e.Message, "'Post.Tags' is a StringSet column with the collation 'case_insensitive'");
        StringAssert.Contains(e.Message, "Remove the collation, or use \"C\"");
    }

    [TestMethod]
    public void AWrapperStringSetColumn_WithACollation_IsRejectedToo()
    {
        using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Keys).UseCollation("de-DE-x-icu"));

        var e = Assert.ThrowsExactly<InvalidOperationException>(() => _ = context.Model);

        StringAssert.Contains(e.Message, "'Post.Keys' is a StringSet<TestKey> column with the collation 'de-DE-x-icu'");
    }

    [TestMethod]
    [DataRow("C")]
    [DataRow("POSIX")]
    [DataRow("ucs_basic")]
    [DataRow("pg_c_utf8")]
    [DataRow("default")]
    public void AStringSetColumn_WithAByteOrderCollation_IsMappedWithIt(string collation)
    {
        using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Tags).UseCollation(collation));

        // Npgsql quotes an identifier only when it needs to: "C", "POSIX" and the keyword "default", but ucs_basic.
        var script = context.Database.GenerateCreateScript();
        Assert.IsTrue(script.Contains($"\"Tags\" text[] COLLATE {collation} NOT NULL", StringComparison.Ordinal)
                   || script.Contains($"\"Tags\" text[] COLLATE \"{collation}\" NOT NULL", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AStringSetInsideAJsonDocument_IsNotChecked_SinceTheDocumentHoldsItsLiteral()
    {
        using var context = new CollationContext(model => model.Entity<Post>().ComplexProperty(p => p.Doc, doc =>
        {
            doc.ToJson();
            doc.Property(d => d.Labels).UseCollation("case_insensitive");
        }));

        Assert.IsNotNull(context.Model.FindEntityType(typeof(Post)));
    }

    [TestMethod]
    public void EfFunctionsCollate_OverAStringSet_IsRefusedUnlessItComparesBytes()
    {
        using var context = new CollationContext(_ => { });

        var e = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Posts.Where(p => EF.Functions.Collate(p.Tags, "case_insensitive").Contains("a")).ToQueryString());
        StringAssert.Contains(e.Message, "A string set cannot be compared under the collation 'case_insensitive'");

        var a = StringSet.From("a");
        Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Posts.Where(p => EF.Functions.Collate(p.Tags, "case_insensitive") == a).ToQueryString());
        Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Posts.Select(p => EF.Functions.Collate(p.Tags, "case_insensitive").Remove("a")).ToQueryString());

        StringAssert.Contains(
            context.Posts.Where(p => EF.Functions.Collate(p.Tags, "C").Contains("a")).ToQueryString(),
            "(p.\"Tags\" COLLATE \"C\") @> ARRAY['a']::text[]");
    }

    /// <summary>
    /// A value compared with a string set brings its collation to the comparison, since PostgreSQL derives the
    /// operator's from both sides (#507). Through a derived table's column, a set operation's and a scalar subquery
    /// the query is rejected as for the column itself; a byte-order collation, an explicit "C" over the column, and a
    /// CASE that only tests the column run.
    /// </summary>
    [TestMethod]
    public void AnElementWithACollationThatMayNotCompareBytes_IsRejected_WhereverItComesFrom()
    {
        using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive"));

        void Rejected(Func<IQueryable> query, string what)
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "with a value under the collation 'case_insensitive'", what);
        }

        Rejected(() => context.Posts.Where(p => p.Tags.Contains(p.Owner)), "a column");
        Rejected(() => context.Posts.Where(p => p.Tags.Contains(p.Owner + "!")), "a concatenation");
        Rejected(() => context.Posts.Where(p => p.Tags.Contains(p.Id > 0 ? p.Owner : "a")), "a CASE result");
        Rejected(() => context.Posts.Select(p => new { p.Tags, Name = p.Owner }).OrderBy(x => x.Name).Take(5).Where(x => x.Tags.Contains(x.Name)),
                 "a derived table's column");
        Rejected(() => context.Posts.Select(p => new { p.Tags, Name = p.Owner })
                              .Concat(context.Posts.Select(p => new { p.Tags, Name = "x" }))
                              .Where(x => x.Tags.Contains(x.Name)), "a set operation's column");
        Rejected(() => context.Posts.Select(p => p.Tags.Remove(p.Owner)), "Remove in a projection");
        Rejected(() => context.Posts.Select(p => p.Tags.Add(p.Owner).Count), "Add, counted");
        Rejected(() => context.Posts.Where(p => p.Tags.Contains(EF.Functions.Collate("a", "case_insensitive"))), "EF.Functions.Collate");

        StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(EF.Functions.Collate(p.Owner, "C"))).ToQueryString(),
                              "@> ARRAY[p.\"Owner\" COLLATE \"C\"]");
        StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(p.Owner.Length > 0 ? "a" : "b")).ToQueryString(), "@> ARRAY[CASE");
        StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(p.Plain)).ToQueryString(), "@> ARRAY[p.\"Plain\"]");
    }

    /// <summary>
    /// A property of a JSON column whose column type declares a collation is read through a column definition list that
    /// declares it, <c>jsonb_to_recordset(…) AS ("Typed" text COLLATE "case_insensitive")</c>, and compares under it:
    /// the guard took the function's arguments' collation, which a document has none of, and the query answered as the
    /// collation does (#905, measured in <c>StringSetCollationIntegrationTests</c>).
    /// </summary>
    [TestMethod]
    public void AnElementReadFromAJsonColumnList_TakesTheCollationItsColumnTypeDeclares()
    {
        using var context = new JsonMembersContext();

        foreach (var (what, query) in new (string, Func<IQueryable<MemberPost>>)[]
                 {
                     ("Contains", () => context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Typed)))),
                     ("Remove", () => context.Posts.Where(p => p.Members.Any(m => p.Tags.Remove(m.Typed).Count == 0)))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "'case_insensitive'", what);
        }

        static string Sql(IQueryable<MemberPost> query) => string.Join(' ', query.ToQueryString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // The list does declare it, so the refusal is about what PostgreSQL will do. Npgsql 10 lists every property of
        // the document, Npgsql 11 the ones the query reads.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(EF.Functions.Collate(m.Typed, "C"))))),
                              """ "Typed" text COLLATE "case_insensitive" )""");
        // EF.Functions.Collate(…, "C") wins over the column's collation, as for any column.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(EF.Functions.Collate(m.Typed, "C"))))),
                              """@> ARRAY[m."Typed" COLLATE "C"]::text[]""");
        // A column type without one, and UseCollation, which Npgsql does not write into the list, compare bytes.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Plain)))), """@> ARRAY[m."Plain"]::text[]""");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Named)))), """AS ( "Named" text,""");
    }

    /// <summary>
    /// A column type that declares a collation gives the column that collation in its table as <c>UseCollation</c>
    /// does, and was not read: a value from it compared with a string set passed (#905). On release/10.x a string set
    /// column declared so is not rejected when the model is built: no released version had one working (#912).
    /// </summary>
    [TestMethod]
    public void AColumnTypeThatDeclaresACollation_CountsAsTheColumnsCollation()
    {
        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType("text COLLATE \"case_insensitive\"")))
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString());
            StringAssert.Contains(e.Message, "'case_insensitive'");
            StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(EF.Functions.Collate(p.Owner, "C"))).ToQueryString(), "COLLATE \"C\"");
        }

        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType("text COLLATE pg_catalog.\"C\"")))
            StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString(), "@> ARRAY[p.\"Owner\"]");
    }

    /// <summary>
    /// A collation the column type spells as PostgreSQL allows, with no space before a quoted name or a comment before
    /// it, is read on a table column and on a JSON element alike: both ran under it (#913).
    /// </summary>
    [TestMethod]
    [DataRow("text COLLATE\"case_insensitive\"")]
    [DataRow("text COLLATE /* x */ \"case_insensitive\"")]
    [DataRow("text COLLATE CASE_INSENSITIVE")]
    public void ACollationSpelledAsPostgreSqlAllows_IsRefusedOnATableColumnAndAJsonElement(string columnType)
    {
        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType(columnType)))
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString(), columnType);
            StringAssert.Contains(e.Message, "'case_insensitive'", columnType);
        }

        using (var context = new JsonMembersContext(columnType))
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(
                () => context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Typed))).ToQueryString(), columnType);
            StringAssert.Contains(e.Message, "'case_insensitive'", columnType);
        }
    }

    /// <summary>A COLLATE the reader can't follow is refused, quoting the column type, rather than read as none (#913).</summary>
    [TestMethod]
    public void ACollateClauseWithoutAReadableName_IsRefusedQuotingTheColumnType()
    {
        using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType("text COLLATE U&\"!0063i\" UESCAPE '!'"));
        var e = Assert.ThrowsExactly<InvalidOperationException>(() => context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString());
        StringAssert.Contains(e.Message, "UESCAPE");
    }

    [TestMethod]
    [DataRow("text COLLATE \"case_insensitive\"", "case_insensitive")]
    [DataRow("text collate ci", "ci")]
    [DataRow("character varying(20) COLLATE \"de-DE-x-icu\"", "de-DE-x-icu")]
    [DataRow("text COLLATE pg_catalog.\"C\"", "C")]
    [DataRow("text COLLATE \"my\"\"one\"", "my\"one")]
    [DataRow("text[] COLLATE \"ci\"", "ci")]
    [DataRow("text", null)]
    [DataRow("collated_text", null)]
    [DataRow(null, null)]
    // As PostgreSQL reads them (#913): no space before a quoted name, a comment in between, case folding, U&"…".
    [DataRow("text COLLATE\"ci\"", "ci")]
    [DataRow("text COLLATE /* x */ \"ci\"", "ci")]
    [DataRow("text COLLATE /* a /* nested */ one */ \"ci\"", "ci")]
    [DataRow("text COLLATE -- to the end of the line\n \"ci\"", "ci")]
    [DataRow("text COLLATE UCS_BASIC", "ucs_basic")]
    [DataRow("text COLLATE CI", "ci")]
    [DataRow("text COLLATE U&\"ci\"", "ci")]
    [DataRow("text COLLATE u&\"\\0063i\"", "ci")]
    [DataRow("text COLLATE pg_catalog . \"C\"", "C")]
    // Not a COLLATE clause: inside a comment or a quoted name.
    [DataRow("text /* COLLATE \"ci\" */", null)]
    [DataRow("\"text COLLATE ci\"", null)]
    // Only the column's own COLLATE, as the server takes it (#928): not one inside a CHECK or a DEFAULT, a dollar-quoted
    // or an E'' string; another schema's "C" is not the built-in one; a second COLLATE is not read, and fails closed.
    [DataRow("text COLLATE s.\"C\"", "s.C")]
    [DataRow("text CHECK (length(\"Owner\" COLLATE \"C\") > 0) COLLATE ci", "ci")]
    [DataRow("text DEFAULT $$ COLLATE \"C\" $$ COLLATE ci", "ci")]
    [DataRow("text DEFAULT $q$ COLLATE \"C\" $q$ COLLATE ci", "ci")]
    [DataRow("text DEFAULT E'x\\' COLLATE \"C\" --' COLLATE ci", "ci")]
    [DataRow("text DEFAULT $q$ $$ COLLATE \"C\" $q$ COLLATE ci", "ci")]
    [DataRow("text DEFAULT $a$ $A$ COLLATE \"C\" $a$ COLLATE ci", "ci")]
    [DataRow("text DEFAULT E'x''\\' COLLATE \"C\" --' COLLATE ci", "ci")]
    [DataRow("text -- a comment ends at a carriage return\r COLLATE ci", "ci")]
    [DataRow("text DEFAULT 'x' -- too\r COLLATE ci", "ci")]
    [DataRow("character varying(20) COLLATE ci", "ci")]
    [DataRow("text COLLATE ci COLLATE \"C\"", "text COLLATE ci COLLATE \"C\"")]
    // A keyword with no name the reader understands: the store type comes back, which no byte-order collation is named.
    [DataRow("text COLLATE", "text COLLATE")]
    [DataRow("text COLLATE 42", "text COLLATE 42")]
    [DataRow("text COLLATE U&\"!0063i\" UESCAPE '!'", "text COLLATE U&\"!0063i\" UESCAPE '!'")]
    public void AStoreTypesCollation_IsReadFromItsCollateClause(string? storeType, string? collation)
        => Assert.AreEqual(collation, CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Infrastructure.StringSetCollation.OfStoreType(storeType));

    public sealed class MemberPost
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public List<PostMember> Members { get; set; } = [];
    }

    public sealed class PostMember
    {
        /// <summary>HasColumnType("text COLLATE \"case_insensitive\"").</summary>
        public string Typed { get; set; } = "";

        /// <summary>UseCollation("case_insensitive"), which the column list does not carry.</summary>
        public string Named { get; set; } = "";

        public string Plain { get; set; } = "";
    }

    private sealed class JsonMembersContext(string typedColumnType = "text COLLATE \"case_insensitive\"") : DbContext
    {
        public DbSet<MemberPost> Posts => Set<MemberPost>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges())
                             .ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKey>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<MemberPost>().OwnsMany(p => p.Members, members =>
            {
                members.ToJson();
                members.Property(m => m.Typed).HasColumnType(typedColumnType);
                members.Property(m => m.Named).UseCollation("case_insensitive");
            });
    }

    public sealed class Post
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public string Owner { get; set; } = "";

        public string Plain { get; set; } = "";

        public StringSet<TestKey> Keys { get; set; } = StringSet<TestKey>.Empty;

        public PostDoc Doc { get; set; } = new();
    }

    public sealed class PostDoc
    {
        public StringSet Labels { get; set; } = StringSet.Empty;
    }

    private sealed class CollationContext(Action<ModelBuilder> configure) : DbContext
    {
        public DbSet<Post> Posts => Set<Post>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges())
                             // Each test configures the model differently.
                             .ReplaceService<IModelCacheKeyFactory, PerInstanceModelCacheKey>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Post>().ComplexProperty(p => p.Doc, doc => doc.ToJson());
            configure(modelBuilder);
        }
    }

    private sealed class PerInstanceModelCacheKey : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context, designTime);
    }
}
