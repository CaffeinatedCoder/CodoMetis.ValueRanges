using System.Collections.Concurrent;
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// <c>CodoMetis.EFCore.SchemaKit.PostgreSQL</c> over the columns this package maps: a <see cref="DateRange"/>,
/// a range set of them (<c>datemultirange</c>) and a <see cref="TimeRange"/> (the custom <c>timerange</c>),
/// under its exclusion constraints and GiST indexes (#333). Neither package references the other; the
/// reference is test-only and names one preview exactly.
/// </summary>
/// <remarks>
/// <para>
/// SchemaKit is the EF Core 11 successor of <c>EFCore.ComplexIndexes</c>, which stays on EF Core 10 and
/// holds the same columns on <c>release/10.x</c>. It owns the model differ and the migrations SQL
/// generator in the CodoMetis family (AGENTS.md), so this is the one place the two meet in this
/// repository. SchemaKit's own cross-tests hold the migration path; these hold the columns on a live
/// server.
/// </para>
/// <para>
/// A range of this package is not one of the types SchemaKit's typed <c>Overlaps</c> knows, so the
/// element is declared with <c>WithUncheckedOperator(x => x.Period, "&amp;&amp;")</c>, which the database
/// checks when the constraint is created. #540 gives it a typed form in a package of its own. As the
/// only element (<c>pg.WithUncheckedOperator(…)</c>, SchemaKit 11.0.0-preview.3) it excludes an overlap
/// whatever the other columns hold.
/// </para>
/// <para>
/// Each test creates its schema with <c>EnsureCreated</c> in a database of its own, with
/// <c>UseSchemaKit()</c> inside <c>UseNpgsql</c>. Without it a declaration is refused when the model is
/// built (<see cref="ADeclaration_IsRefused_WithoutUseSchemaKit"/>), where ComplexIndexes created the
/// table without the constraint. Temporal keys are Npgsql 11's own on this line
/// (<c>NativeTemporalKeyTests</c>). Exclusion constraints run on PostgreSQL 16 and 18, each a container
/// of its own, started on first use.
/// </para>
/// </remarks>
[TestClass]
public class SchemaKitCrossTests
{
    private const string Postgres16 = "postgres:16-alpine";
    private const string Postgres18 = "postgres:18-alpine";

    private static readonly ConcurrentDictionary<string, Lazy<Task<PostgreSqlContainer>>> Servers = new();

    // The row every attempt is measured against, its adjacent neighbour in every column (accepted:
    // adjacent is not overlapping), and the same values for another room (accepted: another key).
    private static readonly Slot First = new()
    {
        Id     = 1,
        RoomId = 1,
        Period = DateRange.CreateFinite(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 10)),
        Days   = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 5))]),
        Hours  = TimeRange.CreateFinite(new TimeOnly(9, 0), new TimeOnly(10, 0)),
    };

    private static readonly Slot Adjacent = new()
    {
        Id     = 2,
        RoomId = 1,
        Period = DateRange.CreateFinite(new DateOnly(2024, 1, 11), new DateOnly(2024, 1, 20)),
        Days   = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2024, 2, 6), new DateOnly(2024, 2, 10))]),
        Hours  = TimeRange.CreateFinite(new TimeOnly(10, 0), new TimeOnly(11, 0)),
    };

    private static readonly Slot OtherRoom = First with { Id = 3, RoomId = 2 };

    /// <summary>Copies, so that parallel tests never track the same instance.</summary>
    private static Slot[] Rows() => [First with { }, Adjacent with { }, OtherRoom with { }];

    /// <summary>A row for room 1 that overlaps <see cref="First"/> in the named column only.</summary>
    private static Slot OverlappingIn(string column)
    {
        var far = new Slot
        {
            Id     = 10,
            RoomId = 1,
            Period = DateRange.CreateFinite(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 10)),
            Days   = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2025, 2, 1), new DateOnly(2025, 2, 5))]),
            Hours  = TimeRange.CreateFinite(new TimeOnly(15, 0), new TimeOnly(16, 0)),
        };

        return column switch
               {
                   nameof(Slot.Period) => far with { Period = DateRange.CreateFinite(new DateOnly(2024, 1, 10), new DateOnly(2024, 1, 11)) },
                   nameof(Slot.Days) => far with
                   {
                       Days = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2024, 2, 5), new DateOnly(2024, 2, 6))])
                   },
                   nameof(Slot.Hours) => far with { Hours = TimeRange.CreateFinite(new TimeOnly(9, 30), new TimeOnly(10, 30)) },
                   _                  => throw new ArgumentOutOfRangeException(nameof(column), column, null)
               };
    }

    private static readonly string[] Columns = [nameof(Slot.Period), nameof(Slot.Days), nameof(Slot.Hours)];

    [ClassCleanup]
    public static async Task StopServers()
    {
        foreach (var server in Servers.Values.Where(server => server.IsValueCreated))
        {
            try { await (await server.Value).DisposeAsync(); }
            catch { /* a server that never started has nothing to stop */ }
        }
    }

    [TestMethod]
    [DataRow(Postgres16)]
    [DataRow(Postgres18)]
    public async Task ExclusionConstraint_AcceptsAdjacentAndOtherKeys_AndRejectsAnOverlapInEachColumn(string image)
    {
        var connectionString = await FreshDatabase(image);

        await using (var context = new ExclusionContext(connectionString))
        {
            var script = context.Database.GenerateCreateScript();
            foreach (var column in Columns)
                StringAssert.Contains(script, $"EXCLUDE USING gist (\"RoomId\" WITH =, \"{column}\" WITH &&)",
                                      $"The create script renders no exclusion constraint over {column}:{Environment.NewLine}{script}");
        }

        await RejectsOverlapsColumnByColumn(() => new ExclusionContext(connectionString), ExclusionContext.Name, Rows(), room: 1);
    }

    [TestMethod]
    [DataRow(Postgres16)]
    [DataRow(Postgres18)]
    public async Task ExclusionConstraint_OverTheRangeAlone_RejectsAnOverlapInAnotherRoomToo(string image)
    {
        var connectionString = await FreshDatabase(image);

        await using (var context = new RangeOnlyExclusionContext(connectionString))
        {
            var script = context.Database.GenerateCreateScript();
            foreach (var column in Columns)
                StringAssert.Contains(script, $"EXCLUDE USING gist (\"{column}\" WITH &&)",
                                      $"The create script renders no exclusion constraint over {column} alone:{Environment.NewLine}{script}");
        }

        // No scalar element: the adjacent row is still saved, and an overlap is rejected in room 2 as in room 1.
        await RejectsOverlapsColumnByColumn(() => new RangeOnlyExclusionContext(connectionString), RangeOnlyExclusionContext.Name,
                                            [First with { }, Adjacent with { }], room: 2);
    }

    [TestMethod]
    public void ADeclaration_IsRefused_WithoutUseSchemaKit()
    {
        // No server is reached: the model is refused while it is built.
        using var context = new UnwiredExclusionContext("Host=localhost;Database=valueranges_tests");

        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => _ = context.Model);
        StringAssert.Contains(refusal.Message, "UseSchemaKit()");
    }

    [TestMethod]
    public async Task GistIndex_ServesEveryRangeOperator_AndAnOverlapsQueryRuns()
    {
        var connectionString = await FreshDatabase(Postgres18);

        await using (var context = new IndexContext(connectionString))
        {
            await context.Database.EnsureCreatedAsync();
            context.Slots.AddRange(Rows());
            await context.SaveChangesAsync();
        }

        var operands = new Dictionary<string, string>
        {
            [nameof(Slot.Period)] = "'[2024-01-03,2024-01-04)'::daterange",
            [nameof(Slot.Days)]   = "'{[2024-02-03,2024-02-04)}'::datemultirange",
            [nameof(Slot.Hours)]  = "'[09:30,09:45)'::timerange",
        };

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using (var noSeqScan = new NpgsqlCommand("SET enable_seqscan = off", connection))
                await noSeqScan.ExecuteNonQueryAsync();

            var unserved = new List<string>();
            foreach (var (column, operand) in operands)
            {
                var index = await IndexOn(connection, column);
                StringAssert.Contains(index.Definition, $"USING gist (\"{column}\")");

                foreach (var op in new[] { "&&", "@>", "<@", "<<", ">>", "&<", "&>", "-|-" })
                {
                    await using var explain = new NpgsqlCommand($"EXPLAIN SELECT \"Id\" FROM \"Slots\" WHERE \"{column}\" {op} {operand}", connection);
                    var plan = string.Join(Environment.NewLine, await ReadAll(explain));
                    if (!plan.Contains(index.Name, StringComparison.Ordinal)) unserved.Add($"{column} {op}: {plan}");
                }
            }

            Assert.AreEqual(0, unserved.Count, "The GiST index does not serve: " + string.Join(Environment.NewLine, unserved));
        }

        await using var read = new IndexContext(connectionString);
        var probe = DateRange.CreateFinite(new DateOnly(2024, 1, 10), new DateOnly(2024, 1, 11));
        var query = read.Slots.Where(slot => slot.Period.Overlaps(probe)).OrderBy(slot => slot.Id).Select(slot => slot.Id);

        StringAssert.Contains(query.ToQueryString(), "\"Period\" && @");
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, await query.ToListAsync());
    }

    /// <summary>
    /// Saves <paramref name="rows"/>, then offers a row for <paramref name="room"/> that overlaps the first
    /// row in one column, once per column: each is rejected by that column's constraint, and the rows stay.
    /// </summary>
    private static async Task RejectsOverlapsColumnByColumn(Func<CrossContext> create, Func<string, string> constraintName, Slot[] rows, int room)
    {
        await using (var setup = create())
        {
            await setup.Database.EnsureCreatedAsync();
            setup.Slots.AddRange(rows);
            await setup.SaveChangesAsync();
        }

        foreach (var column in Columns)
        {
            await using var rejected = create();
            rejected.Slots.Add(OverlappingIn(column) with { RoomId = room });

            var error    = await Assert.ThrowsExactlyAsync<DbUpdateException>(() => rejected.SaveChangesAsync(), $"An overlap in {column} was saved.");
            var postgres = error.InnerException as PostgresException;
            Assert.IsNotNull(postgres, $"Expected a PostgresException inside, got: {error.InnerException}");
            Assert.AreEqual(PostgresErrorCodes.ExclusionViolation, postgres.SqlState, column);
            Assert.AreEqual(constraintName(column), postgres.ConstraintName, column);
        }

        await using var read = create();
        CollectionAssert.AreEqual(rows.Select(row => row.Id).ToArray(), await read.Slots.OrderBy(slot => slot.Id).Select(slot => slot.Id).ToListAsync());
    }

    private static async Task<string> FreshDatabase(string image)
    {
        // Docker is the precondition every integration test shares: without it this skips (or, in CI,
        // fails) exactly like the rest of the suite.
        ContainerLifecycle.RequireServer();

        var server = await Servers.GetOrAdd(image, key => new Lazy<Task<PostgreSqlContainer>>(async () =>
        {
            var container = new PostgreSqlBuilder(key).Build();
            await container.StartAsync();
            return container;
        })).Value;

        return new NpgsqlConnectionStringBuilder(server.GetConnectionString())
        {
            Database = $"schemakit_{Guid.NewGuid():N}"
        }.ConnectionString;
    }

    private static async Task<(string Name, string Definition)> IndexOn(NpgsqlConnection connection, string column)
    {
        await using var command = new NpgsqlCommand(
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'Slots' AND indexdef LIKE '%USING gist%' AND indexdef LIKE $1",
            connection)
        {
            Parameters = { new NpgsqlParameter { Value = $"%\"{column}\"%" } }
        };
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync(), $"There is no GiST index over {column}.");
        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task<List<string>> ReadAll(NpgsqlCommand command)
    {
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return lines;
    }

    private sealed record Slot
    {
        public int Id { get; set; }

        public int RoomId { get; set; }

        public DateRange Period { get; set; } = DateRange.Empty;

        public DateRangeSet Days { get; set; } = DateRangeSet.Empty;

        public TimeRange Hours { get; set; } = TimeRange.Empty;
    }

    /// <summary>One table of <see cref="Slot"/>s; each subclass declares its own constraints, so EF caches one model per subclass.</summary>
    private abstract class CrossContext(string connectionString, bool wired = true) : DbContext
    {
        public DbSet<Slot> Slots => Set<Slot>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());

                // Inside UseNpgsql: SchemaKit's differ and SQL generator, which read its declarations.
                if (wired) npgsql.UseSchemaKit();
            });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.Entity<Slot>(slot =>
            {
                slot.Property(s => s.Id).ValueGeneratedNever();
                Configure(slot);
            });
        }

        protected abstract void Configure(EntityTypeBuilder<Slot> slot);
    }

    private sealed class ExclusionContext(string connectionString) : CrossContext(connectionString)
    {
        public static string Name(string column) => $"ex_slots_room_{column.ToLowerInvariant()}";

        // The recipe docs/efcore.md shows, over each of the three columns.
        protected override void Configure(EntityTypeBuilder<Slot> slot)
            => slot.DeclarePostgres(pg =>
            [
                pg.Exclusion(pg.Equal(s => s.RoomId).WithUncheckedOperator(s => s.Period, "&&"), name: Name(nameof(Slot.Period))),
                pg.Exclusion(pg.Equal(s => s.RoomId).WithUncheckedOperator(s => s.Days, "&&"), name: Name(nameof(Slot.Days))),
                pg.Exclusion(pg.Equal(s => s.RoomId).WithUncheckedOperator(s => s.Hours, "&&"), name: Name(nameof(Slot.Hours)))
            ]);
    }

    private sealed class RangeOnlyExclusionContext(string connectionString) : CrossContext(connectionString)
    {
        public static string Name(string column) => $"ex_slots_{column.ToLowerInvariant()}";

        // The starting form: the range element is the only one, so no room is compared.
        protected override void Configure(EntityTypeBuilder<Slot> slot)
            => slot.DeclarePostgres(pg =>
            [
                pg.Exclusion(pg.WithUncheckedOperator(s => s.Period, "&&"), name: Name(nameof(Slot.Period))),
                pg.Exclusion(pg.WithUncheckedOperator(s => s.Days, "&&"), name: Name(nameof(Slot.Days))),
                pg.Exclusion(pg.WithUncheckedOperator(s => s.Hours, "&&"), name: Name(nameof(Slot.Hours)))
            ]);
    }

    private sealed class UnwiredExclusionContext(string connectionString) : CrossContext(connectionString, wired: false)
    {
        protected override void Configure(EntityTypeBuilder<Slot> slot)
            => slot.DeclarePostgres(pg =>
                [pg.Exclusion(pg.Equal(s => s.RoomId).WithUncheckedOperator(s => s.Period, "&&"), name: "ex_slots_unwired")]);
    }

    private sealed class IndexContext(string connectionString) : CrossContext(connectionString)
    {
        // The doc's own recipe (Npgsql's HasMethod) on Period, SchemaKit's Gist on the other two.
        protected override void Configure(EntityTypeBuilder<Slot> slot)
        {
            slot.HasIndex(s => s.Period).HasMethod("gist");
            slot.DeclarePostgres(pg =>
            [
                pg.Gist([pg.Key(s => s.Days)], name: "ix_slots_days"),
                pg.Gist([pg.Key(s => s.Hours)], name: "ix_slots_hours")
            ]);
        }
    }
}
