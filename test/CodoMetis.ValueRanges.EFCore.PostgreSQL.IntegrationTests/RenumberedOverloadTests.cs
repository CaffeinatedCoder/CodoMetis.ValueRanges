using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Which mapped function a renumbered one was (#1060): EF Core drops the mapping, and the model may hold several functions of
/// that name, with other parameter types, another number of parameters or another schema, each returning an entity whose
/// columns have collations of their own. Beside them, statements that are renumbered without a <c>Take</c>.
/// </summary>
/// <remarks>
/// Two tables hold the same rows, where <c>Word</c> and <c>Plain</c> hold the same text. In the one <c>Word</c> is collated,
/// in the other <c>Plain</c>, and of two functions of a name each reads another one: a function taken for the other is
/// refused where it must run and runs where it must be refused. What runs is held to the same filter over the rows in memory.
/// </remarks>
[TestClass]
public sealed class RenumberedOverloadTests
{
    private const string Refused = "refused";

    private static readonly (int Id, string Tag, string Word, double Number)[] Rows =
        [(7, "a", "A", 2), (3, "a", "a", double.NaN), (5, "B", "b", 7), (2, "c", "c", 4)];

    private static readonly Float64Range Score = Float64Range.CreateFinite(1, 5);

    private static string ByText => Describe(Rows.Where(row => row.Tag == row.Word).Select(row => row.Id));

    /// <summary>A stored NaN is in no range: the server answers so, where a probe in memory throws.</summary>
    private static string ByNumber => Describe(Rows.Where(row => double.IsFinite(row.Number) && Score.Contains(row.Number)).Select(row => row.Id));

    [TestMethod]
    public async Task AFunctionsOverload_IsTheOneTheQueryCalls()
        => await Hold(context =>
        [
            ("shelf(integer), Word", Refused, context.Deleted(Word(context.Shelf(1)))),
            ("shelf(integer), Plain", ByText, context.Deleted(Plain(context.Shelf(1)))),
            ("shelf(integer), Number", ByNumber, context.Deleted(Number(context.Shelf(1)))),
            ("shelf(text), Plain", Refused, context.Deleted(Plain(context.Shelf("a")))),
            ("shelf(text), Word", ByText, context.Deleted(Word(context.Shelf("a")))),
            ("shelf(text), Number", ByNumber, context.Deleted(Number(context.Shelf("a")))),
            ("crate(bigint), Word", Refused, context.Deleted(Word(context.Crate(1L)))),
            ("crate(bigint), Plain", ByText, context.Deleted(Plain(context.Crate(1L)))),
            ("crate(integer), Plain", Refused, context.Deleted(Plain(context.Crate(1)))),
            ("crate(integer), Word", ByText, context.Deleted(Word(context.Crate(1)))),
            ("rack(integer), Word", Refused, context.Deleted(Word(context.Rack(1)))),
            ("rack(integer), Plain", ByText, context.Deleted(Plain(context.Rack(1)))),
            ("rack(integer, integer), Plain", Refused, context.Deleted(Plain(context.Rack(1, 2)))),
            ("rack(integer, integer), Word", ByText, context.Deleted(Word(context.Rack(1, 2)))),
            ("bay(integer), Word", Refused, context.Deleted(Word(context.Bay(1)))),
            ("bay(integer), Plain", ByText, context.Deleted(Plain(context.Bay(1)))),
            ("other.bay(integer), Plain", Refused, context.Deleted(Plain(context.OtherBay(1)))),
            ("other.bay(integer), Word", ByText, context.Deleted(Word(context.OtherBay(1))))
        ]);

    /// <summary>
    /// <c>text</c> and <c>varchar</c> are both a string in .NET, and a string is sent as <c>text</c>: PostgreSQL runs that
    /// overload, so its collations count.
    /// </summary>
    [TestMethod]
    public async Task OfTwoOverloadsOfOneNetType_TheOneOfTheArgumentsStoreTypeCounts()
        => await Hold(context =>
        [
            ("case_of(text), Word", Refused, context.Deleted(Word(context.CaseOfText("a")))),
            ("case_of(text), Plain", ByText, context.Deleted(Plain(context.CaseOfText("a"))))
        ]);

    /// <summary>
    /// A string sent as <c>text</c> to functions over <c>varchar</c> and <c>jsonb</c>: the statement does not say which one
    /// runs, so neither column passes, nor one that takes its argument's collation in one of them.
    /// </summary>
    [TestMethod]
    public async Task AnOverloadTheArgumentsDoNotDecide_IsRefused_WhereACollationIsAskedFor()
    {
        var sent = "a";
        await Hold(context =>
        [
            ("pick(varchar), Word", Refused, context.Deleted(Word(context.PickVarchar(sent)))),
            ("pick(varchar), Plain", Refused, context.Deleted(Plain(context.PickVarchar(sent)))),
            ("pick(varchar), Number", ByNumber, context.Deleted(Number(context.PickVarchar(sent)))),
            ("pick(varchar), Plain under \"C\"", ByText, context.Deleted(context.PickVarchar(sent).Where(r => r.Tags.Contains(EF.Functions.Collate(r.Plain, "C"))).Select(r => r.Id))),
            ("label(varchar), with one column", Refused,
                context.Deleted(context.Things.Where(t => context.LabelVarchar(t.Word).Any(l => t.Tags.Contains(l.Word))).Select(t => t.Id)))
        ]);
    }

    /// <summary>EF Core simplifies an argument and drops the function's mapping, with no alias renumbered and every column mapped.</summary>
    [TestMethod]
    public async Task AFunctionWhoseArgumentChanged_IsStillTheMappedOne()
        => await Hold(context =>
        [
            ("an argument EF Core simplifies, Number", ByNumber,
                () => context.Things.SelectMany(t => context.Shelf(t.Word != null ? t.Id - t.Id : 100).Where(r => r.Id == t.Id && r.Score.Contains(r.Number)).Select(r => r.Id)).ToListAsync())
        ]);

    /// <summary>What is renumbered with no <c>Take</c> or other operator that makes a subquery in the LINQ query.</summary>
    [TestMethod]
    public async Task AnOwnedTypeASplitEntityAndAFunctionReadTwice_AreGuardedToo()
        => await Hold(context =>
        [
            ("ExecuteDelete of an entity with an owned type in its own table, Word", Refused, context.Without(context.Owners.Where(o => o.Tags.Contains(o.Word)))),
            ("ExecuteDelete of an entity with an owned type in its own table, Plain", ByText, context.Without(context.Owners.Where(o => o.Tags.Contains(o.Plain)))),
            ("a split entity joined to itself, Word", Refused,
                () => context.Splits.Join(context.Splits, s => s.Id, o => o.Id, (s, o) => o).Where(o => o.Tags.Contains(o.Word)).Select(o => o.Id).ToListAsync()),
            ("a split entity joined to itself, Plain", ByText,
                () => context.Splits.Join(context.Splits, s => s.Id, o => o.Id, (s, o) => o).Where(o => o.Tags.Contains(o.Plain)).Select(o => o.Id).ToListAsync()),
            ("a function read twice, Number", ByNumber,
                () => context.Shelf(1).Where(r => context.Shelf(1).Where(i => i.Score.Contains(i.Number)).Select(i => i.Id).Contains(r.Id)).Select(r => r.Id).ToListAsync())
        ]);

    private static IQueryable<int> Word<T>(IQueryable<T> rows) where T : Shelved => rows.Where(r => r.Tags.Contains(r.Word)).Select(r => r.Id);

    private static IQueryable<int> Plain<T>(IQueryable<T> rows) where T : Shelved => rows.Where(r => r.Tags.Contains(r.Plain)).Select(r => r.Id);

    private static IQueryable<int> Number<T>(IQueryable<T> rows) where T : Shelved => rows.Where(r => r.Score.Contains(r.Number)).Select(r => r.Id);

    private static string Describe(IEnumerable<int> ids) => "[" + string.Join(",", ids.Order()) + "]";

    private static async Task Hold(Func<OverloadContext, (string Name, string Expected, Func<Task<List<int>>> Ids)[]> cases)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("renumbered_overloads");
        var problems = new List<string>();
        await using (var context = new OverloadContext(connectionString))
        {
            await context.Database.ExecuteSqlRawAsync("CREATE COLLATION ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false)");
            await context.Database.EnsureCreatedAsync();
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE SCHEMA other;
                CREATE TABLE "Others" (LIKE "Things");
                ALTER TABLE "Others" ALTER "Word" TYPE text COLLATE "default", ALTER "Plain" TYPE text COLLATE ci;
                CREATE FUNCTION shelf(first integer) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION shelf(title text) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION crate(first bigint) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION crate(first integer) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION rack(first integer) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION rack(first integer, last integer) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION bay(first integer) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION other.bay(first integer) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION case_of(title text) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION case_of(title varchar) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION pick(title varchar) RETURNS SETOF "Things" LANGUAGE sql AS $$ SELECT * FROM "Things" $$;
                CREATE FUNCTION pick(title jsonb) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                CREATE FUNCTION label(title varchar) RETURNS TABLE ("Word" text) LANGUAGE sql AS $$ SELECT title::text $$;
                CREATE FUNCTION label(title jsonb) RETURNS SETOF "Others" LANGUAGE sql AS $$ SELECT * FROM "Others" $$;
                """);
            context.AddRange(Rows.Select(row => Fill(new Thing(), row)));
            context.AddRange(Rows.Select(row => Fill(new Owner { Home = new Home { City = "Bonn" } }, row)));
            context.AddRange(Rows.Select(row => Fill(new Split(), row)));
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync("INSERT INTO \"Others\" SELECT * FROM \"Things\"");
            context.ChangeTracker.Clear();

            foreach (var (name, expected, ids) in cases(context))
            {
                await using var transaction = await context.Database.BeginTransactionAsync();
                string answered;
                try { answered = Describe(await ids()); }
                catch (InvalidOperationException error) when (error.Message.Contains("'ci'", StringComparison.Ordinal)) { answered = Refused; }
                catch (Exception error) { answered = $"{error.GetType().Name}: {error.Message.Split('\n')[0]}"; }

                await transaction.RollbackAsync();
                if (answered != expected) problems.Add($"{name}: {answered}, expected {expected}");
            }
        }

        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
    }

    private static T Fill<T>(T entity, (int Id, string Tag, string Word, double Number) row) where T : Shelved
    {
        (entity.Id, entity.Tags, entity.Word, entity.Plain, entity.Score, entity.Number) = (row.Id, StringSet.From(row.Tag, "z"), row.Word, row.Word, Score, row.Number);
        return entity;
    }

    /// <summary>What every entity here holds. Not mapped itself, so each one has its own collations.</summary>
    public abstract class Shelved
    {
        public int Id { get; set; }

        public StringSet Tags { get; set; } = StringSet.Empty;

        public string Word { get; set; } = "";

        public string Plain { get; set; } = "";

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public double Number { get; set; }
    }

    /// <summary><c>Word</c> is collated.</summary>
    public sealed class Thing : Shelved;

    /// <summary><c>Plain</c> is collated. Only functions return it.</summary>
    public sealed class Other : Shelved;

    /// <summary>The row of a function that returns one column.</summary>
    public sealed class Label
    {
        public string Word { get; set; } = "";
    }

    public sealed class Owner : Shelved
    {
        /// <summary>An owned type in a table of its own.</summary>
        public Home Home { get; set; } = new();
    }

    public sealed class Home
    {
        public string City { get; set; } = "";
    }

    /// <summary>An entity over two tables.</summary>
    public sealed class Split : Shelved;

    private sealed class OverloadContext(string connectionString) : DbContext
    {
        public DbSet<Thing> Things => Set<Thing>();

        public DbSet<Owner> Owners => Set<Owner>();

        public DbSet<Split> Splits => Set<Split>();

        public IQueryable<Thing> Shelf(int first) => FromExpression(() => Shelf(first));

        public IQueryable<Other> Shelf(string title) => FromExpression(() => Shelf(title));

        public IQueryable<Thing> Crate(long first) => FromExpression(() => Crate(first));

        public IQueryable<Other> Crate(int first) => FromExpression(() => Crate(first));

        public IQueryable<Thing> Rack(int first) => FromExpression(() => Rack(first));

        public IQueryable<Other> Rack(int first, int last) => FromExpression(() => Rack(first, last));

        public IQueryable<Thing> Bay(int first) => FromExpression(() => Bay(first));

        public IQueryable<Other> OtherBay(int first) => FromExpression(() => OtherBay(first));

        public IQueryable<Thing> CaseOfText(string title) => FromExpression(() => CaseOfText(title));

        public IQueryable<Other> CaseOfVarchar(string title) => FromExpression(() => CaseOfVarchar(title));

        public IQueryable<Thing> PickVarchar(string title) => FromExpression(() => PickVarchar(title));

        public IQueryable<Other> PickJsonb(string title) => FromExpression(() => PickJsonb(title));

        public IQueryable<Label> LabelVarchar(string title) => FromExpression(() => LabelVarchar(title));

        public IQueryable<Other> LabelJsonb(string title) => FromExpression(() => LabelJsonb(title));

        /// <summary>The things an <c>ExecuteDelete</c> over a <c>Take</c> deletes, which renumbers.</summary>
        public Func<Task<List<int>>> Deleted(IQueryable<int> ids) => async () =>
        {
            await Things.OrderBy(t => t.Id).Take(9).Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync();
            return [.. Rows.Select(row => row.Id).Except(await Things.Select(t => t.Id).ToListAsync())];
        };

        /// <summary>The owners an <c>ExecuteDelete</c> deletes.</summary>
        public Func<Task<List<int>>> Without(IQueryable<Owner> owners) => async () =>
        {
            await owners.ExecuteDeleteAsync();
            return [.. Rows.Select(row => row.Id).Except(await Set<Owner>().Select(o => o.Id).ToListAsync())];
        };

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.Entity<Thing>().ToTable("Things").Property(t => t.Id).ValueGeneratedNever();
            modelBuilder.Entity<Thing>().Property(t => t.Word).UseCollation("ci");
            modelBuilder.Entity<Other>().ToView(null).Property(t => t.Plain).UseCollation("ci");
            modelBuilder.Entity<Label>().HasNoKey().ToView(null);
            modelBuilder.Entity<Owner>().Property(t => t.Id).ValueGeneratedNever();
            modelBuilder.Entity<Owner>().Property(t => t.Word).UseCollation("ci");
            modelBuilder.Entity<Owner>().OwnsOne(o => o.Home).ToTable("Homes");
            modelBuilder.Entity<Split>().Property(t => t.Id).ValueGeneratedNever();
            modelBuilder.Entity<Split>().Property(t => t.Word).UseCollation("ci");
            modelBuilder.Entity<Split>().ToTable("Splits").SplitToTable("SplitNumbers", table => table.Property(t => t.Number));

            Map(nameof(Shelf), "shelf", typeof(int));
            Map(nameof(Shelf), "shelf", typeof(string));
            Map(nameof(Crate), "crate", typeof(long));
            Map(nameof(Crate), "crate", typeof(int));
            Map(nameof(Rack), "rack", typeof(int));
            Map(nameof(Rack), "rack", typeof(int), typeof(int));
            Map(nameof(Bay), "bay", typeof(int));
            Map(nameof(OtherBay), "bay", typeof(int)).HasSchema("other");
            Map(nameof(CaseOfText), "case_of", typeof(string));
            Map(nameof(CaseOfVarchar), "case_of", typeof(string)).HasParameter("title").HasStoreType("character varying");
            Map(nameof(PickVarchar), "pick", typeof(string)).HasParameter("title").HasStoreType("character varying");
            Map(nameof(PickJsonb), "pick", typeof(string)).HasParameter("title").HasStoreType("jsonb");
            Map(nameof(LabelVarchar), "label", typeof(string)).HasParameter("title").HasStoreType("character varying");
            Map(nameof(LabelJsonb), "label", typeof(string)).HasParameter("title").HasStoreType("jsonb");

            Microsoft.EntityFrameworkCore.Metadata.Builders.DbFunctionBuilder Map(string method, string name, params Type[] parameters)
                => modelBuilder.HasDbFunction(typeof(OverloadContext).GetMethod(method, parameters)!).HasName(name);
        }
    }
}
