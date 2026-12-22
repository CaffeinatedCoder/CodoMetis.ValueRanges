using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A question asked of a range's pieces runs as SQL (#652): <c>Any</c>, <c>All</c> and <c>Count</c> over
/// <c>Split(step)</c> become a subquery over <c>generate_series</c> with one row per piece, built as for a set's
/// elements (#95, #94) and a range's values (#651). That the server's answers are memory's is
/// <c>RangeSplitQuestionParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class RangeSplitQuestionTranslationTests
{
    private const string NotPositive = "CASE WHEN 4 <= 0 THEN ( SELECT 'Cannot step through the range (''' || b.\"Seats\"::text || '''): the step must be greater than zero.')::int ";
    private const string Unbounded   = "WHEN lower_inf(b.\"Seats\") OR upper_inf(b.\"Seats\") THEN ( SELECT 'Cannot enumerate an unbounded range (''' || b.\"Seats\"::text || '''): the sequence would not terminate.')::int ";

    [TestMethod]
    public void Any_OverAnIntegerRangesPieces_BuildsEachPieceFromItsBoundary()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.Seats.Split(4).Any(p => p.Contains(13))).Select(b => b.Id));

        Assert.AreEqual(
            "SELECT b.\"Id\" FROM \"Bookings\" AS b WHERE EXISTS ( SELECT 1 FROM generate_series("
          + NotPositive + Unbounded + "ELSE lower(b.\"Seats\") END, upper(b.\"Seats\") - 1, 4) AS ve0(x) "
          + "WHERE CASE WHEN ve0.x::bigint + 4 <= upper(b.\"Seats\") - 1 THEN int4range(ve0.x, (ve0.x + 4) - 1, '[]') "
          + "ELSE int4range(ve0.x, upper(b.\"Seats\") - 1, '[]') END @> 13)",
            sql,
            "the next boundary is compared in bigint, where it cannot overflow, and the last piece ends on the range's last value");
    }

    /// <summary>
    /// PostgreSQL evaluates the arguments of <c>generate_series</c> while planning, so a message without a column would
    /// fail for every row. A scalar subquery is never evaluated there. The server's answers are
    /// <c>ConstantRangeStepParityTests</c>' (integration) to show.
    /// </summary>
    [TestMethod]
    public void AConstantRange_CutByAStepFromTheRow_RaisesThroughASubquery()
    {
        var pieces = Sql(db => db.Bookings.Select(b => Int32Range.CreateFinite(0, 20, true, false).Split(b.Id).Count()));
        var values = Sql(db => db.Bookings.Select(b => Int32Range.CreateFinite(0, 20, true, false).Values(b.Id).Count()));
        var prices = Sql(db => db.Bookings.Select(b => DecimalRange.CreateFinite(0m, 20m, true, false).Split(b.Id + 1.5m).Count()));

        foreach (var (sql, raises) in new[] { (pieces, 2), (values, 2), (prices, 3) })
        {
            Assert.AreEqual(raises, sql.Split("( SELECT 'Cannot ").Length - 1, sql);
            Assert.DoesNotContain("CAST('Cannot ", sql);
        }
    }

    [TestMethod]
    public void ABigintRange_ComparesTheNextBoundaryInNumeric()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Tickets.Split(10L).LongCount(p => p.Contains(5L))));

        StringAssert.Contains(sql, "WHERE CASE WHEN ve0.x::numeric + 10 <= upper(b.\"Tickets\") - 1 THEN int8range(");
    }

    [TestMethod]
    public void LongCount_ReadsTheCountAsTheBigintItIs()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Tickets.Split(1L).LongCount()));

        StringAssert.Contains(sql, "SELECT count(*) FROM generate_series(");
        Assert.DoesNotContain(")::int", sql, "an integer cast overflows past 2,147,483,647 pieces (#739)");
    }

    [TestMethod]
    public void ADateRange_EndsEachPieceOnTheDayBefore_AsMemoryStoresIt()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Period.Split(7).Count(p => p.Contains(new DateOnly(2026, 6, 1)))));

        StringAssert.Contains(sql, "LEAST(7, 8000000) * INTERVAL '1 day') AS ve0(x) WHERE CASE WHEN ve0.x + LEAST(7, 8000000) * INTERVAL '1 day' <= CAST(");
        StringAssert.Contains(
            sql,
            "THEN daterange(CASE WHEN ve0.x = DATE '0001-01-02' - 1 THEN DATE '-infinity' WHEN ve0.x = DATE '9999-12-30' + 1 THEN DATE 'infinity' ELSE ve0.x::date END, "
          + "CASE WHEN (ve0.x + LEAST(7, 8000000) * INTERVAL '1 day') - INTERVAL '1 day' = DATE '0001-01-02' - 1 THEN DATE '-infinity'",
            "a piece's last day is read as memory reads it: 0001-01-01 is -infinity");
    }

    [TestMethod]
    public void ATimestampRange_StepsByHoursAndSeconds_BoundAsTicks()
    {
        var step = TimeSpan.FromMinutes(30);
        var sql  = Sql(db => db.Bookings.Select(b => b.InstantTime.Split(step).Any()));

        const string start = "CASE WHEN lower(b.\"InstantTime\") = TIMESTAMPTZ '-infinity' THEN TIMESTAMPTZ '0001-01-01 00:00:00+00' "
                           + "WHEN lower(b.\"InstantTime\") = TIMESTAMPTZ 'infinity' THEN TIMESTAMPTZ '10000-01-01 00:00:00+00' ELSE lower(b.\"InstantTime\") END";
        const string stop  = "CASE WHEN upper(b.\"InstantTime\") = TIMESTAMPTZ '-infinity' THEN TIMESTAMPTZ '0001-01-01 00:00:00+00' "
                           + "WHEN upper(b.\"InstantTime\") = TIMESTAMPTZ 'infinity' THEN TIMESTAMPTZ '10000-01-01 00:00:00+00' ELSE upper(b.\"InstantTime\") END";
        const string raise = "( SELECT 'Cannot split the range (''' || b.\"InstantTime\"::text || '''";
        Assert.AreEqual(
            "-- @step='18000000000' SELECT EXISTS ( SELECT 1 FROM generate_series("
          + "CASE WHEN @step::numeric <= 0.0 THEN " + raise + "): the step must be greater than zero.')::timestamptz "
          + "WHEN @step::numeric % 10.0 <> 0.0 THEN " + raise + ") in the database: the step is not a whole number of microseconds, which PostgreSQL cannot hold.')::timestamptz "
          + "WHEN lower_inf(b.\"InstantTime\") OR upper_inf(b.\"InstantTime\") THEN ( SELECT 'Cannot split an unbounded range (''' || b.\"InstantTime\"::text || '''): the sequence would not terminate.')::timestamptz "
          + "ELSE " + start + " END, " + stop + ", "
          + "make_interval(0, 0, 0, 0, LEAST(GREATEST(floor((@step::numeric / 10.0) / 3600000000.0), 0.0), 2000000000.0)::int, 0, CAST(((@step::numeric / 10.0) % 3600000000.0) / 1000000.0 AS double precision))) AS ve0(x) "
          + "WHERE COALESCE(ve0.x < " + stop + " OR ve0.x = " + start + ", TRUE)) FROM \"Bookings\" AS b",
            sql,
            "the step is its ticks, an interval of hours and seconds, never days, and the series stops before where the range does; "
          + "both bounds read -infinity as the first value, so [-infinity,-infinity] is one piece (#742)");
    }

    [TestMethod]
    public void ASpanStepReadFromTheRow_CountsItsTicksInSql_InAFilter()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.LocalTime.Split(b.LocalTime.Length!.Value).Any()).Select(b => b.Id));

        StringAssert.Contains(
            sql,
            "generate_series(CASE WHEN CAST(EXTRACT(epoch FROM CASE WHEN isempty(b.\"LocalTime\") THEN INTERVAL '00:00:00' ",
            "an interval read from the row is counted in ticks in SQL, where a converter cannot bind it (#740)");
        StringAssert.Contains(sql, "upper(b.\"LocalTime\") - lower(b.\"LocalTime\") END) * 10000000.0 AS numeric) <= 0.0 THEN");
        Assert.DoesNotContain("END AS numeric)", sql, "the interval itself is never cast to numeric, which PostgreSQL rejects");
    }

    [TestMethod]
    public void ALengthScaledByANumber_Throws_BeforeAnySqlIsWritten()
    {
        // docs/efcore.md says so (#771, #967): PostgreSQL scales an interval at the microsecond, so it is refused here,
        // ahead of Npgsql's InvalidCastException for the constant (npgsql/efcore.pg#4189).
        var asStep   = Assert.Throws<InvalidOperationException>(() => Sql(db => db.Bookings.Where(b => b.OpeningHours.Split(b.OpeningHours.Length!.Value / 2).Any()).Select(b => b.Id)));
        var inFilter = Assert.Throws<InvalidOperationException>(() => Sql(db => db.Bookings.Where(b => b.LocalTime.Length!.Value * 0.5 > TimeSpan.FromHours(1)).Select(b => b.Id)));

        StringAssert.Contains(asStep.Message, "TimeRange.Length is divided in a query");
        StringAssert.Contains(inFilter.Message, "DateTimeRange.Length is multiplied in a query");
        StringAssert.Contains(inFilter.Message, "scale the TimeSpan in memory");
    }

    [TestMethod]
    public void ALengthPlusASpan_AsAStep_RunsAsSql()
    {
        var sql = Sql(db => db.Bookings.Where(b => b.LocalTime.Split(b.LocalTime.Length!.Value + TimeSpan.FromHours(1)).Any()).Select(b => b.Id));

        StringAssert.Contains(sql, "generate_series(CASE WHEN CAST(EXTRACT(epoch FROM ", "the step is an interval read from the row, counted in ticks");
        StringAssert.Contains(sql, "+ INTERVAL '01:00:00'", "the span added to the length is an interval literal");
    }

    [TestMethod]
    public void ASpanStepReadFromARangeSetsRange_CountsItsTicksInSql()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.OpeningWindows.Any(w => w.Split(w.Length!.Value).Count() > 1)));

        StringAssert.Contains(sql, "generate_series(CASE WHEN CAST(EXTRACT(epoch FROM ", "the outer range's length is an interval, counted in ticks (#740)");
        StringAssert.Contains(sql, ") * 10000000.0 AS numeric) <= 0.0 THEN");
        Assert.DoesNotContain("END AS numeric)", sql, "the interval itself is never cast to numeric, which PostgreSQL rejects");
    }

    [TestMethod]
    public void ASpanStepColumnStoredAsAnInterval_CountsItsTicksInSql()
    {
        using var context = new StepColumnContext();
        var sql = Normalize(context.Slots.Select(s => s.Window.Split(s.IntervalStep).Count()).ToQueryString());

        StringAssert.Contains(sql, "EXTRACT(epoch FROM s.\"IntervalStep\") * 10000000.0", "an interval column is counted in ticks (#740)");
    }

    [TestMethod]
    public void ASpanStepColumnStoredAsItsTicks_FailsAsUntranslated()
    {
        // HasConversion<long>() stores the span as bigint, which EXTRACT(epoch FROM …) does not take: PostgreSQL rejects it
        // with 42883. The question fails before the query is sent, naming the way to ask it in memory.
        using var context = new StepColumnContext();

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => context.Slots.Select(s => s.Window.Split(s.TickStep).Count()).ToQueryString());

        StringAssert.Contains(thrown.Message, "AsEnumerable()", "the untranslated question's message (#729)");
        Assert.DoesNotContain("EXTRACT", thrown.Message);
    }

    private sealed class Slot
    {
        public int Id { get; set; }

        public DateTimeRange Window { get; set; } = DateTimeRange.Empty;

        public TimeSpan IntervalStep { get; set; }

        public TimeSpan TickStep { get; set; }
    }

    private sealed class StepColumnContext : DbContext
    {
        public DbSet<Slot> Slots => Set<Slot>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=valueranges_tests;Username=postgres", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Slot>().Property(s => s.TickStep).HasConversion<long>();
    }

    [TestMethod]
    public void ATimeRange_StepsAsATimestamp_AndIntersectsTheWindow()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.OpeningHours.Split(TimeSpan.FromHours(1)).Count(p => p.Contains(new TimeOnly(12, 0)))));

        StringAssert.Contains(sql, "ELSE DATE '2000-01-01' + lower(b.\"OpeningHours\") END, DATE '2000-01-01' + upper(b.\"OpeningHours\"), make_interval(");
        StringAssert.Contains(sql, "AND (b.\"OpeningHours\" * timerange(CASE WHEN ve0.x = DATE '2000-01-01' + lower(b.\"OpeningHours\") THEN NULL ELSE ve0.x::time without time zone END, CASE WHEN ve0.x + make_interval(");
        StringAssert.Contains(sql, "THEN CAST(ve0.x + make_interval(");
    }

    [TestMethod]
    public void ADecimalRange_RaisesWhereDecimalWouldRoundABoundary()
    {
        var sql = Sql(db => db.Bookings.Select(b => b.Price.Split(2.5m).All(p => p.Length < 3m)));

        const string last = "GREATEST(lower(b.\"Price\"), upper(b.\"Price\") - CASE WHEN mod(upper(b.\"Price\") - lower(b.\"Price\"), 2.5) = 0.0 THEN 2.5 ELSE mod(upper(b.\"Price\") - lower(b.\"Price\"), 2.5) END)";
        StringAssert.Contains(
            sql,
            "WHEN GREATEST(min_scale(lower(b.\"Price\")), min_scale(2.5)) > 28 "
          + "OR GREATEST(abs(lower(b.\"Price\")), abs(" + last + ")) * power(10.0, GREATEST(min_scale(lower(b.\"Price\")), min_scale(2.5))::numeric) >= 79228162514264337593543950336 "
          + "OR (min_scale(2.5) > 0 AND (upper(b.\"Price\") - lower(b.\"Price\")) * power(10.0, min_scale(2.5)::numeric) >= 79228162514264337593543950336) "
          + "THEN ( SELECT 'Cannot split the range (''' || b.\"Price\"::text || ''') in the database: decimal cannot hold its boundaries exactly, and rounds them.')::numeric");
        StringAssert.Contains(sql, "ELSE lower(b.\"Price\") END, upper(b.\"Price\"), 2.5) AS ve0(x)");
        Assert.DoesNotContain("abs(upper(", sql, "the end is not a boundary: a step that lands on it computes it in a value decimal holds (#744)");
    }

    [TestMethod]
    public void BareSplit_InAFinalSelect_StaysInMemory()
    {
        Assert.AreEqual("SELECT b.\"Seats\" FROM \"Bookings\" AS b", Sql(db => db.Bookings.Select(b => b.Seats.Split(4))));
    }

    [TestMethod]
    public void SplitByAPeriodFunction_StaysInMemory()
    {
        Func<DateOnly, DateRange> month = DateRange.Month;
        var sql = Sql(db => db.Bookings.Select(b => b.Period.Split(month).Count()));

        Assert.DoesNotContain("generate_series", sql);
        Assert.Throws<InvalidOperationException>(() => Sql(db => db.Bookings.Where(b => b.Period.Split(DateRange.Month).Any()).Select(b => b.Id)));
    }

    [TestMethod]
    public void SplitOfACapturedRange_RunsBeforeTheQuery()
    {
        var range = Int32Range.CreateFinite(1, 10);
        var sql   = Sql(db => db.Bookings.Where(b => range.Split(4).Count() == b.Id).Select(b => b.Id));

        Assert.DoesNotContain("generate_series", sql);
    }

    private static string Sql<T>(Func<TestDbContext, IQueryable<T>> query)
    {
        using var context = new TestDbContext();
        return Normalize(query(context).ToQueryString());
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
