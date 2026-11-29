using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Internal;

// NpgsqlParameterBasedSqlProcessorFactory is Npgsql-internal (EF1001): replacing the service with
// the provider's own factory is the realistic way a third-party registration drops the guard.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A text value set <c>Union</c> computed on the server answers, groups, sorts and stores as the same
/// expression does in memory. Each test executes one composition and compares, by running the query and
/// never by inspecting its SQL.
/// </summary>
/// <remarks>
/// <para>
/// The data is the probe that found the gaps: concatenated, <c>{a,c} ∪ {a,b}</c> is <c>{a,c,a,b}</c>
/// and <c>{b,c} ∪ {a,b}</c> is <c>{b,c,a,b}</c>, where memory holds <c>{a,b,c}</c> for both. So a
/// union that is not sorted and deduplicated makes the two rows differ under <c>=</c>, <c>GROUP BY</c>,
/// <c>DISTINCT</c> and <c>ORDER BY</c>, and counts four elements.
/// </para>
/// <para>
/// Since 11.0.0 a string set sorts by code point, which PostgreSQL sorts by too
/// (<c>convert_to(x, 'UTF8')</c>), so the union is built canonical like every other family's (#479).
/// Until then it was left a concatenation: up to 9.0.0 every shape below translated and answered
/// wrongly, then the SQL guard refused them, and from 10.4.0 equality and <c>Count</c> were rewritten
/// so that order and repeats did not matter (#485) while the rest stayed refused.
/// </para>
/// </remarks>
[TestClass]
public sealed class UnionCanonicalityTests
{
    private const int First  = 12001;
    private const int Second = 12002;

    private static readonly StringSet Operand = StringSet.From("a", "b");
    private static readonly StringSet Target  = StringSet.From("a", "b", "c");

    private static readonly SemaphoreSlim SeedLock = new(1, 1);
    private static bool _seeded;

    /// <summary>Seeds the two rows once; every test only reads them (or fails to write them).</summary>
    private static async Task<IntegrationDbContext> Context()
    {
        ContainerLifecycle.RequireDatabase();

        await SeedLock.WaitAsync();
        try
        {
            if (!_seeded)
            {
                await using var write = new IntegrationDbContext();
                write.Reservations.AddRange(
                    new Reservation { Id = First,  Tags = StringSet.From("a", "c") },
                    new Reservation { Id = Second, Tags = StringSet.From("b", "c") });
                await write.SaveChangesAsync();
                _seeded = true;
            }
        }
        finally
        {
            SeedLock.Release();
        }

        return new IntegrationDbContext();
    }

    private static IQueryable<Reservation> Rows(IntegrationDbContext context)
        => context.Reservations.Where(r => r.Id == First || r.Id == Second);

    private static IQueryable<Reservation> FirstRow(IntegrationDbContext context)
        => context.Reservations.Where(r => r.Id == First);

    /// <summary>
    /// Both rows' unions as a column of a <c>UNION ALL</c> — a derived table EF cannot inline, so
    /// whatever composes on <c>U</c> reads a column rather than the <c>array_cat</c> itself.
    /// </summary>
    private static IQueryable<UnionRow> Concatenated(IntegrationDbContext context)
        => FirstRow(context).Select(r => new UnionRow { Id = r.Id, U = r.Tags.Union(Operand) })
                            .Concat(context.Reservations.Where(r => r.Id == Second)
                                           .Select(r => new UnionRow { Id = r.Id, U = r.Tags.Union(Operand) }));

    /// <summary>Member-initialized rather than positional: a constructor call is a client projection.</summary>
    private sealed class UnionRow
    {
        public int Id { get; init; }
        public StringSet U { get; init; } = StringSet.Empty;
    }

    [TestMethod]
    public void TheData_IsWhatTheTestsAssume()
    {
        Assert.AreEqual(Target, StringSet.From("a", "c").Union(Operand));
        Assert.AreEqual(Target, StringSet.From("b", "c").Union(Operand));
    }

    // -- Equality: the union is a canonical array, so = compares what memory compares --

    /// <summary>The first row's tags, and both rows' as loaded, for the expectations.</summary>
    private static async Task<List<Reservation>> Loaded(IntegrationDbContext context)
        => await Rows(context).AsNoTracking().OrderBy(r => r.Id).ToListAsync();

    [TestMethod]
    public async Task EqualityInAProjection_AnswersAsMemoryDoes()
    {
        await using var context = await Context();
        var first = (await Loaded(context))[0];

        // Was: SELECT array_cat(r."Tags", @x) = @target → false, where memory says true; then refused.
        Assert.AreEqual(first.Tags.Union(Operand) == Target, await FirstRow(context).Select(r => r.Tags.Union(Operand) == Target).SingleAsync());
        Assert.AreEqual(first.Tags.Union(Operand).Equals(Target),
                        (await FirstRow(context).Select(r => new { r.Id, Same = r.Tags.Union(Operand).Equals(Target) }).SingleAsync()).Same);
        Assert.IsTrue(first.Tags.Union(Operand) == Target, "the data makes the answer true");
    }

    [TestMethod]
    public async Task EqualityOnAProjectedUnion_AnswersAsMemoryDoes()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // Was: 0 rows, where memory finds 1; then refused.
        Assert.AreEqual(rows.Take(1).Count(r => r.Tags.Union(Operand) == Target),
                        await FirstRow(context).Select(r => new { r.Id, U = r.Tags.Union(Operand) }).Where(a => a.U == Target).CountAsync());

        // The same over a UNION ALL, which EF cannot inline: the predicate reads a column of the derived
        // table, so the rewrite has to follow the column to the array_cat that fills it.
        Assert.AreEqual(rows.Count(r => r.Tags.Union(Operand) != Target), await Concatenated(context).Where(a => a.U != Target).CountAsync());
        Assert.AreEqual(rows.Count(r => r.Tags.Union(Operand) == Target), await Concatenated(context).Where(a => a.U == Target).CountAsync());
    }

    [TestMethod]
    public async Task EqualityOnAConditionalOrCoalescedUnion_AnswersAsMemoryDoes()
    {
        await using var context = await Context();
        var first = (await Loaded(context))[0];

        // Was: CASE … = @target and COALESCE(…) = @target, 0 rows each; then refused.
        Assert.AreEqual((first.Id > 0 ? first.Tags.Union(Operand) : first.Tags) == Target ? 1 : 0,
                        await FirstRow(context).CountAsync(r => (r.Id > 0 ? r.Tags.Union(Operand) : r.Tags) == Target));
        Assert.AreEqual((first.OptionalTags ?? first.Tags.Union(Operand)) == Target ? 1 : 0,
                        await FirstRow(context).CountAsync(r => (r.OptionalTags ?? r.Tags.Union(Operand)) == Target));
    }

    [TestMethod]
    public async Task EqualityOnAUnionFromAScalarSubquery_AnswersAsMemoryDoes()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // The row's own union, read back through a correlated scalar subquery, which EF Core keeps a
        // subquery in the comparison. Was (10.4.0 before #505): (SELECT array_cat(…) … LIMIT 1) = @target, 0 rows; 10.3.0 refused it.
        Assert.AreEqual(rows.Count(r => r.Tags.Union(Operand) == Target),
                        await Rows(context).CountAsync(r => context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Union(Operand)).FirstOrDefault() == Target));
        Assert.AreEqual(rows.Count(r => r.Tags.Union(Operand) != Target),
                        await Rows(context).CountAsync(r => context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Union(Operand)).FirstOrDefault() != Target));
        Assert.AreEqual(rows.Count(r => (r.OptionalTags ?? r.Tags.Union(Operand)) == Target),
                        await Rows(context).CountAsync(r => (r.OptionalTags ?? context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Union(Operand)).FirstOrDefault()) == Target));

        // The other text operations take the same path: {a,c} + a, {a,c} ∩ {a,b,c}, {a,c} ∖ {z}.
        var repeated = StringSet.From("a", "b", "c");
        var absent   = StringSet.From("z");
        Assert.AreEqual(rows.Count(r => r.Tags.Add("a") == r.Tags),
                        await Rows(context).CountAsync(r => context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Add("a")).FirstOrDefault() == r.Tags));
        Assert.AreEqual(rows.Count(r => r.Tags.Intersect(repeated) == r.Tags),
                        await Rows(context).CountAsync(r => context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Intersect(repeated)).FirstOrDefault() == r.Tags));
        Assert.AreEqual(rows.Count(r => r.Tags.Except(absent) == r.Tags),
                        await Rows(context).CountAsync(r => context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Except(absent)).FirstOrDefault() == r.Tags));
    }

    [TestMethod]
    public async Task CountOverAUnionFromAScalarSubquery_CountsTheDistinctElements_AsMemoryDoes()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // EF Core moves a bare .Count into the subquery; behind a COALESCE it stays outside.
        // Was (10.4.0 before #505): cardinality(COALESCE((SELECT array_cat(…) …), …)) = 3 → 4 for {a,c,a,b}.
        Assert.AreEqual(rows.Count(r => (r.OptionalTags ?? r.Tags.Union(Operand)).Count == 3),
                        await Rows(context).CountAsync(r => (r.OptionalTags ?? context.Reservations.Where(o => o.Id == r.Id).Select(o => o.Tags.Union(Operand)).FirstOrDefault())!.Count == 3));
    }

    [TestMethod]
    public async Task EqualityOnARemovedUnion_AnswersAsMemoryDoes()
    {
        await using var context = await Context();
        var first = (await Loaded(context))[0];

        Assert.AreEqual(first.Tags.Union(Operand).Remove("z") == Target ? 1 : 0,
                        await FirstRow(context).CountAsync(r => r.Tags.Union(Operand).Remove("z") == Target));
    }

    // -- Refused until 11.0.0: each sees the order and the repeats of a concatenation --

    [TestMethod]
    public async Task MembershipAmongUnions_AnswersAsMemoryDoes()
    {
        await using var context = await Context();

        // Membership is equality against each candidate: the first row's union is among the second
        // row's in memory, and {a,c,a,b} was not among {b,c,a,b} on the server.
        Assert.AreEqual(StringSet.From("b", "c").Union(Operand), StringSet.From("a", "c").Union(Operand));
        Assert.AreEqual(1, await FirstRow(context).CountAsync(r => context.Reservations.Where(o => o.Id == Second)
                                                                          .Select(o => o.Tags.Union(Operand))
                                                                          .Contains(r.Tags.Union(Operand))));
    }

    [TestMethod]
    public async Task GroupingByAUnion_FormsTheGroupsMemoryForms()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // Concatenated: 2 groups, where memory forms 1 group of 2.
        var expected = rows.GroupBy(r => r.Tags.Union(Operand)).Select(g => g.Count()).Order().ToList();
        CollectionAssert.AreEqual(new[] { 2 }, expected);
        CollectionAssert.AreEqual(expected, (await Rows(context).GroupBy(r => r.Tags.Union(Operand)).Select(g => g.Count()).ToListAsync()).Order().ToList());
    }

    [TestMethod]
    public async Task DistinctOverAUnion_KeepsWhatMemoryKeeps()
    {
        await using var context = await Context();

        // Concatenated: 2, where memory counts 1.
        Assert.AreEqual(1, await Rows(context).Select(r => r.Tags.Union(Operand)).Distinct().CountAsync());
        CollectionAssert.AreEqual(new[] { Target }, await Rows(context).Select(r => r.Tags.Union(Operand)).Distinct().ToListAsync());
    }

    [TestMethod]
    public async Task OrderingByAUnion_SortsAsMemoryDoes()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // The two unions are equal, so the second key decides, descending to tell it from the default order.
        // Concatenated, {a,c,a,b} sorted before {b,c,a,b} and the first key decided.
        var expected = rows.OrderBy(r => string.Join("\0", r.Tags.Union(Operand).Values), StringComparer.Ordinal)
                           .ThenByDescending(r => r.Id).Select(r => r.Id).ToList();
        CollectionAssert.AreEqual(new[] { Second, First }, expected);
        CollectionAssert.AreEqual(
            expected,
            await Rows(context).OrderBy(r => r.Tags.Union(Operand)).ThenByDescending(r => r.Id).Select(r => r.Id).ToListAsync());
    }

    [TestMethod]
    public async Task ADeduplicatingSetOperationOverAUnion_KeepsOneRow()
    {
        await using var context = await Context();

        CollectionAssert.AreEqual(
            new[] { Target },
            await FirstRow(context).Select(r => r.Tags.Union(Operand))
                                   .Union(context.Reservations.Where(r => r.Id == Second).Select(r => r.Tags.Union(Operand)))
                                   .ToListAsync());
    }

    [TestMethod]
    public async Task CountOverAUnion_CountsTheDistinctElements_AsMemoryDoes()
    {
        await using var context = await Context();
        var rows = await Loaded(context);

        // Was: cardinality(COALESCE(…, array_cat(…))) = 3 → 0 rows; then refused. The distinct elements are
        // the set's (#485).
        Assert.AreEqual(rows.Take(1).Count(r => (r.OptionalTags ?? r.Tags.Union(Operand)).Count == 3),
                        await FirstRow(context).CountAsync(r => (r.OptionalTags ?? r.Tags.Union(Operand)).Count == 3));
        Assert.AreEqual(rows[0].Tags.Union(Operand).Count, await FirstRow(context).Select(r => r.Tags.Union(Operand).Count).SingleAsync());
        Assert.AreEqual(rows[0].Tags.Union(Operand).Remove("c").Count,
                        await FirstRow(context).Select(r => r.Tags.Union(Operand).Remove("c").Count).SingleAsync());

        // Through a column of a derived table, which the rewrite follows to the array_cat that fills it.
        Assert.AreEqual(rows.Count(r => r.Tags.Union(Operand).Count == 3), await Concatenated(context).CountAsync(a => a.U.Count == 3));
    }

    [TestMethod]
    public async Task ExecuteUpdateToAUnion_StoresTheCanonicalArray()
    {
        // A row of its own, so that a regression corrupts nothing the other tests read.
        const int updated = 12003;
        await using (var write = await Context())
        {
            write.Reservations.Add(new Reservation { Id = updated, Tags = StringSet.From("a", "c") });
            await write.SaveChangesAsync();
        }

        // Concatenated, the row stored {a,c,a,b}, after which server-side equality and Count on it were
        // wrong; so this was refused until 11.0.0.
        await using (var context = new IntegrationDbContext())
        {
            Assert.AreEqual(1, await context.Reservations.Where(r => r.Id == updated)
                                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Tags, r => r.Tags.Union(Operand))));
        }

        // = sees order and repeats, so it holds only for the array memory builds.
        await using var read = new IntegrationDbContext();
        Assert.AreEqual(1, await read.Reservations.CountAsync(r => r.Id == updated && r.Tags == Target && r.Tags.Count == 3));
        Assert.AreEqual(Target, (await read.Reservations.AsNoTracking().SingleAsync(r => r.Id == updated)).Tags);
    }

    // -- Still translated, and agreeing with memory --

    [TestMethod]
    public async Task OrderAndMultiplicityInsensitiveOperators_ComposeOnAUnion()
    {
        await using var context = await Context();
        var probe = StringSet.From("a", "b", "c", "d");

        // Each answer is checked against the same expression evaluated in memory over both rows.
        var rows = await Rows(context).Select(r => r.Tags).ToListAsync();
        int Expected(Func<StringSet, bool> predicate) => rows.Count(predicate);

        Assert.AreEqual(Expected(t => t.Union(Operand).Contains("c")), await Rows(context).CountAsync(r => r.Tags.Union(Operand).Contains("c")));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsSubsetOf(Target)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsSubsetOf(Target)));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsSupersetOf(Target)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsSupersetOf(Target)));
        Assert.AreEqual(Expected(t => t.Union(Operand).Overlaps(Target)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).Overlaps(Target)));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsProperSubsetOf(probe)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsProperSubsetOf(probe)));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsProperSubsetOf(Target)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsProperSubsetOf(Target)));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsProperSupersetOf(Operand)), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsProperSupersetOf(Operand)));
        Assert.AreEqual(Expected(t => Target.IsSubsetOf(t.Union(Operand))), await Rows(context).CountAsync(r => Target.IsSubsetOf(r.Tags.Union(Operand))));
        Assert.AreEqual(Expected(t => t.Union(Operand).Remove("c").IsSupersetOf(Operand)),
                        await Rows(context).CountAsync(r => r.Tags.Union(Operand).Remove("c").IsSupersetOf(Operand)));
        Assert.AreEqual(Expected(t => t.Union(Operand).IsEmpty), await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsEmpty));

        // Set equality spelled as mutual containment — the remedy the equality refusal names.
        Assert.AreEqual(2, await Rows(context).CountAsync(r => r.Tags.Union(Operand).IsSubsetOf(Target) && r.Tags.Union(Operand).IsSupersetOf(Target)));
        Assert.AreEqual(2, Expected(t => t.Union(Operand) == Target));
    }

    [TestMethod]
    public async Task AProjectedUnion_IsMaterializedCanonical()
    {
        await using var context = await Context();

        // Reading through the set's From canonicalizes, so the concatenation never reaches the caller.
        var bare = await FirstRow(context).Select(r => r.Tags.Union(Operand)).SingleAsync();
        Assert.AreEqual(Target, bare);
        Assert.AreEqual(3, bare.Count);

        var anonymous = await FirstRow(context).Select(r => new { r.Id, U = r.Tags.Union(Operand) }).SingleAsync();
        Assert.AreEqual(Target, anonymous.U);

        var dto = await FirstRow(context).Select(r => new UnionDto(r.Id, r.Tags.Union(Operand).Remove("z"))).SingleAsync();
        Assert.AreEqual(Target, dto.Union);

        var conditional = await FirstRow(context).Select(r => r.Id > 0 ? r.Tags.Union(Operand) : r.Tags).SingleAsync();
        Assert.AreEqual(Target, conditional);

        // A derived table's column, read by the outer SELECT — and its insensitive compositions.
        var throughDerivedTable = await Concatenated(context).OrderBy(a => a.Id).Select(a => a.U).ToListAsync();
        CollectionAssert.AreEqual(new[] { Target, Target }, throughDerivedTable);
        Assert.AreEqual(2, await Concatenated(context).CountAsync(a => a.U.IsSupersetOf(Target) && !a.U.IsEmpty));

        // A nested collection: its columns are part of the outermost projection too.
        var nested = await FirstRow(context)
                          .Select(r => new
                           {
                               r.Id,
                               Unions = context.Reservations.Where(o => o.Id == First || o.Id == Second)
                                               .OrderBy(o => o.Id)
                                               .Select(o => o.Tags.Union(Operand))
                                               .ToList()
                           })
                          .SingleAsync();
        CollectionAssert.AreEqual(new[] { Target, Target }, nested.Unions);

        // UNION ALL keeps rows rather than comparing them.
        var concatenated = await FirstRow(context).Select(r => r.Tags.Union(Operand))
                                                  .Concat(context.Reservations.Where(r => r.Id == Second).Select(r => r.Tags.Union(Operand)))
                                                  .ToListAsync();
        CollectionAssert.AreEqual(new[] { Target, Target }, concatenated);

        // Count in a projection counts the distinct elements on the server (#485).
        Assert.AreEqual(3, await FirstRow(context).Select(r => r.Tags.Union(Operand).Count).SingleAsync());
        Assert.AreEqual(3, await FirstRow(context).Select(r => (r.OptionalTags ?? r.Tags.Union(Operand)).Count).SingleAsync());
    }

    // -- Fail-closed: the guard replaced away --

    /// <summary>
    /// A later <c>ReplaceService</c> of the processor factory drops the decorator the guard runs from.
    /// Before the final 9.0.0 review a <c>Union</c> then ran as a bare concatenation and answered as in
    /// 8.x — here, no rows where memory finds both. Every server-side <c>Union</c> now fails instead,
    /// harmless compositions included: only the guard builds the translator's placeholder.
    /// </summary>
    [TestMethod]
    public async Task WithTheProcessorFactoryReplaced_AUnionFailsInsteadOfAnsweringWrongly()
    {
        await (await Context()).DisposeAsync();
        await using var context = new ReplacedProcessorContext();
        Assert.IsInstanceOfType<PlainProcessorFactory>(context.GetService<IRelationalParameterBasedSqlProcessorFactory>());

        var inMemory = new[] { StringSet.From("a", "c"), StringSet.From("b", "c") }.Count(tags => tags.Union(Operand) == Target);
        Assert.AreEqual(2, inMemory);

        foreach (var query in new Func<Task>[]
                 {
                     () => context.Reservations.Where(r => (r.Id == First || r.Id == Second) && r.Tags.Union(Operand) == Target)
                                  .Select(r => r.Id).ToListAsync(),
                     () => context.Reservations.Where(r => r.Id == First && r.Tags.Union(Operand).Contains("a"))
                                  .Select(r => r.Id).ToListAsync()
                 })
        {
            var refusal = await Assert.ThrowsExactlyAsync<PostgresException>(query);
            Assert.AreEqual(PostgresErrorCodes.UndefinedFunction, refusal.SqlState);
            StringAssert.Contains(refusal.MessageText, "valueranges_canonical_union_without_sql_guard");
        }
    }

    private sealed record UnionDto(int Id, StringSet Union);

    /// <summary>The integration model's configuration, with the parameter-based processor factory replaced.</summary>
    private sealed class ReplacedProcessorContext : DbContext
    {
        public DbSet<Reservation> Reservations => Set<Reservation>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                                  ContainerLifecycle.ConnectionString!,
                                  npgsql => npgsql.UseValueRangesNodaTime()
                                                  .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()))
                             .ReplaceService<IRelationalParameterBasedSqlProcessorFactory, PlainProcessorFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Reservation>().Property(r => r.Id).ValueGeneratedNever();
    }

    /// <summary>What a library replacing the service registers: the provider's own processor, no guard.</summary>
    private sealed class PlainProcessorFactory(RelationalParameterBasedSqlProcessorDependencies dependencies)
        : IRelationalParameterBasedSqlProcessorFactory
    {
        public RelationalParameterBasedSqlProcessor Create(RelationalParameterBasedSqlProcessorParameters parameters)
            => new NpgsqlParameterBasedSqlProcessorFactory(dependencies).Create(parameters);
    }
}
