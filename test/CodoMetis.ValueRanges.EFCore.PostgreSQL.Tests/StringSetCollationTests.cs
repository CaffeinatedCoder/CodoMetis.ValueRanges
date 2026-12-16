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
    /// A set operation's column takes the collation PostgreSQL derives from both arms, whichever comes first and whatever
    /// the first arm's own column is mapped with (#1017): <c>COLLATE "ci"</c> in one arm wins over the <c>"C"</c> of the
    /// other arm's column. With the mapped column first, its collation was taken for the whole. Two columns with
    /// different collations and no <c>COLLATE</c> give a <c>Concat</c> none, which compares bytes and runs.
    /// </summary>
    [TestMethod]
    public void AColumnOfASetOperation_TakesTheCollationOfBothArms_InEitherOrder()
    {
        using var context = new CollationContext(model =>
        {
            model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
            model.Entity<Post>().Property(p => p.Plain).UseCollation("C");
        });

        var bytes = context.Posts.Select(p => new { p.Id, p.Tags, Name = p.Plain });
        var explicitly = context.Posts.Select(p => new { p.Id, p.Tags, Name = EF.Functions.Collate(p.Plain, "case_insensitive") });
        var mapped = context.Posts.Select(p => new { p.Id, p.Tags, Name = p.Owner });
        var computed = context.Posts.Select(p => new { p.Id, p.Tags, Name = p.Owner + "!" });

        foreach (var (arm, other) in new[] { ("COLLATE", explicitly), ("a mapped column", mapped), ("a concatenation", computed) })
        foreach (var (first, second, order) in new[] { (bytes, other, "last"), (other, bytes, "first") })
        foreach (var (op, combined) in new[]
                 {
                     ("Union", first.Union(second)), ("Concat", first.Concat(second)), ("Intersect", first.Intersect(second)), ("Except", first.Except(second)),
                     ("Concat, limited", first.Concat(second).OrderBy(r => r.Id).Take(5)), ("Concat, then Concat with the same", first.Concat(second).Concat(other))
                 })
        {
            var what = $"{op}, {arm} {order}";
            if (arm != "COLLATE" && (op == "Concat" || op == "Concat, limited"))
            {
                StringAssert.Contains(combined.Where(r => r.Tags.Contains(r.Name)).ToQueryString(), "@> ARRAY[", what);
                StringAssert.Contains(combined.Select(r => r.Tags.Remove(r.Name)).ToQueryString(), "array_remove(", what);
                continue;
            }

            var e = Assert.ThrowsExactly<InvalidOperationException>(() => combined.Where(r => r.Tags.Contains(r.Name)).ToQueryString(), what);
            StringAssert.Contains(e.Message, "with a value under the collation 'case_insensitive'", what);
            Assert.ThrowsExactly<InvalidOperationException>(() => combined.Select(r => r.Tags.Remove(r.Name)).ToQueryString(), $"{what}, Remove");

            // Collated "C" where it is used, it compares as memory does.
            StringAssert.Contains(combined.Where(r => r.Tags.Contains(EF.Functions.Collate(r.Name, "C"))).ToQueryString(), "COLLATE \"C\"]", what);
        }

        // Each step's result is a column: an explicit "C" counts in its own step and not in the next (#1017), and a nested
        // Concat is written without parentheses, so it is read from the left as well.
        var c = context.Posts.Select(p => new { p.Id, p.Tags, Name = EF.Functions.Collate(p.Plain, "C") });
        foreach (var (what, query) in new[]
                 {
                     ("COLLATE C, ci, ci, ci", c.Concat(mapped).Concat(mapped).Concat(mapped)), ("ci, COLLATE C, ci, ci", mapped.Concat(c).Concat(mapped).Concat(mapped)),
                     ("C, (ci, ci)", bytes.Concat(mapped.Concat(mapped)))
                 })
            Assert.ThrowsExactly<InvalidOperationException>(() => query.Where(r => r.Tags.Contains(r.Name)).ToQueryString(), what);
        foreach (var (what, query) in new[]
                 {
                     ("COLLATE C, ci", c.Concat(mapped)), ("ci, COLLATE C, ci", mapped.Concat(c).Concat(mapped)), ("(ci, ci) limited, C", mapped.Concat(mapped).OrderBy(r => r.Id).Take(5).Concat(bytes))
                 })
            StringAssert.Contains(query.Where(r => r.Tags.Contains(r.Name)).ToQueryString(), "@> ARRAY[", what);

        // Two arms that compare bytes run.
        StringAssert.Contains(bytes.Concat(bytes).Where(r => r.Tags.Contains(r.Name)).ToQueryString(), "@> ARRAY[");
    }

    [TestMethod]
    public void AnElementReadFromAList_TakesItsCollationWithIt()
    {
        // A list written in the query is a VALUES source. The guard read the collation of a derived table's columns
        // only, so the list's values compared under their own collation without a word (#829, ported as #1049).
        using var context = new CollationContext(model =>
        {
            model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
            model.Entity<Post>().Property(p => p.OwnerNames).UseCollation("case_insensitive");
        });

        foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                 {
                     ("a list of one", () => context.Posts.Where(p => new[] { p.Owner }.Any(n => p.Tags.Contains(n)))),
                     ("a list in a list", () => context.Posts.Where(p => new[] { p.Owner }.Any(n => new[] { n, p.Plain }.Any(m => p.Tags.Contains(m))))),
                     ("a list of two", () => context.Posts.Where(p => new[] { p.Plain, p.Owner }.Any(n => p.Tags.Contains(n)))),
                     ("a computed row", () => context.Posts.Where(p => new[] { p.Plain, p.Owner + "x" }.Any(n => p.Tags.Contains(n)))),
                     ("All", () => context.Posts.Where(p => new[] { p.Owner, "q" }.All(n => !p.Tags.Contains(n)))),
                     ("Count", () => context.Posts.Where(p => new[] { p.Owner, "q" }.Count(n => p.Tags.Contains(n)) > 0)),
                     ("Remove", () => context.Posts.Where(p => new[] { p.Owner, "q" }.Any(n => p.Tags.Remove(n).Count == 1))),
                     // One value picked from the list by a subquery: the comparison is judged before its operands
                     // are walked, so the list has to be read first.
                     ("First of an ordered list", () => context.Posts.Where(p => p.Tags.Contains(new[] { p.Owner, "q" }.OrderBy(n => n).First()))),
                     ("Max of a list", () => context.Posts.Where(p => p.Tags.Contains(new[] { p.Owner, "q" }.Max()!))),
                     // An element of a collated array column.
                     ("an element of a collated array", () => context.Posts.Where(p => p.Tags.Contains(p.OwnerNames[0]))),
                     ("an element of a collated array, computed index", () => context.Posts.Where(p => p.Tags.Contains(p.OwnerNames[p.Id % 2])))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "'case_insensitive'", what);
        }

        // Sources whose values compare bytes run as before: uncollated columns and constants, an uncollated array
        // column, the elements of a JSON array, and a collated value given "C" in the list.
        static string Sql(IQueryable<Post> query) => string.Join(' ', query.ToQueryString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        StringAssert.Contains(Sql(context.Posts.Where(p => new[] { p.Plain, "q" }.Any(n => p.Tags.Contains(n)))),
                              """FROM (VALUES (p."Plain"), ('q')) AS v("Value") WHERE p."Tags" @> ARRAY[v."Value"]::text[]""");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Aliases.Any(n => p.Tags.Contains(n)))),
                              """FROM unnest(p."Aliases") AS a(value) WHERE p."Tags" @> ARRAY[a.value]::text[]""");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Doc.Names.Any(n => p.Tags.Contains(n)))),
                              """FROM jsonb_array_elements_text(p."Doc" -> 'Names') WITH ORDINALITY AS n(element) WHERE p."Tags" @> ARRAY[n.element]::text[]""");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Tags.Contains(new[] { p.Plain, "q" }.OrderBy(n => n).First()))), "FROM (VALUES (p.\"Plain\"), ('q')) AS v(\"Value\")");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Tags.Contains(p.Aliases[0]))), "p.\"Tags\" @> ARRAY[p.\"Aliases\"[1]]::text[]");
        StringAssert.Contains(Sql(context.Posts.Where(p => new[] { EF.Functions.Collate(p.Owner, "C") }.Any(n => p.Tags.Contains(n)))),
                              """FROM (VALUES (CAST(p."Owner" COLLATE "C" AS text))) AS v("Value")""");
    }

    /// <summary>
    /// PostgreSQL passes its arguments' collation on to a table-valued function that returns one column, and gives each
    /// column of one that returns several its type's own (#854, #829). The model shows what the entity maps, so a function
    /// mapped to one column is refused and one mapped to several runs, also where EF Core rewrote the argument.
    /// </summary>
    [TestMethod]
    public void AValueReadFromATableValuedFunction_TakesItsArgumentsCollation_IfItMapsOneColumn()
    {
        using var context = new CollationContext(model =>
        {
            model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
            model.Entity<OwnerName>().HasNoKey().ToTable((string?)null);
            model.Entity<SingleName>().HasNoKey().ToTable((string?)null);
            model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.NamesOf))!).HasName("names_of");
            model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.NameOf))!).HasName("name_of");
        });

        foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                 {
                     ("one column", () => context.Posts.Where(p => context.NameOf(p.Owner).Any(n => p.Tags.Contains(n.Name)))),
                     ("one column, a computed argument", () => context.Posts.Where(p => context.NameOf(p.Owner + "!").Any(n => p.Tags.Contains(n.Name))))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "'case_insensitive'", what);
        }

        foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                 {
                     ("two columns", () => context.Posts.Where(p => context.NamesOf(p.Owner).Any(n => p.Tags.Contains(n.Name)))),
                     ("two columns, a subquery as the argument",
                      () => context.Posts.Where(p => context.NamesOf(context.Posts.OrderBy(o => o.Id).Select(o => o.Owner).First()).Any(n => p.Tags.Contains(n.Name)))),
                     ("one column, an argument under \"C\"", () => context.Posts.Where(p => context.NameOf(EF.Functions.Collate(p.Owner, "C")).Any(n => p.Tags.Contains(n.Name)))),
                     ("one column, given \"C\"", () => context.Posts.Where(p => context.NameOf(p.Owner).Any(n => p.Tags.Contains(EF.Functions.Collate(n.Name, "C")))))
                 })
            StringAssert.Contains(query().ToQueryString(), "p.\"Tags\" @> ARRAY[n.\"Name\"", what);
    }

    /// <summary>
    /// A single property of a JSON column is read with <c>->></c>, as text under no collation, whatever its column type
    /// declares, so it compares bytes also behind a set operation or a grouping (#924, ported as #1048). Beside another
    /// value in a list EF Core casts to that type, <c>'a'::text COLLATE "ci"</c>, which does put the collation on it.
    /// </summary>
    [TestMethod]
    public void AJsonPropertyWhoseColumnTypeDeclaresACollation_ComparesBytes_UnlessAListCastsToIt()
    {
        using var context = new JsonMembersContext();
        var typed = context.Posts.Select(p => new { p.Id, p.Tags, Name = p.Doc.Typed });

        foreach (var (what, query) in new[]
                 {
                     ("directly", typed), ("Concat", typed.Concat(typed)), ("Union", typed.Union(typed)), ("Distinct", typed.Distinct()),
                     ("Concat with a plain one", typed.Concat(context.Posts.Select(p => new { p.Id, p.Tags, Name = p.Doc.Plain }))),
                     ("limited", typed.OrderBy(x => x.Id).Take(5)), ("a grouping key", typed.GroupBy(x => x).Select(g => g.Key))
                 })
        {
            StringAssert.Contains(query.Where(x => x.Tags.Contains(x.Name)).ToQueryString(), "@> ARRAY[", what);
            StringAssert.Contains(query.Select(x => x.Tags.Remove(x.Name)).ToQueryString(), "array_remove(", what);
        }

        var cast = context.Posts.Where(p => new[] { "a", p.Doc.Typed }.Any(n => p.Tags.Contains(n)));
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => cast.ToQueryString()).Message, "'case_insensitive'");
        StringAssert.Contains(context.Posts.Where(p => new[] { "a", p.Doc.Typed }.Any(n => n.Length > 1)).ToQueryString(), "'a'::text COLLATE \"case_insensitive\"",
                              "the cast is the server's reason to compare under it");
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

        public PostMember Doc { get; set; } = new();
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
        {
            modelBuilder.Entity<MemberPost>().OwnsMany(p => p.Members, members =>
            {
                members.ToJson();
                members.Property(m => m.Typed).HasColumnType(typedColumnType);
                members.Property(m => m.Named).UseCollation("case_insensitive");
            });
            modelBuilder.Entity<MemberPost>().ComplexProperty(p => p.Doc, doc =>
            {
                doc.ToJson();
                doc.Property(m => m.Typed).HasColumnType(typedColumnType);
            });
        }
    }

    public sealed class Post
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public string Owner { get; set; } = "";

        public string Plain { get; set; } = "";

        public string[] OwnerNames { get; set; } = [];

        public string[] Aliases { get; set; } = [];

        public StringSet<TestKey> Keys { get; set; } = StringSet<TestKey>.Empty;

        public PostDoc Doc { get; set; } = new();
    }

    public sealed class PostDoc
    {
        public StringSet Labels { get; set; } = StringSet.Empty;

        public List<string> Names { get; set; } = [];
    }

    public sealed class OwnerName
    {
        public string Name { get; set; } = "";

        public int Position { get; set; }
    }

    public sealed class SingleName
    {
        public string Name { get; set; } = "";
    }

    private sealed class CollationContext(Action<ModelBuilder> configure) : DbContext
    {
        public DbSet<Post> Posts => Set<Post>();

        public IQueryable<OwnerName> NamesOf(string owner) => FromExpression(() => NamesOf(owner));

        public IQueryable<SingleName> NameOf(string owner) => FromExpression(() => NameOf(owner));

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
