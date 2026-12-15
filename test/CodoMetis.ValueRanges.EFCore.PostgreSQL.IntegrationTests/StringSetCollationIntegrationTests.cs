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
    /// A set operation's column compares under the collation PostgreSQL derives from both arms (#1017): an explicit
    /// <c>COLLATE</c> in either arm wins over the other arm's column, whichever comes first. Under a case-insensitive one
    /// the query is rejected, where it matched <c>{A,b}</c> with <c>"a"</c>; under <c>"C"</c> it answers as memory does.
    /// </summary>
    [TestMethod]
    public async Task AValueFromASetOperation_ComparesUnderTheCollationOfBothArms_InEitherOrder()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_set_operation");
        await using var context = new MembersContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        context.Groups.AddRange(
            new MemberGroup { Id = 1, Members = StringSet.From("A", "b"), Owner = "a", Login = "a" },
            new MemberGroup { Id = 2, Members = StringSet.From("a", "b"), Owner = "a", Login = "A" },
            new MemberGroup { Id = 3, Members = StringSet.From("c"), Owner = "c", Login = "c" });
        await context.SaveChangesAsync();
        var loaded = await context.Groups.AsNoTracking().ToListAsync();

        var login    = context.Groups.Select(g => new { g.Id, g.Members, Name = g.Login });
        var owner    = context.Groups.Select(g => new { g.Id, g.Members, Name = g.Owner });
        var loginCi  = context.Groups.Select(g => new { g.Id, g.Members, Name = EF.Functions.Collate(g.Login, "case_insensitive") });
        var loginC   = context.Groups.Select(g => new { g.Id, g.Members, Name = EF.Functions.Collate(g.Login, "C") });
        var logins   = loaded.Select(g => new { g.Id, g.Members, Name = g.Login }).ToList();
        var owners   = loaded.Select(g => new { g.Id, g.Members, Name = g.Owner }).ToList();

        foreach (var (order, first, second) in new[] { ("last", login, loginCi), ("first", loginCi, login) })
        foreach (var (op, query) in new[] { ("Union", first.Union(second)), ("Concat", first.Concat(second)), ("Intersect", first.Intersect(second)), ("Except", first.Except(second)) })
        {
            var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => query.Where(x => x.Members.Contains(x.Name)).ToListAsync(), $"{op}, COLLATE {order}");
            StringAssert.Contains(e.Message, "'case_insensitive'", $"{op}, COLLATE {order}");
        }

        // Neither says COLLATE: a third arm that is case-insensitive again gives its collation to the column.
        var twice = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => login.Concat(owner).Concat(owner).Where(x => x.Members.Contains(x.Name)).ToListAsync());
        StringAssert.Contains(twice.Message, "'case_insensitive'");

        // The other way round: an explicit "C" beside a case-insensitive column.
        foreach (var (what, query, memory) in new[]
                 {
                     ("Union, C last", owner.Union(loginC), owners.Union(logins)), ("Union, C first", loginC.Union(owner), logins.Union(owners)),
                     ("Concat, C last", owner.Concat(loginC), owners.Concat(logins)), ("Concat, C first", loginC.Concat(owner), logins.Concat(owners)),
                     ("Intersect, C last", owner.Intersect(loginC), owners.Intersect(logins)), ("Intersect, C first", loginC.Intersect(owner), logins.Intersect(owners)),
                     ("Except, C last", owner.Except(loginC), owners.Except(logins)), ("Except, C first", loginC.Except(owner), logins.Except(owners)),
                     // Two columns and no COLLATE: the column of a UNION ALL has no collation then, and compares bytes.
                     ("Concat, implicit, ci last", login.Concat(owner), logins.Concat(owners)), ("Concat, implicit, ci first", owner.Concat(login), owners.Concat(logins)),
                     ("Concat, implicit, limited, ci last", login.Concat(owner).OrderBy(x => x.Id).Take(50), logins.Concat(owners)),
                     ("Concat, implicit, limited, ci first", owner.Concat(login).OrderBy(x => x.Id).Take(50), owners.Concat(logins)),
                     ("Concat of three, C last", owner.Concat(login).Concat(login), owners.Concat(logins).Concat(logins))
                 })
            Assert.AreEqual(
                string.Join(", ", memory.Where(x => x.Members.Contains(x.Name)).Select(x => $"{x.Id} {x.Name}").Order(StringComparer.Ordinal)),
                string.Join(", ", (await query.Where(x => x.Members.Contains(x.Name)).ToListAsync()).Select(x => $"{x.Id} {x.Name}").Order(StringComparer.Ordinal)),
                what);

        // Three arms, every choice of a "C" column, a case-insensitive one and the two COLLATEs, nested left and right: what is
        // not rejected answers as memory does, or PostgreSQL finds no collation and says so.
        var arms = new[] { ("login", login, logins), ("owner", owner, owners), ("COLLATE C", loginC, logins), ("COLLATE ci", loginCi, logins) };
        var ran  = 0;
        foreach (var (one, a, inA) in arms)
        foreach (var (two, b, inB) in arms)
        foreach (var (three, c, inC) in arms)
        foreach (var (nested, query) in new[] { ("left", a.Concat(b).Concat(c)), ("right", a.Concat(b.Concat(c))), ("left, limited", a.Concat(b).OrderBy(x => x.Id).Take(50).Concat(c)), ("right, limited", a.Concat(b.Concat(c).OrderBy(x => x.Id).Take(50))) })
        {
            string answer;
            try { answer = string.Join(", ", (await query.Where(x => x.Members.Contains(x.Name)).ToListAsync()).Select(x => $"{x.Id} {x.Name}").Order(StringComparer.Ordinal)); }
            catch (InvalidOperationException e)
            {
                StringAssert.Contains(e.Message, "'case_insensitive'");
                continue;
            }
            catch (PostgresException e) when (e.SqlState is "42P21" or "42P22") { continue; }

            ran++;
            Assert.AreEqual(
                string.Join(", ", inA.Concat(inB).Concat(inC).Where(x => x.Members.Contains(x.Name)).Select(x => $"{x.Id} {x.Name}").Order(StringComparer.Ordinal)),
                answer, $"{one}, {two}, {three}, nested {nested}");
        }

        Assert.IsGreaterThan(80, ran, "Too few combinations ran to judge by.");

        // A set operation compares under it too, and stores what memory builds.
        Assert.AreEqual(
            string.Join(", ", logins.Concat(owners).Select(x => x.Members.Add(x.Name).ToString()).Order(StringComparer.Ordinal)),
            string.Join(", ", (await login.Concat(owner).Select(x => x.Members.Add(x.Name)).ToListAsync()).Select(x => x.ToString()).Order(StringComparer.Ordinal)));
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
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Owner, g.Login }.Any(n => g.Members.Contains(n))), "Owner and Login, Any(Contains)");
            await Rejected(() => context.Groups.AnyAsync(g => new[] { g.Login, g.Owner + "x" }.Any(n => g.Members.Contains(n))), "Login and Owner + x, Any(Contains)");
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
    /// A column of a table-valued function takes its arguments' collation when the function returns a scalar, and
    /// its type's default when it returns a row (#854). Which one a function mapped with <c>HasDbFunction</c> returns
    /// is not in the model, whose columns are what the entity maps, so a string set compared with any such column is
    /// refused when an argument is collated, and <c>EF.Functions.Collate(column, "C")</c> runs it as memory does.
    /// Each case asserts beside it the collation PostgreSQL gives the column.
    /// </summary>
    [TestMethod]
    public async Task AValueReadFromATableValuedFunction_IsRejected_WhenAnArgumentIsCollated_AndRunsUnderC()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_function");
        var stored = StringSet.From("A", "b");

        await using (var seed = new FunctionsContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            await seed.Database.ExecuteSqlRawAsync(
                """
                CREATE FUNCTION names_of(owner text) RETURNS TABLE("Name" text, "Position" int) LANGUAGE sql AS $$ SELECT owner, 1 $$;
                CREATE FUNCTION name_of(owner text) RETURNS TABLE("Name" text) LANGUAGE sql AS $$ SELECT owner $$;
                """);
            seed.Rows.Add(new FunctionRow { Id = 1, Members = stored, Owner = "a", OwnerNames = ["a"] });
            await seed.SaveChangesAsync();
        }

        await using (var context = new FunctionsContext(connectionString))
        {
            // The collation PostgreSQL gives the function's column, for the row seeded above.
            async Task<string> CollationOf(FormattableString query) => await context.Database.SqlQuery<string>(query).SingleAsync();

            async Task Rejected(Func<Task> query, string what)
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(query, what);
                StringAssert.Contains(e.Message, "'case_insensitive'", what);
            }

            // RETURNS TABLE with two columns: the server gives "Name" the default collation, but the model cannot
            // say so, so the comparison is refused; collated "C" it answers as memory does.
            Assert.AreEqual("\"default\"", await CollationOf($"""SELECT pg_collation_for(f."Name")::text AS "Value" FROM "Rows" r, names_of(r."Owner") f"""), "names_of's column");
            await Rejected(() => context.Rows.CountAsync(r => context.NamesOf(r.Owner).Any(n => r.Members.Contains(n.Name))), "NamesOf(Owner).Any(Contains)");
            Assert.AreEqual(new[] { "a" }.Count(stored.Contains),
                            await context.Rows.CountAsync(r => context.NamesOf(r.Owner).Any(n => r.Members.Contains(EF.Functions.Collate(n.Name, "C")))),
                            "NamesOf(Owner).Any(Contains(Collate(Name, \"C\")))");

            // RETURNS TABLE with one column, mapped to an entity with a second property the function lacks: the
            // server gives "Name" the argument's collation, which compares "a" with "A" as equal.
            Assert.AreEqual("case_insensitive", await CollationOf($"""SELECT pg_collation_for(f."Name")::text AS "Value" FROM "Rows" r, name_of(r."Owner") f"""), "name_of's column");
            await Rejected(() => context.Rows.CountAsync(r => context.NameOf(r.Owner).Any(n => r.Members.Contains(n.Name))), "NameOf(Owner).Any(Contains)");
            Assert.AreEqual(new[] { "a" }.Count(stored.Contains),
                            await context.Rows.CountAsync(r => context.NameOf(r.Owner).Any(n => r.Members.Contains(EF.Functions.Collate(n.Name, "C")))),
                            "NameOf(Owner).Any(Contains(Collate(Name, \"C\")))");

            // PostgreSQL's own unnest over a collated array: its column takes the argument's collation.
            Assert.AreEqual("case_insensitive", await CollationOf($"""SELECT pg_collation_for(u)::text AS "Value" FROM "Rows" r, unnest(r."OwnerNames") u"""), "unnest's column");
            await Rejected(() => context.Rows.CountAsync(r => context.Unnest(r.OwnerNames).Any(n => r.Members.Contains(n.Value))),
                           "Unnest(OwnerNames).Any(Contains)");
            StringAssert.Contains(context.Rows.Where(r => context.Unnest(r.OwnerNames).Any(n => n.Value == "a")).ToQueryString(),
                                  """FROM unnest(r."OwnerNames") AS u""", "the mapped unnest is PostgreSQL's");

            // The same filter decides an ExecuteDelete and an ExecuteUpdate, on the table, a table joined to it and a
            // subquery joined to it (#849's statement forms).
            foreach (var (form, rows) in new (string, IQueryable<FunctionRow>)[]
                     {
                         ("the table", context.Rows.Where(r => context.NamesOf(r.Owner).Any(n => r.Members.Contains(n.Name)))),
                         ("a table joined to it", context.Rows.Join(context.Rows, r => r.Id, s => s.Id, (r, s) => new { R = r, S = s })
                                                         .Where(x => context.NamesOf(x.S.Owner).Any(n => x.S.Members.Contains(n.Name)))
                                                         .Select(x => x.R)),
                         ("a subquery joined to it", context.Rows.Join(context.Rows.Where(s => context.NamesOf(s.Owner).Any(n => s.Members.Contains(n.Name))),
                                                                       r => r.Id, s => s.Id, (r, s) => r))
                     })
            {
                await Rejected(() => rows.ExecuteDeleteAsync(), $"ExecuteDelete from {form}");
                await Rejected(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Owner, "z")), $"ExecuteUpdate from {form}");
            }
        }

        await using (var reread = new FunctionsContext(connectionString))
            Assert.AreEqual("a", (await reread.Rows.SingleAsync()).Owner, "each statement was rejected, so the row is there and unchanged");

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
        }
    }

    /// <summary>
    /// A column typed as a domain over text with a case-insensitive collation compares under it: <c>{alice} @&gt; {ALICE}</c>
    /// was true, where memory answers false, on a table column and a JSON element (#914). Refused now, in a query, an
    /// <c>ExecuteUpdate</c> and a joined <c>ExecuteDelete</c>; collated "C" it answers as memory does.
    /// </summary>
    [TestMethod]
    public async Task AColumnTypedAsACollatedDomain_IsRejected_AndRunsUnderC()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_domain");
        var allowed = StringSet.From("alice");

        await using (var seed = new DomainContext(connectionString))
        {
            await seed.Database.ExecuteSqlRawAsync(
                """
                CREATE COLLATION IF NOT EXISTS case_insensitive (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
                CREATE DOMAIN ci_text AS text COLLATE case_insensitive;
                CREATE TABLE "Groups" ("Id" integer PRIMARY KEY, "Allowed" text[] NOT NULL, "Owner" ci_text NOT NULL, "Members" jsonb NOT NULL);
                """);
            seed.Groups.Add(new DomainGroup { Id = 1, Allowed = allowed, Owner = "ALICE", Members = [new DomainMember { Typed = "ALICE" }] });
            seed.Groups.Add(new DomainGroup { Id = 2, Allowed = allowed, Owner = "alice", Members = [new DomainMember { Typed = "alice" }] });
            await seed.SaveChangesAsync();
        }

        await using (var context = new DomainContext(connectionString))
        {
            async Task Rejected(Func<Task> statement, string what)
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(statement, what);
                StringAssert.Contains(e.Message, "column type 'ci_text'", what);
            }

            // What PostgreSQL does: the domain's collation survives the ::text[] cast, and folds case.
            Assert.IsTrue(await context.Database.SqlQuery<bool>(
                              $"""SELECT g."Allowed" @> ARRAY[g."Owner"]::text[] AS "Value" FROM "Groups" g WHERE g."Id" = 1""").SingleAsync(),
                          "the domain's collation folds case");

            var byOwner = context.Groups.Where(g => g.Allowed.Contains(g.Owner));
            await Rejected(() => byOwner.Select(g => g.Id).ToListAsync(), "Allowed.Contains(Owner)");
            await Rejected(() => context.Groups.Where(g => g.Members.Any(m => g.Allowed.Contains(m.Typed))).Select(g => g.Id).ToListAsync(), "a JSON element");
            await Rejected(() => byOwner.ExecuteUpdateAsync(s => s.SetProperty(g => g.Allowed, StringSet.Empty)), "ExecuteUpdate");
            await Rejected(() => context.Groups.Join(byOwner, g => g.Id, h => h.Id, (g, h) => g).ExecuteDeleteAsync(), "a joined ExecuteDelete");

            int[] expected = [2];
            CollectionAssert.AreEqual(expected,
                await context.Groups.Where(g => g.Allowed.Contains(EF.Functions.Collate(g.Owner, "C"))).OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(),
                "Collate(Owner, \"C\")");
        }

        await using (var reread = new DomainContext(connectionString))
            Assert.AreEqual(2, await reread.Groups.CountAsync(g => g.Allowed.Count == 1), "each statement was rejected, so both rows are there and unchanged");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// The same domain under a <c>StringSet&lt;T&gt;</c> element converted to text, which the guard took for uncollated
    /// because its CLR type is not <c>string</c> (the review of PR #874): <c>{alice} @&gt; {ALICE}</c> was true and
    /// <c>Remove</c> emptied the set. Refused now. <c>UseCollation("C")</c> on a column of the domain, for a string and
    /// for an element, tells the model the column compares bytes, and answers as memory does.
    /// </summary>
    [TestMethod]
    public async Task AStringSetElementColumnOnACollatedDomain_IsRejected_AndUseCollationCRunsAsMemory()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("collation_wrapper_domain");
        var allowed = StringSet<Login>.From([new Login("alice")]);
        var names = StringSet.From("alice");

        await using (var seed = new LoginContext(connectionString))
        {
            await seed.Database.ExecuteSqlRawAsync(
                """
                CREATE COLLATION IF NOT EXISTS case_insensitive (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
                CREATE DOMAIN ci_text AS text COLLATE case_insensitive;
                CREATE TABLE "Logins" ("Id" integer PRIMARY KEY, "Allowed" text[] NOT NULL, "Names" text[] NOT NULL,
                                       "Owner" ci_text NOT NULL, "OwnerC" ci_text COLLATE "C" NOT NULL, "NameC" ci_text COLLATE "C" NOT NULL);
                CREATE TYPE mood AS ENUM ('alice', 'ALICE');
                CREATE TABLE "Moods" ("Id" integer PRIMARY KEY, "Names" text[] NOT NULL, "Feeling" mood NOT NULL);
                INSERT INTO "Moods" VALUES (1, ARRAY['alice'], 'ALICE'), (2, ARRAY['alice'], 'alice');
                """);
            foreach (var (id, owner) in new[] { (1, "ALICE"), (2, "alice") })
                seed.Logins.Add(new LoginGroup { Id = id, Allowed = allowed, Names = names, Owner = new(owner), OwnerC = new(owner), NameC = owner });
            await seed.SaveChangesAsync();
        }

        await using (var context = new LoginContext(connectionString))
        {
            // What PostgreSQL does: the domain's collation folds case for the element column.
            Assert.IsTrue(await context.Database.SqlQuery<bool>(
                              $"""SELECT l."Allowed" @> ARRAY[l."Owner"]::text[] AS "Value" FROM "Logins" l WHERE l."Id" = 1""").SingleAsync(),
                          "the domain's collation folds case");

            var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => context.Logins.Where(l => l.Allowed.Contains(l.Owner)).Select(l => l.Id).ToListAsync());
            StringAssert.Contains(e.Message, "'LoginGroup.Owner', whose column type 'ci_text'");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => context.Logins.ExecuteUpdateAsync(s => s.SetProperty(l => l.Allowed, l => l.Allowed.Remove(l.Owner))), "Remove in ExecuteUpdate");

            int[] memory = [2];
            CollectionAssert.AreEqual(memory, await context.Logins.Where(l => l.Allowed.Contains(l.OwnerC)).OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(),
                                      "UseCollation(\"C\") on the domain, a StringSet<T> element");
            CollectionAssert.AreEqual(memory, await context.Logins.Where(l => l.Names.Contains(l.NameC)).OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(),
                                      "UseCollation(\"C\") on the domain, a string");

            // A string on an enum column the model declares: an enum has no collation, and it runs as memory answers.
            CollectionAssert.AreEqual(memory, await context.Moods.Where(m => m.Names.Contains(m.Feeling)).OrderBy(m => m.Id).Select(m => m.Id).ToListAsync(),
                                      "a string on a declared enum column");
        }

        await using (var reread = new LoginContext(connectionString))
            Assert.AreEqual(2, await reread.Logins.CountAsync(l => l.Allowed.Count == 1), "Remove was rejected, so both sets are unchanged");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>A login that keeps its case, as a <c>StringSet&lt;T&gt;</c> element.</summary>
    public readonly record struct Login(string Value) : IFormattable, IParsable<Login>
    {
        public static Login Parse(string s, IFormatProvider? provider) => new(s);

        public static bool TryParse(string? s, IFormatProvider? provider, out Login result)
        {
            result = new(s ?? "");
            return s is not null;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => Value;

        public override string ToString() => Value;
    }

    public sealed class LoginGroup
    {
        public int Id { get; set; }

        public StringSet<Login> Allowed { get; set; } = StringSet<Login>.Empty;

        public StringSet Names { get; set; } = StringSet.Empty;

        /// <summary>HasColumnType("ci_text").</summary>
        public Login Owner { get; set; }

        /// <summary>HasColumnType("ci_text"), UseCollation("C").</summary>
        public Login OwnerC { get; set; }

        /// <summary>HasColumnType("ci_text"), UseCollation("C").</summary>
        public string NameC { get; set; } = "";
    }

    public sealed class MoodRow
    {
        public int Id { get; set; }

        public StringSet Names { get; set; } = StringSet.Empty;

        /// <summary>HasColumnType("mood"), an enum the model declares with HasPostgresEnum.</summary>
        public string Feeling { get; set; } = "";
    }

    private sealed class LoginContext(string connectionString) : DbContext
    {
        public DbSet<LoginGroup> Logins => Set<LoginGroup>();

        public DbSet<MoodRow> Moods => Set<MoodRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var logins = modelBuilder.Entity<LoginGroup>();
            logins.Property(l => l.Id).ValueGeneratedNever();
            logins.Property(l => l.Owner).HasConversion(l => l.Value, v => new Login(v)).HasColumnType("ci_text");
            logins.Property(l => l.OwnerC).HasConversion(l => l.Value, v => new Login(v)).HasColumnType("ci_text").UseCollation("C");
            logins.Property(l => l.NameC).HasColumnType("ci_text").UseCollation("C");
            modelBuilder.HasPostgresEnum("mood", ["alice", "ALICE"]);
            modelBuilder.Entity<MoodRow>().ToTable("Moods").Property(m => m.Feeling).HasColumnType("mood");
        }
    }

    public sealed class DomainGroup
    {
        public int Id { get; set; }

        public StringSet Allowed { get; set; } = StringSet.Empty;

        /// <summary>HasColumnType("ci_text"), a domain over text with a case-insensitive collation.</summary>
        public string Owner { get; set; } = "";

        public List<DomainMember> Members { get; set; } = [];
    }

    public sealed class DomainMember
    {
        /// <summary>HasColumnType("ci_text").</summary>
        public string Typed { get; set; } = "";
    }

    private sealed class DomainContext(string connectionString) : DbContext
    {
        public DbSet<DomainGroup> Groups => Set<DomainGroup>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<DomainGroup>().Property(g => g.Id).ValueGeneratedNever();
            modelBuilder.Entity<DomainGroup>().Property(g => g.Owner).HasColumnType("ci_text");
            modelBuilder.Entity<DomainGroup>().OwnsMany(g => g.Members, members =>
            {
                members.ToJson();
                members.Property(m => m.Typed).HasColumnType("ci_text");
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

    public sealed class FunctionRow
    {
        public int Id { get; set; }

        public StringSet Members { get; set; } = StringSet.Empty;

        /// <summary>Case-insensitive.</summary>
        public string Owner { get; set; } = "";

        /// <summary>Case-insensitive.</summary>
        public string[] OwnerNames { get; set; } = [];
    }

    /// <summary>A row of <c>names_of</c>, which returns two columns.</summary>
    public sealed class OwnerName
    {
        public string Name { get; set; } = "";

        public int Position { get; set; }
    }

    /// <summary>A row of <c>name_of</c>, which returns one column: <see cref="Extra"/> is a column it lacks, which no query reads.</summary>
    public sealed class SingleName
    {
        public string Name { get; set; } = "";

        public string? Extra { get; set; }
    }

    /// <summary>
    /// A row of PostgreSQL's own <c>unnest</c>, whose one column is named after the table alias, <c>u</c>, the one
    /// EF Core gives it.
    /// </summary>
    public sealed class UnnestedName
    {
        public string Value { get; set; } = "";
    }

    private sealed class FunctionsContext(string connectionString) : DbContext
    {
        public DbSet<FunctionRow> Rows => Set<FunctionRow>();

        public IQueryable<OwnerName> NamesOf(string owner) => FromExpression(() => NamesOf(owner));

        public IQueryable<SingleName> NameOf(string owner) => FromExpression(() => NameOf(owner));

        public IQueryable<UnnestedName> Unnest(string[] names) => FromExpression(() => Unnest(names));

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<FunctionRow>().ToTable("Rows").Property(r => r.Id).ValueGeneratedNever();
            modelBuilder.Entity<FunctionRow>().Property(r => r.Owner).UseCollation("case_insensitive");
            modelBuilder.Entity<FunctionRow>().Property(r => r.OwnerNames).UseCollation("case_insensitive");

            modelBuilder.Entity<OwnerName>().HasNoKey().ToTable((string?)null);
            modelBuilder.Entity<SingleName>().HasNoKey().ToTable((string?)null);
            modelBuilder.Entity<UnnestedName>().HasNoKey().ToTable((string?)null).Property(n => n.Value).HasColumnName("u");
            modelBuilder.HasDbFunction(typeof(FunctionsContext).GetMethod(nameof(NamesOf))!).HasName("names_of");
            modelBuilder.HasDbFunction(typeof(FunctionsContext).GetMethod(nameof(NameOf))!).HasName("name_of");
            modelBuilder.HasDbFunction(typeof(FunctionsContext).GetMethod(nameof(Unnest))!).HasName("unnest");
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
