using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>One row of the session grid: a JSON document, a second one to copy from, and the same values as columns.</summary>
public sealed class SessionTextRow<TRange, T>
    where TRange : class, IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    public int Id { get; set; }

    /// <summary>What every statement of the grid writes into.</summary>
    public SessionTextDoc<TRange, T> Doc { get; set; } = new();

    /// <summary>The row's values as <c>SaveChanges</c> wrote them into a document: the source of a JSON-to-JSON copy.</summary>
    public SessionTextDoc<TRange, T> Saved { get; set; } = new();

    public TRange Range { get; set; } = TRange.Empty;

    public TRange RangeElse { get; set; } = TRange.Empty;

    public RangeSet<TRange, T> Set { get; set; } = RangeSet<TRange, T>.Empty;

    public RangeSet<TRange, T> SetElse { get; set; } = RangeSet<TRange, T>.Empty;
}

/// <summary>The document of a <see cref="SessionTextRow{TRange,T}"/>.</summary>
public sealed class SessionTextDoc<TRange, T>
    where TRange : class, IRangeFactory<TRange, T>, IRange<T>
    where T : struct, IComparable<T>, IEquatable<T>
{
    public TRange Range { get; set; } = null!;

    public RangeSet<TRange, T> Set { get; set; } = null!;
}

/// <summary>The tables of <see cref="SessionTextGridTests"/>, one per discovered range type, in the database a connection string names.</summary>
public sealed class SessionTextDbContext(string connectionString) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(
            connectionString,
            npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var (range, element) in FuzzTypes.Ranges)
        {
            var row = modelBuilder.Entity(SessionTextGridTests.RowType(range, element));
            row.ToTable($"session_{FuzzTypes.Name(range)}");
            row.Property(nameof(SessionTextRow<Int32Range, int>.Id)).ValueGeneratedNever();
            row.ComplexProperty(nameof(SessionTextRow<Int32Range, int>.Doc), doc => doc.ToJson());
            row.ComplexProperty(nameof(SessionTextRow<Int32Range, int>.Saved), doc => doc.ToJson());
        }

        modelBuilder.HasPostgresRange("timerange", "time");
        modelBuilder.HasPostgresRange("float8range", "double precision");
        modelBuilder.HasPostgresRange("float4range", "real");
    }
}

/// <summary>
/// The text <c>ExecuteUpdate</c> stores for a range or a range set inside a JSON document, under every session setting
/// that changes how PostgreSQL prints a value (#938): it is the text the server prints under <c>DateStyle = ISO</c>,
/// <c>TimeZone = UTC</c> and the default <c>extra_float_digits</c>, whatever the session says, so the row loads as the
/// value that was written and reads as the same value on every other session.
/// </summary>
/// <remarks>
/// <para>
/// The grid is every discovered range type and its range set type × the shapes of <see cref="Values{TRange,T}"/> × the
/// forms a setter's value takes (<see cref="Sources{TRange,T}"/>) × the settings of <see cref="Settings"/>, each
/// declared on a database of its own with <c>ALTER DATABASE … SET</c>, which is how a setting reaches a pooled Npgsql
/// connection: Npgsql sends none of them at startup. A <c>SET</c> on an open connection or <c>ALTER ROLE … SET</c> gives
/// the same session.
/// </para>
/// <para>
/// The oracle is PostgreSQL's own output of the same value, read from the row's column on a connection that sets the
/// three settings itself. It does not share a line with the fix. The JSON-to-JSON copy is the control: EF Core copies
/// the text <c>SaveChanges</c> wrote, which no session touches.
/// </para>
/// <para>
/// One family of cells cannot be written in SQL and is refused instead: a float range or range set with a bound that
/// PostgreSQL prints as another number under an <c>extra_float_digits</c> below 1, where every way it has of printing a
/// <c>double precision</c> keeps 15 + that many significant digits (6 + it for <c>real</c>). The statement then fails
/// with <c>22P02</c> naming the setting, and writes nothing. A bound that reads back as itself is written, perhaps
/// spelled otherwise (<c>1e+13</c>), and must load as the value written; <see cref="Rounded{TRange,T}"/> computes
/// which is which in memory, from the digits alone.
/// </para>
/// <para>
/// Not in the grid: a whole document built in the setter from columns, which EF Core does not translate, and a property
/// of a column declared <c>json</c>, which fails before the plugin is involved
/// (<c>Expression 'null' in the SQL tree does not have a type mapping assigned</c>, for an <c>Int32Range</c> alike).
/// </para>
/// </remarks>
[TestClass]
public sealed class SessionTextGridTests
{
    /// <summary>A database-level setting, and whether a float value that needs every digit can be written under it.</summary>
    /// <remarks>
    /// <c>FloatDigits</c>: the <c>extra_float_digits</c> below 1 the setting declares, under which PostgreSQL prints a
    /// <c>double precision</c> with 15 + it significant digits and a <c>real</c> with 6 + it; <see langword="null"/>
    /// where it prints every digit a value needs.
    /// </remarks>
    internal sealed record Setting(string Name, string[] Assignments, int? FloatDigits = null)
    {
        public override string ToString() => Name;
    }

    internal static readonly IReadOnlyList<Setting> Settings =
    [
        new("the defaults", []),
        // How a date or timestamp is printed.
        new("DateStyle ISO, DMY", ["DateStyle = 'ISO, DMY'"]),
        new("DateStyle German, DMY", ["DateStyle = 'German, DMY'"]),
        new("DateStyle German, MDY", ["DateStyle = 'German, MDY'"]),
        new("DateStyle SQL, MDY", ["DateStyle = 'SQL, MDY'"]),
        new("DateStyle SQL, DMY", ["DateStyle = 'SQL, DMY'"]),
        new("DateStyle SQL, YMD", ["DateStyle = 'SQL, YMD'"]),
        new("DateStyle Postgres, DMY", ["DateStyle = 'Postgres, DMY'"]),
        new("TimeZone Europe/Berlin", ["TimeZone = 'Europe/Berlin'"]),
        new("TimeZone Asia/Kolkata, DateStyle German", ["TimeZone = 'Asia/Kolkata'", "DateStyle = 'German, DMY'"]),
        new("IntervalStyle sql_standard", ["IntervalStyle = 'sql_standard'"]),
        // How a number is printed.
        new("extra_float_digits 0", ["extra_float_digits = 0"], FloatDigits: 0),
        new("extra_float_digits -3", ["extra_float_digits = -3"], FloatDigits: -3),
        new("extra_float_digits -15", ["extra_float_digits = -15"], FloatDigits: -15),
        new("extra_float_digits 3", ["extra_float_digits = 3"]),
        // How the string literals of the statement are read (#938's review: a backslash was read as an octal escape).
        new("standard_conforming_strings off", ["standard_conforming_strings = off"]),
        new("standard_conforming_strings off, backslash_quote on", ["standard_conforming_strings = off", "backslash_quote = on"]),
        new("escape_string_warning off", ["escape_string_warning = off"]),
        // The locale settings, which to_char and messages read; none of the statement's functions does.
        new("lc_numeric, lc_time, lc_messages de_DE", ["lc_numeric = 'de_DE.UTF-8'", "lc_time = 'de_DE.UTF-8'", "lc_messages = 'de_DE.UTF-8'"]),
        new("bytea_output escape", ["bytea_output = 'escape'"])
    ];

    /// <summary>
    /// Two ordered values per element type, chosen to show a session: a day that reads as a month, a fraction of a
    /// second, a zone offset, and floats that need 17 and 9 digits. The second pair lies before the first, with a year
    /// before the common era where the type holds one.
    /// </summary>
    private static readonly Dictionary<Type, (object Low, object High, object Lower, object Earlier)> Bounds = new()
    {
        [typeof(int)]            = (-5, 10, -90, -80),
        [typeof(long)]           = (-5L, 5_000_000_000L, -90L, -80L),
        [typeof(decimal)]        = (-1.50m, 9.25m, -90.0m, -80m),
        [typeof(double)]         = (0.1d + 0.2d, 1e300 / 3, -2.5d, -1.5d),
        [typeof(float)]          = (0.1f + 0.2f, 1e30f / 3, -2.5f, -1.5f),
        [typeof(DateOnly)]       = (new DateOnly(2026, 1, 2), new DateOnly(2026, 3, 5), new DateOnly(1, 2, 3), new DateOnly(1880, 4, 5)),
        [typeof(TimeOnly)]       = (new TimeOnly(9, 30), new TimeOnly(17, 0, 0, 500), new TimeOnly(1, 2), new TimeOnly(3, 4, 5)),
        [typeof(DateTime)]       = (new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Unspecified).AddTicks(1_234_560),
                                    new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Unspecified),
                                    new DateTime(1, 2, 3, 4, 5, 6, DateTimeKind.Unspecified),
                                    new DateTime(1880, 4, 5, 0, 0, 0, DateTimeKind.Unspecified)),
        [typeof(DateTimeOffset)] = (new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.FromHours(1)).AddTicks(1_234_560),
                                    new DateTimeOffset(2026, 7, 5, 23, 30, 0, TimeSpan.FromHours(2)),
                                    new DateTimeOffset(1, 2, 3, 4, 5, 6, TimeSpan.Zero),
                                    new DateTimeOffset(1880, 4, 5, 0, 0, 0, TimeSpan.Zero)),
        [typeof(LocalDate)]      = (new LocalDate(2026, 1, 2), new LocalDate(2026, 3, 5), new LocalDate(-43, 3, 15), new LocalDate(1880, 4, 5)),
        [typeof(LocalDateTime)]  = (new LocalDateTime(2026, 1, 2, 10, 0, 0).PlusNanoseconds(123_456_000), new LocalDateTime(2026, 3, 5, 0, 0),
                                    new LocalDateTime(-43, 3, 15, 10, 0, 0).PlusNanoseconds(500_000_000), new LocalDateTime(1880, 4, 5, 0, 0)),
        [typeof(Instant)]        = (Instant.FromUtc(2026, 1, 2, 9, 0).PlusNanoseconds(123_456_000), Instant.FromUtc(2026, 7, 5, 21, 30),
                                    Instant.FromUtc(-43, 3, 15, 10, 0), Instant.FromUtc(1880, 4, 5, 0, 0)),
        [typeof(YearMonth)]      = (new YearMonth(2026, 1), new YearMonth(2026, 3), new YearMonth(-43, 3), new YearMonth(1880, 4))
    };

    /// <summary>The shapes of a range, and under each the range set written beside it.</summary>
    internal static (string Name, TRange Range, TRange Else)[] Values<TRange, T>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        Assert.IsTrue(Bounds.TryGetValue(typeof(T), out var bounds), $"SessionTextGridTests has no values for the element type {typeof(T).Name}; add them to Bounds.");
        var (low, high, lower, earlier) = ((T)bounds.Low, (T)bounds.High, (T)bounds.Lower, (T)bounds.Earlier);

        return
        [
            ("[low,high)", TRange.CreateFinite(low, high, startInclusive: true, endInclusive: false), TRange.CreateFinite(lower, earlier, startInclusive: true, endInclusive: false)),
            ("(low,high]", TRange.CreateFinite(low, high, startInclusive: false, endInclusive: true), TRange.CreateFinite(lower, earlier, startInclusive: false, endInclusive: true)),
            ("[lower,earlier]", TRange.CreateFinite(lower, earlier, startInclusive: true, endInclusive: true), TRange.CreateFinite(low, high, startInclusive: true, endInclusive: true)),
            ("[low,)", TRange.CreateUnboundedEnd(low, startInclusive: true), TRange.CreateFinite(lower, earlier, startInclusive: true, endInclusive: false)),
            ("[lower,earlier) alone", TRange.CreateFinite(lower, earlier, startInclusive: true, endInclusive: false), TRange.Empty),
            ("(,high)", TRange.CreateUnboundedStart(high, endInclusive: false), TRange.Empty),
            ("(,)", TRange.Infinite, TRange.Empty),
            ("empty", TRange.Empty, TRange.Empty)
        ];
    }

    /// <summary>A setter's value, by the form it reaches the statement in.</summary>
    internal sealed record Source<TRange, T>(
        string Name,
        Func<TRange, RangeSet<TRange, T>, Action<UpdateSettersBuilder<SessionTextRow<TRange, T>>>> Setters,
        bool Joined = false)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>;

    internal static Source<TRange, T>[] Sources<TRange, T>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        =>
        [
            new("a value", (range, set) => s => s.SetProperty(r => r.Doc.Range, range).SetProperty(r => r.Doc.Set, set)),
            new("a captured variable", (range, set) => s => s.SetProperty(r => r.Doc.Range, r => range).SetProperty(r => r.Doc.Set, r => set)),
            new("EF.Constant", (range, set) => s => s.SetProperty(r => r.Doc.Range, r => EF.Constant(range)).SetProperty(r => r.Doc.Set, r => EF.Constant(set))),
            new("a column", (_, _) => s => s.SetProperty(r => r.Doc.Range, r => r.Range).SetProperty(r => r.Doc.Set, r => r.Set)),
            new("a condition over columns", (_, _) => s => s.SetProperty(r => r.Doc.Range, r => r.Id > 0 ? r.Range : r.RangeElse)
                                                             .SetProperty(r => r.Doc.Set, r => r.Id > 0 ? r.Set : r.SetElse)),
            new("an operator's result", (_, _) => s => s.SetProperty(r => r.Doc.Range, r => r.Range.Intersect(r.Range))
                                                         .SetProperty(r => r.Doc.Set, r => r.Set.Union(r.SetElse).Except(r.SetElse).Union(r.Set))),
            new("a joined row's column", (_, _) => _ => { }, Joined: true),
            new("a JSON-to-JSON copy", (_, _) => s => s.SetProperty(r => r.Doc.Range, r => r.Saved.Range).SetProperty(r => r.Doc.Set, r => r.Saved.Set))
        ];

    internal static Type RowType(Type range, Type element)
        => typeof(SessionTextRow<,>).MakeGenericType(range, element);

    private static readonly ConcurrentDictionary<string, string> Databases = new();

    private static string Database(Setting setting)
        => "valueranges_session_" + (Settings.ToList().IndexOf(setting)).ToString(CultureInfo.InvariantCulture);

    private static async Task<string> Create(Setting setting)
    {
        var name   = Database(setting);
        var server = ContainerLifecycle.ServerConnectionString!;
        await using (var admin = new NpgsqlConnection(server))
        {
            await admin.OpenAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) await create.ExecuteNonQueryAsync();
            foreach (var assignment in setting.Assignments)
            {
                await using var alter = new NpgsqlCommand($"ALTER DATABASE {name} SET {assignment}", admin);
                await alter.ExecuteNonQueryAsync();
            }
        }

        // A pool of its own per database, small, and dropped with it.
        var connectionString = new NpgsqlConnectionStringBuilder(server) { Database = name, MaxPoolSize = 4 }.ConnectionString;
        Databases[name] = connectionString;
        await using var context = new SessionTextDbContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        return connectionString;
    }

    [ClassCleanup]
    public static async Task DropDatabases()
    {
        if (ContainerLifecycle.ServerConnectionString is not { } server) return;
        foreach (var connectionString in Databases.Values) await SessionGrid.Drop(server, connectionString);
        await SessionGrid.RequireNoneLeft(server, [.. Databases.Keys]);
    }

    public static IEnumerable<object[]> EverySetting => Settings.Select(setting => new object[] { setting.Name });

    /// <summary>
    /// Every cell under one setting: the statement stores the text PostgreSQL prints for the value under ISO, UTC and
    /// the default float digits, the row loads, and it loads as the value written. A float range that the session
    /// would round is refused, and only there.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(EverySetting))]
    public async Task ExecuteUpdate_StoresTheSameText_WhateverTheSessionSays(string name)
    {
        ContainerLifecycle.RequireServer();
        RangeCensus.AssertReachedEveryUnion(FuzzTypes.Ranges.Select(t => t.Range), nameof(ExecuteUpdate_StoresTheSameText_WhateverTheSessionSays));

        var setting          = Settings.Single(s => s.Name == name);
        var connectionString = await Create(setting);
        await RequireSession(setting, connectionString);

        var sweep = typeof(SessionTextGridTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!;
        var cells = 0;
        var lines = new List<string>();
        foreach (var (range, element) in FuzzTypes.Ranges)
        {
            var (count, failed) = await (Task<(int, List<string>)>)sweep
               .MakeGenericMethod(range, element)
               .Invoke(null, [setting, connectionString])!;
            cells += count;
            lines.AddRange(failed);
        }

        // 13 range types and their sets, 8 shapes, 8 sources.
        Assert.IsGreaterThanOrEqualTo(2 * 13 * 8 * 8, cells, $"the grid ran {cells} cells under {setting}");
        Assert.IsEmpty(lines, $"{lines.Count} of {cells} cells under {setting}:\n{string.Join("\n", lines)}");
    }

    /// <summary>The session EF Core's connection gets is the one the database declares: Npgsql overrides none of it.</summary>
    private static async Task RequireSession(Setting setting, string connectionString)
    {
        await using var context    = new SessionTextDbContext(connectionString);
        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        await connection.OpenAsync();
        foreach (var assignment in setting.Assignments)
        {
            var (key, value) = (assignment.Split('=')[0].Trim(), assignment.Split('=')[1].Trim().Trim('\''));
            await using var show = new NpgsqlCommand($"SHOW {key}", connection);
            Assert.AreEqual(value, (string)(await show.ExecuteScalarAsync())!, $"{key} on EF Core's connection to the database of '{setting}'");
        }
    }

    private static async Task<(int Cells, List<string> Failed)> Sweep<TRange, T>(Setting setting, string connectionString)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var values = Values<TRange, T>();
        var table  = $"\"session_{FuzzTypes.Name(typeof(TRange))}\"";
        var floats = typeof(T) == typeof(double) || typeof(T) == typeof(float);

        await using (var seed = new SessionTextDbContext(connectionString))
        {
            for (var i = 0; i < values.Length; i++)
            {
                var (set, setElse) = (Set<TRange, T>(values[i].Range, values[i].Else), RangeSet<TRange, T>.From([values[i].Else]));
                seed.Add(new SessionTextRow<TRange, T>
                {
                    Id        = i + 1,
                    Doc       = new() { Range = TRange.Empty, Set = RangeSet<TRange, T>.Empty },
                    Saved     = new() { Range = values[i].Range, Set = set },
                    Range     = values[i].Range,
                    RangeElse = values[i].Else,
                    Set       = set,
                    SetElse   = setElse
                });
            }

            await seed.SaveChangesAsync();
        }

        var cells  = 0;
        var failed = new List<string>();
        for (var i = 0; i < values.Length; i++)
        {
            var id    = i + 1;
            var range = values[i].Range;
            var set   = Set<TRange, T>(values[i].Range, values[i].Else);

            // PostgreSQL's own text of the two values under ISO, UTC and the default float digits, and what SaveChanges wrote.
            var (printedRange, printedSet, savedRange, savedSet) = await Printed(connectionString, table, id);

            foreach (var source in Sources<TRange, T>())
            {
                var copy = source.Name == "a JSON-to-JSON copy";
                await Raw(connectionString, $$"""UPDATE {{table}} SET "Doc" = '{"Range":"unset","Set":"unset"}' WHERE "Id" = {{id.ToString(CultureInfo.InvariantCulture)}}""");

                Exception? refused = null;
                try
                {
                    await using var update = new SessionTextDbContext(connectionString);
                    var rows = update.Set<SessionTextRow<TRange, T>>();
                    Assert.AreEqual(1, source.Joined
                        ? await rows.Where(r => r.Id == id)
                                    .Join(rows, r => r.Id, o => o.Id, (r, o) => new { Row = r, Other = o })
                                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Row.Doc.Range, x => x.Other.Range).SetProperty(x => x.Row.Doc.Set, x => x.Other.Set))
                        : await rows.Where(r => r.Id == id).ExecuteUpdateAsync(source.Setters(range, set)));
                }
                catch (Exception error) when (error is not AssertFailedException)
                {
                    refused = error;
                }

                var (storedRange, storedSet) = await Stored(connectionString, table, id);
                (TRange? Range, RangeSet<TRange, T>? Set, Exception? Error) loaded;
                try
                {
                    await using var read = new SessionTextDbContext(connectionString);
                    var doc = (await read.Set<SessionTextRow<TRange, T>>().AsNoTracking().SingleAsync(r => r.Id == id)).Doc;
                    loaded = (doc.Range, doc.Set, null);
                }
                catch (Exception error)
                {
                    loaded = (null, null, error);
                }

                foreach (var (what, stored, expected, wanted, got) in new (string, string?, string?, object, object?)[]
                         {
                             (typeof(TRange).Name, storedRange, copy ? savedRange : printedRange, range, loaded.Range),
                             (typeof(RangeSet<TRange, T>).Name, storedSet, copy ? savedSet : printedSet, set, loaded.Set)
                         })
                {
                    cells++;
                    var cell = $"{what} {values[i].Name} from {source.Name}";

                    // One statement writes both values: it fails exactly where one of them has a bound the session prints as
                    // another number, and then writes nothing.
                    var rounded = !copy && setting.FloatDigits is { } digits && floats
                               && (Rounded<TRange, T>([range], digits) || Rounded<TRange, T>(set, digits));
                    if (refused is not null)
                    {
                        if (!rounded || !IsRoundingRefusal(refused) || stored != "unset")
                            failed.Add($"{cell}: the statement failed with {SessionGrid.Describe(refused)}");
                        continue;
                    }

                    if (rounded)
                    {
                        failed.Add($"{cell}: stored {stored ?? "(null)"}, where a bound prints as another number under {setting}; "
                                 + (loaded.Error is not null ? "the row does not load" : Equals(wanted, got) ? "loads as the value written" : $"loads as another value, {got}"));
                        continue;
                    }

                    // A bound that reads back as itself under fewer digits may be spelled otherwise (1e+13), and loads the same.
                    if (setting.FloatDigits is not null && floats && !copy)
                    {
                        if (loaded.Error is not null)
                            failed.Add($"{cell}: stored {stored}, and the row does not load ({SessionGrid.Describe(loaded.Error)})");
                        else if (!Equals(wanted, got))
                            failed.Add($"{cell}: stored {stored}, which loads as {got}, not as {wanted}");
                        continue;
                    }

                    if (stored != expected)
                        failed.Add($"{cell}: stored {stored ?? "(null)"}, expected {expected ?? "(null)"}; "
                                 + (loaded.Error is not null ? $"the row does not load ({SessionGrid.Describe(loaded.Error)})"
                                    : Equals(wanted, got) ? "loads as the value written" : $"loads as another value, {got}"));
                    else if (loaded.Error is not null)
                        failed.Add($"{cell}: stored {stored}, and the row does not load ({SessionGrid.Describe(loaded.Error)})");
                    else if (!Equals(wanted, got))
                        failed.Add($"{cell}: stored {stored}, which loads as {got}, not as {wanted}");
                }
            }
        }

        return (cells, failed);
    }

    /// <summary>A range set of two ranges where both hold something and are apart, of one otherwise.</summary>
    private static RangeSet<TRange, T> Set<TRange, T>(TRange range, TRange other)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => RangeSet<TRange, T>.From([range, other]);

    /// <summary>
    /// Whether a finite bound of <paramref name="ranges"/> reads back as another number once printed with the
    /// significant digits PostgreSQL uses under <c>extra_float_digits</c> = <paramref name="digits"/>: 15 + it for a
    /// <c>double precision</c>, 6 + it for a <c>real</c>, at least 1 (<c>float8out</c>'s <c>%.*g</c>).
    /// </summary>
    private static bool Rounded<TRange, T>(IEnumerable<TRange> ranges, int digits)
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
        => ranges.SelectMany(BoundsOf<T>).Any(bound => bound switch
        {
            double d => double.Parse(d.ToString("G" + Math.Max(1, 15 + digits).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != d,
            float f  => float.Parse(f.ToString("G" + Math.Max(1, 6 + digits).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != f,
            _        => false
        });

    private static IEnumerable<object> BoundsOf<T>(IRange<T> range)
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (range.LowerBound() is { } lower) yield return lower;
        if (range.UpperBound() is { } upper) yield return upper;
    }

    private static bool IsRoundingRefusal(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is PostgresException { SqlState: PostgresErrorCodes.InvalidTextRepresentation } postgres
             && postgres.MessageText.Contains("extra_float_digits", StringComparison.Ordinal)
             // The type is spelled as C# spells it: a range set is RangeSet<Float64Range, Double> on this line, never RangeSet`2.
             && !postgres.MessageText.Contains('`')) return true;
        return false;
    }

    private static async Task Raw(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(string? Range, string? Set)> Stored(string connectionString, string table, int id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""SELECT "Doc" ->> 'Range', "Doc" ->> 'Set' FROM {table} WHERE "Id" = {id.ToString(CultureInfo.InvariantCulture)}""", connection);
        await using var reader  = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private static async Task<(string Range, string Set, string SavedRange, string SavedSet)> Printed(string connectionString, string table, int id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var set = new NpgsqlCommand("SET DateStyle = 'ISO, MDY'; SET TimeZone = 'UTC'; SET extra_float_digits = 1", connection))
            await set.ExecuteNonQueryAsync();
        await using var command = new NpgsqlCommand(
            $"""SELECT "Range"::text, "Set"::text, "Saved" ->> 'Range', "Saved" ->> 'Set' FROM {table} WHERE "Id" = {id.ToString(CultureInfo.InvariantCulture)}""", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        var printed = (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
        await reader.CloseAsync();
        await using var reset = new NpgsqlCommand("RESET ALL", connection);
        await reset.ExecuteNonQueryAsync();
        return printed;
    }
}

/// <summary>
/// What <c>SessionTextGridTests</c> needs of the SQL guard grid of <c>main</c>, which this line does not have: an error
/// by where it was raised, and a database dropped <c>WITH (FORCE)</c> so no pool leaves a connection on the shared server.
/// </summary>
internal static class SessionGrid
{
    /// <summary>An error by where it was raised: PostgreSQL's code and message, or the type and first line of the exception.</summary>
    public static string Describe(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
            if (inner is PostgresException postgres) return $"PostgreSQL {postgres.SqlState}: {FirstLine(postgres.MessageText)}";

        var unwrapped = error;
        while (unwrapped is TargetInvocationException or AggregateException && unwrapped.InnerException is { } inner) unwrapped = inner;
        return $"{unwrapped.GetType().Name}: {FirstLine(unwrapped.Message)}";
    }

    private static string FirstLine(string message)
    {
        var line = message.Split('\n')[0].Trim();
        return line.Length > 220 ? line[..220] + "…" : line;
    }

    /// <summary>
    /// Drops a database <c>WITH (FORCE)</c>, which ends every connection to it whatever pool holds it: EF Core's data
    /// source and the seed's own pool are both out of <c>NpgsqlConnection.ClearPool</c>'s reach.
    /// </summary>
    public static async Task Drop(string server, string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        await using var admin = new NpgsqlConnection(server);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    /// <summary>Fails when one of <paramref name="databases"/> still exists or a connection to it is still open.</summary>
    public static async Task RequireNoneLeft(string server, IReadOnlyCollection<string> databases)
    {
        await using var admin = new NpgsqlConnection(server);
        await admin.OpenAsync();
        await using var count = new NpgsqlCommand(
            """
            SELECT datname || ' exists' FROM pg_database WHERE datname = ANY(@names)
            UNION ALL
            SELECT datname || ' holds ' || count(*) || ' connections' FROM pg_stat_activity WHERE datname = ANY(@names) GROUP BY datname
            """, admin);
        count.Parameters.AddWithValue("names", databases.ToArray());
        var left = new List<string>();
        await using (var reader = await count.ExecuteReaderAsync())
            while (await reader.ReadAsync()) left.Add(reader.GetString(0));
        Assert.IsEmpty(left, $"of the session grid's {databases.Count} databases: {string.Join("; ", left)}");
    }
}
