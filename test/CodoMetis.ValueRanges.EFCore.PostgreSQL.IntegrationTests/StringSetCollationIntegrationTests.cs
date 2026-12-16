using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A string set column with a byte-order collation answers as memory does (#483), where a nondeterministic one did
/// not: on a case-insensitive column <c>Contains("a")</c> was true for <c>{A}</c> and <c>ExecuteUpdate</c> with
/// <c>Remove("a")</c> stored <c>{}</c>. That collation is now rejected when the model is built.
/// </summary>
[TestClass]
public sealed class StringSetCollationIntegrationTests
{
    [TestMethod]
    public async Task AStringSetColumnCollatedC_ComparesElementsAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_c");
        var stored = StringSet.From("A", "b");
        var a = StringSet.From("a");

        await using (var seed = new CollatedContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Posts.Add(new CollatedPost { Id = 1, Tags = stored });
            await seed.SaveChangesAsync();
        }

        await using (var context = new CollatedContext(connectionString))
        {
            Assert.AreEqual(stored.Contains("a"), await context.Posts.AnyAsync(p => p.Tags.Contains("a")), "Contains(\"a\")");
            Assert.AreEqual(stored.Contains("A"), await context.Posts.AnyAsync(p => p.Tags.Contains("A")), "Contains(\"A\")");
            Assert.AreEqual(stored.Overlaps(a), await context.Posts.AnyAsync(p => p.Tags.Overlaps(a)), "Overlaps({a})");
            Assert.AreEqual(stored.Remove("a"), await context.Posts.Select(p => p.Tags.Remove("a")).SingleAsync(), "Remove(\"a\")");

            await context.Posts.ExecuteUpdateAsync(s => s.SetProperty(p => p.Tags, p => p.Tags.Remove("a")));
        }

        await using (var reread = new CollatedContext(connectionString))
            Assert.AreEqual(stored.Remove("a"), (await reread.Posts.SingleAsync()).Tags, "ExecuteUpdate with Remove(\"a\")");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// PostgreSQL takes an operator's collation from both sides, so an element from a case-insensitive column, or
    /// collated by <c>EF.Functions.Collate</c>, made <c>@&gt;</c> and <c>array_remove</c> compare case-insensitively with
    /// the set column uncollated, as #483's fix leaves it: <c>Contains(owner)</c> was true for <c>{A,b}</c>, and
    /// <c>ExecuteUpdate</c> with <c>Remove(owner)</c> stored <c>{b}</c> (#507). Each throws now, naming the collation.
    /// </summary>
    [TestMethod]
    public async Task AnElementWithACaseInsensitiveCollation_IsRejected_WhereItWouldCompareAsTheCollationDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_element");
        var stored = StringSet.From("A", "b");

        await using (var seed = new MembersContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Groups.Add(new MemberGroup { Id = 1, Members = stored, Owner = "a", Login = "a" });
            await seed.SaveChangesAsync();
        }

        await using (var context = new MembersContext(connectionString))
        {
            async Task Rejected(Func<Task> query, string what)
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(query, what);
                StringAssert.Contains(e.Message, "'case_insensitive'", what);
            }

            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(g.Owner)), "Contains(Owner)");
            await Rejected(() => context.Groups.AnyAsync(g => !g.Members.Contains(g.Owner)), "!Contains(Owner)");
            await Rejected(() => context.Groups.Select(g => g.Members.Remove(g.Owner)).SingleAsync(), "Remove(Owner)");
            await Rejected(() => context.Groups.Select(g => g.Members.Add(g.Owner).Count).SingleAsync(), "Add(Owner).Count");
            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(g.Owner.ToLower())), "Contains(Owner.ToLower())");
            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(EF.Functions.Collate("a", "case_insensitive"))),
                           "Contains(Collate(\"a\"))");
            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(context.Groups.Select(o => o.Owner).First())),
                           "Contains(a subquery's Owner)");
            await Rejected(() => context.Groups.ExecuteUpdateAsync(s => s.SetProperty(g => g.Members, g => g.Members.Remove(g.Owner))),
                           "ExecuteUpdate with Remove(Owner)");

            // A byte-order collation on the element's column, or one EF.Functions.Collate puts on it, which wins over
            // the column's: both answer as memory does. So does a CASE that only tests a case-insensitive column.
            Assert.AreEqual(stored.Contains("a"), await context.Groups.AnyAsync(g => g.Members.Contains(g.Login)), "Contains(Login)");
            Assert.AreEqual(stored.Contains("a"), await context.Groups.AnyAsync(g => g.Members.Contains(EF.Functions.Collate(g.Owner, "C"))),
                            "Contains(Collate(Owner, \"C\"))");
            Assert.AreEqual(stored.Contains("a"), await context.Groups.AnyAsync(g => g.Members.Contains(g.Owner.Length > 0 ? "a" : "b")),
                            "Contains(a CASE whose test reads Owner)");
        }

        await using (var reread = new MembersContext(connectionString))
            Assert.AreEqual(stored, (await reread.Groups.SingleAsync()).Members, "ExecuteUpdate was rejected, so the row is unchanged");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A value read from a list written in the query takes its collation with it (#829). The guard learned the
    /// collation of a derived table's columns and not of a <c>VALUES</c> list's, so
    /// <c>new[] { g.Owner }.Any(n =&gt; g.Members.Contains(n))</c> ran and answered as the case-insensitive collation
    /// compares, <c>true</c> for <c>{A, b}</c> and <c>"a"</c>, where memory answers <c>false</c>.
    /// </summary>
    [TestMethod]
    public async Task AnElementReadFromAListOfCollatedValues_IsRejected_AndAListOfByteOrderValuesAnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_list");
        var stored = StringSet.From("A", "b");

        await using (var seed = new MembersContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Groups.Add(new MemberGroup { Id = 1, Members = stored, Owner = "a", Login = "a" });
            await seed.SaveChangesAsync();
        }

        await using (var context = new MembersContext(connectionString))
        {
            async Task Rejected(Func<Task> query, string what)
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(query, what);
                StringAssert.Contains(e.Message, "'case_insensitive'", what);
            }

            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner }.Any(n => g.Members.Contains(n))), "one Owner, Any(Contains)");
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner, "q" }.All(n => !g.Members.Contains(n))), "All(!Contains)");
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner, "q" }.Count(n => g.Members.Contains(n)) > 0), "Count(Contains)");
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner, "q" }.Any(n => g.Members.Remove(n).Count == 1)), "Any(Remove.Count)");
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner, "q" }.Any(n => g.Members.Add(n).Count == 2)), "Any(Add.Count)");
            // One value picked from the list by a scalar subquery.
            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(new[] { g.Owner, "q" }.OrderBy(n => n).First())), "Contains(First of an ordered list)");
            await Rejected(() => context.Groups.AnyAsync(g => g.Members.Contains(new[] { g.Owner, "q" }.Max()!)), "Contains(Max of a list)");

            // The same lists of values that compare bytes answer as memory does: a column collated "C", a constant,
            // a captured list, and a collated value given "C" in the list.
            var names = new[] { "a", "A" };
            // Rows under two different collations leave the list's column none, and it compares bytes (#1017).
            Assert.AreEqual(new[] { "a", "a" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { g.Owner, g.Login }.Any(n => g.Members.Contains(n))), "Owner and Login");
            Assert.AreEqual(new[] { "a", "ax" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { g.Login, g.Owner + "x" }.Any(n => g.Members.Contains(n))), "Login and Owner + x");
            Assert.AreEqual(new[] { "a" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { g.Login }.Any(n => g.Members.Contains(n))), "one Login");
            Assert.AreEqual(new[] { "a", "q" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { g.Login, "q" }.Any(n => g.Members.Contains(n))), "Login and a constant");
            Assert.AreEqual(new[] { "a", "A" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { g.Login, "A" }.Any(n => g.Members.Contains(n))), "Login and A");
            Assert.AreEqual(names.Any(stored.Contains), await context.Groups.AnyAsync(g => names.Any(n => g.Members.Contains(n))), "a captured list");
            Assert.AreEqual(new[] { "a" }.Any(stored.Contains),
                            await context.Groups.AnyAsync(g => new[] { EF.Functions.Collate(g.Owner, "C") }.Any(n => g.Members.Contains(n))),
                            "Owner collated C in the list");
            Assert.AreEqual(stored.Contains(new[] { "a", "q" }.Order(StringComparer.Ordinal).First()),
                            await context.Groups.AnyAsync(g => g.Members.Contains(new[] { g.Login, "q" }.OrderBy(n => n).First())),
                            "Contains(First of an ordered list of byte-order values)");
            // A captured list compared with the collated column itself, and then with the set: the list's value
            // has the default collation, and the comparison with Owner is not the set's.
            Assert.IsFalse(await context.Groups.AnyAsync(g => names.Any(n => n == g.Login && g.Members.Contains(n))), "a captured value that equals Login");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// An <c>ExecuteDelete</c> over a <c>Take</c> is <c>DELETE … WHERE "Id" IN (SELECT …)</c>, whose columns EF Core builds
    /// without the table's column, so the guard saw no collation and the statement deleted rows memory keeps (#1049).
    /// </summary>
    [TestMethod]
    public async Task AnExecuteDeleteOverASubquery_IsRejected_WhereItWouldCompareAsTheCollationDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_delete_subquery");
        await using (var context = new MembersContext(connectionString))
        {
            await context.Database.EnsureCreatedAsync();
            context.Groups.AddRange(
                new MemberGroup { Id = 1, Members = StringSet.From("A", "b"), Owner = "a", Login = "a" },
                new MemberGroup { Id = 2, Members = StringSet.From("A", "b"), Owner = "A", Login = "A" });
            await context.SaveChangesAsync();

            foreach (var (what, rows) in new[]
                     {
                         ("a column", context.Groups.Where(g => g.Members.Contains(g.Owner))),
                         ("a list", context.Groups.Where(g => new[] { g.Owner }.Any(n => g.Members.Contains(n))))
                     })
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => rows.OrderBy(g => g.Id).Take(5).ExecuteDeleteAsync(), what);
                StringAssert.Contains(e.Message, "'case_insensitive'", what);
            }

            Assert.AreEqual(2, await context.Groups.CountAsync(), "each statement was rejected");
            Assert.AreEqual(1, await context.Groups.Where(g => new[] { g.Owner, g.Login }.Any(n => g.Members.Contains(n))).OrderBy(g => g.Id).Take(5).ExecuteDeleteAsync(),
                            "a list under two collations compares bytes");
            Assert.AreEqual(1, (await context.Groups.SingleAsync()).Id, "the row memory keeps");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A function that returns one column gives it its argument's collation, and one that returns two gives each its
    /// type's own (#854): the first is refused, where it answered as the collation compares (#829, ported as #1049), and
    /// the second runs and answers as memory does, as it did in 10.7.0.
    /// </summary>
    [TestMethod]
    public async Task AValueReadFromATableValuedFunction_IsRejected_WhereTheFunctionPassesItsArgumentsCollationOn()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_function");
        await using (var context = new FunctionsContext(connectionString))
        {
            await context.Database.EnsureCreatedAsync();
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE FUNCTION names_of(owner text) RETURNS TABLE("Name" text, "Position" int) LANGUAGE sql AS $$ SELECT owner, 1 $$;
                CREATE FUNCTION name_of(owner text) RETURNS TABLE("Name" text) LANGUAGE sql AS $$ SELECT owner $$;
                """);
            context.Groups.AddRange(
                new MemberGroup { Id = 1, Members = StringSet.From("A", "b"), Owner = "a", Login = "a" },
                new MemberGroup { Id = 2, Members = StringSet.From("A", "b"), Owner = "A", Login = "A" });
            await context.SaveChangesAsync();

            Assert.AreEqual("case_insensitive", await context.Database.SqlQuery<string>(
                $"""SELECT pg_collation_for(f."Name")::text AS "Value" FROM "Groups" g, name_of(g."Owner") f WHERE g."Id" = 1""").SingleAsync(), "one column");
            Assert.AreEqual("\"default\"", await context.Database.SqlQuery<string>(
                $"""SELECT pg_collation_for(f."Name")::text AS "Value" FROM "Groups" g, names_of(g."Owner") f WHERE g."Id" = 1""").SingleAsync(), "two columns");

            var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => context.Groups.Where(g => context.NameOf(g.Owner).Any(n => g.Members.Contains(n.Name))).ToListAsync());
            StringAssert.Contains(e.Message, "'case_insensitive'");

            int[] expected = [2];
            foreach (var (what, query) in new[]
                     {
                         ("two columns", context.Groups.Where(g => context.NamesOf(g.Owner).Any(n => g.Members.Contains(n.Name)))),
                         ("two columns, a rewritten argument", context.Groups.Where(g => context.NamesOf(g.Owner + "").Any(n => g.Members.Contains(n.Name)))),
                         ("one column, given \"C\"", context.Groups.Where(g => context.NameOf(g.Owner).Any(n => g.Members.Contains(EF.Functions.Collate(n.Name, "C"))))),
                         ("one column, a byte-order argument", context.Groups.Where(g => context.NameOf(g.Login).Any(n => g.Members.Contains(n.Name))))
                     })
                CollectionAssert.AreEqual(expected, await query.Select(g => g.Id).ToListAsync(), what);

            // EF Core copies these subqueries and drops the function's mapping on the way, and TableColumns finds it in the model (#1060).
            var two = context.Groups.Where(g => context.NamesOf(g.Owner).Any(n => g.Members.Contains(n.Name)));
            var one = context.Groups.Where(g => context.NameOf(g.Owner).Any(n => g.Members.Contains(n.Name)));
            foreach (var (what, form) in new (string, Func<IQueryable<MemberGroup>, IQueryable<MemberGroup>>)[]
                     {
                         ("Take", rows => rows.OrderBy(g => g.Id).Take(5)), ("Skip", rows => rows.OrderBy(g => g.Id).Skip(0)), ("Distinct", rows => rows.Distinct())
                     })
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => form(one).ExecuteDeleteAsync(), $"{what}, one column");
                await using var transaction = await context.Database.BeginTransactionAsync();
                Assert.AreEqual(1, await form(two).ExecuteDeleteAsync(), what);
                Assert.AreEqual(1, (await context.Groups.AsNoTracking().SingleAsync()).Id, what);
            }

            CollectionAssert.AreEqual(
                expected, (await two.GroupBy(g => g.Login).Select(g => g.OrderBy(x => x.Id).First()).ToListAsync()).Select(g => g.Id).ToList(), "the first of each group");
            CollectionAssert.AreEqual(
                expected,
                (await context.Groups.GroupBy(g => g.Login)
                              .Select(g => g.Where(x => context.NamesOf(x.Owner).Any(n => x.Members.Contains(n.Name))).OrderBy(x => x.Id).FirstOrDefault())
                              .ToListAsync()).Where(g => g is not null).Select(g => g!.Id).ToList(), "a filter inside a group");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A single property of a JSON column is text under no collation, whatever its column type declares, and answers as
    /// memory does behind a set operation, a <c>Distinct</c> and a row limit (#924, ported as #1048).
    /// </summary>
    [TestMethod]
    public async Task AJsonPropertyWhoseColumnTypeDeclaresACollation_AnswersAsMemoryDoes()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_json_property");
        await using (var context = new JsonMembersContext(connectionString))
        {
            await context.Database.EnsureCreatedAsync();
            foreach (var (id, name) in new[] { (1, "ALICE"), (2, "alice") })
                context.Groups.Add(new JsonGroup { Id = id, Allowed = StringSet.From("alice"), Lead = new JsonMember { Typed = name, Plain = name } });
            await context.SaveChangesAsync();

            var typed = context.Groups.Select(g => new { g.Id, g.Allowed, Name = g.Lead.Typed });
            foreach (var (what, query, times) in new[]
                     {
                         ("directly", typed, 1), ("Concat", typed.Concat(typed), 2), ("Union", typed.Union(typed), 1), ("Distinct", typed.Distinct(), 1),
                         ("limited", typed.OrderBy(x => x.Id).Take(5), 1)
                     })
            {
                CollectionAssert.AreEqual(Enumerable.Repeat(2, times).ToList(), await query.Where(x => x.Allowed.Contains(x.Name)).Select(x => x.Id).ToListAsync(), what);
                CollectionAssert.AreEqual(Enumerable.Repeat(1, times).ToList(), await query.Where(x => x.Allowed.Remove(x.Name).Count == 1).Select(x => x.Id).ToListAsync(), $"{what}, Remove");
            }
        }

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A property of a JSON column whose column type declares a collation is read through a column definition list that
    /// declares it, and PostgreSQL compares under it: <c>{alice} @&gt; {ALICE}</c> was true, where memory answers false
    /// (#905). Refused now, in a query, an <c>ExecuteUpdate</c> and a joined <c>ExecuteDelete</c>; collated "C" it
    /// answers as memory does, and so does a column of the list whose type declares no collation.
    /// </summary>
    [TestMethod]
    public async Task AJsonElementWhoseColumnTypeDeclaresACollation_IsRejected_AndRunsUnderC()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_json_list");
        var allowed = StringSet.From("alice");

        await using (var seed = new JsonMembersContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Groups.Add(new JsonGroup { Id = 1, Allowed = allowed, Members = [new JsonMember { Typed = "ALICE", Plain = "ALICE" }] });
            seed.Groups.Add(new JsonGroup { Id = 2, Allowed = allowed, Members = [new JsonMember { Typed = "alice", Plain = "alice" }] });
            await seed.SaveChangesAsync();
        }

        await using (var context = new JsonMembersContext(connectionString))
        {
            async Task Rejected(Func<Task> statement, string what)
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(statement, what);
                StringAssert.Contains(e.Message, "'case_insensitive'", what);
            }

            // What PostgreSQL does with the list Npgsql writes: the column takes the declared collation and folds case.
            Assert.AreEqual(
                "case_insensitive",
                await context.Database.SqlQuery<string>(
                    $"""SELECT pg_collation_for(m."Typed")::text AS "Value" FROM "Groups" g, ROWS FROM (jsonb_to_recordset(g."Members") AS ("Typed" text COLLATE "case_insensitive")) AS m WHERE g."Id" = 1""").SingleAsync());
            Assert.IsTrue(await context.Database.SqlQuery<bool>(
                              $"""SELECT g."Allowed" @> ARRAY[m."Typed"]::text[] AS "Value" FROM "Groups" g, ROWS FROM (jsonb_to_recordset(g."Members") AS ("Typed" text COLLATE "case_insensitive")) AS m WHERE g."Id" = 1""").SingleAsync(),
                          "the comparison folds case under the declared collation");

            var matching = context.Groups.Where(g => g.Members.Any(m => g.Allowed.Contains(m.Typed)));
            await Rejected(() => matching.Select(g => g.Id).ToListAsync(), "Members.Any(Allowed.Contains(Typed))");
            await Rejected(() => matching.ExecuteUpdateAsync(s => s.SetProperty(g => g.Allowed, StringSet.Empty)), "ExecuteUpdate");
            await Rejected(() => context.Groups.Join(matching, g => g.Id, h => h.Id, (g, h) => g).ExecuteDeleteAsync(), "a joined ExecuteDelete");

            int[] expected = [2];
            CollectionAssert.AreEqual(expected,
                await context.Groups.Where(g => g.Members.Any(m => g.Allowed.Contains(EF.Functions.Collate(m.Typed, "C")))).OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(),
                "Collate(Typed, \"C\")");
            CollectionAssert.AreEqual(expected,
                await context.Groups.Where(g => g.Members.Any(m => g.Allowed.Contains(m.Plain))).OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(),
                "a column of the list with no collation");
        }

        await using (var reread = new JsonMembersContext(connectionString))
            Assert.AreEqual(2, await reread.Groups.CountAsync(g => g.Allowed.Count == 1), "each statement was rejected, so both rows are there and unchanged");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    public sealed class JsonGroup
    {
        public int Id { get; set; }

        public StringSet Allowed { get; set; } = StringSet.Empty;

        public List<JsonMember> Members { get; set; } = [];

        public JsonMember Lead { get; set; } = new();
    }

    public sealed class JsonMember
    {
        /// <summary>HasColumnType("text COLLATE \"case_insensitive\"").</summary>
        public string Typed { get; set; } = "";

        public string Plain { get; set; } = "";
    }

    private sealed class JsonMembersContext(string connectionString) : DbContext
    {
        public DbSet<JsonGroup> Groups => Set<JsonGroup>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<JsonGroup>().Property(g => g.Id).ValueGeneratedNever();
            modelBuilder.Entity<JsonGroup>().OwnsMany(g => g.Members, members =>
            {
                members.ToJson();
                members.Property(m => m.Typed).HasColumnType("text COLLATE \"case_insensitive\"");
            });
            modelBuilder.Entity<JsonGroup>().ComplexProperty(g => g.Lead, lead =>
            {
                lead.ToJson();
                lead.Property(m => m.Typed).HasColumnType("text COLLATE \"case_insensitive\"");
            });
        }
    }

    /// <summary>
    /// The read-optimized model a query runs on keeps no collation, so the convention names a collated column's on its
    /// property; a compiled model carries that annotation too, or the guard would see no collation at all.
    /// </summary>
    [TestMethod]
    public void AnElementWithACaseInsensitiveCollation_IsRejected_OnACompiledModelToo()
    {
        const string connectionString = "Host=localhost;Database=collation_compiled;Username=postgres";
        IModel compiled;
        using (var design = new MembersContext(connectionString))
            compiled = CompiledModels.CompiledModelJsonTests.CompileModel(design, "CodoMetis.ValueRanges.CompiledCollation");

        using var context = new MembersContext(connectionString, compiled);
        var e = Assert.ThrowsExactly<InvalidOperationException>(() => context.Groups.Where(g => g.Members.Contains(g.Owner)).ToQueryString());
        StringAssert.Contains(e.Message, "'case_insensitive'");
        StringAssert.Contains(context.Groups.Where(g => g.Members.Contains(g.Login)).ToQueryString(), "@> ARRAY[g.\"Login\"]");
    }

    public sealed class MemberGroup
    {
        public int Id { get; set; }

        public StringSet Members { get; set; } = StringSet.Empty;

        /// <summary>Case-insensitive.</summary>
        public string Owner { get; set; } = "";

        /// <summary>Byte order.</summary>
        public string Login { get; set; } = "";
    }

    public sealed class OneName
    {
        public string Name { get; set; } = "";
    }

    public sealed class NameAndPosition
    {
        public string Name { get; set; } = "";

        public int Position { get; set; }
    }

    private sealed class FunctionsContext(string connectionString) : DbContext
    {
        public DbSet<MemberGroup> Groups => Set<MemberGroup>();

        public IQueryable<NameAndPosition> NamesOf(string owner) => FromExpression(() => NamesOf(owner));

        public IQueryable<OneName> NameOf(string owner) => FromExpression(() => NameOf(owner));

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<MemberGroup>().Property(g => g.Id).ValueGeneratedNever();
            modelBuilder.Entity<MemberGroup>().Property(g => g.Owner).UseCollation("case_insensitive");
            modelBuilder.Entity<OneName>().HasNoKey().ToTable((string?)null);
            modelBuilder.Entity<NameAndPosition>().HasNoKey().ToTable((string?)null);
            modelBuilder.HasDbFunction(typeof(FunctionsContext).GetMethod(nameof(NamesOf))!).HasName("names_of");
            modelBuilder.HasDbFunction(typeof(FunctionsContext).GetMethod(nameof(NameOf))!).HasName("name_of");
        }
    }

    /// <summary>Public, so that a compiled model of it compiles.</summary>
    public sealed class MembersContext(string connectionString, IModel? model = null) : DbContext
    {
        public DbSet<MemberGroup> Groups => Set<MemberGroup>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            CompositionDatabase.Configure(optionsBuilder, connectionString);
            if (model is not null) optionsBuilder.UseModel(model);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<MemberGroup>().Property(g => g.Id).ValueGeneratedNever();
            modelBuilder.Entity<MemberGroup>().Property(g => g.Owner).UseCollation("case_insensitive");
            modelBuilder.Entity<MemberGroup>().Property(g => g.Login).UseCollation("C");
        }
    }

    public sealed class CollatedPost
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    private sealed class CollatedContext(string connectionString) : DbContext
    {
        public DbSet<CollatedPost> Posts => Set<CollatedPost>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CollatedPost>().Property(p => p.Id).ValueGeneratedNever();
            modelBuilder.Entity<CollatedPost>().Property(p => p.Tags).UseCollation("C");
        }
    }
}
