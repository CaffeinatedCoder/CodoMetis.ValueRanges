using System.Linq.Expressions;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A step of a bound, <c>UpperBound()!.Value.AddDays(1)</c>, beside the values 10.8.0 took: a <see cref="DateTime"/> of
/// <see cref="DateTimeKind.Utc"/> as a parameter, a constant, <c>DateTime.UtcNow</c> and in a list, a
/// <see cref="DateTimeOffset"/> with an offset, and a <c>timestamptz</c> column, in a filter, <c>ExecuteDelete</c> and
/// <c>ExecuteUpdate</c>. Each answers as memory does in a UTC session, as in 10.8.0 (pre-tag review of 10.9.0, #1054).
/// </summary>
/// <remarks>
/// The part translator packed the step with the mapping Npgsql gives it, its own <c>timestamp</c> mapping, which refuses
/// those values while the query is translated or its parameters are bound; 10.8.0 left the step with the library's element
/// mapping, as the bound itself has. <see cref="DatePartReleaseParityTests"/> could not see it: its parameters are of
/// <see cref="DateTimeKind.Unspecified"/>. The rows are ordinary values, so every answer is 10.8.0's too.
/// </remarks>
[TestClass]
public sealed class BoundStepOperandParityTests
{
    private static readonly DateTime Utc = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTimeOffset Offset = new(2026, 6, 1, 2, 0, 0, TimeSpan.FromHours(2));

    [TestMethod]
    [DataRow(false, DisplayName = "the core plugin")]
    [DataRow(true, DisplayName = "with the NodaTime plugin")]
    public void AStepOfABound_BesideAUtcValue_AnOffsetOrATimestamptzColumn_AnswersAsMemory(bool noda)
    {
        ContainerLifecycle.RequireServer();
        var connection = Create(noda);
        List<StepRow> rows;
        using (var db = new StepDb(connection, noda)) rows = [.. db.Rows.AsNoTracking().OrderBy(r => r.Id)];

        var utcs      = new List<DateTime> { new(2026, 12, 6, 9, 0, 15, DateTimeKind.Utc), new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        var offsets   = new List<DateTimeOffset> { new(2026, 12, 6, 11, 0, 15, TimeSpan.FromHours(2)) };
        var failures  = new List<string>();

        void Asked(string name, Expression<Func<StepRow, bool>> question, Func<StepRow, bool>? inMemory = null)
        {
            var memory = string.Join(',', rows.Where(inMemory ?? question.Compile()).Select(r => r.Id));
            string answer;
            try
            {
                using var db = new StepDb(connection, noda);
                answer = string.Join(',', db.Rows.Where(question).OrderBy(r => r.Id).Select(r => r.Id).ToList());
            }
            catch (Exception e) when (e is not AssertFailedException)
            {
                answer = e.GetType().Name + " " + e.Message.Split('\n')[0];
            }

            if (answer != memory) failures.Add($"{name}: memory [{memory}], the query [{answer}]");
        }

        Asked("a day on < a UTC parameter", r => r.Slot.UpperBound()!.Value.AddDays(1) < Utc);
        Asked("two hours on < DateTime.UtcNow", r => r.Slot.UpperBound()!.Value.AddHours(2) < DateTime.UtcNow);
        Asked("a day on < EF.Constant of a UTC value", r => r.Slot.UpperBound()!.Value.AddDays(1) < EF.Constant(Utc), r => r.Slot.UpperBound()!.Value.AddDays(1) < Utc);
        Asked("a list of UTC values contains a day on", r => utcs.Contains(r.Slot.UpperBound()!.Value.AddDays(1)));
        Asked("an inline list contains a day on", r => new[] { new DateTime(2026, 4, 1), new DateTime(2026, 12, 6, 9, 0, 15) }.Contains(r.Slot.UpperBound()!.Value.AddDays(1)));
        Asked("a day on > a timestamptz column", r => r.Slot.UpperBound()!.Value.AddDays(1) > r.Stamp);
        Asked("a day on, or a UTC parameter, == the parameter", r => (r.N > 0 ? r.Slot.UpperBound()!.Value.AddDays(1) : Utc) == Utc);
        Asked("a day on == the lower bound a day on, or < a UTC parameter",
            r => r.Slot.UpperBound()!.Value.AddDays(1) == r.Slot.LowerBound()!.Value.AddDays(1) || r.Slot.UpperBound()!.Value.AddDays(1) < Utc);
        Asked("an offset bound a day on < a parameter with an offset", r => r.Moment.UpperBound()!.Value.AddDays(1) < Offset);
        Asked("a list with an offset contains an offset bound a day on", r => offsets.Contains(r.Moment.UpperBound()!.Value.AddDays(1)));

        // ExecuteDelete and ExecuteUpdate, undone: the rows are every method's.
        var deleted = rows.Count(r => r.Slot.UpperBound()!.Value.AddDays(30) < Utc);
        try
        {
            using var db = new StepDb(connection, noda);
            using var transaction = db.Database.BeginTransaction();
            var count = db.Rows.Where(r => r.Slot.UpperBound()!.Value.AddDays(30) < Utc).ExecuteDelete();
            if (count != deleted) failures.Add($"ExecuteDelete where thirty days on < a UTC parameter: memory deletes {deleted}, the query {count}");
            transaction.Rollback();
        }
        catch (Exception e) when (e is not AssertFailedException)
        {
            failures.Add($"ExecuteDelete where thirty days on < a UTC parameter: memory deletes {deleted}, the query [{e.GetType().Name} {e.Message.Split('\n')[0]}]");
        }

        var written = string.Join(',', rows.Select(r => r.Slot.UpperBound()!.Value.AddDays(1).Ticks));
        try
        {
            using var db = new StepDb(connection, noda);
            using var transaction = db.Database.BeginTransaction();
            db.Rows.ExecuteUpdate(s => s.SetProperty(r => r.Stamp, r => r.Slot.UpperBound()!.Value.AddDays(1)));
            var read = string.Join(',', db.Rows.AsNoTracking().OrderBy(r => r.Id).Select(r => r.Stamp).ToList().Select(stamp => stamp.Ticks));
            if (read != written) failures.Add($"ExecuteUpdate of a day on into a timestamptz column: memory [{written}], the column [{read}]");
            transaction.Rollback();
        }
        catch (Exception e) when (e is not AssertFailedException)
        {
            failures.Add($"ExecuteUpdate of a day on into a timestamptz column: memory [{written}], the query [{e.GetType().Name} {e.Message.Split('\n')[0]}]");
        }

        Assert.IsEmpty(failures, $"{failures.Count} questions about a step of a bound do not answer as memory does:\n" + string.Join('\n', failures));
    }

    /// <summary>A database of its own per plugin, in a UTC session: a timestamptz column is compared by the session's zone (#1055).</summary>
    private static string Create(bool noda)
    {
        var database = "valueranges_bound_step_" + (noda ? "noda" : "core");
        using (var admin = new NpgsqlConnection(ContainerLifecycle.ServerConnectionString))
        {
            admin.Open();
            using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", admin);
            drop.ExecuteNonQuery();
        }

        // Not pooled: a rerun drops this database by force, and a pooled connection to it would be handed out dead.
        var connection = new NpgsqlConnectionStringBuilder(ContainerLifecycle.ServerConnectionString) { Database = database, Timezone = "UTC", Pooling = false }.ConnectionString;
        using var db = new StepDb(connection, noda);
        db.Database.EnsureCreated();

        static DateTime T(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) => new(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        void Add(int id, DateTime lower, DateTime upper, int n) => db.Add(new StepRow
        {
            Id = id, N = n,
            Slot   = DateTimeRange.CreateFinite(lower, upper),
            Moment = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(lower, TimeSpan.Zero), new DateTimeOffset(upper, TimeSpan.Zero)),
            Stamp  = DateTime.SpecifyKind(upper, DateTimeKind.Utc)
        });

        Add(1, T(2026, 1, 10, 8), T(2026, 3, 31, 12, 0, 30), 1);
        Add(2, T(2026, 2, 1), T(2026, 12, 5, 9, 0, 15), 0);
        Add(3, T(2026, 5, 31), T(2026, 5, 31, 23), 1);
        Add(4, T(2030, 1, 1), T(2031, 1, 1), 1);
        db.SaveChanges();
        return connection;
    }
}

public sealed class StepRow
{
    public int Id { get; set; }
    public int N { get; set; }
    public DateTimeRange Slot { get; set; } = null!;
    public DateTimeOffsetRange Moment { get; set; } = null!;

    /// <summary>A <c>timestamptz</c> column, Npgsql's default for a <see cref="DateTime"/>.</summary>
    public DateTime Stamp { get; set; }
}

public sealed class StepDb(string connection, bool noda) : DbContext
{
    public DbSet<StepRow> Rows => Set<StepRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
        => options.UseNpgsql(connection, npgsql => { if (noda) npgsql.UseValueRangesNodaTime(); else npgsql.UseValueRanges(); });

    protected override void OnModelCreating(ModelBuilder model) => model.Entity<StepRow>(e => e.Property(r => r.Id).ValueGeneratedNever());
}
