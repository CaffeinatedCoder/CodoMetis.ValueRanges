using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// The collation the guard derives for a column of a set operation and of a list is the one PostgreSQL gives it
/// (#1017), held against <c>pg_collation_for</c> over every nesting of three inputs and a fixed random choice of larger
/// trees: a string set compared under a collation that folds case is refused, and under any other it runs and answers as
/// the same query collated <c>"C"</c>. Only a tree that meets a collation the guard can't compare by name may be refused
/// without need.
/// </summary>
[TestClass]
public sealed class StringSetCollationDerivationTests
{
    /// <summary>A query with one name per row, <c>Certain</c> where the guard knows each collation in it by its name.</summary>
    private sealed record Tree(string Name, IQueryable<Named> Query, bool Certain);

    [TestMethod]
    public async Task ASetOperation_IsRefusedExactlyWhereItsColumnFoldsCase()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("collation_derived_set_operation");
        await using var context = new RowsContext(connectionString);
        var rows = context.Rows.AsNoTracking();

        Tree[] certain =
        [
            new("C", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Login }), true),
            new("ci", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Owner }), true),
            new("COLLATE C", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = EF.Functions.Collate(r.Login, "C") }), true),
            new("COLLATE ci", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = EF.Functions.Collate(r.Login, "case_insensitive") }), true),
            new("default", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Free }), true)
        ];
        Tree[] all =
        [
            .. certain,
            new("POSIX", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Posix }), true),
            new("C || ci", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Login + r.Owner }), true),
            new("(SELECT COLLATE C)", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = rows.Where(o => o.Id == r.Id).OrderBy(o => o.Id).Select(o => EF.Functions.Collate(o.Owner, "C")).First() }), true),
            new("ci2", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Other }), false),
            new("domain over ci3", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Folding }), false),
            new("domain", rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Plain }), false)
        ];

        static Tree Join(Tree one, Tree other, bool distinct) => new(
            $"({one.Name} {(distinct ? "UNION" : "ALL")} {other.Name})", distinct ? one.Query.Union(other.Query) : one.Query.Concat(other.Query), one.Certain && other.Certain);
        static Tree Limited(Tree tree) => tree with { Name = $"LIMIT{tree.Name}", Query = tree.Query.OrderBy(x => x.Id).Take(50) };

        var trees = new List<Tree>();
        foreach (var a in certain)
        foreach (var b in certain)
        foreach (var c in certain)
            trees.AddRange([
                Join(Join(a, b, false), c, false), Join(a, Join(b, c, false), false),
                Join(Limited(Join(a, b, false)), c, false), Join(a, Limited(Join(b, c, false)), false)
            ]);

        var random = new Random(1017);
        Tree Grown(Tree[] leaves, int inputs)
        {
            if (inputs == 1) return leaves[random.Next(leaves.Length)];
            var left = random.Next(1, inputs);
            var tree = Join(Grown(leaves, left), Grown(leaves, inputs - left), distinct: random.Next(6) == 0);
            return random.Next(5) == 0 ? Limited(tree) : tree;
        }

        for (var i = 0; i < 400; i++) trees.Add(Grown(certain, random.Next(4, 6)));
        for (var i = 0; i < 600; i++) trees.Add(Grown(all, random.Next(2, 6)));

        var tally = new Tally();
        foreach (var tree in trees.DistinctBy(tree => tree.Name))
            await tally.Hold(
                tree.Name, tree.Certain,
                () => tree.Query.Select(x => RowsContext.CollationOf(x.Name)).FirstAsync(),
                () => tree.Query.Where(x => x.Members.Contains(x.Name)).Select(x => x.Id + " " + x.Name).ToListAsync(),
                () => tree.Query.Where(x => x.Members.Contains(EF.Functions.Collate(x.Name, "C"))).Select(x => x.Id + " " + x.Name).ToListAsync());

        tally.Judge(atLeastRun: 400, atLeastRefused: 300);

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A list written in the query, <c>new[] { r.Login, r.Owner }</c>: PostgreSQL derives one collation from all its rows
    /// at once, so two rows under different collations leave it none and it compares bytes, whatever a third one has.
    /// </summary>
    [TestMethod]
    public async Task AList_IsRefusedExactlyWhereItsColumnFoldsCase()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("collation_derived_list");
        await using var context = new RowsContext(connectionString);
        var source = context.Rows.AsNoTracking()
                            .Select(r => new Derived { Id = r.Id, Members = r.Members, Login = r.Login, Owner = r.Owner, Free = r.Free, Collated = EF.Functions.Collate(r.Login, "C") })
                            .OrderBy(x => x.Id).Take(50);

        var x = Expression.Parameter(typeof(Derived), "x");
        Expression Column(string name) => Expression.Property(x, name);
        Expression Collate(string name, string collation) => ((Expression<Func<string, string>>)(value => EF.Functions.Collate(value, collation))).Body is MethodCallExpression call
            ? Expression.Call(call.Method, call.Arguments[0], Column(name), Expression.Constant(collation))
            : throw new InvalidOperationException();

        (string Name, Expression Value)[] values =
        [
            ("C", Column("Login")), ("ci", Column("Owner")), ("default", Column("Free")), ("COLLATE C, derived", Column("Collated")),
            ("COLLATE C", Collate("Login", "C")), ("COLLATE ci", Collate("Login", "case_insensitive"))
        ];
        var lists = (from a in values from b in values select new[] { a, b })
                   .Concat(from a in values from b in values from c in values select new[] { a, b, c });

        IQueryable<T> Over<T>(Expression<Func<IEnumerable<string>, Derived, T>> question, Expression list)
            => source.Select(Expression.Lambda<Func<Derived, T>>(new Replace(question.Parameters[0], list, question.Parameters[1], x).Visit(question.Body)!, x));

        var tally = new Tally();
        foreach (var list in lists)
        {
            var array = Expression.NewArrayInit(typeof(string), list.Select(value => value.Value));
            await tally.Hold(
                string.Join(", ", list.Select(value => value.Name)), certain: true,
                () => Over((names, _) => names.Select(n => RowsContext.CollationOf(n)).First(), array).FirstAsync(),
                () => Over((names, row) => row.Id + " " + names.Count(n => row.Members.Contains(n)), array).ToListAsync(),
                () => Over((names, row) => row.Id + " " + names.Count(n => row.Members.Contains(EF.Functions.Collate(n, "C"))), array).ToListAsync());
        }

        tally.Judge(atLeastRun: 100, atLeastRefused: 50);

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// A function that returns a domain over text gives its result the collation of its text arguments, and only without
    /// one the domain's, which folds case and which the model does not show. Read directly or through a row source, the
    /// second is refused, where it matched <c>{A,b}</c> with <c>"a"</c>, and the first runs.
    /// </summary>
    [TestMethod]
    public async Task AFunctionReturningADomain_TakesItsTextArgumentsCollation_AndIsRefusedWithoutOne()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seeded("collation_domain_function");
        await using var context = new RowsContext(connectionString);
        var rows = context.Rows.AsNoTracking();

        var without = rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = RowsContext.NameOf(r.Id) });
        var with    = rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = RowsContext.Echo(r.Free) });
        var json    = rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = RowsContext.OfDocument(r.Document) });

        Assert.AreEqual("ci3", (await without.Select(x => RowsContext.CollationOf(x.Name)).FirstAsync())?.Trim('"'), "name_of(Id)");
        Assert.AreEqual("default", (await with.Select(x => RowsContext.CollationOf(x.Name)).FirstAsync())?.Trim('"'), "echo(Free)");
        Assert.AreEqual("ci3", (await json.Select(x => RowsContext.CollationOf(x.Name)).FirstAsync())?.Trim('"'), "of_document(Document), a jsonb argument");

        IEnumerable<(string What, IQueryable<Named> Query)> Carriers(IQueryable<Named> source) =>
        [
            ("directly", source), ("Concat", source.Concat(source)), ("Concat with the default", source.Concat(rows.Select(r => new Named { Id = r.Id, Members = r.Members, Name = r.Free }))),
            ("limited", source.OrderBy(x => x.Id).Take(50)),
            ("Distinct, joined", rows.Join(source.Select(x => new { x.Id, x.Name }).Distinct(), r => r.Id, x => x.Id, (r, x) => new Named { Id = r.Id, Members = r.Members, Name = x.Name })),
            ("GroupBy key", source.GroupBy(x => new { x.Id, x.Members, x.Name }).Select(g => new Named { Id = g.Key.Id, Members = g.Key.Members, Name = g.Key.Name }))
        ];

        foreach (var (source, function) in new[] { (without, "name_of"), (json, "of_document") })
        foreach (var (what, query) in Carriers(source))
        {
            foreach (var refused in new Func<Task>[] { () => query.Where(x => x.Members.Contains(x.Name)).Select(x => x.Id).ToListAsync(), () => query.Select(x => x.Members.Remove(x.Name)).ToListAsync() })
            {
                var e = await Assert.ThrowsExactlyAsync<InvalidOperationException>(refused, $"{function}, {what}");
                StringAssert.Contains(e.Message, $"the result of '{function}', whose type 'folding_text'");
            }

            Assert.IsNotEmpty(await query.Where(x => x.Members.Contains(EF.Functions.Collate(x.Name, "C"))).Select(x => x.Id).ToListAsync(), $"{function}, {what}, under \"C\"");
        }

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => rows.Where(r => new[] { RowsContext.NameOf(r.Id), "q" }.Any(n => r.Members.Contains(n))).Select(r => r.Id).ToListAsync(), "a list");

        foreach (var (what, query) in Carriers(with))
        {
            var loaded = await query.Select(x => new { x.Id, x.Members, x.Name }).ToListAsync();
            CollectionAssert.AreEqual(
                loaded.Where(x => x.Members.Contains(x.Name)).Select(x => x.Id).Order().ToList(),
                (await query.Where(x => x.Members.Contains(x.Name)).Select(x => x.Id).ToListAsync()).Order().ToList(), $"echo, {what}");
            CollectionAssert.AreEqual(
                loaded.Select(x => $"{x.Id} {x.Members.Remove(x.Name)}").Order(StringComparer.Ordinal).ToList(),
                (await query.Select(x => new { x.Id, Left = x.Members.Remove(x.Name) }).ToListAsync()).Select(x => $"{x.Id} {x.Left}").Order(StringComparer.Ordinal).ToList(), $"echo, {what}, Remove");
        }

        // An enum has no collation; mapped as text, which the message says, the function runs.
        CollectionAssert.AreEqual(new[] { 2, 4 }, await rows.Where(r => r.Members.Contains(RowsContext.MoodOf(r.Id))).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(), "mood_of");

        await using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>What the server gives a column, what the guard did with it, and the disagreements.</summary>
    private sealed class Tally
    {
        private int _ran, _refused, _failed, _careful;
        private readonly List<string> _wrong = [];

        public async Task Hold(string what, bool certain, Func<Task<string?>> collation, Func<Task<List<string>>> query, Func<Task<List<string>>> byBytes)
        {
            string? derived = null, error = null;
            try { derived = await collation(); }
            catch (PostgresException e) when (e.SqlState is "42P21" or "42P22") { error = e.SqlState; }

            var name = error ?? derived?.Trim('"') ?? "none";
            List<string>? answer = null;
            var refused = false;
            try { answer = await query(); }
            catch (InvalidOperationException) { refused = true; }
            catch (PostgresException e) when (error is not null && e.SqlState == error) { }

            switch (name)
            {
                case "42P21" or "42P22":
                    if (answer is not null) _wrong.Add($"{what}: ran, where the server gives {name}");
                    _failed++;
                    return;

                case "none" or "default" or "C" or "POSIX" when refused:
                    if (certain) _wrong.Add($"{what}: refused, where its collation is {name}");
                    _careful++;
                    return;

                case "none" or "default" or "C" or "POSIX":
                    if (!answer!.Order(StringComparer.Ordinal).SequenceEqual((await byBytes()).Order(StringComparer.Ordinal))) _wrong.Add($"{what}: another answer than under \"C\", where its collation is {name}");
                    _ran++;
                    return;

                default:
                    if (!refused) _wrong.Add($"{what}: ran under {name}");
                    _refused++;
                    return;
            }
        }

        public void Judge(int atLeastRun, int atLeastRefused)
        {
            var tally = $"{_ran} ran, {_refused} refused, {_failed} fail on the server, {_careful} refused that would compare bytes";
            Console.WriteLine(tally);
            Assert.IsEmpty(_wrong, $"{tally}; {_wrong.Count} wrong:{Environment.NewLine}{string.Join(Environment.NewLine, _wrong.Take(40))}");
            Assert.IsGreaterThanOrEqualTo(atLeastRun, _ran, tally);
            Assert.IsGreaterThanOrEqualTo(atLeastRefused, _refused, tally);
        }
    }

    private sealed class Replace(Expression one, Expression oneBy, Expression other, Expression otherBy) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node) => node == one ? oneBy : node == other ? otherBy : base.Visit(node);
    }

    private static async Task<string> Seeded(string database)
    {
        var connectionString = await CompositionDatabase.Create(database);
        await using var context = new RowsContext(connectionString);
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE COLLATION ci3 (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            CREATE DOMAIN folding_text AS text COLLATE ci3;
            CREATE DOMAIN plain_text AS text;
            CREATE TYPE mood AS ENUM ('a', 'A');
            CREATE FUNCTION name_of(id integer) RETURNS folding_text LANGUAGE sql IMMUTABLE AS $$ SELECT (CASE id WHEN 2 THEN 'A' WHEN 3 THEN 'c' ELSE 'a' END)::folding_text $$;
            CREATE FUNCTION echo(v text) RETURNS folding_text LANGUAGE sql IMMUTABLE AS $$ SELECT v::folding_text $$;
            CREATE FUNCTION of_document(v jsonb) RETURNS folding_text LANGUAGE sql IMMUTABLE AS $$ SELECT (v #>> ARRAY[]::text[])::folding_text $$;
            CREATE FUNCTION mood_of(id integer) RETURNS mood LANGUAGE sql IMMUTABLE AS $$ SELECT 'a'::mood $$;
            """);
        await context.Database.EnsureCreatedAsync();
        foreach (var (id, members, name) in new[] { (1, StringSet.From("A", "b"), "a"), (2, StringSet.From("a", "b"), "A"), (3, StringSet.From("c"), "c"), (4, StringSet.From("a"), "a") })
            context.Rows.Add(new Row { Id = id, Members = members, Login = name, Owner = name, Free = name, Posix = name, Other = name, Folding = name, Plain = name, Document = $"\"{name}\"" });
        await context.SaveChangesAsync();
        return connectionString;
    }

    private sealed class Named
    {
        public int Id { get; set; }

        public StringSet Members { get; set; } = StringSet.Empty;

        public string Name { get; set; } = "";
    }

    private sealed class Derived
    {
        public int Id { get; set; }

        public StringSet Members { get; set; } = StringSet.Empty;

        public string Login { get; set; } = "";

        public string Owner { get; set; } = "";

        public string Free { get; set; } = "";

        public string Collated { get; set; } = "";
    }

    public sealed class Row
    {
        public int Id { get; set; }

        public StringSet Members { get; set; } = StringSet.Empty;

        /// <summary><c>"C"</c>.</summary>
        public string Login { get; set; } = "";

        /// <summary>Case-insensitive.</summary>
        public string Owner { get; set; } = "";

        /// <summary>The database default.</summary>
        public string Free { get; set; } = "";

        /// <summary><c>"POSIX"</c>, another byte-order collation than <c>"C"</c>.</summary>
        public string Posix { get; set; } = "";

        /// <summary>Case-insensitive, under another name.</summary>
        public string Other { get; set; } = "";

        /// <summary>A domain over <c>text</c> with a case-insensitive collation of its own.</summary>
        public string Folding { get; set; } = "";

        /// <summary>A domain over <c>text</c> without one.</summary>
        public string Plain { get; set; } = "";

        /// <summary>A string kept as <c>jsonb</c>, which has no collation.</summary>
        public string Document { get; set; } = "";
    }

    private sealed class RowsContext(string connectionString) : DbContext
    {
        public DbSet<Row> Rows => Set<Row>();

        public static string? CollationOf(string value) => throw new NotSupportedException();

        public static string NameOf(int id) => throw new NotSupportedException();

        public static string Echo(string value) => throw new NotSupportedException();

        public static string OfDocument(string document) => throw new NotSupportedException();

        public static string MoodOf(int id) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => CompositionDatabase.Configure(optionsBuilder, connectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(() => CollationOf(default!)).HasName("pg_collation_for").IsBuiltIn();
            modelBuilder.HasDbFunction(() => NameOf(default)).HasName("name_of").HasStoreType("folding_text");
            modelBuilder.HasDbFunction(() => Echo(default!)).HasName("echo").HasStoreType("folding_text");
            var ofDocument = modelBuilder.HasDbFunction(() => OfDocument(default!)).HasName("of_document").HasStoreType("folding_text");
            ofDocument.HasParameter("document").HasStoreType("jsonb");
            modelBuilder.HasDbFunction(() => MoodOf(default)).HasName("mood_of").HasStoreType("text");
            modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.HasCollation("ci2", locale: "und-u-ks-level2", provider: "icu", deterministic: false);
            modelBuilder.Entity<Row>(row =>
            {
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.Login).UseCollation("C");
                row.Property(r => r.Owner).UseCollation("case_insensitive");
                row.Property(r => r.Posix).UseCollation("POSIX");
                row.Property(r => r.Other).UseCollation("ci2");
                row.Property(r => r.Folding).HasColumnType("folding_text");
                row.Property(r => r.Plain).HasColumnType("plain_text");
                row.Property(r => r.Document).HasColumnType("jsonb");
            });
        }
    }
}
