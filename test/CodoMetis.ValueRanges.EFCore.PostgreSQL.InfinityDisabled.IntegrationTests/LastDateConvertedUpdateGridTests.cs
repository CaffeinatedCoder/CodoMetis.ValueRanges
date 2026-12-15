using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// The family of #910: a value <c>ExecuteUpdate</c> writes that is not a range type of the library but is stored as a
/// date range, crossed over what it is (a class, a record struct, a nullable struct, a list converted to a range set,
/// Npgsql's <c>NpgsqlRange&lt;DateOnly&gt;</c> and an array of it), how it arrives (a parameter, <c>EF.Constant</c>, in
/// the arm of a <c>CASE</c> that is taken and one that is not, <c>null</c>) and where it goes (a column, a nullable
/// column, a domain over <c>daterange</c>). A converted property inside a JSON column cannot be saved at all yet (#892),
/// so it is not a target here.
/// </summary>
/// <remarks>
/// With <c>Npgsql.DisableDateTimeInfinityConversions</c> set, a value that ends on the last day is refused before the
/// statement runs (<c>InvalidOperationException</c>), as <c>SaveChanges</c> refuses it: the guide's "ExecuteUpdate throws
/// the same exception when you set a column to such a value", "for a value anywhere else in the setter that is written as
/// it is". No cell may write a row that does not load. A value that ends earlier is written and loads as it is.
/// </remarks>
[TestClass]
public sealed class LastDateConvertedUpdateGridTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly Week  = Start.AddDays(6);

    private const string RefusedBefore = "refused before it runs";
    private const string Loads         = "written; loads";

    [TestMethod]
    public async Task EveryConvertedValue_EndingOnTheLastDay_IsRefusedBeforeTheStatementRuns_AndNoRowIsLeftUnreadable()
    {
        ContainerLifecycle.RequireDatabase();
        await GridContext.EnsureTable();

        var failures = new List<string>();
        var statements = 0;
        var cannotWrite = 0;

        async Task Cells<T>(string target, Expression<Func<GridRow, T>> property, T last, T earlier, bool nullable = false)
        {
            foreach (var (value, isLast) in nullable ? [(last, true), (earlier, false), (default(T)!, false)] : new[] { (last, true), (earlier, false) })
            foreach (var (arrival, setter) in Arrivals(property, value))
            {
                statements++;
                var taken = arrival != "a CASE arm not taken";
                var expected = isLast ? RefusedBefore : Loads;
                var (outcome, stored) = await Outcome(property, setter);
                if (outcome == Loads && Text(stored) != Text(taken ? value : Seed(property)))
                    outcome = $"written; loads {Text(stored)}";
                // Npgsql inlines a range constant through the range mapping's subtype, which a domain store type has none
                // of: NpgsqlRangeTypeMapping.GenerateEmbeddedNonNullSqlLiteral throws before any guard of this package runs.
                if (target.Contains("domain", StringComparison.Ordinal) && arrival == "EF.Constant" && outcome.StartsWith("NullReferenceException", StringComparison.Ordinal))
                {
                    cannotWrite++;
                    continue;
                }

                if (outcome != expected)
                    failures.Add($"{target} | {Text(value)} | {arrival} | {outcome} | expected {expected}");
            }
        }

        await Cells("a class, column", r => r.C, Last(), Earlier());
        await Cells("a class, nullable column", r => r.NC, Last(), Earlier(), nullable: true);
        await Cells("a record struct, column", r => r.S, LastS(), EarlierS());
        await Cells("a nullable record struct, nullable column", r => r.NS, (WinS?)LastS(), (WinS?)EarlierS(), nullable: true);
        await Cells("a list converted to a range set", r => r.L, new Windows([new Window(Start, Week), Last()]), new Windows([new Window(Start, Week)]));
        await Cells("NpgsqlRange<DateOnly>", r => r.R, new NpgsqlRange<DateOnly>(Start, DateOnly.MaxValue), new NpgsqlRange<DateOnly>(Start, Week));
        await Cells("NpgsqlRange<DateOnly>[] in a datemultirange", r => r.RA,
                    [new NpgsqlRange<DateOnly>(Start, Week), new NpgsqlRange<DateOnly>(Start.AddDays(30), DateOnly.MaxValue)], [new NpgsqlRange<DateOnly>(Start, Week)]);
        await Cells("a class converted to NpgsqlRange<DateOnly>, domain over daterange", r => r.D, Last(), Earlier());

        Console.WriteLine($"Converted last-day grid: {statements} statements, {cannotWrite} Npgsql cannot inline, {failures.Count} disagreements");
        Assert.IsEmpty(failures, $"{failures.Count} of {statements} statements:\n{string.Join("\n", failures)}");
    }

    private static Window Last() => new(Start, DateOnly.MaxValue);
    private static Window Earlier() => new(Start, Week.AddDays(1));
    private static WinS LastS() => new(Start, DateOnly.MaxValue);
    private static WinS EarlierS() => new(Start, Week.AddDays(1));

    /// <summary>The value the seeded row holds in the property.</summary>
    private static object? Seed<T>(Expression<Func<GridRow, T>> property) => property.Compile()(new GridRow { Id = 1 });

    /// <summary>The ways the value reaches the setter.</summary>
    private static IEnumerable<(string, Expression<Func<GridRow, T>>)> Arrivals<T>(Expression<Func<GridRow, T>> property, T value)
    {
        var r = property.Parameters[0];
        var held = ((Expression<Func<GridRow, T>>)(x => value)).Body;
        var id = Expression.Property(r, nameof(GridRow.Id));
        yield return ("a parameter", Expression.Lambda<Func<GridRow, T>>(held, r));
        yield return ("EF.Constant", Expression.Lambda<Func<GridRow, T>>(Expression.Call(typeof(EF), nameof(EF.Constant), [typeof(T)], held), r));
        yield return ("a CASE arm taken", Expression.Lambda<Func<GridRow, T>>(Expression.Condition(Expression.GreaterThan(id, Expression.Constant(0)), held, property.Body), r));
        yield return ("a CASE arm not taken", Expression.Lambda<Func<GridRow, T>>(Expression.Condition(Expression.LessThan(id, Expression.Constant(0)), held, property.Body), r));
    }

    /// <summary>What the statement did to row 1, read back before its transaction is rolled back.</summary>
    private static async Task<(string, object?)> Outcome<T>(Expression<Func<GridRow, T>> property, Expression<Func<GridRow, T>> value)
    {
        await using var context = new GridContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            await context.Rows.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(property, value));
        }
        catch (InvalidOperationException refused) when (refused.Message.Contains("ends inclusively on the last date", StringComparison.Ordinal))
        {
            return (RefusedBefore, null);
        }
        catch (Exception error)
        {
            var inner = error;
            while (inner.InnerException is not null) inner = inner.InnerException;
            return (inner is PostgresException { SqlState: PostgresErrorCodes.InvalidTextRepresentation } server && server.MessageText.Contains("last day", StringComparison.Ordinal)
                        ? "refused by the server"
                        : $"{inner.GetType().Name}: {inner.Message.Split('\n')[0]} at {inner.StackTrace?.Split('\n')[0].Trim()}", null);
        }

        try
        {
            var row = await context.Rows.AsNoTracking().SingleAsync(r => r.Id == 1);
            return (Loads, property.Compile()(row));
        }
        catch (Exception)
        {
            return ("written; the row does not load", null);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static string Text(object? value)
        => value switch
        {
            null => "null",
            System.Collections.IEnumerable items and not string => "{" + string.Join(",", items.Cast<object?>().Select(Text)) + "}",
            Windows windows => Text(windows.Items),
            // PostgreSQL stores [a,b] as [a,b+1), which Npgsql reads as it is: the same days, compared as such.
            NpgsqlRange<DateOnly> range => range.IsEmpty ? "empty"
                : $"[{(range.LowerBoundInfinite ? "" : (range.LowerBoundIsInclusive ? range.LowerBound : range.LowerBound.AddDays(1)).ToString("O", System.Globalization.CultureInfo.InvariantCulture))},"
                + $"{(range.UpperBoundInfinite ? "" : range.UpperBoundIsInclusive && range.UpperBound == DateOnly.MaxValue ? "10000-01-01" : (range.UpperBoundIsInclusive ? range.UpperBound.AddDays(1) : range.UpperBound).ToString("O", System.Globalization.CultureInfo.InvariantCulture))})",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""
        };

    public sealed record Window(DateOnly From, DateOnly To);

    public readonly record struct WinS(DateOnly From, DateOnly To);

    public sealed record Windows(Window[] Items)
    {
        public override string ToString() => Text(Items);
    }

    public sealed class GridRow
    {
        public int Id { get; set; }
        public Window C { get; set; } = new(Start, Week);
        public Window? NC { get; set; } = new(Start, Week);
        public WinS S { get; set; } = new(Start, Week);
        public WinS? NS { get; set; } = new WinS(Start, Week);
        public Windows L { get; set; } = new([new Window(Start, Week)]);
        public NpgsqlRange<DateOnly> R { get; set; } = new(Start, Week);
        public NpgsqlRange<DateOnly>[] RA { get; set; } = [new(Start, Week)];
        public Window D { get; set; } = new(Start, Week);
    }

    private sealed class GridContext : DbContext
    {
        public DbSet<GridRow> Rows => Set<GridRow>();

        private static readonly Lazy<Task> s_table = new(CreateTable);

        public static Task EnsureTable() => s_table.Value;

        private static async Task CreateTable()
        {
            await using var context = new GridContext();
            await context.Database.ExecuteSqlRawAsync(
                """
                DO $$ BEGIN
                    CREATE DOMAIN daterange_grid_dom AS daterange;
                EXCEPTION WHEN duplicate_object THEN NULL; END $$;
                DROP TABLE IF EXISTS last_date_converted_grid;
                CREATE TABLE last_date_converted_grid ("Id" integer PRIMARY KEY, "C" daterange NOT NULL, "NC" daterange,
                    "S" daterange NOT NULL, "NS" daterange, "L" datemultirange NOT NULL, "R" daterange NOT NULL,
                    "RA" datemultirange NOT NULL, "D" daterange_grid_dom NOT NULL);
                """);
            context.Rows.Add(new GridRow { Id = 1 });
            await context.SaveChangesAsync();
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(ContainerLifecycle.ConnectionString!, npgsql => npgsql.UseValueRangesNodaTime());

        private static DateRange Range(DateOnly from, DateOnly to) => DateRange.CreateFinite(from, to, true, true);

        private static readonly ValueConverter<Window, DateRange> ToWindow
            = new(v => Range(v.From, v.To), v => new Window(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<GridRow>(row =>
            {
                row.ToTable("last_date_converted_grid");
                row.Property(r => r.Id).ValueGeneratedNever();
                row.Property(r => r.C).HasConversion(ToWindow).HasColumnType("daterange");
                row.Property(r => r.NC).HasConversion(ToWindow!).HasColumnType("daterange");
                row.Property(r => r.S).HasConversion(new ValueConverter<WinS, DateRange>(
                    v => Range(v.From, v.To), v => new WinS(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End))).HasColumnType("daterange");
                row.Property(r => r.NS).HasConversion(new ValueConverter<WinS, DateRange>(
                    v => Range(v.From, v.To), v => new WinS(((DateRange.Finite)v).Start, ((DateRange.Finite)v).End))).HasColumnType("daterange");
                row.Property(r => r.L).HasConversion(new ValueConverter<Windows, RangeSet<DateRange, DateOnly>>(
                    v => RangeSet<DateRange, DateOnly>.From(v.Items.Select(w => Range(w.From, w.To))),
                    v => new Windows(v.Select(d => new Window(((DateRange.Finite)d).Start, ((DateRange.Finite)d).End)).ToArray()))).HasColumnType("datemultirange");
                row.Property(r => r.R).HasColumnType("daterange");
                row.Property(r => r.RA).HasColumnType("datemultirange");
                // The library's mapping takes no domain; a consumer converts to Npgsql's range for one.
                row.Property(r => r.D).HasConversion(new ValueConverter<Window, NpgsqlRange<DateOnly>>(
                    v => new NpgsqlRange<DateOnly>(v.From, true, v.To, true), v => new Window(v.LowerBound, v.UpperBound.AddDays(-1)))).HasColumnType("daterange_grid_dom");
            });
    }
}
