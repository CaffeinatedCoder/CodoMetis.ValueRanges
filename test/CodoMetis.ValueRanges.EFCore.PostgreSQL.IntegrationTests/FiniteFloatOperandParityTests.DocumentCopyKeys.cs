using System.Globalization;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

// The reach test of a part two keys deep names the parent's keys in SQL (#1002). A JSON name that needs quoting must
// read there as it reads in Npgsql's own path, under every standard_conforming_strings: with the setting off, a key
// quoted with backslashes inside a plain string literal made every statement that writes below it fail, the finite
// marker included, where EF Core's statement runs. The JSON paths a whole copy is tested by name the parent too, and
// with the setting off a key holding a backslash or a double quote made every whole copy of the document fail with
// 42601.
//
// EF Core 10.0.0 writes a renamed complex property under its JSON name but reads it, and writes a path to it, under its
// CLR name (dotnet/efcore#37009): there the part setter's path names the plain CLR name, which a row EF Core wrote does
// not hold, so nothing reaches the row, and a whole copy is tested under the CLR name, which holds no bad value. The
// cells are asked at the floor too, with those answers asserted by the EF Core version, as the renamed sweep does.
public sealed partial class FiniteFloatOperandParityTests
{
    /// <summary>
    /// A part two keys deep under a parent renamed in JSON to a name holding a double quote, a single quote, a
    /// backslash, a comma or a brace, under <c>standard_conforming_strings</c> on and off (a database each): the
    /// finite marker lands and the row loads, a <c>NaN</c> or a date range past the last day that reaches the row is
    /// refused, and where the target lacks the parent the statement runs and the row loads (a parent that is a JSON null
    /// leaves a row that does not load whatever is written, so it is not asked). A backslash with the setting off is
    /// read as an escape in EF Core's own path too, where the source's part is then missing and the statement fails
    /// with 23502 (measured with the marker on <c>origin/main</c> as well), so there the statement with the bad value
    /// must answer as it does with the marker. A whole copy of the document, under both settings, copies the marker
    /// and refuses the bad value under every parent. On EF Core 10.0.0 no part reaches the row and no whole copy is
    /// refused, since the parent's JSON name is never read there.
    /// </summary>
    [TestMethod]
    public async Task ExecuteUpdate_ThatCopiesAPartBelowAQuotedParent_IsRefusedExactlyWhereTheWriteReachesTheRow()
    {
        var cells   = new List<string>();
        var answers = new List<string>();
        var (asked, owed, notAsked) = (0, 0, 0);
        var readsJson = RenamedComplexProperties.EfCoreReadsTheJsonName;

        foreach (var conforming in new[] { true, false })
        {
            var connectionString = await KeyDatabase(conforming);
            await using var context = new KeyContext(connectionString);
            var third = context.Rows.Join(context.Rows, r => r.Id % 3 + 1, o => o.Id, (r, o) => new KeyPair { R = r, O = o }).Where(x => x.R.Id == 3);

            var parents = new (string Json, Func<Task<int>> Update)[]
            {
                (KeyNames.DoubleQuote, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.DoubleQuote.Deep, x => x.O.Doc.DoubleQuote.Deep))),
                (KeyNames.SingleQuote, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.SingleQuote.Deep, x => x.O.Doc.SingleQuote.Deep))),
                (KeyNames.Backslash, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Backslash.Deep, x => x.O.Doc.Backslash.Deep))),
                (KeyNames.Comma, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Comma.Deep, x => x.O.Doc.Comma.Deep))),
                (KeyNames.Brace, () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Brace.Deep, x => x.O.Doc.Brace.Deep)))
            };
            var bads = new (string Leaf, string Marker, string Bad)[]
            {
                ("Range", "[0,424242.5]", "[0,NaN]"),
                ("Day", "[2031-07-17,2031-07-20)", "[2026-01-01,10000-01-01)")
            };
            var states = new (string Name, string Sql)[]
            {
                ("none", ""),
                ("row 3 without the parent", "UPDATE \"KeyRows\" SET \"Doc\" = \"Doc\" - {0} WHERE \"Id\" = 3"),
                ("row 3's parent a JSON null", "UPDATE \"KeyRows\" SET \"Doc\" = jsonb_set(\"Doc\", ARRAY[{0}], 'null') WHERE \"Id\" = 3")
            };

            foreach (var parent in parents)
            foreach (var bad in bads)
            foreach (var state in states)
            {
                var name = $"standard_conforming_strings {(conforming ? "on" : "off")}; {parent.Json}.Deep.{bad.Leaf}; {state.Name}";
                // EF Core's own path reads a backslash as an escape with the setting off.
                var escaped = readsJson && !conforming && parent.Json.Contains('\\', StringComparison.Ordinal);

                await Prepare(bad.Marker);
                var reference = await Outcome(parent.Update);
                var reached   = reference == "ran" && await Holds(bad.Marker);
                var loads     = await Loads();
                if (!readsJson)
                {
                    // EF Core 10.0.0 writes at the CLR name, which row 3 does not hold: nothing reaches the row.
                    if (reached)
                        cells.Add($"{name}: on EF Core {RenamedComplexProperties.EfCoreVersion} the marker reached the row, written at the parent's CLR name");
                }
                else if (!escaped)
                {
                    // A JSON null parent is a row that no longer loads, whatever the statement writes: not asked.
                    var landed = state.Name == "none";
                    if (reference != "ran" || reached != landed || (!loads && state.Name != "row 3's parent a JSON null"))
                        cells.Add($"{name}: the marker {reference}, {(reached ? "" : "not ")}reached, the row {(loads ? "loads" : "does not load")}; expected it to run, {(landed ? "" : "not ")}reach, and load");
                }

                if (reference == "ran" && !loads)
                {
                    notAsked++;
                    continue;
                }

                var breaks = false;
                if (reached)
                {
                    await context.Database.ExecuteSqlRawAsync("UPDATE \"KeyRows\" SET \"Doc\" = replace(\"Doc\"::text, {0}, {1})::jsonb WHERE \"Id\" = 3", bad.Marker, bad.Bad);
                    breaks = !await Loads();
                }

                await Prepare(bad.Bad);
                var actual = await Outcome(parent.Update);
                asked++;
                var expected = reference != "ran" ? reference : breaks ? "refused" : "ran";
                if (breaks) owed++;
                if (actual != expected)
                    cells.Add($"{name}: {actual}, where {(expected == "refused" ? "the row would not load" : expected == "ran" ? "the row loads" : $"the marker answers {reference}")}");
                if (actual == "ran" && !await Loads())
                    cells.Add($"{name}: ran, and row 3 no longer loads");
                if (escaped && state.Name == "none")
                    answers.Add($"{name}: the marker {reference} ({(reached ? "" : "not ")}reached), the bad value {actual}");

                async Task Prepare(string text)
                {
                    await Restore();
                    await context.Database.ExecuteSqlRawAsync(
                        "UPDATE \"KeyRows\" SET \"Doc\" = jsonb_set(\"Doc\", {0}, to_jsonb(CAST({1} AS text))) WHERE \"Id\" = 1",
                        new[] { parent.Json, "Deep", bad.Leaf }, text);
                    if (state.Sql.Length > 0) await context.Database.ExecuteSqlRawAsync(state.Sql, parent.Json);
                }
            }

            // A whole copy is tested by JSON paths that name the parent: the finite marker is copied, the bad value refused.
            foreach (var parent in parents)
            foreach (var bad in bads)
            {
                var name = $"standard_conforming_strings {(conforming ? "on" : "off")}; Doc = other.Doc; {parent.Json}.Deep.{bad.Leaf}";
                Func<Task<int>> whole = () => third.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc, x => x.O.Doc));

                await Restore();
                await Poison(parent.Json, bad.Leaf, bad.Marker);
                var reference = await Outcome(whole);
                if (reference != "ran" || !await Holds(bad.Marker) || !await Loads())
                {
                    cells.Add($"{name}: the marker {reference}; expected it to be copied and the row to load");
                    continue;
                }

                // The bad value in the marker's place: the refusal is owed where the row then no longer loads, which is
                // under every parent where EF Core reads the JSON name, and under none on EF Core 10.0.0.
                await context.Database.ExecuteSqlRawAsync("UPDATE \"KeyRows\" SET \"Doc\" = replace(\"Doc\"::text, {0}, {1})::jsonb WHERE \"Id\" = 3", bad.Marker, bad.Bad);
                var breaks = !await Loads();
                if (breaks != readsJson)
                    cells.Add($"{name}: on EF Core {RenamedComplexProperties.EfCoreVersion} the copied bad value {(breaks ? "breaks" : "does not break")} the row");

                await Restore();
                await Poison(parent.Json, bad.Leaf, bad.Bad);
                var actual = await Outcome(whole);
                asked++;
                if (breaks) owed++;
                if (actual != (breaks ? "refused" : "ran")) cells.Add($"{name}: {actual}, where the row {(breaks ? "would not load" : "loads")}");
            }

            Task Poison(string json, string leaf, string text)
                => context.Database.ExecuteSqlRawAsync(
                    "UPDATE \"KeyRows\" SET \"Doc\" = jsonb_set(\"Doc\", {0}, to_jsonb(CAST({1} AS text))) WHERE \"Id\" = 1",
                    new[] { json, "Deep", leaf }, text);

            async Task Restore()
            {
                await using var seed = new KeyContext(connectionString);
                await seed.Rows.ExecuteDeleteAsync();
                for (var id = 1; id <= 3; id++) seed.Rows.Add(KeySource(id));
                await seed.SaveChangesAsync();
            }

            async Task<bool> Loads()
            {
                try
                {
                    await using var read = new KeyContext(connectionString);
                    await read.Rows.AsNoTracking().SingleAsync(r => r.Id == 3);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            Task<bool> Holds(string text)
                => context.Database.SqlQueryRaw<bool>("SELECT strpos(\"Doc\"::text, {0}) > 0 AS \"Value\" FROM \"KeyRows\" WHERE \"Id\" = 3", text).SingleAsync();
        }

        Console.WriteLine(string.Join(Environment.NewLine, [$"Quoted parents: {asked} cells, {owed} owed a refusal, {notAsked} not asked", .. answers]));
        Assert.IsTrue((readsJson ? owed > 0 : owed == 0) && asked - owed > 0, $"the sweep asked {asked} cells, {owed} of them owed a refusal, on EF Core {RenamedComplexProperties.EfCoreVersion}");
        Assert.AreEqual(0, cells.Count, string.Join(Environment.NewLine, [$"{cells.Count} of {asked} cells ({owed} owed a refusal, {notAsked} not asked):", .. cells]));

        static async Task<string> Outcome(Func<Task<int>> update)
        {
            try
            {
                await update();
                return "ran";
            }
            catch (PostgresException raised) when (raised.SqlState == PostgresErrorCodes.InvalidTextRepresentation
                                                && (raised.MessageText.Contains("holds finite numbers only; ExecuteUpdate would store", StringComparison.Ordinal)
                                                    || raised.MessageText.Contains("cannot reach past the last day", StringComparison.Ordinal)))
            {
                return "refused";
            }
            catch (PostgresException raised)
            {
                return $"failed ({raised.SqlState}: {raised.MessageText})";
            }
        }
    }

    /// <summary>A database of its own for the setting, declared on it so every pooled connection has it.</summary>
    private static async Task<string> KeyDatabase(bool conforming)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create(conforming ? "float_document_copy_keys_on" : "float_document_copy_keys_off");
        if (!conforming)
        {
            await using var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString);
            await admin.OpenAsync();
            await using var alter = new NpgsqlCommand($"ALTER DATABASE {new NpgsqlConnectionStringBuilder(connectionString).Database} SET standard_conforming_strings = off", admin);
            await alter.ExecuteNonQueryAsync();
        }

        await using var context = new KeyContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        Assert.AreEqual(conforming ? "on" : "off", await context.Database.SqlQueryRaw<string>("SELECT current_setting('standard_conforming_strings') AS \"Value\"").SingleAsync());
        return connectionString;
    }

    private static KeyRow KeySource(int id) => new()
    {
        Id  = id,
        Doc = new KeyDoc
        {
            DoubleQuote = KeyParentOf(id), SingleQuote = KeyParentOf(id + 1), Backslash = KeyParentOf(id + 2),
            Comma = KeyParentOf(id + 3), Brace = KeyParentOf(id + 4), Named = Float64Range.CreateFinite(id, id + 5)
        }
    };

    private static KeyParent KeyParentOf(int n) => new()
    {
        Deep = new KeyItem { Range = Float64Range.CreateFinite(n, n + 1), Day = DateRange.CreateFinite(new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 1).AddDays(n)) }
    };

    public sealed class KeyRow
    {
        public int Id { get; set; }
        public KeyDoc Doc { get; set; } = new();
    }

    /// <summary>The JSON names of <see cref="KeyDoc"/>'s parents, each one a path must quote.</summary>
    private static class KeyNames
    {
        public const string DoubleQuote = "q\"x";
        public const string SingleQuote = "s'x";
        public const string Backslash   = "b\\x";
        public const string Comma       = "c,x";
        public const string Brace       = "{x}";
    }

    public sealed class KeyDoc
    {
        public KeyParent DoubleQuote { get; set; } = new();
        public KeyParent SingleQuote { get; set; } = new();
        public KeyParent Backslash { get; set; } = new();
        public KeyParent Comma { get; set; } = new();
        public KeyParent Brace { get; set; } = new();

        /// <summary>
        /// A range renamed in JSON to a name a path must quote with a backslash, <c>n"x</c>. Every EF Core 10 reads a
        /// renamed scalar under its JSON name, 10.0.0 included, so every whole copy's paths hold a backslash at the floor
        /// too, where the parents above are named by their CLR names.
        /// </summary>
        public Float64Range Named { get; set; } = Float64Range.Empty;
    }

    public sealed class KeyParent
    {
        public KeyItem Deep { get; set; } = new();
    }

    public sealed class KeyItem
    {
        public Float64Range Range { get; set; } = Float64Range.Empty;
        public DateRange Day { get; set; } = DateRange.Empty;
    }

    public sealed class KeyPair
    {
        public KeyRow R { get; set; } = null!;
        public KeyRow O { get; set; } = null!;
    }

    private sealed class KeyContext(string connectionString) : DbContext
    {
        public DbSet<KeyRow> Rows => Set<KeyRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var rows = modelBuilder.Entity<KeyRow>();
            rows.ToTable("KeyRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc =>
            {
                doc.ToJson();
                doc.ComplexProperty(d => d.DoubleQuote).HasJsonPropertyName(KeyNames.DoubleQuote);
                doc.ComplexProperty(d => d.SingleQuote).HasJsonPropertyName(KeyNames.SingleQuote);
                doc.ComplexProperty(d => d.Backslash).HasJsonPropertyName(KeyNames.Backslash);
                doc.ComplexProperty(d => d.Comma).HasJsonPropertyName(KeyNames.Comma);
                doc.ComplexProperty(d => d.Brace).HasJsonPropertyName(KeyNames.Brace);
                doc.Property(d => d.Named).HasJsonPropertyName("n\"x");
            });
        }
    }
}
