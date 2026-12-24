using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Three forms of a final <c>Select</c> that 10.8.0 computed in memory, because it could not translate a part of a bound, and
/// whose SQL does not give memory's answer: <c>Second</c>, which Npgsql rounds; a date built from parts,
/// <c>new DateTime(bound.Year, bound.Month, 1)</c>, which the NodaTime plugin cannot read back once another member follows;
/// and a date joined to a text with <c>+</c>, which is PostgreSQL's text in SQL. Each answers as memory does on ordinary
/// rows, as in 10.8.0 (pre-tag review of 10.9.0, #1054).
/// </summary>
/// <remarks>
/// Every question here answers as memory does in 10.8.0: the class was run against the <c>v10.8.0</c> tag before the fix was
/// written. <see cref="DatePartReleaseParityTests"/> could not see the three forms: its rows hold whole seconds, and its grid
/// has no constructor and no <c>+</c> with a text.
/// </remarks>
// It sets the current culture, which a date's text is written in.
[TestClass]
[DoNotParallelize]
public sealed class DatePartFinalSelectParityTests
{
    [TestMethod]
    [DataRow(false, DisplayName = "the core plugin")]
    [DataRow(true, DisplayName = "with the NodaTime plugin")]
    public void SecondADateFromPartsAndADateInAText_InAFinalSelect_AnswerAsMemory(bool noda)
    {
        ContainerLifecycle.RequireServer();
        var culture = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
        try
        {
            var connection = Create(noda);
            List<SelectRow> rows;
            using (var db = new SelectDb(connection, noda)) rows = [.. db.Rows.AsNoTracking().OrderBy(r => r.Id)];
            var failures = new List<string>();

            void Asked<T>(string name, Expression<Func<SelectRow, T>> part)
            {
                var inMemory = part.Compile();
                var memory   = string.Join(" | ", rows.Select(r => Text(inMemory(r))));
                string answer;
                try
                {
                    using var db = new SelectDb(connection, noda);
                    answer = string.Join(" | ", db.Rows.OrderBy(r => r.Id).Select(part).ToList().Select(v => Text(v)));
                }
                catch (Exception e) when (e is not AssertFailedException)
                {
                    answer = e.GetType().Name + " " + e.Message.Split('\n')[0];
                }

                if (answer != memory) failures.Add($"{name}: memory [{memory}], the query [{answer}]");
            }

            // Second: Npgsql writes date_part('second', …)::int, which rounds 30.75 to 31.
            Asked("Second of a bound", r => r.Slot.UpperBound()!.Value.Second);
            Asked("Second of a bound's date and a fraction on", r => r.Slot.UpperBound()!.Value.Date.AddSeconds(0.75).Second);
            Asked("Second of a bound a day on", r => r.Slot.UpperBound()!.Value.AddDays(1).Second);
            Asked("Second of an offset bound", r => r.Moment.UpperBound()!.Value.Second);
            Asked("Second of the time of a bound", r => TimeOnly.FromDateTime(r.Slot.UpperBound()!.Value).Second);
            Asked("Second of a bound, as a nullable", r => (int?)r.Slot.UpperBound()!.Value.Second);
            Asked("Second of a bound in a ?:", r => r.N > 0 ? r.Slot.UpperBound()!.Value.Second : -1);
            Asked("Second and Minute of a bound in one object", r => new { r.Slot.UpperBound()!.Value.Second, r.Slot.UpperBound()!.Value.Minute });

            // A date built from parts of a bound.
            Asked("first of the bound's month", r => new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1));
            Asked("first of the bound's month, a month on", r => new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1).AddMonths(1));
            Asked("last day of the month before the bound's", r => new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1).AddDays(-1));
            Asked("first of the bound's month as a text", r => new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1).ToString());
            Asked("first of the bound's month as a date", r => DateOnly.FromDateTime(new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1)));
            Asked("time of day of the first of the bound's month", r => new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1).TimeOfDay);
            Asked("first of the bound's month a day on, or null", r => r.N > 0 ? (DateTime?)new DateTime(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month, 1).AddDays(1) : null);
            Asked("weekday of the first of the bound's year", r => new DateTime(r.Slot.UpperBound()!.Value.Year, 1, 1).DayOfWeek);
            Asked("a date from parts of two steps", r => new DateTime(r.Slot.UpperBound()!.Value.Date.Year, r.Slot.UpperBound()!.Value.AddMonths(1).Month, 1).AddDays(1));
            Asked("a date from parts of an offset bound", r => new DateTime(r.Moment.UpperBound()!.Value.Year, r.Moment.UpperBound()!.Value.Month, 1).AddMonths(1));
            Asked("first of a date bound's month, a month on", r => new DateOnly(r.Stay.UpperBound()!.Value.Year, r.Stay.UpperBound()!.Value.Month, 1).AddMonths(1));
            Asked("first of a date bound's month at nine", r => new DateOnly(r.Stay.UpperBound()!.Value.Year, r.Stay.UpperBound()!.Value.Month, 1).ToDateTime(new TimeOnly(9, 0)));
            Asked("days in the bound's month", r => DateTime.DaysInMonth(r.Slot.UpperBound()!.Value.Year, r.Slot.UpperBound()!.Value.Month));

            // A date joined to a text with +.
            Asked("text + date of a bound", r => "x" + r.Slot.UpperBound()!.Value.Date);
            Asked("date of a bound + text", r => r.Slot.UpperBound()!.Value.Date + "x");
            Asked("text + a bound", r => "x" + r.Slot.UpperBound()!.Value);
            Asked("text + a bound a day on + text", r => "x" + r.Slot.UpperBound()!.Value.AddDays(1) + "y");
            Asked("text + an offset bound a day on", r => "x" + r.Moment.UpperBound()!.Value.AddDays(1));
            Asked("text + a date bound a day on", r => "x" + r.Stay.UpperBound()!.Value.AddDays(1));
            Asked("text + the date of a bound as a DateOnly", r => "x" + DateOnly.FromDateTime(r.Slot.UpperBound()!.Value));
            Asked("text + the time of a bound", r => "x" + TimeOnly.FromDateTime(r.Slot.UpperBound()!.Value));
            Asked("text + a nullable step of a bound", r => "x" + (r.N > 0 ? (DateTime?)r.Slot.UpperBound()!.Value.Date : null));
            Asked("string.Concat of a text and a date of a bound", r => string.Concat("x", r.Slot.UpperBound()!.Value.Date));
            Asked("ToString() of a bound", r => r.Slot.UpperBound()!.Value.ToString());
            Asked("ToString() of a bound a day on", r => r.Slot.UpperBound()!.Value.AddDays(1).ToString());
            Asked("ToString() of an offset bound a day on", r => r.Moment.UpperBound()!.Value.AddDays(1).ToString());

            if (noda)
            {
                List<NodaSelectRow> nodaRows;
                using (var db = new SelectDb(connection, noda)) nodaRows = [.. db.NodaRows.AsNoTracking().OrderBy(r => r.Id)];

                void AskedOfNoda<T>(string name, Expression<Func<NodaSelectRow, T>> part)
                {
                    var inMemory = part.Compile();
                    var memory   = string.Join(" | ", nodaRows.Select(r => Text(inMemory(r))));
                    string answer;
                    try
                    {
                        using var db = new SelectDb(connection, noda);
                        answer = string.Join(" | ", db.NodaRows.OrderBy(r => r.Id).Select(part).ToList().Select(v => Text(v)));
                    }
                    catch (Exception e) when (e is not AssertFailedException)
                    {
                        answer = e.GetType().Name + " " + e.Message.Split('\n')[0];
                    }

                    if (answer != memory) failures.Add($"{name}: memory [{memory}], the query [{answer}]");
                }

                AskedOfNoda("Second of a LocalDateTime bound", r => r.Call.UpperBound()!.Value.Second);
                AskedOfNoda("Second of an Instant bound in UTC", r => r.At.UpperBound()!.Value.InUtc().Second);
                AskedOfNoda("first of a LocalDate bound's month, a month on", r => new LocalDate(r.Stay.UpperBound()!.Value.Year, r.Stay.UpperBound()!.Value.Month, 1).PlusMonths(1));
                AskedOfNoda("first of a LocalDateTime bound's month, a day on",
                    r => new LocalDateTime(r.Call.UpperBound()!.Value.Year, r.Call.UpperBound()!.Value.Month, 1, 0, 0).PlusDays(1));
                AskedOfNoda("text + a LocalDate bound a day on", r => "x" + r.Stay.UpperBound()!.Value.PlusDays(1));
                AskedOfNoda("text + the date of a LocalDateTime bound", r => "x" + r.Call.UpperBound()!.Value.Date);
            }

            Assert.IsEmpty(failures, $"{failures.Count} parts of a bound in a final Select do not answer as memory does:\n" + string.Join('\n', failures));
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = culture;
        }
    }

    private static string Text(object? value) => value switch
    {
        null                   => "null",
        DateTime time          => time.ToString("O", CultureInfo.InvariantCulture) + "/" + time.Kind,
        DateTimeOffset moment  => moment.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture),
        _                      => value.ToString() ?? ""
    };

    /// <summary>A database of its own per plugin, in a UTC session.</summary>
    private static string Create(bool noda)
    {
        var database = "valueranges_final_select_" + (noda ? "noda" : "core");
        using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
        {
            admin.Open();
            using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", admin);
            drop.ExecuteNonQuery();
        }

        // Not pooled: a rerun drops this database by force, and a pooled connection to it would be handed out dead.
        var connection = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = database, Timezone = "UTC", Pooling = false }.ConnectionString;
        using var db = new SelectDb(connection, noda);
        db.Database.EnsureCreated();

        static DateTime T(int year, int month, int day, int hour = 0, int minute = 0, double second = 0)
            => new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified).AddMilliseconds(second * 1000);
        void Add(int id, DateTime lower, DateTime upper, int n)
        {
            db.Add(new SelectRow
            {
                Id = id, N = n,
                Slot   = DateTimeRange.CreateFinite(lower, upper),
                Moment = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(lower, TimeSpan.Zero), new DateTimeOffset(upper, TimeSpan.Zero)),
                Stay   = DateRange.CreateFinite(DateOnly.FromDateTime(lower), DateOnly.FromDateTime(upper))
            });
            if (noda)
                db.Add(new NodaSelectRow
                {
                    Id = id,
                    Stay = LocalDateRange.CreateFinite(LocalDate.FromDateTime(lower), LocalDate.FromDateTime(upper)),
                    Call = LocalDateTimeRange.CreateFinite(LocalDateTime.FromDateTime(lower), LocalDateTime.FromDateTime(upper)),
                    At   = InstantRange.CreateFinite(Instant.FromDateTimeUtc(DateTime.SpecifyKind(lower, DateTimeKind.Utc)), Instant.FromDateTimeUtc(DateTime.SpecifyKind(upper, DateTimeKind.Utc)))
                });
        }

        // The seconds hold a fraction of a half or more, and a month's last day and a year's last month are among the bounds.
        Add(1, T(2026, 1, 10, 8), T(2026, 3, 31, 12, 0, 30.75), 1);
        Add(2, T(2026, 2, 1), T(2026, 12, 5, 9, 0, 15), 0);
        Add(3, T(2024, 2, 28), T(2024, 2, 29, 23, 59, 59.5), 1);
        Add(4, T(2030, 1, 1), T(2030, 12, 31, 6, 30, 0.999), 1);
        db.SaveChanges();
        return connection;
    }
}

public sealed class SelectRow
{
    public int Id { get; set; }
    public int N { get; set; }
    public DateTimeRange Slot { get; set; } = null!;
    public DateTimeOffsetRange Moment { get; set; } = null!;
    public DateRange Stay { get; set; } = null!;
}

public sealed class NodaSelectRow
{
    public int Id { get; set; }
    public LocalDateRange Stay { get; set; } = null!;
    public LocalDateTimeRange Call { get; set; } = null!;
    public InstantRange At { get; set; } = null!;
}

public sealed class SelectDb(string connection, bool noda) : DbContext
{
    public DbSet<SelectRow> Rows => Set<SelectRow>();

    public DbSet<NodaSelectRow> NodaRows => Set<NodaSelectRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseNpgsql(connection, npgsql => { if (noda) npgsql.UseValueRangesNodaTime(); else npgsql.UseValueRanges(); })
                  // One model per plugin: the NodaTime rows exist only with it.
                  .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, SelectModelKey>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<SelectRow>(e => e.Property(r => r.Id).ValueGeneratedNever());
        if (noda) model.Entity<NodaSelectRow>(e => e.Property(r => r.Id).ValueGeneratedNever());
        else model.Ignore<NodaSelectRow>();
    }

    internal bool Noda => noda;
}

public sealed class SelectModelKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => (context.GetType(), ((SelectDb)context).Noda, designTime);
}
