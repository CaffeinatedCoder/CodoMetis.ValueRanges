using System.Linq.Expressions;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A statement whose table aliases EF Core renumbered is guarded as any other (#1060): a <c>SELECT</c>, an
/// <c>ExecuteUpdate</c> and an <c>ExecuteDelete</c> of one filter refuse the same, and where they run they affect the
/// rows memory finds.
/// </summary>
/// <remarks>
/// <para>
/// After translating, EF Core closes the gaps in a statement's table aliases, and it rebuilds each column of a
/// renumbered table without the table's column. An <c>ExecuteDelete</c> over a <c>Take</c> or a navigation always has
/// such a gap, because EF Core translates its source twice: <c>DELETE … WHERE "Id" IN (SELECT …)</c>. The collation
/// guard asked that column for its property, saw no collation, and the statement deleted rows that memory keeps.
/// </para>
/// <para>
/// <b>The oracle</b> is memory: the same form and filter over the same rows as lists, with
/// <c>EF.Functions.Collate(x, "C")</c> read as <c>x</c>. Nothing about a row follows from its <c>Id</c>.
/// </para>
/// </remarks>
[TestClass]
public sealed class RenumberedAliasParityTests
{
    private const string Refused = "refused";

    private static readonly double NaN = double.NaN;

    private const string MayBeNull = "the value written may be null on some rows";

    /// <param name="Name">The filter as it reads in a message.</param>
    /// <param name="Rejected">What the refusal must name, or <see langword="null"/> for a filter that must run.</param>
    /// <param name="Of">The filter.</param>
    private sealed record Filter(string Name, string? Rejected, Expression<Func<Post, bool>> Of);

    private static readonly Filter[] Filters =
    [
        new("Tags.Contains(Ci), UseCollation", "'ci'", p => p.Tags.Contains(p.Ci)),
        new("!Tags.Contains(Ci), UseCollation", "'ci'", p => !p.Tags.Contains(p.Ci)),
        new("Tags.Remove(Ci).IsEmpty, UseCollation", "'ci'", p => p.Tags.Remove(p.Ci).IsEmpty),
        new("Tags.Contains(Typed), a collation in the column type", "'ci'", p => p.Tags.Contains(p.Typed)),
        new("Tags.Contains(Dom), a domain", "'ci_text'", p => p.Tags.Contains(p.Dom)),
        new("Tags.Contains(Meta.Ci), an owned type", "'ci'", p => p.Tags.Contains(p.Meta.Ci)),
        // The other guards that judge a column or an operand: none of them may miss a renumbered one.
        new("Score.Contains(Number + NaN)", "22P02", p => p.Score.Contains(p.Number + NaN)),
        new("Score.Length < NaN", "NaN", p => p.Score.Length < NaN),
        new("Price.Contains(Cents), a converter that changes the value", "'Cents' is stored through a value converter", p => p.Price.Contains(p.Cents)),
        // Compared under byte order, or with no string set in it: each runs as memory answers.
        new("Tags.Contains(Plain), no collation", null, p => p.Tags.Contains(p.Plain)),
        new("Tags.Contains(Byte), \"C\"", null, p => p.Tags.Contains(p.Byte)),
        new("Tags.Contains(DomByte), a domain under \"C\"", null, p => p.Tags.Contains(p.DomByte)),
        new("Tags.Contains(Collate(Ci, \"C\"))", null, p => p.Tags.Contains(EF.Functions.Collate(p.Ci, "C"))),
        new("Tags.Contains(Collate(Dom, \"C\"))", null, p => p.Tags.Contains(EF.Functions.Collate(p.Dom, "C"))),
        new("Tags.Contains(\"a\")", null, p => p.Tags.Contains("a")),
        new("Score.Contains(Number)", null, p => p.Score.Contains(p.Number)),
        new("Score.Contains(Number + 1)", null, p => p.Score.Contains(p.Number + 1)),
        new("Score.Length < Number", null, p => p.Score.Length < p.Number),
        new("Stay.Contains(Day)", null, p => p.Stay.Contains(p.Day)),
        new("Stay.UpperBound() == Day", null, p => p.Stay.UpperBound() == p.Day),
        new("Shift.Contains(Started.AddDays(1))", null, p => p.Shift.Contains(p.Started.AddDays(1))),
        new("Shift.LowerBound() == Started", null, p => p.Shift.LowerBound() == p.Started),
        new("Plain == \"a\"", null, p => p.Plain == "a"),
        new("Number > 2", null, p => p.Number > 2)
    ];

    /// <summary>The tables of a database, or the same rows in memory.</summary>
    private sealed record Source(IQueryable<Post> Posts, IQueryable<Project> Projects, IQueryable<Comment> Comments, IQueryable<Post> Raw);

    private static readonly (string Name, Func<Source, Expression<Func<Post, bool>>, IQueryable<Post>> Of)[] Forms =
    [
        ("Where", (s, f) => s.Posts.Where(f)),
        ("Take, Where", (s, f) => s.Posts.Take(1000).Where(f)),
        ("Skip, Where", (s, f) => s.Posts.OrderBy(p => p.Rank).Skip(2).Where(f)),
        ("OrderBy, Take, Where", (s, f) => s.Posts.OrderBy(p => p.Rank).Take(9).Where(f)),
        ("Where, OrderBy, Take", (s, f) => s.Posts.Where(f).OrderBy(p => p.Rank).Take(3)),
        ("Where, OrderBy, Skip", (s, f) => s.Posts.Where(f).OrderBy(p => p.Rank).Skip(1)),
        ("Distinct, Where", (s, f) => s.Posts.Take(1000).Distinct().Where(f)),
        ("a reference navigation", (s, f) => s.Posts.Where(p => p.Project.Name == "red").Where(f)),
        ("a reference navigation, Take", (s, f) => s.Posts.Where(f).OrderBy(p => p.Project.Rank).ThenBy(p => p.Rank).Take(3)),
        ("a collection navigation", (s, f) => s.Projects.Where(j => j.Name == "red").SelectMany(j => j.Posts).Where(f)),
        ("the posts of a comment", (s, f) => s.Comments.Where(c => c.Stars > 2).Select(c => c.Post).Where(f)),
        ("any of a collection navigation", (s, f) => s.Posts.Where(p => p.Project.Posts.AsQueryable().Any(f))),
        ("Join", (s, f) => s.Posts.Join(s.Projects, p => p.ProjectId, j => j.Id, (p, j) => p).Where(f)),
        ("Join, Take", (s, f) => s.Posts.Where(f).Join(s.Projects, p => p.ProjectId, j => j.Id, (p, j) => p).OrderBy(p => p.Rank).Take(3)),
        ("Join with a filtered Take", (s, f) => s.Posts.Join(s.Posts.OrderBy(p => p.Rank).Take(9).Where(f), p => p.Id, o => o.Id, (p, o) => p)),
        ("GroupJoin, DefaultIfEmpty", (s, f) => from p in s.Posts.Where(f)
                                                join j in s.Projects.Where(j => j.Name == "red") on p.ProjectId equals j.Id into js
                                                from j in js.DefaultIfEmpty()
                                                select p),
        ("Contains of a filtered Take", (s, f) => s.Posts.Where(p => s.Posts.OrderBy(o => o.Rank).Take(9).Where(f).Select(o => o.Id).Contains(p.Id))),
        ("Contains of the entity", (s, f) => s.Posts.Where(p => s.Posts.Where(f).Contains(p))),
        ("Concat, Where", (s, f) => s.Posts.Where(p => p.Rank < 5).Concat(s.Posts.Where(p => p.Rank >= 5)).Where(f)),
        ("Union, Where", (s, f) => s.Posts.Where(p => p.Rank < 8).Union(s.Posts.Where(p => p.Rank >= 5)).Where(f)),
        ("Where, Except", (s, f) => s.Posts.Where(f).Except(s.Posts.Where(p => p.Rank == 5))),
        ("FromSql, Take, Where", (s, f) => s.Raw.OrderBy(p => p.Rank).Take(9).Where(f)),
        // EF Core joins the owned type in its own table, finds it unused and drops it, which leaves a gap in a SELECT too.
        ("beside a pruned join", (s, f) => s.Projects.Join(s.Posts, j => j.Id, p => p.ProjectId, (j, p) => p).Where(f)),
        ("beside a pruned join, Take", (s, f) => s.Projects.Join(s.Posts, j => j.Id, p => p.ProjectId, (j, p) => p).Where(f).OrderBy(p => p.Rank).Take(3)),
        ("a subquery over a pruned join", (s, f) => s.Posts.Where(p => s.Projects.Join(s.Posts.Where(f), j => j.Id, o => o.ProjectId, (j, o) => o.Id).Contains(p.Id)))
    ];

    /// <summary>Forms EF Core translates in a <c>SELECT</c> only.</summary>
    private static readonly (string Name, Func<Source, Expression<Func<Post, bool>>, IQueryable<Post>> Of)[] Queries =
    [
        ("the first of each group", (s, f) => s.Posts.Where(f).GroupBy(p => p.ProjectId).Select(g => g.OrderBy(p => p.Rank).First())),
        ("the first post of each project", (s, f) => s.Projects.Select(j => j.Posts.AsQueryable().Where(f).OrderBy(p => p.Rank).FirstOrDefault()!).Where(p => p != null))
    ];

    private static readonly string[] Statements = ["SELECT", "ExecuteUpdate", "ExecuteDelete"];

    /// <summary>A setter: what memory writes, and the refusal it must meet, or <see langword="null"/>.</summary>
    private sealed record Setter(string Name, string? Rejected, Action<UpdateSettersBuilder<Pair>> Of, Action<Post, Post> InMemory);

    private static readonly Setter[] Setters =
    [
        new("Kept = Tags.Remove(Ci)", "A string set cannot be compared", s => s.SetProperty(x => x.P.Kept, x => x.O.Tags.Remove(x.O.Ci)), (_, _) => { }),
        new("Kept = Tags.Remove(Byte)", null, s => s.SetProperty(x => x.P.Kept, x => x.O.Tags.Remove(x.O.Byte)), (p, o) => p.Kept = o.Tags.Remove(o.Byte)),
        new("Kept = Tags.Add(DomByte)", null, s => s.SetProperty(x => x.P.Kept, x => x.O.Tags.Add(x.O.DomByte)), (p, o) => p.Kept = o.Tags.Add(o.DomByte)),
        new("Score = [Number + NaN,)", "22P02", s => s.SetProperty(x => x.P.Score, x => Float64Range.CreateUnboundedEnd(x.O.Number + NaN)), (_, _) => { }),
        new("Stay = [Day,Last + 1]", "22P02", s => s.SetProperty(x => x.P.Stay, x => DateRange.CreateFinite(x.O.Day, x.O.Last.AddDays(1))), (_, _) => { }),
        new("Doc.Period = [Day,Last + 1]", "22P02", s => s.SetProperty(x => x.P.Doc.Period, x => DateRange.CreateFinite(x.O.Day, x.O.Last.AddDays(1))), (_, _) => { }),
        new("Score = [Number + 1,)", null, s => s.SetProperty(x => x.P.Score, x => Float64Range.CreateUnboundedEnd(x.O.Number + 1)),
            (p, o) => p.Score = Float64Range.CreateUnboundedEnd(o.Number + 1)),
        new("Doc.Period = Doc.Period", null, s => s.SetProperty(x => x.P.Doc.Period, x => x.O.Doc.Period), (p, o) => p.Doc.Period = o.Doc.Period),
        new("Doc.Maybe = Doc.Maybe", null, s => s.SetProperty(x => x.P.Doc.Maybe, x => x.O.Doc.Maybe), (p, o) => p.Doc.Maybe = o.Doc.Maybe),
        new("Doc.Maybe = Stay", null, s => s.SetProperty(x => x.P.Doc.Maybe, x => x.O.Stay), (p, o) => p.Doc.Maybe = o.Stay),
        new("Doc.Period = MaybeDoc.Period", MayBeNull, s => s.SetProperty(x => x.P.Doc.Period, x => x.O.MaybeDoc!.Period), (_, _) => { }),
        new("Doc.Period = Doc.Maybe", MayBeNull, s => s.SetProperty(x => x.P.Doc.Period, x => x.O.Doc.Maybe!), (_, _) => { }),
        new("Doc.Held = Doc.MaybeHeld", MayBeNull, s => s.SetProperty(x => x.P.Doc.Held, x => x.O.Doc.MaybeHeld!), (_, _) => { }),
        new("Doc.MaybeHeld = Doc.MaybeHeld", null, s => s.SetProperty(x => x.P.Doc.MaybeHeld, x => x.O.Doc.MaybeHeld), (p, o) => p.Doc.MaybeHeld = o.Doc.MaybeHeld),
        new("Doc.At = Clock.LowerBound()", null, s => s.SetProperty(x => x.P.Doc.At, x => x.O.Clock.LowerBound()!.Value),
            (p, o) => p.Doc.At = DateTime.SpecifyKind(o.Clock.LowerBound()!.Value, DateTimeKind.Utc))
    ];

    /// <summary>
    /// The post a setter writes, <c>P</c>, and the one it reads, <c>O</c>. Beside a project joined and not used, EF Core
    /// renumbers the table of one of them.
    /// </summary>
    private static readonly (string Name, Func<Source, IQueryable<Pair>> Of)[] Pairs =
    [
        ("the post itself", s => s.Posts.Select(p => new Pair { P = p, O = p })),
        ("the next post", s => Next(s.Posts, s.Posts)),
        ("the next post, renumbered", s => Next(InAProject(s), s.Posts)),
        ("the next post, the one written renumbered", s => Next(s.Posts, InAProject(s), swapped: true)),
        ("the next post of a Take", s => Next(s.Posts, s.Posts.OrderBy(o => o.Rank).Take(9))),
        ("the next post of a Take, renumbered", s => Next(InAProject(s), s.Posts.OrderBy(o => o.Rank).Take(9)))
    ];

    private static IQueryable<Post> InAProject(Source source)
        => source.Posts.Join(source.Projects, p => p.ProjectId, j => j.Id, (p, j) => p);

    private static IQueryable<Pair> Next(IQueryable<Post> posts, IQueryable<Post> others, bool swapped = false)
        => swapped ? others.Join(posts, o => o.Rank, p => p.Rank % 12 + 1, (o, p) => new Pair { P = p, O = o })
                   : posts.Join(others, p => p.Rank, o => o.Rank % 12 + 1, (p, o) => new Pair { P = p, O = o });

    [TestMethod]
    public async Task EverySetter_IsRefused_OrWritesWhatMemoryDoes_FromARenumberedTableToo()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();
        var problems = new List<string>();
        var asked    = 0;

        await using (var context = new BlogContext(connectionString))
        {
            await Berlin(context);
            var database = Database(context);
            foreach (var (name, of) in Pairs)
            foreach (var setter in Setters)
            {
                var memory = Rows();
                var before = Rows().Posts.ToDictionary(p => p.Id);
                foreach (var pair in of(InMemory(memory)).ToList()) setter.InMemory(pair.P, before[pair.O.Id]);
                var found    = Written(memory.Posts);
                var expected = setter.Rejected is null ? found : Refused;

                string answered;
                await using (var transaction = await context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        await of(database).ExecuteUpdateAsync(setter.Of);
                        answered = Written(await context.Posts.AsNoTracking().ToListAsync());
                    }
                    catch (Exception error)
                    {
                        answered = Describe(error, setter.Rejected);
                    }

                    await transaction.RollbackAsync();
                }

                asked++;
                if (answered != expected) problems.Add($"{setter.Name} from {name}:{Environment.NewLine}  {answered}{Environment.NewLine}  expected {expected}");
            }
        }

        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        Assert.IsEmpty(problems, $"{problems.Count} of {asked} statements:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    /// <summary>
    /// The same for a column of a view, of a function mapped with <c>HasDbFunction</c>, which loses its mapping as its
    /// columns do, and of a type in a hierarchy with a table each. Each question is asked inside an <c>ExecuteDelete</c>
    /// over a <c>Take</c>, which renumbers, and must refuse, or delete the rows its <c>SELECT</c> finds.
    /// </summary>
    [TestMethod]
    public async Task AViewAFunctionAndAHierarchy_AreGuardedInARenumberedStatementToo()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("renumbered_sources");
        await using var context = new ShelfContext(connectionString);
        await context.Database.ExecuteSqlRawAsync("CREATE COLLATION ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false)");
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE VIEW "BookView" AS SELECT * FROM "Books";
            CREATE FUNCTION books_from(first integer) RETURNS SETOF "Books" LANGUAGE sql AS $$ SELECT * FROM "Books" WHERE "Id" >= first $$;
            CREATE FUNCTION books_from(title text) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
            INSERT INTO "Books" ("Id", "Tags", "Ci", "Plain", "Score", "Number") VALUES
                (7, ARRAY['a'], 'A', 'A', '[1,5)', 2), (3, ARRAY['a'], 'a', 'a', '[1,)', 'NaN'), (5, ARRAY['B'], 'b', 'b', '[1,5)', 7), (2, ARRAY['c'], 'c', 'c', '[3,5)', 4);
            INSERT INTO "Novel" ("Id", "Tags", "Ci", "Plain") VALUES (7, ARRAY['a'], 'A', 'A'), (3, ARRAY['a'], 'a', 'a');
            INSERT INTO "Atlas" ("Id", "Tags", "Ci", "Plain") VALUES (5, ARRAY['B'], 'b', 'b'), (2, ARRAY['c'], 'c', 'c');
            """);

        var problems = new List<string>();
        var first    = 1;
        foreach (var (name, rejected, ids) in new (string, bool, IQueryable<int>)[]
                 {
                     ("a view's Ci", true, context.BookView.Where(b => b.Tags.Contains(b.Ci)).Select(b => b.Id)),
                     ("a view's Plain", false, context.BookView.Where(b => b.Tags.Contains(b.Plain)).Select(b => b.Id)),
                     ("a function's Ci", true, context.BooksFrom(first).Where(b => b.Tags.Contains(b.Ci)).Select(b => b.Id)),
                     ("a function's Plain", false, context.BooksFrom(first).Where(b => b.Tags.Contains(b.Plain)).Select(b => b.Id)),
                     // A stored NaN is compared as it is, where a computed one fails the query: the function has to be known as mapped.
                     ("a table's Number", false, context.Books.Where(b => b.Score.Contains(b.Number)).Select(b => b.Id)),
                     ("a view's Number", false, context.BookView.Where(b => b.Score.Contains(b.Number)).Select(b => b.Id)),
                     ("a function's Number", false, context.BooksFrom(first).Where(b => b.Score.Contains(b.Number)).Select(b => b.Id)),
                     ("a hierarchy's Ci", true, context.Works.Where(w => w.Tags.Contains(w.Ci)).Select(w => w.Id)),
                     ("a hierarchy's Plain", false, context.Works.Where(w => w.Tags.Contains(w.Plain)).Select(w => w.Id)),
                     ("a hierarchy's type's Ci", true, context.Set<Novel>().Where(w => w.Tags.Contains(w.Ci)).Select(w => w.Id)),
                     ("a hierarchy's type's Plain", false, context.Set<Novel>().Where(w => w.Tags.Contains(w.Plain)).Select(w => w.Id))
                 })
        {
            var selected = await Answer(() => ids.ToListAsync());
            var deleted  = await Answer(async () =>
            {
                await context.Books.OrderBy(b => b.Plain).Take(100).Where(b => ids.Contains(b.Id)).ExecuteDeleteAsync();
                return new[] { 2, 3, 5, 7 }.Except(await context.Books.Select(b => b.Id).ToListAsync());
            });
            if (deleted != selected || rejected != (deleted == Refused) || !rejected && !deleted.StartsWith('[')) problems.Add($"{name}: SELECT {selected}, ExecuteDelete {deleted}");
        }

        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));

        async Task<string> Answer<TIds>(Func<Task<TIds>> ids) where TIds : IEnumerable<int>
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            try { return Describe(await ids()); }
            catch (Exception error) { return Describe(error, "'ci'"); }
            finally { await transaction.RollbackAsync(); }
        }
    }

    private static string Written(IEnumerable<Post> posts)
        => string.Join("; ", posts.OrderBy(p => p.Id).Select(
               p => $"{p.Id}: {p.Kept} {p.Score} {p.Doc.Period} {p.Doc.Maybe} {p.Doc.Held.Inner} {p.Doc.MaybeHeld?.Inner} {p.Doc.At.ToUniversalTime():O}"));

    /// <summary>A session outside UTC, where a step of a day across the change of 2026-03-29 differs from memory's unless it is made in UTC.</summary>
    private static async Task Berlin(BlogContext context)
    {
        await context.Database.OpenConnectionAsync();
        await context.Database.ExecuteSqlRawAsync("SET TimeZone = 'Europe/Berlin'");
    }

    [TestMethod]
    public async Task EveryStatementOfAFilter_IsRefused_OrAffectsTheRowsMemoryFinds()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();
        var memory   = InMemory(Rows());
        var problems = new List<string>();
        var asked    = 0;

        await using (var context = new BlogContext(connectionString))
        {
            await Berlin(context);
            var database = Database(context);
            foreach (var (form, of) in Forms.Concat(Queries))
            foreach (var filter in Filters)
            {
                var found = filter.Rejected is null || filter.Rejected.StartsWith("'ci", StringComparison.Ordinal)
                                ? Describe(of(memory, (Expression<Func<Post, bool>>)new Uncollated().Visit(filter.Of)).Select(p => p.Id).AsEnumerable().Distinct())
                                : "throws";
                foreach (var statement in Queries.Any(query => query.Name == form) ? Statements.Take(1) : Statements)
                {
                    var expected = filter.Rejected is null ? found : Refused;
                    var answered = await Run(context, statement, of(database, filter.Of), filter.Rejected);
                    asked++;
                    if (answered != expected) problems.Add($"{statement} over {form}, {filter.Name}: {answered}; expected {expected}, memory {found}");
                }
            }
        }

        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        Assert.IsEmpty(problems, $"{problems.Count} of {asked} statements:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    private static async Task<string> Run(BlogContext context, string statement, IQueryable<Post> posts, string? rejected)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            switch (statement)
            {
                case "SELECT":
                    return Describe((await posts.Select(p => p.Id).ToListAsync()).Distinct());
                case "ExecuteUpdate":
                    await posts.ExecuteUpdateAsync(s => s.SetProperty(p => p.Note, "touched"));
                    return Describe(await context.Posts.Where(p => p.Note == "touched").Select(p => p.Id).ToListAsync());
                default:
                    await posts.ExecuteDeleteAsync();
                    return Describe(Rows().Posts.Select(p => p.Id).Except(await context.Posts.Select(p => p.Id).ToListAsync()));
            }
        }
        catch (Exception error)
        {
            return Describe(error, rejected);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static string Describe(IEnumerable<int> ids) => "[" + string.Join(",", ids.Order()) + "]";

    /// <summary><see cref="Refused"/> where the error names <paramref name="rejected"/>, and the error itself anywhere else.</summary>
    private static string Describe(Exception error, string? rejected)
    {
        for (var inner = error; rejected is not null && inner is not null; inner = inner.InnerException)
            if (inner.Message.Contains(rejected, StringComparison.Ordinal)) return Refused;
        return $"{error.GetType().Name}: {error.Message.Split('\n')[0]}";
    }

    /// <summary><c>EF.Functions.Collate(x, "C")</c> as <c>x</c>: memory compares bytes anyway.</summary>
    private sealed class Uncollated : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
            => node.Method.Name == nameof(RelationalDbFunctionsExtensions.Collate) ? Visit(node.Arguments[1]) : base.VisitMethodCall(node);
    }

    private static Source Database(BlogContext context)
        => new(context.Posts, context.Projects, context.Comments, context.Posts.FromSqlRaw("SELECT * FROM \"Posts\""));

    private static Source InMemory((Project[] Projects, Post[] Posts, Comment[] Comments) rows)
        => new(rows.Posts.AsQueryable(), rows.Projects.AsQueryable(), rows.Comments.AsQueryable(), rows.Posts.AsQueryable());

    private static async Task<string> Seed()
    {
        var connectionString = await CompositionDatabase.Create("renumbered_alias");
        await using var seed = new BlogContext(connectionString);
        await seed.Database.ExecuteSqlRawAsync(
            """
            CREATE COLLATION ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            CREATE DOMAIN ci_text AS text COLLATE ci;
            """);
        await seed.Database.EnsureCreatedAsync();
        var rows = Rows();
        seed.AddRange(rows.Projects);
        seed.AddRange(rows.Comments);
        await seed.SaveChangesAsync();
        return connectionString;
    }

    /// <summary>The rows, with their navigations set. <c>Rank</c> and every other value are shuffled against <c>Id</c>.</summary>
    private static (Project[] Projects, Post[] Posts, Comment[] Comments) Rows()
    {
        Project[] projects = [new() { Id = 1, Name = "red", Rank = 2, Office = new Office { City = "Bonn" } }, new() { Id = 2, Name = "blue", Rank = 1, Office = new Office { City = "Ulm" } }];
        (int Id, int Rank, int Project, string Tag, string Word, double Number, int Day)[] values =
        [
            (1, 7, 1, "a", "A", 0.5, 9), (2, 3, 2, "b", "b", 3.5, 2), (3, 11, 1, "c", "C", 2.5, 4), (4, 1, 1, "d", "d", 7.5, 1),
            (5, 9, 2, "A", "a", 1.5, 8), (6, 4, 1, "a", "a", 9.5, 3), (7, 12, 2, "B", "b", 4.5, 12), (8, 2, 2, "e", "x", 0.25, 5),
            (9, 10, 1, "f", "f", 5.5, 7), (10, 5, 2, "D", "d", 6.5, 10), (11, 8, 2, "g", "g", 2.25, 6), (12, 6, 1, "h", "H", 8.5, 11)
        ];
        var start = new DateOnly(2026, 1, 1);
        var at    = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero);
        var posts = values.Select(v => new Post
        {
            Id = v.Id, Rank = v.Rank, Tags = StringSet.From(v.Tag, "z"), ProjectId = v.Project, Project = projects[v.Project - 1],
            Ci = v.Word, Typed = v.Word, Dom = v.Word, Plain = v.Word, Byte = v.Word, DomByte = v.Word, Meta = new Meta { Ci = v.Word },
            Score = Float64Range.CreateFinite(1, 1 + v.Day / 2.0), Number = v.Number,
            Stay = DateRange.CreateFinite(start, start.AddDays(v.Day % 5 + 2)), Day = start.AddDays(v.Rank - 1),
            Shift = DateTimeOffsetRange.CreateFinite(at.AddDays(1), at.AddDays(4)), Started = at.AddDays(v.Day % 6 - 1),
            Clock = DateTimeRange.CreateFinite(new DateTime(2026, 3, v.Day), new DateTime(2026, 4, v.Day)),
            Doc = new Doc
            {
                Period = DateRange.CreateFinite(start, start.AddDays(v.Rank)), Maybe = v.Rank % 3 == 0 ? null : DateRange.CreateFinite(start, start.AddDays(v.Day)),
                Held = new Held(DateRange.CreateFinite(start, start.AddDays(v.Rank + 20))), MaybeHeld = v.Rank % 4 == 0 ? null : new Held(DateRange.CreateFinite(start, start.AddDays(v.Day + 20))),
                At = new DateTime(2026, 5, v.Day, 0, 0, 0, DateTimeKind.Utc)
            },
            MaybeDoc = v.Rank % 2 == 0 ? null : new Doc { Period = DateRange.CreateFinite(start, start.AddDays(v.Day)), Held = new Held(DateRange.CreateFinite(start, start.AddDays(v.Day))) }
        }).ToArray();
        foreach (var post in posts) post.Project.Posts.Add(post);
        var comments = values.Select(v => new Comment { Id = 100 - v.Id, Stars = v.Day % 5, Post = posts[v.Id - 1], PostId = v.Id }).ToArray();
        return (projects, posts, comments);
    }

    public sealed class Project
    {
        public int Id { get; set; }

        public int Rank { get; set; }

        public string Name { get; set; } = "";

        /// <summary>An owned type in a table of its own.</summary>
        public Office Office { get; set; } = new();

        public List<Post> Posts { get; set; } = [];
    }

    public sealed class Office
    {
        public string City { get; set; } = "";
    }

    public sealed class Pair
    {
        public Post P { get; set; } = null!;

        public Post O { get; set; } = null!;
    }

    /// <summary>A type of the consumer's own, stored as a date range.</summary>
    public sealed record Held(DateRange Inner);

    /// <summary>A complex type in a JSON column.</summary>
    public sealed class Doc
    {
        public DateRange Period { get; set; } = DateRange.Empty;

        public DateRange? Maybe { get; set; }

        public Held Held { get; set; } = new(DateRange.Empty);

        public Held? MaybeHeld { get; set; }

        /// <summary>A <c>timestamptz</c> in the document.</summary>
        public DateTime At { get; set; }
    }

    public sealed class Comment
    {
        public int Id { get; set; }

        public int Stars { get; set; }

        public int PostId { get; set; }

        public Post Post { get; set; } = null!;
    }

    public sealed class Post
    {
        public int Id { get; set; }

        public int Rank { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public StringSet Kept { get; set; } = StringSet.Empty;

        /// <summary>UseCollation("ci").</summary>
        public string Ci { get; set; } = "";

        /// <summary>HasColumnType("text COLLATE \"ci\"").</summary>
        public string Typed { get; set; } = "";

        /// <summary>HasColumnType("ci_text"), a domain with a case-insensitive collation.</summary>
        public string Dom { get; set; } = "";

        /// <summary>HasColumnType("ci_text"), UseCollation("C").</summary>
        public string DomByte { get; set; } = "";

        /// <summary>UseCollation("C").</summary>
        public string Byte { get; set; } = "";

        public string Plain { get; set; } = "";

        public string Note { get; set; } = "";

        public Meta Meta { get; set; } = new();

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public double Number { get; set; }

        public DateRange Stay { get; set; } = DateRange.Empty;

        public DateOnly Day { get; set; }

        /// <summary>9999-12-30: a day later is the last one, which no date range ends on.</summary>
        public DateOnly Last { get; set; } = DateOnly.MaxValue.AddDays(-1);

        public DecimalRange Price { get; set; } = DecimalRange.CreateFinite(1, 2);

        /// <summary>An amount stored in cents, by a converter that changes the value.</summary>
        public decimal Cents { get; set; } = 1.5m;

        public DateTimeOffsetRange Shift { get; set; } = DateTimeOffsetRange.Empty;

        public DateTimeOffset Started { get; set; }

        public DateTimeRange Clock { get; set; } = DateTimeRange.Empty;

        public Doc Doc { get; set; } = new();

        /// <summary>A complex type in a nullable JSON column, which every other post has.</summary>
        public Doc? MaybeDoc { get; set; }

        public int ProjectId { get; set; }

        public Project Project { get; set; } = null!;
    }

    /// <summary>An owned type in the post's own table.</summary>
    public sealed class Meta
    {
        /// <summary>UseCollation("ci").</summary>
        public string Ci { get; set; } = "";
    }

    private sealed class BlogContext(string connectionString) : DbContext
    {
        public DbSet<Post> Posts => Set<Post>();

        public DbSet<Project> Projects => Set<Project>();

        public DbSet<Comment> Comments => Set<Comment>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Project>().Property(j => j.Id).ValueGeneratedNever();
            modelBuilder.Entity<Project>().OwnsOne(j => j.Office).ToTable("ProjectOffices");

            static void Configure(ComplexPropertyBuilder<Doc> doc)
            {
                doc.ToJson();
                doc.Property(d => d.Held).HasConversion(v => v.Inner, v => new Held(v));
                doc.Property(d => d.MaybeHeld).HasConversion(v => v!.Inner, v => new Held(v));
            }
            modelBuilder.Entity<Comment>().Property(c => c.Id).ValueGeneratedNever();
            var post = modelBuilder.Entity<Post>();
            post.Property(p => p.Id).ValueGeneratedNever();
            post.Property(p => p.Ci).UseCollation("ci");
            post.Property(p => p.Typed).HasColumnType("text COLLATE \"ci\"");
            post.Property(p => p.Dom).HasColumnType("ci_text");
            post.Property(p => p.DomByte).HasColumnType("ci_text").UseCollation("C");
            post.Property(p => p.Byte).UseCollation("C");
            post.Property(p => p.Cents).HasConversion(v => v * 100, v => v / 100);
            post.OwnsOne(p => p.Meta).Property(m => m.Ci).UseCollation("ci");
            post.Navigation(p => p.Meta).IsRequired();
            post.ComplexProperty(p => p.Doc, Configure);
            post.ComplexProperty(p => p.MaybeDoc, Configure);
        }
    }

    public class Book
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        /// <summary>UseCollation("ci").</summary>
        public string Ci { get; set; } = "";

        public string Plain { get; set; } = "";

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public double Number { get; set; }
    }

    /// <summary>A row of the view.</summary>
    public sealed class ViewedBook : Book;

    /// <summary>A hierarchy with a table for each type.</summary>
    public abstract class Work
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        /// <summary>UseCollation("ci").</summary>
        public string Ci { get; set; } = "";

        public string Plain { get; set; } = "";
    }

    public sealed class Novel : Work;

    public sealed class Atlas : Work;

    private sealed class ShelfContext(string connectionString) : DbContext
    {
        public DbSet<Book> Books => Set<Book>();

        public DbSet<ViewedBook> BookView => Set<ViewedBook>();

        public DbSet<Work> Works => Set<Work>();

        public IQueryable<Book> BooksFrom(int first) => FromExpression(() => BooksFrom(first));

        /// <summary>A function of the same name that returns a number, which must not be taken for the other.</summary>
        public int BooksFrom(string title) => throw new NotSupportedException();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Book>().Property(b => b.Ci).UseCollation("ci");
            modelBuilder.Entity<ViewedBook>().HasBaseType((Type?)null).ToView("BookView").Property(b => b.Ci).UseCollation("ci");
            modelBuilder.Entity<Work>().UseTpcMappingStrategy().Property(w => w.Ci).UseCollation("ci");
            modelBuilder.Entity<Work>().Property(w => w.Id).ValueGeneratedNever();
            modelBuilder.Entity<Novel>();
            modelBuilder.Entity<Atlas>();
            foreach (var parameters in new Type[][] { [typeof(int)], [typeof(string)] })
                modelBuilder.HasDbFunction(typeof(ShelfContext).GetMethod(nameof(BooksFrom), parameters)!).HasName("books_from");
        }
    }
}
