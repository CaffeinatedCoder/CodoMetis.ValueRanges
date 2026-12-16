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
        // only, so the list's values compared under their own collation without a word (#829). (EF Core does not
        // translate a question over an array column that has a collation, so that source cannot be shown here.)
        using var context = new CollationContext(model =>
        {
            model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
            model.Entity<Post>().Property(p => p.OwnerNames).UseCollation("case_insensitive");
        });

        foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                 {
                     ("a list of one", () => context.Posts.Where(p => new[] { p.Owner }.Any(n => p.Tags.Contains(n)))),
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
                              """FROM (VALUES (p."Owner" COLLATE "C")) AS v("Value")""");
    }

    [TestMethod]
    public void AValueReadFromATableValuedFunction_TakesItsArgumentsCollation()
    {
        // PostgreSQL gives a function's column its arguments' collation when it returns a scalar, and its type's
        // default when it returns a row. The model holds neither, only the columns the entity maps, so a mapped
        // function's column takes its arguments' collation whatever it returns (#854, measured in
        // StringSetCollationIntegrationTests).
        using var context = new CollationContext(model =>
        {
            model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
            model.Entity<Post>().Property(p => p.OwnerNames).UseCollation("case_insensitive");
            model.Entity<OwnerName>().HasNoKey().ToTable((string?)null);
            model.Entity<SingleName>().HasNoKey().ToTable((string?)null);
            model.Entity<UnnestedName>().HasNoKey().ToTable((string?)null).Property(n => n.Value).HasColumnName("u");
            model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.NamesOf))!).HasName("names_of");
            model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.NameOf))!).HasName("name_of");
            model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.Unnest))!).HasName("unnest");
        });

        foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                 {
                     ("two columns", () => context.Posts.Where(p => context.NamesOf(p.Owner).Any(n => p.Tags.Contains(n.Name)))),
                     ("one column, two mapped", () => context.Posts.Where(p => context.NameOf(p.Owner).Any(n => p.Tags.Contains(n.Name)))),
                     ("unnest", () => context.Posts.Where(p => context.Unnest(p.OwnerNames).Any(n => p.Tags.Contains(n.Value))))
                 })
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
            StringAssert.Contains(e.Message, "'case_insensitive'", what);
        }

        static string Sql(IQueryable<Post> query) => string.Join(' ', query.ToQueryString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        StringAssert.Contains(Sql(context.Posts.Where(p => context.NamesOf(p.Owner).Any(n => p.Tags.Contains(EF.Functions.Collate(n.Name, "C"))))),
                              """FROM names_of(p."Owner") AS n WHERE p."Tags" @> ARRAY[n."Name" COLLATE "C"]::text[]""");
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

        // The list does declare it, so the refusal is about what PostgreSQL will do.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(EF.Functions.Collate(m.Typed, "C"))))),
                              """AS ("Typed" text COLLATE "case_insensitive")""");
        // EF.Functions.Collate(…, "C") wins over the column's collation, as for any column.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(EF.Functions.Collate(m.Typed, "C"))))),
                              """@> ARRAY[m."Typed" COLLATE "C"]::text[]""");
        // A column type without one, and UseCollation, which Npgsql does not write into the list, compare bytes.
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Plain)))), """@> ARRAY[m."Plain"]::text[]""");
        StringAssert.Contains(Sql(context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Named)))), """AS ("Named" text""");
    }

    /// <summary>
    /// A column type that declares a collation gives the column that collation in its table as <c>UseCollation</c>
    /// does, and was not read: a value from it compared with a string set, and a string set column declared so, passed
    /// (#905).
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

        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Tags).HasColumnType("text[] COLLATE \"case_insensitive\"")))
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => _ = context.Model);
            StringAssert.Contains(e.Message, "'Post.Tags' is a StringSet column with the collation 'case_insensitive'");
            // The remedy that builds: "use C" in the column type is a type Npgsql does not map a string set to (#915).
            StringAssert.Contains(e.Message, "which its column type 'text[] COLLATE \"case_insensitive\"' declares");
            StringAssert.Contains(e.Message, "Take the COLLATE clause out of the column type, HasColumnType(\"text[]\"), and use UseCollation(\"C\")");
        }

        // As the message says, the model builds.
        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Tags).HasColumnType("text[]").UseCollation("C")))
            Assert.IsNotNull(context.Model.FindEntityType(typeof(Post)));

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

    /// <summary>
    /// A value of a column type that is not one of PostgreSQL's text types, a domain over text, may carry a collation the
    /// model can't show: <c>CREATE DOMAIN ci_text AS text COLLATE ci</c> keeps it through the <c>ARRAY[x]::text[]</c> the
    /// operators are written with, and a string set compared with it answered under it (#914). Refused, on a table
    /// column and a JSON element alike, unless it is collated explicitly; PostgreSQL's own types run.
    /// </summary>
    [TestMethod]
    public void AValueOfAColumnTypeThatIsNotAPostgreSqlTextType_IsRefusedUnlessCollated()
    {
        using (var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType("ci_text")))
        {
            foreach (var (what, query) in new (string, Func<IQueryable<Post>>)[]
                     {
                         ("Contains", () => context.Posts.Where(p => p.Tags.Contains(p.Owner))),
                         ("Remove", () => context.Posts.Where(p => p.Tags.Remove(p.Owner).Count == 0)),
                         ("Contains(Owner + \"!\")", () => context.Posts.Where(p => p.Tags.Contains(p.Owner + "!")))
                     })
            {
                var e = Assert.ThrowsExactly<InvalidOperationException>(() => query().ToQueryString(), what);
                StringAssert.Contains(e.Message, "column type 'ci_text'", what);

                // The message names the property and the model changes that make the column compare bytes: "map the
                // column as text" would bring the domain's collation back unseen (the review of PR #874).
                StringAssert.Contains(e.Message, "'Post.Owner'", what);
                StringAssert.Contains(e.Message, "HasColumnType(\"ci_text COLLATE \\\"C\\\"\") or UseCollation(\"C\")", what);
                StringAssert.Contains(e.Message, "EF.Functions.Collate(value, \"C\")", what);
                StringAssert.Contains(e.Message, "docs/efcore.md#store-a-value-set-in-an-array-column", what);
                StringAssert.Contains(e.Message, "apply the migration", what);
                // An enum the model doesn't declare can't be told from a domain, and the remedies above fail on one (42804).
                StringAssert.Contains(e.Message, "declare it in the model with HasPostgresEnum or MapEnum instead", what);
                Assert.DoesNotContain("as text", e.Message, what);
            }

            StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(EF.Functions.Collate(p.Owner, "C"))).ToQueryString(), "COLLATE \"C\"");
        }

        using (var context = new JsonMembersContext("ci_text"))
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => context.Posts.Where(p => p.Members.Any(m => p.Tags.Contains(m.Typed))).ToQueryString());
            StringAssert.Contains(e.Message, "column type 'ci_text'");

            // A JSON property is read through a column definition list, which takes the column type and not UseCollation:
            // the message names the property and offers only what runs there (the check of PR #874's fixes).
            StringAssert.Contains(e.Message, "PostMember.Typed'");
            StringAssert.Contains(e.Message, "HasColumnType(\"ci_text COLLATE \\\"C\\\"\")");
            Assert.DoesNotContain("UseCollation", e.Message);
        }

        foreach (var builtIn in new[]
                 {
                     "text", "character varying(20)", "varchar(10)", "character(3)", "citext", "TEXT", "pg_catalog.text", "jsonb",
                     "text /* x */ COLLATE \"C\"", "text\nCOLLATE \"C\"", "\"text\" COLLATE \"C\"", "text DEFAULT ('x' COLLATE ci)",
                     "text GENERATED ALWAYS AS (upper(\"Name\")) STORED", "ci_text COLLATE \"C\""
                 })
        {
            using var context = new CollationContext(model => model.Entity<Post>().Property(p => p.Owner).HasColumnType(builtIn));
            StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString(), "@> ARRAY[p.\"Owner\"]", builtIn);
        }
    }

    [TestMethod]
    [DataRow("ci_text", true)]
    [DataRow("public.ci_text", true)]
    [DataRow("my_text(20)", true)]
    [DataRow("text", false)]
    [DataRow("character varying(20)", false)]
    [DataRow("text[]", false)]
    [DataRow("text COLLATE \"ci\"", false)]
    [DataRow("citext", false)]
    [DataRow(null, false)]
    // Read as PostgreSQL reads a column definition, not by its first space (the review of #958 on PR #874): each of
    // these is the type text, under a byte-order collation or none, and 11.0.0-preview.5 answered it as memory does.
    [DataRow("text /* x */ COLLATE \"C\"", false)]
    [DataRow("text\nCOLLATE \"C\"", false)]
    [DataRow("text\r\nCOLLATE \"C\"", false)]
    [DataRow("text\tCOLLATE \"C\"", false)]
    [DataRow("\"text\" COLLATE \"C\"", false)]
    [DataRow("text COLLATE\"C\"", false)]
    [DataRow("text DEFAULT 'x' COLLATE \"C\"", false)]
    [DataRow("text DEFAULT ('x' COLLATE ci)", false)]
    [DataRow("text GENERATED ALWAYS AS (upper(\"Name\")) STORED", false)]
    [DataRow("text NOT NULL", false)]
    [DataRow("text -- a comment\n", false)]
    [DataRow("pg_catalog.\"text\"", false)]
    [DataRow("national character varying(5)", false)]
    [DataRow("\"char\"", false)]
    [DataRow("text ARRAY", false)]
    // A domain stays unknown however it is spelled, unless the column type collates it by bytes itself.
    [DataRow("ci_text /* text */", true)]
    [DataRow("\"ci_text\" DEFAULT 'text'", true)]
    [DataRow("ci_text\nCOLLATE \"ci\"", true)]
    [DataRow("public . ci_text", true)]
    [DataRow("\"TEXT\"", true)]
    [DataRow("ci_text COLLATE \"C\"", false)]
    [DataRow("ci_text COLLATE pg_catalog.\"C\"", false)]
    public void AColumnTypeIsATextTypeOfPostgreSqlsOwn_OrUnknown(string? storeType, bool unknown)
        => Assert.AreEqual(unknown, CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Infrastructure.StringSetCollation.UnknownTextType(storeType) is not null);

    /// <summary>
    /// The column forms the review of PR #874 probed, each with the answer it must give: refused where the column may
    /// compare under a collation the model does not show, and translated where the model shows it compares bytes or
    /// the value is not text in the column. Decided by what the mapping writes (#871), not by the property's CLR type.
    /// </summary>
    public static IEnumerable<object[]> ColumnForms =>
    [
        // A domain over text with a nondeterministic collation: the #914 case, a string property and a wrapper element.
        ["a string on a case-insensitive domain", Form.Owner(o => o.HasColumnType("ci_text")), true],
        ["a StringSet<T> element on a case-insensitive domain", Form.Key(k => k.HasColumnType("ci_text")), true],
        ["a StringSet<T> element on text", Form.Key(k => k.HasColumnType("text")), false],
        ["a table-valued function's StringSet<T> element column, its argument case-insensitive", Form.FunctionKey("text"), true],
        // Recognized as text by what the mapping writes, not by a store type's name (the check of PR #874's fixes).
        ["the same, its column typed citext", Form.FunctionKey("citext"), true],
        // The model says the column compares bytes, whatever the domain's own collation is.
        ["UseCollation(\"C\") on a domain", Form.Owner(o => o.HasColumnType("ci_text").UseCollation("C")), false],
        ["UseCollation(\"C\") on a domain, a StringSet<T> element", Form.Key(k => k.HasColumnType("ci_text").UseCollation("C")), false],
        ["a domain with COLLATE \"C\" in its column type", Form.Owner(o => o.HasColumnType("ci_text COLLATE \"C\"")), false],
        // Not text in the column: the converter writes a number or a uuid, which carries no collation.
        ["a string converted to integer", Form.Owner(o => o.HasConversion<int>().HasColumnType("integer")), false],
        ["a string converted to uuid", Form.Owner(o => o.HasConversion<Guid>().HasColumnType("uuid")), false],
        // An extension's text type, in whatever schema it was installed.
        ["public.citext", Form.Owner(o => o.HasColumnType("public.citext")), false],
        // Refused, because the model cannot tell it from a domain with a nondeterministic collation (the maintainer's
        // decision of 2026-12-15 on PR #874).
        ["a domain over text with no collation", Form.Owner(o => o.HasColumnType("email")), true],
        // An enum has no collation. The model knows the type is one only where it declares it.
        ["a PostgreSQL enum type the model doesn't declare", Form.Owner(o => o.HasColumnType("mood")), true],
        ["a PostgreSQL enum type the model declares", Form.Owner(o => o.HasColumnType("mood"), model => model.HasPostgresEnum("mood", ["happy", "sad"])), false],
        ["the same, its column type schema-qualified", Form.Owner(o => o.HasColumnType("public.mood"), model => model.HasPostgresEnum("mood", ["happy", "sad"])), false],
        ["an enum the model declares in another schema", Form.Owner(o => o.HasColumnType("mood"), model => model.HasPostgresEnum("moods", "mood", ["happy", "sad"])), true]
    ];

    [TestMethod]
    [DynamicData(nameof(ColumnForms))]
    public void AColumnForm_IsRefusedOrTranslated_AsItsCollationIsKnown(string form, Form.Case setup, bool refused)
    {
        using var context = new CollationContext(setup.Configure);
        var query = setup.Query(context);
        if (refused)
        {
            var e = Assert.ThrowsExactly<InvalidOperationException>(() => query.ToQueryString(), form);
            StringAssert.Contains(e.Message, "cannot be compared", form);
        }
        else
            StringAssert.Contains(query.ToQueryString(), "@> ARRAY[", form);
    }

    /// <summary>
    /// <c>MapEnum</c> on the provider's options declares the enum in the model as <c>HasPostgresEnum</c> does, so a
    /// string property on its column runs too (the message names both).
    /// </summary>
    [TestMethod]
    public void AStringOnAnEnumColumnMappedWithMapEnum_IsTranslated()
    {
        using var context = new MapEnumContext();
        StringAssert.Contains(context.Posts.Where(p => p.Tags.Contains(p.Owner)).ToQueryString(), "@> ARRAY[");
    }

    public enum Mood { Happy, Sad }

    private sealed class MapEnumContext : DbContext
    {
        public DbSet<Post> Posts => Set<Post>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges().MapEnum<Mood>("mood"));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Post>().ComplexProperty(p => p.Doc, doc => doc.ToJson());
            modelBuilder.Entity<Post>().Property(p => p.Owner).HasColumnType("mood");
        }
    }

    public static class Form
    {
        public sealed record Case(Action<ModelBuilder> Configure, Func<CollationContext, IQueryable<Post>> Query);

        public static Case Owner(Action<Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<string>> owner, Action<ModelBuilder>? also = null)
            => new(model =>
                   {
                       owner(model.Entity<Post>().Property(p => p.Owner));
                       also?.Invoke(model);
                   },
                   context => context.Posts.Where(p => p.Tags.Contains(p.Owner)));

        public static Case Key(Action<Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<TestKey>> key)
            => new(model => key(model.Entity<Post>().Property(p => p.OwnerKey).HasConversion(k => k.ToString(), v => TestKey.Parse(v, null))),
                   context => context.Posts.Where(p => p.Keys.Contains(p.OwnerKey)));

        public static Case FunctionKey(string columnType)
            => new(model =>
                   {
                       model.Entity<Post>().Property(p => p.Owner).UseCollation("case_insensitive");
                       model.Entity<OwnerName>().HasNoKey().ToTable((string?)null)
                            .Property(n => n.Key).HasConversion(k => k.ToString(), v => TestKey.Parse(v, null)).HasColumnType(columnType);
                       model.HasDbFunction(typeof(CollationContext).GetMethod(nameof(CollationContext.NamesOf))!).HasName("names_of");
                   },
                   context => context.Posts.Where(p => context.NamesOf(p.Owner).Any(n => p.Keys.Contains(n.Key))));
    }

    public sealed class OwnerName
    {
        public string Name { get; set; } = "";

        public int Position { get; set; }

        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public TestKey Key { get; set; }
    }

    public sealed class SingleName
    {
        public string Name { get; set; } = "";

        public string? Extra { get; set; }
    }

    public sealed class UnnestedName
    {
        public string Value { get; set; } = "";
    }

    public sealed class Post
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public string Owner { get; set; } = "";

        public string Plain { get; set; } = "";

        public StringSet<TestKey> Keys { get; set; } = StringSet<TestKey>.Empty;

        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public TestKey OwnerKey { get; set; }

        public PostDoc Doc { get; set; } = new();

        public string[] Aliases { get; set; } = [];

        public string[] OwnerNames { get; set; } = [];
    }

    public sealed class PostDoc
    {
        public StringSet Labels { get; set; } = StringSet.Empty;

        public List<string> Names { get; set; } = [];
    }

    public sealed class CollationContext(Action<ModelBuilder> configure) : DbContext
    {
        public DbSet<Post> Posts => Set<Post>();

        public IQueryable<OwnerName> NamesOf(string owner) => FromExpression(() => NamesOf(owner));

        public IQueryable<SingleName> NameOf(string owner) => FromExpression(() => NameOf(owner));

        public IQueryable<UnnestedName> Unnest(string[] names) => FromExpression(() => Unnest(names));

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
