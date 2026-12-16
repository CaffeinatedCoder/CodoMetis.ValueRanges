using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// EF1002: the only text put into the SQL is the table's name, built from a type's.
#pragma warning disable EF1002

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A property inside a JSON column whose value converter stores the consumer's own type as a range, range set or value
/// set (#892), and JSON <c>null</c> in a required property of one (#789), over every discovered type.
/// </summary>
/// <remarks>
/// The document holds each value twice, behind the converter and as the library's own type, and the second is the oracle:
/// the two texts are equal, a filter finds the row, and an <c>ExecuteUpdate</c> either writes both alike or fails both alike.
/// EF Core composes the two converters and hands the mapping's JSON reader/writer the value Npgsql would be sent, which it
/// cast to the range: <c>SaveChanges</c> threw <see cref="InvalidCastException"/> for every type.
/// </remarks>
[TestClass]
public sealed class JsonConvertedPropertyTests
{
    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        if (ContainerLifecycle.ConnectionString is null) return;

        await using (var connection = new NpgsqlConnection(ContainerLifecycle.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {JsonHeldContext.DatabaseName}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var context = new JsonHeldContext();
        await context.Database.EnsureCreatedAsync();
    }

    /// <summary>The wrapper arities whose probes hold fractions of a microsecond, which no document keeps (docs/efcore.md).</summary>
    private static readonly Type[] Finer =
    [
        .. JsonHeldContext.Types.Where(type => type.IsGenericType && type.Name.Split('`')[0]
               is "DateTimeSet" or "DateTimeOffsetSet" or "TimeSet" or "InstantSet" or "LocalDateTimeSet" or "LocalTimeSet")
    ];

    private static IEnumerable<Type> Types => JsonHeldContext.Types;

    private static bool WritesJsonNull
        => typeof(Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions).Assembly
                                                                                        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                                                                                        .InformationalVersion.Split('+', '-')[0] is var version
        && Version.Parse(version) >= new Version(10, 0, 3);

    /// <summary>
    /// With no PostgreSQL version set, Npgsql writes a value that may be null as <c>COALESCE(…, 'null'::jsonb)</c>, and with
    /// version 16 through <c>jsonb_set_lax</c> (from its 10.0.3 on), and the guards look at both forms.
    /// </summary>
    [TestMethod]
    [DataRow(null, DisplayName = "no version set")]
    [DataRow(16, DisplayName = "version 16 set")]
    public async Task EveryType_BehindAConverter_IsSavedLoadedFilteredAndUpdatedAsItselfInAJsonColumn(int? version)
        => await Sweep(nameof(Converted), version);

    [TestMethod]
    public async Task EveryRequiredProperty_HoldingJsonNull_FailsToLoadNamingItsType_AndANullableOneLoadsNull()
        => await Sweep(nameof(NullInTheDocument), null);

    private static async Task Sweep(string cells, int? version)
    {
        ContainerLifecycle.RequireDatabase();
        Assert.IsGreaterThanOrEqualTo(60, Types.Count(), "type discovery found too few types");

        var method = typeof(JsonConvertedPropertyTests).GetMethod(cells, BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new List<string>();
        foreach (var type in Types)
            await (Task)method.MakeGenericMethod(type).Invoke(null, [failures, version])!;

        Assert.IsEmpty(failures, $"{failures.Count}:\n{string.Join("\n", failures)}");
    }

    private static async Task Converted<T>(List<string> failures, int? version)
        where T : class
    {
        var name   = FuzzTypes.Name(typeof(T));
        var values = JsonHeldContext.Values<T>();
        for (var n = 0; n < values.Length; n++)
        {
            var i = (version ?? 0) * 10 + n;
            var (value, next) = (values[n], values[(n + 1) % values.Length]);
            var what = $"{name} {value}";
            var at   = "saved";
            try
            {
                await using (var write = new JsonHeldContext(version))
                {
                    write.Add(new JsonHeldRow<T> { Id = i, Column = new(next), PlainColumn = next, Doc = new() { Value = new(value), Maybe = new(value), Plain = value, MaybePlain = value } });
                    await write.SaveChangesAsync();
                }

                await using var context = new JsonHeldContext(version);
                // Under these settings PostgreSQL prints other text for a date or a timestamp, which the library does not read
                // (#938): the document has to hold the same text whatever the property's own type is.
                await context.Database.OpenConnectionAsync();
                await context.Database.ExecuteSqlRawAsync("SET DateStyle = 'German, DMY'; SET TimeZone = 'Asia/Tokyo'");
                var rows = context.Set<JsonHeldRow<T>>().Where(r => r.Id == i);
                await Same("saved", value);

                var held = new JsonHeld<T>(value);
                if (await rows.CountAsync(r => r.Doc.Value == held) != 1) failures.Add($"{what}: a filter on the converted property misses its row");

                // Tracked, and to null where the property is nullable.
                var row = await rows.SingleAsync();
                (row.Doc.Value, row.Doc.Plain, row.Doc.Maybe, row.Doc.MaybePlain) = (new(next), next, null, null);
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();
                await Same("changed", next);
                if ((await rows.AsNoTracking().SingleAsync()).Doc.Maybe is not null) failures.Add($"{what}: Maybe = null did not load as null");

                await Alike("a parameter", r => r.Doc.Value, r => held, r => r.Doc.Plain, r => value, value);
                await Alike("a column", r => r.Doc.Value, r => r.Column, r => r.Doc.Plain, r => r.PlainColumn, next);
                await Alike("another property", r => r.Doc.Value, r => r.Doc.Other, r => r.Doc.Plain, r => r.Doc.PlainOther, JsonHeldContext.Values<T>()[0]);

                // Every way a null reaches the setter: refused for the required property, or the row no longer loads, and written
                // into the nullable one. The row's nullable sources hold NULL by now.
                JsonHeld<T>? none = null;
                T? plainNone = null;
                var noRow = context.Set<JsonHeldRow<T>>().Where(o => o.Id == -1);
                foreach (var (form, from, plainFrom) in new (string, Expression<Func<JsonHeldRow<T>, JsonHeld<T>?>>, Expression<Func<JsonHeldRow<T>, T?>>)[]
                         {
                             ("a null parameter", r => none, r => plainNone),
                             ("a null constant", r => null, r => null),
                             ("a nullable property", r => r.Doc.Maybe, r => r.Doc.MaybePlain),
                             ("a nullable column", r => r.MaybeColumn, r => r.MaybePlainColumn),
                             ("a null branch", r => r.Id >= 0 ? null : r.Column, r => r.Id >= 0 ? null : r.PlainColumn),
                             ("a subquery over no row", r => noRow.Select(o => o.Column).FirstOrDefault(), r => noRow.Select(o => o.PlainColumn).FirstOrDefault())
                         })
                {
                    await Alike(form, r => r.Doc.Value, from!, r => r.Doc.Plain, plainFrom!, null!);
                    await Alike(form + ", into a nullable property", r => r.Doc.Maybe!, from!, r => r.Doc.MaybePlain!, plainFrom!, null!, nullable: true);
                }

                // One statement per property, so a refusal of one says nothing of the other.
                async Task Alike(
                    string form, Expression<Func<JsonHeldRow<T>, JsonHeld<T>>> converted, Expression<Func<JsonHeldRow<T>, JsonHeld<T>>> from,
                    Expression<Func<JsonHeldRow<T>, T>> plain, Expression<Func<JsonHeldRow<T>, T>> plainFrom, T written, bool nullable = false)
                {
                    var own    = await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(plain, plainFrom)));
                    var behind = await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(converted, from)));
                    // A null reaches no required property, the library's type or the consumer's. Npgsql EF 10.0.3 and later write r => null as
                    // 'null'::jsonb, which a nullable property takes.
                    if (written is null && !nullable && own == "ran") failures.Add($"{what}, the library's type from {form}: ran");
                    if (nullable && form.StartsWith("a null constant", StringComparison.Ordinal) && WritesJsonNull && own != "ran")
                        failures.Add($"{what}, the library's type from {form}: {own}");
                    if (own != behind) failures.Add($"{what}, ExecuteUpdate from {form}: {behind}; the library's type: {own}");
                    else if (own == "ran" && nullable)
                    {
                        var doc = (await rows.AsNoTracking().SingleAsync()).Doc;
                        if (doc.Maybe is not null || doc.MaybePlain is not null) failures.Add($"{what}, set from {form}: loads {doc.Maybe} and {doc.MaybePlain}");
                    }
                    else if (own == "ran" && written is not null) await Same($"set from {form}", written);
                }

                async Task Same(string step, T expected)
                {
                    at = step;
                    var texts = await context.Database.SqlQueryRaw<string>(
                        $$"""SELECT concat("Doc" ->> 'Value', '|', "Doc" ->> 'Plain') AS "Value" FROM "{{JsonHeldContext.Table(typeof(T))}}" WHERE "Id" = {0}""", i).SingleAsync();
                    if (texts.Length % 2 == 0 || texts[..(texts.Length / 2)] != texts[(texts.Length / 2 + 1)..]) failures.Add($"{what}, {step}: the document holds {texts}");
                    var loaded = await rows.AsNoTracking().SingleAsync();
                    // The document holds microseconds, so a finer value loads as the library's own property beside it does.
                    if (!loaded.Doc.Value.Inner.Equals(loaded.Doc.Plain) || !Finer.Contains(typeof(T)) && !loaded.Doc.Plain.Equals(expected))
                        failures.Add($"{what}, {step}: loads {loaded.Doc.Value.Inner} and {loaded.Doc.Plain}, expected {expected}");
                }
            }
            catch (Exception error)
            {
                failures.Add($"{what}, {at}: {(error.InnerException ?? error).GetType().Name}: {(error.InnerException ?? error).Message.Split('\n')[0]}");
            }
        }

        // A constant NULL into several rows at once. On this line PostgreSQL cannot type the NULL EF Core writes for the
        // library's own types either (42804), and a value set is refused by name: the two are alike.
        JsonHeld<T>? nothing = null;
        T? plainNothing = null;
        await using var several = new JsonHeldContext(version);
        var below900 = several.Set<JsonHeldRow<T>>().Where(r => r.Id < 900);
        var behindIt   = await Run(() => below900.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Maybe, nothing)));
        var itself     = await Run(() => below900.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybePlain, plainNothing)));
        if (behindIt != itself) failures.Add($"{name}: null into a nullable property of several rows: {behindIt}; the library's type: {itself}");
    }

    /// <summary>
    /// A <c>NaN</c> another tool stored in one property of a document is not copied into another behind a converter, as it is
    /// not between two of the library's own types (#880): the copy fails, and the row still loads.
    /// </summary>
    [TestMethod]
    public async Task AFloatRangeBehindAConverter_HoldingNaNInAnotherProperty_IsNotCopied()
    {
        ContainerLifecycle.RequireDatabase();
        const int id = 950;
        var held = Float64Range.CreateFinite(1, 2);
        await using var context = new JsonHeldContext();
        context.Add(new JsonHeldRow<Float64Range> { Id = id, Column = new(held), PlainColumn = held, Doc = new() { Value = new(held), Plain = held } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await context.Database.ExecuteSqlRawAsync(
            $$"""UPDATE "{{JsonHeldContext.Table(typeof(Float64Range))}}" SET "Doc" = "Doc" || jsonb_build_object('Other', '[1,NaN)', 'PlainOther', '[1,NaN)') WHERE "Id" = {0}""", id);

        var rows = context.Set<JsonHeldRow<Float64Range>>().Where(r => r.Id == id);
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Plain, r => r.Doc.PlainOther))), nameof(PostgresException), "the library's type");
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Value, r => r.Doc.Other))), nameof(PostgresException), "behind a converter");

        // From a nullable property of another row, whose copy Npgsql EF 10.0.3 writes as COALESCE(…, 'null'::jsonb) where no
        // PostgreSQL version is set.
        await context.Database.ExecuteSqlRawAsync(
            $$"""INSERT INTO "{{JsonHeldContext.Table(typeof(Float64Range))}}" SELECT {0}, "Column", "PlainColumn", "MaybeColumn", "MaybePlainColumn", "Doc" || jsonb_build_object('Maybe', '[1,NaN)', 'MaybePlain', '[1,NaN)') FROM "{{JsonHeldContext.Table(typeof(Float64Range))}}" WHERE "Id" = {1}""", id + 10, id);
        foreach (var version in new int?[] { null, 16 })
        {
            await using var other = new JsonHeldContext(version);
            var pairs = other.Set<JsonHeldRow<Float64Range>>().Where(r => r.Id == id).Join(other.Set<JsonHeldRow<Float64Range>>().Where(o => o.Id == id + 10), r => 1, o => 1, (r, o) => new { R = r, O = o });
            StringAssert.StartsWith(await Run(() => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.MaybePlain, x => x.O.Doc.MaybePlain))), nameof(PostgresException), $"nullable, the library's type, {version}");
            StringAssert.StartsWith(await Run(() => pairs.ExecuteUpdateAsync(s => s.SetProperty(x => x.R.Doc.Maybe, x => x.O.Doc.Maybe))), nameof(PostgresException), $"nullable, behind a converter, {version}");
        }
    }

    /// <summary>
    /// A struct of the consumer's own, whose value <c>MaybeDay!.Value</c> is not nullable in C# and may be missing in the
    /// document: written into a required property it fails, and the row still loads.
    /// </summary>
    [TestMethod]
    public async Task AStructBehindAConverter_ReadFromANullableProperty_IsNotWrittenAsNull()
    {
        ContainerLifecycle.RequireDatabase();
        await using var context = new StructContext();
        await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS json_struct_held; CREATE TABLE json_struct_held (\"Id\" integer PRIMARY KEY, \"Doc\" jsonb NOT NULL)");
        context.Add(new StructRow { Id = 1 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Day, r => r.Doc.MaybeDay!.Value)));
        StringAssert.Contains(refused.Message, "'Doc.Day' inside a JSON column to null");
        Assert.AreEqual(new StructRow().Doc.Day, (await context.Rows.AsNoTracking().SingleAsync()).Doc.Day);

        Assert.AreEqual(1, await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.MaybeDay, r => r.Doc.Day)));
        Assert.AreEqual(new StructRow().Doc.Day, (await context.Rows.AsNoTracking().SingleAsync()).Doc.MaybeDay);
    }

    public readonly record struct Day(DateRange Range);

    public sealed class StructRow
    {
        public int Id { get; set; }
        public StructDocument Doc { get; set; } = new();
    }

    public sealed class StructDocument
    {
        public Day Day { get; set; } = new(DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1)));
        public Day? MaybeDay { get; set; }
    }

    private sealed class StructContext : DbContext
    {
        public DbSet<StructRow> Rows => Set<StructRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var converter = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Day, DateRange>(v => v.Range, v => new Day(v));
            modelBuilder.Entity<StructRow>(row =>
            {
                row.ToTable("json_struct_held");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.ComplexProperty(r => r.Doc, doc =>
                {
                    doc.ToJson();
                    doc.Property(d => d.Day).HasConversion(converter);
                    doc.Property(d => d.MaybeDay).HasConversion(converter);
                });
            });
        }
    }

    /// <summary>
    /// A month range another tool stored as <c>[2026-01-01,infinity)</c>, which does not load (#976), behind a converter: from
    /// a column and from another property the statement fails, as for the library's type.
    /// </summary>
    [TestMethod]
    public async Task AMonthRangeBehindAConverter_EndingExclusivelyAtInfinity_IsNotCopied()
    {
        ContainerLifecycle.RequireDatabase();
        const int id = 951;
        var held = YearMonthRange.CreateFinite(new NodaTime.YearMonth(2026, 1), new NodaTime.YearMonth(2026, 2));
        await using var context = new JsonHeldContext();
        context.Add(new JsonHeldRow<YearMonthRange> { Id = id, Column = new(held), PlainColumn = held, Doc = new() { Value = new(held), Plain = held } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await context.Database.ExecuteSqlRawAsync(
            $$"""UPDATE "{{JsonHeldContext.Table(typeof(YearMonthRange))}}" SET "Column" = '[2026-01-01,infinity)', "PlainColumn" = '[2026-01-01,infinity)', "Doc" = "Doc" || jsonb_build_object('Other', '[2026-01-01,infinity)', 'PlainOther', '[2026-01-01,infinity)') WHERE "Id" = {0}""", id);

        var rows = context.Set<JsonHeldRow<YearMonthRange>>().Where(r => r.Id == id);
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Plain, r => r.PlainColumn))), nameof(PostgresException), "a column, the library's type");
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Value, r => r.Column))), nameof(PostgresException), "a column, behind a converter");
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Plain, r => r.Doc.PlainOther))), nameof(PostgresException), "a property, the library's type");
        StringAssert.StartsWith(await Run(() => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Doc.Value, r => r.Doc.Other))), nameof(PostgresException), "a property, behind a converter");
    }

    private static async Task<string> Run(Func<Task<int>> statement)
    {
        try
        {
            await statement();
            return "ran";
        }
        catch (Exception error) when (error is InvalidOperationException or PostgresException)
        {
            // With the message, but for the names of the properties: the two are refused for the same reason.
            return $"{error.GetType().Name}: {error.Message.Split('\n')[0].Replace("Doc.MaybePlain", "Doc.Maybe", StringComparison.Ordinal).Replace("Doc.Plain", "Doc.Value", StringComparison.Ordinal)}";
        }
    }

    private static async Task NullInTheDocument<T>(List<string> failures, int? version)
        where T : class
    {
        const int id = 900;
        var name = FuzzTypes.Name(typeof(T));
        var value = JsonHeldContext.Values<T>()[0];
        await using (var write = new JsonHeldContext(version))
        {
            write.Add(new JsonHeldRow<T> { Id = id, Column = new(value), PlainColumn = value, Doc = new() { Value = new(value), Maybe = new(value), Plain = value, MaybePlain = value } });
            await write.SaveChangesAsync();
        }

        await using var context = new JsonHeldContext(version);
        var rows = context.Set<JsonHeldRow<T>>().AsNoTracking().Where(r => r.Id == id);
        Task<int> Set(string key, string json) => context.Database.ExecuteSqlRawAsync(
            $$"""UPDATE "{{JsonHeldContext.Table(typeof(T))}}" SET "Doc" = jsonb_set("Doc", ARRAY[{0}], {1}::jsonb) WHERE "Id" = {2}""", key, json, id);

        foreach (var key in new[] { nameof(JsonHeldDocument<T>.Plain), nameof(JsonHeldDocument<T>.Value) })
        {
            await Set(key, "null");
            try
            {
                await rows.SingleAsync();
                failures.Add($"{name}.{key}: loaded");
            }
            catch (Exception error)
            {
                var type = typeof(T).IsGenericType ? $"{typeof(T).Name.Split('`')[0]}<{string.Join(", ", typeof(T).GetGenericArguments().Select(a => a.Name))}>" : typeof(T).Name;
                if (error is not InvalidOperationException || !error.Message.StartsWith($"The JSON document holds null where the model requires a value of type '{type}'.", StringComparison.Ordinal))
                    failures.Add($"{name}.{key}: {error.GetType().Name}: {error.Message.Split('\n')[0]} at {error.StackTrace?.Split('\n')[0].Trim()}");
            }

            await context.Database.ExecuteSqlRawAsync(
                $$"""UPDATE "{{JsonHeldContext.Table(typeof(T))}}" SET "Doc" = jsonb_set("Doc", ARRAY[{0}], "Doc" -> 'Maybe') WHERE "Id" = {1}""", key, id);
        }

        await Set(nameof(JsonHeldDocument<T>.Maybe), "null");
        await Set(nameof(JsonHeldDocument<T>.MaybePlain), "null");
        var loaded = await rows.SingleAsync();
        if (loaded.Doc.Maybe is not null || loaded.Doc.MaybePlain is not null) failures.Add($"{name}: a nullable property holding JSON null did not load as null");
    }
}

/// <summary>The consumer's own type, stored as the library's.</summary>
public sealed record JsonHeld<T>(T Inner);

public sealed class JsonHeldRow<T>
    where T : class
{
    public int Id { get; set; }
    public required JsonHeld<T> Column { get; set; }
    public required T PlainColumn { get; set; }
    public JsonHeld<T>? MaybeColumn { get; set; }
    public T? MaybePlainColumn { get; set; }
    public required JsonHeldDocument<T> Doc { get; set; }
}

public sealed class JsonHeldDocument<T>
    where T : class
{
    public required JsonHeld<T> Value { get; set; }
    public JsonHeld<T>? Maybe { get; set; }
    public JsonHeld<T> Other { get; set; } = new(JsonHeldContext.Values<T>()[0]);
    public required T Plain { get; set; }
    public T? MaybePlain { get; set; }
    public T PlainOther { get; set; } = JsonHeldContext.Values<T>()[0];
}

public sealed class JsonHeldContext(int? version = null) : DbContext
{
    internal const string DatabaseName = "valueranges_json_held";

    internal static readonly Type[] Types =
        [.. FuzzTypes.Ranges.Select(t => t.Range), .. FuzzTypes.Ranges.Select(t => typeof(RangeSet<,>).MakeGenericType(t.Range, t.Element)), .. FuzzTypes.Sets.Select(t => t.Set)];

    internal static string Table(Type type) => "held_" + FuzzTypes.Name(type);

    /// <summary>The empty value, and one or more that hold something.</summary>
    internal static T[] Values<T>() => (T[])s_values.GetOrAdd(typeof(T), static type =>
    {
        var (method, arguments) = FuzzTypes.Ranges.FirstOrDefault(t => t.Range == type) is { Range: not null } range ? (nameof(OfRange), [range.Range, range.Element])
                                : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RangeSet<,>) ? (nameof(OfRangeSet), type.GetGenericArguments())
                                : (nameof(OfSet), new[] { type, FuzzTypes.Sets.Single(t => t.Set == type).Element });
        return typeof(JsonHeldContext).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(arguments).Invoke(null, [])!;
    });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, object> s_values = new();

    private static TRange[] OfRange<TRange, T>()
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (low, high) = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        return [TRange.Empty, TRange.CreateFinite(low, high, true, false), TRange.CreateUnboundedEnd(low, true), TRange.CreateUnboundedStart(high, false), TRange.Infinite];
    }

    private static RangeSet<TRange, T>[] OfRangeSet<TRange, T>()
        where TRange : IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var ranges = OfRange<TRange, T>();
        return
        [
            RangeSet<TRange, T>.Empty, RangeSet<TRange, T>.From([ranges[1]]),
            RangeSet<TRange, T>.From([TRange.CreateUnboundedStart((T)RangeProbes.Bounds[typeof(T)].Low, false), TRange.CreateUnboundedEnd((T)RangeProbes.Bounds[typeof(T)].High, true)])
        ];
    }

    private static TSet[] OfSet<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
        => [TSet.Empty, TSet.From(SetProbes.For<T>())];

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            new NpgsqlConnectionStringBuilder(ContainerLifecycle.ConnectionString) { Database = DatabaseName }.ConnectionString,
            npgsql =>
            {
                npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                if (version is { } major) npgsql.SetPostgresVersion(major, 0);
            });

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var map = typeof(JsonHeldContext).GetMethod(nameof(Map), BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var type in Types) map.MakeGenericMethod(type).Invoke(null, [modelBuilder]);

        modelBuilder.HasPostgresRange("timerange", "time");
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.HasPostgresRange("float4range", "real");
    }

    private static void Map<T>(ModelBuilder modelBuilder)
        where T : class
        => modelBuilder.Entity<JsonHeldRow<T>>(row =>
        {
            row.ToTable(Table(typeof(T)));
            row.Property(r => r.Id).ValueGeneratedNever();
            row.Property(r => r.Column).HasConversion(v => v.Inner, v => new JsonHeld<T>(v));
            row.Property(r => r.MaybeColumn).HasConversion(v => v!.Inner, v => new JsonHeld<T>(v));
            row.ComplexProperty(r => r.Doc, doc =>
            {
                doc.ToJson();
                doc.Property(d => d.Value).HasConversion(v => v.Inner, v => new JsonHeld<T>(v));
                doc.Property(d => d.Other).HasConversion(v => v.Inner, v => new JsonHeld<T>(v));
                doc.Property(d => d.Maybe).HasConversion(v => v!.Inner, v => new JsonHeld<T>(v));
            });
        });
}
