using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.Core;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Fuzzing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A question asked of a range's pieces (#652), <c>Any</c>, <c>All</c>, <c>Count</c> and <c>LongCount</c> over
/// <c>Split(step)</c>, after <c>Where</c>, answers in PostgreSQL as it does in memory, for every discovered range type
/// whose <c>Split</c> steps by a number, a number of days or months, a <see cref="TimeSpan"/> or a <see cref="Duration"/>.
/// </summary>
/// <remarks>
/// <para>
/// Per type, six rows: the empty range, a range of the probe bounds, one value, a range that ends at the element
/// type's last value (an <c>infinity</c> sentinel for a date or a timestamp), a range that starts at its first value
/// where PostgreSQL holds it, and a NULL column. Each question compares the pieces with pieces memory cut from the
/// rows as loaded, and asks whether a piece holds a probe bound, inlined as a constant and bound as a parameter, in
/// a projection and in a filter, by steps that do and do not divide the probe range, a step past the end of every
/// range, a step past the domain's end, and a step bound as a parameter. A NULL column answers by the value set rule
/// (#355).
/// </para>
/// <para>
/// What raises in the database: an unbounded range and a step of zero or less, where memory throws; and, where memory
/// answers, a time step that is not a whole number of microseconds, and an instant range from <c>-infinity</c>, whose
/// first pieces are before PostgreSQL's first timestamp.
/// </para>
/// </remarks>
[TestClass]
public sealed class RangeSplitQuestionParityTests
{
    private const int NullRow = 6;

    /// <summary>A database of its own: <see cref="RangeValuesQuestionParityTests"/> writes the same rows to the same range tables.</summary>
    private const string Database = "valueranges_split_questions";

    private static readonly Type[] TranslatedSteps = [typeof(int), typeof(long), typeof(decimal), typeof(TimeSpan), typeof(Duration)];

    /// <summary>Every discovered range type whose <c>Split</c> a question translates, with its step type.</summary>
    internal static IReadOnlyList<(Type Range, Type Element, Type Step)> Splittable { get; } =
    [
        .. FuzzTypes.Ranges
                    .Select(t => (t.Range, t.Element, Step: t.Range.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                                                              .Where(m => m.Name == "Split" && m.DeclaringType == t.Range)
                                                              .Select(m => m.GetParameters() is [var p] ? p.ParameterType : null)
                                                              .FirstOrDefault(TranslatedSteps.Contains)))
                    .Where(t => t.Step is not null)
                    .Select(t => (t.Range, t.Element, t.Step!))
    ];

    /// <summary>A range at each end of the element type, where PostgreSQL can store and split it.</summary>
    private static readonly Dictionary<Type, (object? FirstEnd, object LastEnd)> Ends = new()
    {
        [typeof(int)]            = (Int32Range.CreateFinite(int.MinValue, int.MinValue + 3), Int32Range.CreateFinite(int.MaxValue - 4, int.MaxValue, endInclusive: false)),
        [typeof(long)]           = (Int64Range.CreateFinite(long.MinValue, long.MinValue + 3), Int64Range.CreateFinite(long.MaxValue - 4, long.MaxValue, endInclusive: false)),
        [typeof(decimal)]        = (DecimalRange.CreateFinite(decimal.MinValue, decimal.MinValue + 10), DecimalRange.CreateFinite(decimal.MaxValue - 10, decimal.MaxValue, endInclusive: true)),
        [typeof(DateOnly)]       = (DateRange.CreateFinite(DateOnly.MinValue, new DateOnly(1, 1, 5)), DateRange.CreateFinite(new DateOnly(9999, 12, 25), DateOnly.MaxValue)),
        [typeof(TimeOnly)]       = (TimeRange.CreateFinite(TimeOnly.MinValue, new TimeOnly(0, 10)), TimeRange.CreateFinite(new TimeOnly(23, 50), TimeOnly.MaxValue, endInclusive: true)),
        [typeof(DateTime)]       = (DateTimeRange.CreateFinite(DateTime.MinValue, new DateTime(1, 1, 1, 5, 0, 0)),
                                    DateTimeRange.CreateFinite(new DateTime(9999, 12, 31, 20, 0, 0), DateTime.MaxValue, endInclusive: true)),
        [typeof(DateTimeOffset)] = (DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, new DateTimeOffset(1, 1, 1, 5, 0, 0, TimeSpan.Zero)),
                                    DateTimeOffsetRange.CreateFinite(new DateTimeOffset(9999, 12, 31, 20, 0, 0, TimeSpan.Zero), DateTimeOffset.MaxValue, endInclusive: true)),
        // NodaTime's first instant and first month are before PostgreSQL's first timestamp and date (RangeSplit, RangeSeries).
        [typeof(Instant)]        = (null, InstantRange.CreateFinite(Instant.FromUtc(9999, 12, 31, 20, 0), Instant.MaxValue, endInclusive: true)),
        [typeof(YearMonth)]      = (null, YearMonthRange.CreateFinite(new YearMonth(9999, 9), new YearMonth(9999, 12)))
    };

    /// <summary>
    /// The steps per step type: one that divides the probe range, two that don't, one past the end of every probe
    /// range, and one past the end of the domain.
    /// </summary>
    private static readonly Dictionary<Type, object[]> Steps = new()
    {
        [typeof(int)]      = [1, 2, 7, 400, int.MaxValue / 2],
        [typeof(long)]     = [1L, 2L, 7L, 400L, long.MaxValue / 2],
        [typeof(decimal)]  = [1m, 2m, 7m, 400m, 1e28m],
        [typeof(TimeSpan)] = [TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(7), TimeSpan.FromHours(1), TimeSpan.FromDays(400), TimeSpan.FromDays(5_000_000)],
        [typeof(Duration)] = [Duration.FromMinutes(30), Duration.FromMinutes(7), Duration.FromHours(1), Duration.FromDays(400), Duration.FromDays(5_000_000)]
    };

    /// <summary>A step the database refuses where memory answers: one that is not a whole number of microseconds.</summary>
    private static readonly Dictionary<Type, object> SubMicrosecond = new()
    {
        [typeof(TimeSpan)] = TimeSpan.FromTicks(15),
        [typeof(Duration)] = Duration.FromNanoseconds(1_500)
    };

    /// <summary>
    /// The DST test's own database: the methods run in parallel, and the sweep asks every question of the whole table,
    /// so a row the DST test adds while it runs is an answer memory doesn't have.
    /// </summary>
    private const string DstDatabase = "valueranges_split_questions_dst";

    /// <summary>The first-value test's own database, for the same reason as <see cref="DstDatabase"/>.</summary>
    private const string FirstValueDatabase = "valueranges_split_questions_first_value";

    /// <summary>The decimal boundary tests' own database, for the same reason as <see cref="DstDatabase"/>.</summary>
    private const string DecimalDatabase = "valueranges_split_questions_decimal";

    /// <summary>The row-step test's own database, for the same reason as <see cref="DstDatabase"/>.</summary>
    private const string RowStepDatabase = "valueranges_split_questions_row_step";

    [ClassInitialize]
    public static async Task CreateDatabase(TestContext _)
    {
        await QuestionDbContext.EnsureDatabase(Database);
        await QuestionDbContext.EnsureDatabase(DstDatabase);
        await QuestionDbContext.EnsureDatabase(FirstValueDatabase);
        await QuestionDbContext.EnsureDatabase(DecimalDatabase);
        await QuestionDbContext.EnsureDatabase(RowStepDatabase);
    }

    /// <summary>
    /// A range of the first value alone, <c>[DateTime.MinValue, DateTime.MinValue]</c>, is stored <c>[-infinity,-infinity]</c>:
    /// both ends read as memory's first value, and memory cuts one piece, the range itself (#742).
    /// </summary>
    [TestMethod]
    public async Task ARangeOfTheFirstValueAlone_IsOnePiece()
    {
        ContainerLifecycle.RequireDatabase();

        var local  = DateTimeRange.CreateFinite(DateTime.MinValue, DateTime.MinValue, endInclusive: true);
        var offset = DateTimeOffsetRange.CreateFinite(DateTimeOffset.MinValue, DateTimeOffset.MinValue, endInclusive: true);
        await using (var write = new QuestionDbContext(FirstValueDatabase))
        {
            write.Add(new QuestionRow<DateTimeRange> { Id = 1, Value = local });
            write.Add(new QuestionRow<DateTimeOffsetRange> { Id = 1, Value = offset });
            await write.SaveChangesAsync();
        }

        await using var db   = new QuestionDbContext(FirstValueDatabase);
        var hour             = TimeSpan.FromHours(1);
        var (localPiece, offsetPiece) = (local.Split(hour).Single(), offset.Split(hour).Single());

        Assert.AreEqual(1, await db.Set<QuestionRow<DateTimeRange>>().Select(r => r.Value!.Split(hour).Count()).SingleAsync(), "DateTimeRange: Count");
        Assert.IsTrue(await db.Set<QuestionRow<DateTimeRange>>().Select(r => r.Value!.Split(hour).Any(p => p == localPiece)).SingleAsync(), "DateTimeRange: the piece");
        Assert.AreEqual(1, await db.Set<QuestionRow<DateTimeOffsetRange>>().Select(r => r.Value!.Split(hour).Count()).SingleAsync(), "DateTimeOffsetRange: Count");
        Assert.IsTrue(await db.Set<QuestionRow<DateTimeOffsetRange>>().Select(r => r.Value!.Split(hour).Any(p => p == offsetPiece)).SingleAsync(), "DateTimeOffsetRange: the piece");
    }

    /// <summary>
    /// A step that lands exactly on a decimal range's end computes the end in a value <see cref="decimal"/> holds, and
    /// memory answers with the range as one piece: the database answers too, though the end at the step's scale is past
    /// what <see cref="decimal"/> holds (#744). A product <c>n × step</c> that <see cref="decimal"/> rounds still raises, and one
    /// that overflows, after which memory adds the step to the boundary before, answers.
    /// </summary>
    [TestMethod]
    public async Task ADecimalStep_ThatLandsOnTheEnd_AnswersAsInMemory_AndOneMemoryRounds_Raises()
    {
        ContainerLifecycle.RequireDatabase();

        var lands  = DecimalRange.CreateFinite(4000000000000000000000000000.5m, 8000000000000000000000000001m);
        var rounds = DecimalRange.CreateFinite(-7000000000000000000000000000m, 7000000000000000000000000000m);
        await using (var write = new QuestionDbContext(DecimalDatabase))
        {
            write.AddRange(
                new QuestionRow<DecimalRange> { Id = 1, Value = lands }, new QuestionRow<DecimalRange> { Id = 2, Value = rounds },
                new QuestionRow<DecimalRange> { Id = 3, Value = DecimalRange.CreateFinite(decimal.MinValue, decimal.MaxValue) });
            await write.SaveChangesAsync();
        }

        await using var db = new QuestionDbContext(DecimalDatabase);
        var rows = db.Set<QuestionRow<DecimalRange>>();

        const decimal landing = 4000000000000000000000000000.5m;
        var pieces = lands.Split(landing).ToArray();
        Assert.HasCount(1, pieces, "memory cuts the range as one piece");
        Assert.AreEqual(1, await rows.Where(r => r.Id == 1).Select(r => r.Value!.Split(landing).Count()).SingleAsync());
        Assert.IsTrue(await rows.Where(r => r.Id == 1).Select(r => r.Value!.Split(landing).Any(p => p == pieces[0])).SingleAsync());

        // 3 × step is 10500000000000000000000000001.5, which decimal rounds to …02: memory's third boundary is not the one
        // numeric computes, so the database refuses the range.
        const decimal rounding = 3500000000000000000000000000.5m;
        Assert.AreEqual(3500000000000000000000000002m, ((DecimalRange.Finite)rounds.Split(rounding).ElementAt(3)).Start, "memory rounds the third boundary");
        var raised = await Assert.ThrowsAsync<PostgresException>(() => rows.Where(r => r.Id == 2).Select(r => r.Value!.Split(rounding).Count()).SingleAsync());
        StringAssert.Contains(raised.MessageText, "decimal cannot hold its boundaries exactly");

        // A whole-number step's products never round: one past decimal.MaxValue overflows, and memory adds the step to the
        // boundary before, exactly. The database answers too.
        var whole = DecimalRange.CreateFinite(decimal.MinValue, decimal.MaxValue);
        Assert.AreEqual(whole.Split(1e28m).Count(), await rows.Where(r => r.Id == 3).Select(r => r.Value!.Split(1e28m).Count()).SingleAsync());
    }

    /// <summary>
    /// A span step read from the row, <c>r.Split(r.Length!.Value)</c> or a span of another column, answers as memory does,
    /// in a filter and inside a range set's question (#740): it is an interval, counted as ticks in SQL.
    /// </summary>
    [TestMethod]
    public async Task ASpanStepReadFromTheRow_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();

        var times = new[]
        {
            DateTimeRange.CreateFinite(new DateTime(2026, 3, 1, 8, 0, 0), new DateTime(2026, 3, 1, 9, 30, 0)),
            DateTimeRange.CreateFinite(new DateTime(2026, 3, 1, 8, 0, 0), new DateTime(2026, 3, 4, 8, 0, 0, 0, 1), endInclusive: true)
        };
        var windows = new[]
        {
            TimeRangeSet.From([TimeRange.CreateFinite(new TimeOnly(8, 0), new TimeOnly(9, 0)), TimeRange.CreateFinite(new TimeOnly(12, 0), new TimeOnly(12, 0, 0, 1), endInclusive: true)]),
            TimeRangeSet.From([TimeRange.CreateFinite(new TimeOnly(10, 0), new TimeOnly(10, 30))])
        };
        await using (var write = new QuestionDbContext(RowStepDatabase))
        {
            write.AddRange(times.Select((t, i) => new QuestionRow<DateTimeRange> { Id = i + 1, Value = t }));
            write.AddRange(windows.Select((w, i) => new QuestionRow<TimeRangeSet> { Id = i + 1, Value = w }));
            await write.SaveChangesAsync();
        }

        await using var db = new QuestionDbContext(RowStepDatabase);
        var halfHour = TimeSpan.FromMinutes(30);

        var counted = await db.Set<QuestionRow<DateTimeRange>>().OrderBy(r => r.Id)
                              .Select(r => r.Value!.Split(r.Value!.Length!.Value).Count()).ToListAsync();
        CollectionAssert.AreEqual(times.Select(t => t.Split(t.Length!.Value).Count()).ToList(), counted, "Split(Length) in a projection");

        var hour   = TimeSpan.FromHours(1);
        var shorter = await db.Set<QuestionRow<DateTimeRange>>().OrderBy(r => r.Id)
                              .Select(r => r.Value!.Split(r.Value!.Length!.Value - hour).Count()).ToListAsync();
        CollectionAssert.AreEqual(times.Select(t => t.Split(t.Length!.Value - hour).Count()).ToList(), shorter, "Split(Length - 1h), which cuts more than one piece");

        var filtered = await db.Set<QuestionRow<DateTimeRange>>().Where(r => r.Value!.Split(r.Value!.Length!.Value).Any(p => p == r.Value)).Select(r => r.Id).ToListAsync();
        Assert.HasCount(times.Length, filtered, "Split(Length) of a range is the range itself, in a filter");

        var nested = await db.Set<QuestionRow<TimeRangeSet>>().OrderBy(r => r.Id)
                             .Select(r => r.Value!.Count(w => w.Split(w.Length!.Value + halfHour).Count() == 1)).ToListAsync();
        CollectionAssert.AreEqual(windows.Select(s => s.Count(w => w.Split(w.Length!.Value + halfHour).Count() == 1)).ToList(), nested, "a step read from a range set's range");
    }

    [TestMethod]
    public async Task EverySplittableRangeType_AnswersAsInMemory()
    {
        ContainerLifecycle.RequireDatabase();
        Assert.HasCount(9, Splittable, "splittable range type discovery: " + string.Join(", ", Splittable.Select(t => t.Range.Name)));

        var method   = typeof(RangeSplitQuestionParityTests).GetMethod(nameof(Sweep), BindingFlags.NonPublic | BindingFlags.Static)!;
        var failures = new ConcurrentBag<string>();
        var asked    = 0;

        await Parallel.ForEachAsync(Splittable, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (type, _) =>
        {
            var (lines, count) = await (Task<(List<string>, int)>)method.MakeGenericMethod(type.Range, type.Element, type.Step).Invoke(null, [])!;
            foreach (var line in lines) failures.Add(line);
            Interlocked.Add(ref asked, count);
        });

        Assert.IsGreaterThan(2500, asked, "too few questions were asked");
        Assert.IsEmpty(failures, $"{failures.Count} of {asked} answers differ:\n" + string.Join('\n', failures.Order(StringComparer.Ordinal).Take(60)));
    }

    /// <summary>
    /// A day's step is 24 hours in memory. A <c>timestamptz</c> plus <c>interval '1 day'</c> is a calendar day in the
    /// session's time zone, 23 hours across the change to summer time in Berlin: the step is bound as hours instead.
    /// </summary>
    [TestMethod]
    public async Task ADayStep_AcrossTheChangeToSummerTime_IsTwentyFourHours()
    {
        ContainerLifecycle.RequireDatabase();

        var range  = DateTimeOffsetRange.CreateFinite(new DateTimeOffset(2026, 3, 27, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));
        var pieces = range.Split(TimeSpan.FromDays(1)).ToArray();
        await using (var write = new QuestionDbContext(DstDatabase))
        {
            write.Add(new QuestionRow<DateTimeOffsetRange> { Id = 100, Value = range });
            await write.SaveChangesAsync();
        }

        await using var db = new QuestionDbContext(DstDatabase);
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("SET TIME ZONE 'Europe/Berlin'");

        var rows = db.Set<QuestionRow<DateTimeOffsetRange>>().Where(r => r.Id == 100);
        foreach (var piece in pieces)
            Assert.IsTrue(await rows.Select(r => r.Value!.Split(TimeSpan.FromDays(1)).Any(p => p == piece)).SingleAsync(), $"no piece {piece} in the database");
        Assert.AreEqual(pieces.Length, await rows.Select(r => r.Value!.Split(TimeSpan.FromDays(1)).Count()).SingleAsync());
    }

    private sealed class Box<T>
    {
        public T Value = default!;
    }

    /// <summary>Stands for <c>==</c> between two pieces in a question's template, which generic code cannot write.</summary>
    private static bool Same<TRange>(TRange left, TRange right) => throw new NotSupportedException();

    private static async Task<(List<string>, int)> Sweep<TRange, T, TStep>()
        where TRange : class, IRangeFactory<TRange, T>, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var (low, high)         = ((T)RangeProbes.Bounds[typeof(T)].Low, (T)RangeProbes.Bounds[typeof(T)].High);
        var (firstEnd, lastEnd) = Ends[typeof(T)];
        var name                = typeof(TRange).Name;
        var split               = typeof(TRange).GetMethod("Split", [typeof(TStep)])!;

        await using (var write = new QuestionDbContext(Database))
        {
            write.AddRange(
                new QuestionRow<TRange> { Id = 1, Value = TRange.Empty },
                new QuestionRow<TRange> { Id = 2, Value = TRange.CreateFinite(low, high, startInclusive: true, endInclusive: true) },
                new QuestionRow<TRange> { Id = 3, Value = TRange.CreateFinite(high, high, startInclusive: true, endInclusive: true) },
                new QuestionRow<TRange> { Id = 4, Value = (TRange)lastEnd },
                new QuestionRow<TRange> { Id = 5, Value = (TRange?)firstEnd ?? TRange.CreateFinite(low, high, startInclusive: false, endInclusive: false) },
                new QuestionRow<TRange> { Id = NullRow, Value = null });
            await write.SaveChangesAsync();
        }

        List<QuestionRow<TRange>> rows;
        await using (var read = new QuestionDbContext(Database))
            rows = await read.Set<QuestionRow<TRange>>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();

        var failures = new List<string>();
        var asked    = 0;
        var row      = Expression.Parameter(typeof(QuestionRow<TRange>), "r");
        var column   = Expression.Property(row, nameof(QuestionRow<TRange>.Value));

        LambdaExpression Q<TResult>(Expression of, Expression? piece, Expression? value, Expression<Func<IEnumerable<TRange>, TRange, T, TResult>> template)
            => Question(row, of, piece, value, template);
        IEnumerable<TRange> Pieces(QuestionRow<TRange> of, TStep step) => (IEnumerable<TRange>)split.Invoke(of.Value, [step])!;
        Expression Bound<TValue>(TValue value) => Expression.Field(Expression.Constant(new Box<TValue> { Value = value }), nameof(Box<TValue>.Value));

        async Task Ask(string label, LambdaExpression body, object? nullAnswer)
        {
            asked++;
            failures.AddRange(await QuestionParity.Projected(label, rows, body, nullAnswer, Database));
            if (body.ReturnType != typeof(bool)) return;

            asked++;
            failures.AddRange(await QuestionParity.Filtered(label, rows, (Expression<Func<QuestionRow<TRange>, bool>>)body, Database));
        }

        foreach (var step in Steps[typeof(TStep)].Cast<TStep>())
        {
            var stepText = step!.ToString();
            var pieces   = Expression.Call(column, split, Expression.Constant(step, typeof(TStep)));

            // The pieces as memory cuts them from the rows as loaded: a middle one, the last at the domain's end, and
            // the first at its start.
            var comparands = new[]
            {
                Pieces(rows[1], step).Skip(1).DefaultIfEmpty(Pieces(rows[1], step).First()).First(),
                Pieces(rows[3], step).Last(),
                Pieces(rows[4], step).First()
            };

            await Ask($"{name} Split({stepText}).Count()", Q(pieces, null, null, (p, _, _) => p.Count()), null);
            await Ask($"{name} Split({stepText}).Any()", Q(pieces, null, null, (p, _, _) => p.Any()), false);

            foreach (var comparand in comparands)
            {
                foreach (var (form, c) in new[] { ("constant", (Expression)Expression.Constant(comparand, typeof(TRange))), ("parameter", Bound(comparand)) })
                {
                    var label = $"{name} Split({stepText}) with {comparand} as a {form}";
                    await Ask($"{label}: Any(==)", Q(pieces, c, null, (p, x, _) => p.Any(e => Same(e, x))), false);
                    await Ask($"{label}: All(!=)", Q(pieces, c, null, (p, x, _) => p.All(e => !Same(e, x))), false);
                    await Ask($"{label}: !Any(==)", Q(pieces, c, null, (p, x, _) => !p.Any(e => Same(e, x))), true);
                    await Ask($"{label}: Count(==)", Q(pieces, c, null, (p, x, _) => p.Count(e => Same(e, x))), null);
                    await Ask($"{label}: Where(!=).LongCount()", Q(pieces, c, null, (p, x, _) => p.Where(e => !Same(e, x)).LongCount()), null);
                }
            }

            foreach (var value in new[] { low, high })
            {
                foreach (var (form, v) in new[] { ("constant", (Expression)Expression.Constant(value, typeof(T))), ("parameter", Bound(value)) })
                {
                    var label = $"{name} Split({stepText}) with {TRange.FormatValue(value, null, CultureInfo.InvariantCulture)} as a {form}";
                    await Ask($"{label}: Count(Contains)", Q(pieces, null, v, (p, _, e) => p.Count(piece => piece.Contains(e))), null);
                    await Ask($"{label}: Any(Contains)", Q(pieces, null, v, (p, _, e) => p.Any(piece => piece.Contains(e))), false);
                }
            }
        }

        // The questions run in the database, not in a projection EF Core finishes in memory.
        await using (var db = new QuestionDbContext(Database))
        {
            var sql = db.Set<QuestionRow<TRange>>().Select((Expression<Func<QuestionRow<TRange>, int?>>)Q(
                Expression.Call(column, split, Expression.Constant(Steps[typeof(TStep)][0], typeof(TStep))), null, null, (p, _, _) => p.Count())).ToQueryString();
            if (!sql.Contains("generate_series", StringComparison.Ordinal))
                failures.Add($"{name} Split(step).Count() is not translated:\n{sql}");
        }

        // The step bound as a parameter.
        var third    = Steps[typeof(TStep)].Cast<TStep>().ElementAt(2);
        var bound    = Expression.Call(column, split, Bound(third));
        var oneThird = Pieces(rows[1], third).Last();
        await Ask($"{name} Split(@{third}).Count()", Q(bound, null, null, (p, _, _) => p.Count()), null);
        await Ask($"{name} Split(@{third}).Any(==)", Q(bound, Expression.Constant(oneThird, typeof(TRange)), null, (p, x, _) => p.Any(e => Same(e, x))), false);

        // What raises in the database. The range comes from the column: over a captured range EF Core splits it in
        // memory before the query, as memory would.
        var merge     = typeof(RangeExtensions).GetMethods()
                                               .Single(m => m.Name == "Merge" && m.GetGenericArguments().Length == 2 && m.GetParameters().Length == 2)
                                               .MakeGenericMethod(typeof(TRange), typeof(T));
        Expression Merged(TRange with) => Expression.Call(merge, column, Expression.Convert(Bound(with), typeof(IRange<T>)));
        var zero      = (TStep)(typeof(TStep) == typeof(TimeSpan) ? TimeSpan.Zero : typeof(TStep) == typeof(Duration) ? Duration.Zero : Convert.ChangeType(0, typeof(TStep)));
        var first     = (TStep)Steps[typeof(TStep)][0];
        var raising   = new List<(string What, Expression Pieces, bool MemoryThrows, int Row)>
        {
            ("Split of a column merged with an unbounded range", Expression.Call(Merged(TRange.CreateUnboundedEnd(low, startInclusive: true)), split, Expression.Constant(first, typeof(TStep))), true, 2),
            ("Split(0) of a column", Expression.Call(column, split, Expression.Constant(zero, typeof(TStep))), true, 2)
        };
        if (SubMicrosecond.TryGetValue(typeof(TStep), out var fine))
            raising.Add(("Split by a step of a fraction of a microsecond", Expression.Call(column, split, Bound((TStep)fine)), false, 2));
        if (typeof(T) == typeof(Instant))
            raising.Add(("Split of a column merged with a range from -infinity",
                         Expression.Call(Merged(TRange.CreateFinite((T)(object)Instant.MinValue, low, startInclusive: true, endInclusive: true)), split, Expression.Constant(first, typeof(TStep))), false, 2));
        // Decimal cannot hold Max - 10 + 0.25 and rounds it back: memory refuses the step, and the database the range.
        if (typeof(T) == typeof(decimal))
            raising.Add(("Split(0.25) of the range at decimal's end", Expression.Call(column, split, Bound((TStep)(object)0.25m)), true, 4));

        foreach (var (what, source, memoryThrows, id) in raising)
        {
            asked++;
            var any  = Q(source, null, null, (p, _, _) => p.Any(e => e != null));
            var memo = ((Expression<Func<QuestionRow<TRange>, bool>>)any).Compile();
            var thrown = Thrown(() => memo(rows[id - 1]));
            if (memoryThrows && thrown is not (NotSupportedException or ArgumentOutOfRangeException))
                failures.Add($"{name} {what}: memory does not throw");
            if (!memoryThrows && thrown is not null)
                failures.Add($"{name} {what}: memory throws {thrown.GetType().Name}");

            await using var db = new QuestionDbContext(Database);
            try
            {
                await db.Set<QuestionRow<TRange>>().Where(r => r.Id == id).Select((Expression<Func<QuestionRow<TRange>, bool>>)any).ToListAsync();
                failures.Add($"{name} {what}: the database answers");
            }
            catch (PostgresException exception) when (exception.SqlState is "22P02" or "22007" or "22008")
            {
            }
            catch (Exception exception)
            {
                failures.Add($"{name} {what}: {exception.GetType().Name}: {exception.Message.Split('\n')[0]}");
            }
        }

        return (failures, asked);

        static Exception? Thrown(Action action)
        {
            try { action(); return null; }
            catch (Exception exception) { return exception; }
        }
    }

    /// <summary>
    /// <paramref name="template"/> over the row: its first parameter becomes <paramref name="pieces"/>, its second the
    /// comparand piece, its third the comparand value, and <see cref="Same{TRange}"/> the range's <c>==</c>.
    /// </summary>
    private static LambdaExpression Question<TRange, T, TResult>(
        ParameterExpression row, Expression pieces, Expression? piece, Expression? value,
        Expression<Func<IEnumerable<TRange>, TRange, T, TResult>> template)
        where TRange : class, IRange<T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        var body = new Substitution(template.Parameters[0], pieces, template.Parameters[1], piece, template.Parameters[2], value).Visit(template.Body);
        if (typeof(TResult) == typeof(int) || typeof(TResult) == typeof(long))
            body = Expression.Convert(body, typeof(Nullable<>).MakeGenericType(typeof(TResult)));
        return Expression.Lambda(body, row);
    }

    private sealed class Substitution(
        ParameterExpression pieces, Expression piecesWith, ParameterExpression piece, Expression? pieceWith, ParameterExpression value, Expression? valueWith)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == pieces ? piecesWith
             : node == piece  ? pieceWith ?? node
             : node == value  ? valueWith ?? node
             : node;

        protected override Expression VisitMethodCall(MethodCallExpression node)
            => node.Method is { Name: nameof(Same), DeclaringType: var declaring } && declaring == typeof(RangeSplitQuestionParityTests)
                   ? Expression.Equal(Visit(node.Arguments[0]), Visit(node.Arguments[1]), false, node.Method.GetGenericArguments()[0].GetMethod("op_Equality"))
                   : base.VisitMethodCall(node);
    }
}
