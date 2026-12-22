using System.Globalization;
using System.Linq.Expressions;
using CodoMetis.ValueRanges.Conventions.Tests;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Tests;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// An element operand whose column goes through a value converter answers as memory does or is refused in translation
/// (#1012). The database sees the stored value only, so <c>Price.Contains(r.Amount)</c> over money kept in cents compared
/// 125 with <c>[1,2)</c>, without an error.
/// </summary>
/// <remarks>
/// The answer is compared in a default session and in one with another <c>DateStyle</c> and <c>TimeZone</c>: a date a
/// converter of the consumer's own writes as <c>MM/dd/yyyy</c> was read by the session's <c>DateStyle</c> in a set.
/// </remarks>
[TestClass]
public sealed class ConvertedElementParityTests
{
    private static readonly string[] Sessions = ["", "-c DateStyle=German -c TimeZone=Europe/Berlin"];

    private static IEnumerable<(string Name, Expression<Func<ConvertedRow, bool>> Where)> Accepted() =>
    [
        ("DateTimeOffset to UTC, range", r => r.Window.Contains(r.Utc)),
        ("DateTimeOffset to UTC, set", r => r.Moments.Contains(r.Utc)),
        ("DateTimeOffset to UTC, factory", r => DateTimeOffsetRange.CreateUnboundedEnd(r.Utc, true).Overlaps(r.Window)),
        ("DateTime with its kind specified on read", r => r.Shift.Contains(r.Clock)),
        ("string lower-cased on write", r => r.Tags.Contains(r.Lower)),
        ("decimal rounded on write", r => r.Price.Contains(r.Rounded)),
        ("wrapper over int", r => r.Codes.Contains(r.Code)),
        ("wrapper over int, Add", r => r.Codes.Add(r.Code).Count == 2),
        ("wrapper over Guid", r => r.Tenants.Contains(r.Tenant)),
        ("wrapper over string", r => r.Keys.Contains(r.Key)),
        ("YearMonth as the first day, range", r => r.Months.Contains(r.Month)),
        ("YearMonth as the first day, set", r => r.MonthSet.Contains(r.Month)),
        ("built-in: double as decimal", r => r.Score.Contains(r.AsNumeric)),
        ("built-in: decimal as text", r => r.Price.Contains(r.AmountText)),
        ("built-in: int as uint", r => r.Levels.Contains(r.AsUInt)),
        ("built-in: int as sbyte", r => r.Levels.Contains(r.AsSByte)),
        ("built-in: double as uint", r => r.Score.Contains(r.DoubleAsUInt)),
        ("built-in: double as decimal, set", r => r.Doubles.Contains(r.AsNumeric)),
        ("built-in: decimal as text, set", r => r.Amounts.Contains(r.AmountText)),
        ("built-in: DateOnly as text, set", r => r.Days.Contains(r.DayIso)),
        ("built-in: Guid as text, set", r => r.Ids.Contains(r.GuidText)),
        ("built-in: string as int, set", r => r.Tags.Contains(r.NumberText)),
        ("built-in: int as uint, set", r => r.Numbers.Contains(r.AsUInt)),
        ("built-in: int as ushort, set", r => r.Numbers.Contains(r.AsUShort)),
        ("built-in: int as sbyte, set", r => r.Numbers.Contains(r.AsSByte)),
        ("built-in: long as ulong, set", r => r.Longs.Contains(r.AsULong)),
        ("built-in: double as uint, set", r => r.Doubles.Contains(r.DoubleAsUInt)),
        ("built-in: double as ushort, set", r => r.Doubles.Contains(r.DoubleAsUShort)),
        ("a function of the consumer's own over a converted column", r => r.Price.Contains(EuroOf(r.Cents))),
        ("enum whose converter takes its own values only", r => r.Levels.Contains((int)r.StrictFive)),
        ("a converted column as a sort key only", r => r.Tags.Contains(r.Others.GroupBy(o => o.Zero).Select(g => string.Join(",", g.OrderBy(o => o.Scaled).Select(o => o.Name))).First())),
        ("a converted column searched in an array", r => r.Levels.Contains(Array.IndexOf(Sought, r.Scaled))),
        ("enum, cast to its number", r => r.Levels.Contains((int)r.Five)),
        ("enum with a converter of its own to its number, cast", r => r.Levels.Contains((int)r.FiveByHand)),
        ("enum stored as text, ToString()", r => r.Tags.Contains(r.FiveText.ToString())),
        ("three letters and nothing else", r => r.Tags.Contains(r.Currency)),
        ("step of Split, a TimeSpan", r => r.Shift.Split(r.Step).Count() == 2),
        ("step of Values, an int of the consumer's own as it is", r => r.Levels.Values(r.StepSame).Count() == 2),
        ("step of Values, an int as text of the consumer's own", r => r.Levels.Values(r.NumberByHand).Count() == 2),
        ("calendar year, an int as text of the consumer's own", r => DateRange.Year(r.YearText).Contains(new DateOnly(2026, 3, 7))),
        ("built-in: calendar year, an int as text", r => DateRange.Year(r.YearBuiltIn).Contains(new DateOnly(2026, 3, 7))),
        ("a converted column in a test only", r => r.Levels.Contains(r.Scaled == 5 ? r.Plain : 99)),
        ("a converted column in a subquery's filter only", r => r.Levels.Contains(r.Others.Where(o => o.Scaled == 5).Count() + 1)),
        // Another type than the set or range stores, which PostgreSQL reads as the converter does in every session.
        ("DateTimeOffset as a UTC DateTime, range", r => r.Window.Contains(r.UtcClock)),
        ("DateTimeOffset as a UTC DateTime, set", r => r.Moments.Contains(r.UtcClock)),
        ("DateOnly as a DateTime in a date column, range", r => r.Stay.Contains(r.DayAsDateTime)),
        ("DateOnly as a DateTime in a timestamp column, set", r => r.Days.Contains(r.DayAsTimestamp)),
        ("DateOnly as ISO text of the consumer's own, set", r => r.Days.Contains(r.DayIsoByHand)),
        ("DateTimeOffset as ISO text with its offset, set", r => r.Moments.Contains(r.MomentIso)),
        ("int as text of the consumer's own, the first by a plain order", r => r.Numbers.Contains(r.Others.OrderBy(o => o.Id).Select(o => o.NumberByHand).First())),
        ("TimeOnly as a TimeSpan, set", r => r.Times.Contains(r.TimeAsSpan)),
        ("decimal as a whole number of the consumer's own, set", r => r.Amounts.Contains(r.WholeAmount)),
        ("decimal as a whole number of the consumer's own, factory", r => DecimalRange.CreateFinite(r.WholeAmount, 9m, true, false).Contains(7m)),
        ("int as text of the consumer's own, set", r => r.Numbers.Contains(r.NumberByHand)),
        ("wrapper over Guid as text, set", r => r.Tenants.Contains(r.TenantText)),
        ("wrapper over int as text, set", r => r.Codes.Contains(r.CodeText)),
        ("string lower-cased on write and on read", r => r.Tags.Contains(r.LowerBothWays)),
        ("DateOnly as a DateTime at noon in a date column, set", r => r.Days.Remove(r.NoonInDate).IsEmpty),
        ("id of five digits as a long, set", r => r.Orders.Contains(r.OrderLong)),
        ("id of five digits as text, set", r => r.Orders.Contains(r.OrderText)),
        ("whole seconds on write", r => r.Shift.Contains(r.SecondsOnWrite)),
        ("string padded in a char column", r => r.Tags.Contains(r.Padded)),
        ("parameters with and without a converter", r => r.Scaled == Five && r.Levels.Contains(Five) && r.Code.Equals(CodeFive) && r.Codes.Contains(CodeFive)),
        ("a parameter picked by a converted column", r => r.Levels.Contains(r.Scaled == Five ? Five : r.Plain)),
        ("a nullable column that is NULL, coalesced", r => r.Levels.Contains(r.MaybeKept ?? 5)),
        ("a bound of another range", r => r.Price.Contains(r.Price.LowerBound()!.Value)),
        // A range takes no element of another store type, so the operand is cast to the element's own.
        ("DateOnly as ISO text of the consumer's own, range", r => r.Stay.Contains(r.DayIsoByHand)),
        ("DateOnly as a DateTime in a timestamp column, range", r => r.Stay.Contains(r.DayAsTimestamp)),
        ("DateOnly as ISO text of the consumer's own, factory", r => DateRange.CreateUnboundedEnd(r.DayIsoByHand, true).Overlaps(r.Stay)),
        ("DateOnly as ISO text of the consumer's own, set Remove", r => r.Days.Remove(r.DayIsoByHand).IsEmpty),
        ("int as a decimal of the consumer's own, range", r => r.Levels.Contains(r.NumberAsDecimal)),
        ("DateTimeOffset as a UTC DateTime, coalesced", r => r.Window.Contains(r.MaybeUtcClock ?? r.UtcClock)),
        ("DateTimeOffset as a UTC DateTime, the latest", r => r.Moments.Contains(r.Others.Max(o => o.UtcClock))),
        // What a converter stores as another type picks a row by its order as before.
        ("cents as a subquery's sort key only", r => r.Levels.Contains(r.Others.OrderByDescending(o => o.Scaled).Select(o => o.Five).First())),
        ("enum with a converter of its own to its number, plus one", r => r.Levels.Contains((int)r.FiveByHand + 1)),
        ("enum with a converter of its own to its number, halved", r => r.Levels.Contains((int)r.FiveByHand / 2)),
        ("DateTime as ISO text, set", r => r.Clocks.Contains(r.ClockIso)),
        ("DateTime cut to minutes both ways in a timestamptz column, set", r => r.Clocks.Contains(r.Minutes)),
        // What 11.0.0 answers keeps its rule: none of these stores another type, or EF Core's own converter does (review of PR #1076).
        ("wrapper over Instant, set", r => r.EventSet.Contains(r.Event)),
        ("wrapper over LocalDateTime, set", r => r.StampSet.Contains(r.Stamp)),
        ("wrapper over LocalTime, set", r => r.OpeningSet.Contains(r.Opening)),
        ("Instant as it is", r => r.Instants.Contains(r.InstantSame)),
        ("DateTime cut to seconds on write, its date", r => r.Days.Contains(DateOnly.FromDateTime(r.SecondsOnWrite.Date.AddDays(65)))),
        ("DateTime cut to seconds on write, its hour", r => r.Numbers.Add(9).Contains(r.SecondsOnWrite.Hour)),
        ("built-in: Guid as text, the greatest", r => r.Ids.Contains(r.Others.Max(o => o.Key))),
        ("built-in: Guid as text, a row picked by its order", r => r.Levels.Contains(r.Others.OrderBy(o => o.Key).Select(o => o.Five).First())),
        ("DateTimeOffset read with another offset, the hour of its UTC time", r => r.Numbers.Add(11).Contains(r.OffsetOnRead.UtcDateTime.Hour)),
        ("text trimmed both ways, coalesced with a parameter", r => r.Tags.Contains(r.MaybeTrimmed ?? Seven)),
        ("no converter", r => r.Levels.Contains(r.Plain))
    ];

    private static IEnumerable<(string Name, Expression<Func<ConvertedRow, bool>> Where)> Refused() =>
    [
        ("cents, range", r => r.Price.Contains(r.Cents)),
        ("cents, range set", r => r.Prices.Contains(r.Cents)),
        ("cents, set", r => r.Amounts.Contains(r.Cents)),
        ("cents, set Add", r => r.Amounts.Add(r.Cents).Count == 2),
        ("cents, set Remove", r => r.Amounts.Remove(r.Cents).Count == 2),
        ("cents, Clamp", r => r.Price.Clamp(r.Cents) == 1.25m),
        ("cents, factory", r => DecimalRange.CreateFinite(r.Cents, 5m, true, false).Contains(2m)),
        ("cents, computed", r => r.Price.Contains(r.Cents + 1m)),
        ("cents, coalesced", r => r.Price.Contains(r.MaybeCents ?? 1m)),
        ("cents, converted to double", r => r.Score.Contains((double)r.Cents)),
        ("int stored times 10, range", r => r.Levels.Contains(r.Scaled)),
        ("int stored times 10, calendar year", r => DateRange.Year(r.Scaled).IsEmpty()),
        ("wrapper stored times 10", r => r.Codes.Contains(r.ScaledCode)),
        ("date as MM/dd/yyyy text, set", r => r.Days.Contains(r.DayUs)),
        ("date as MM/dd/yyyy text, range", r => r.Stay.Contains(r.DayUs)),
        ("date as MM/dd/yyyy text, wrong only in another session", r => r.Days.Remove(r.DayUs).IsEmpty),
        ("DateTimeOffset as text without its offset, set", r => r.Moments.Contains(r.MomentNoOffset)),
        ("DateOnly as a day number, set", r => r.Numbers.Contains(r.Plain) && r.Days.Contains(r.DayNumber)),
        ("DateOnly as a DateTime at noon, set", r => r.Days.Remove(r.Noon).IsEmpty),
        ("DateOnly as a UTC DateTime in a timestamptz column, set", r => r.Days.Contains(r.DayZoned)),
        ("DateTimeOffset as a DateTime in a timestamp column, set", r => r.Moments.Contains(r.MomentUnzoned)),
        ("Guid as text without hyphens, ToString()", r => r.Tags.Contains(r.GuidPacked.ToString())),
        ("Guid as text without hyphens, concatenated", r => r.Tags.Contains(r.GuidPacked + "")),
        ("padded number, ToString()", r => r.Tags.Contains(r.PaddedNumber.ToString())),
        ("string reversed", r => r.Tags.Contains(r.Reversed)),
        ("second operand of a sum", r => r.Levels.Contains(r.Zero + r.Scaled)),
        ("first operand of a sum", r => r.Levels.Contains(r.Scaled + r.Zero)),
        ("second operand of ??", r => r.Levels.Contains(r.Missing ?? r.Scaled)),
        ("last arm of a condition", r => r.Levels.Contains(r.Id != 1 ? r.Plain : r.Scaled)),
        ("first arm of a condition", r => r.Levels.Contains(r.Id == 1 ? r.Scaled : r.Plain)),
        ("second argument of a function", r => r.Levels.Contains(Math.Max(r.Zero, r.Scaled))),
        ("argument of a function", r => r.Price.Contains(Math.Round(r.Cents, 2))),
        ("cast inside a sum", r => r.Longs.Contains((long)r.Scaled + 0L)),
        ("average of a subquery", r => r.Score.Contains(r.Others.Average(o => o.Scaled))),
        ("sum over a subquery", r => r.Levels.Contains(r.Others.Sum(o => o.Zero + o.Scaled))),
        ("string concatenation", r => r.Tags.Contains(r.Reversed + "")),
        ("number as text", r => r.Tags.Contains(r.Scaled.ToString())),
        ("property of a JSON document", r => r.Levels.Contains(r.Doc.Zero + r.Doc.Scaled)),
        ("sum as a calendar year", r => DateRange.Year(2000 + r.Scaled).IsEmpty()),
        ("enum stored times 10, cast", r => r.Levels.Contains((int)r.ScaledFive)),
        ("int stored times 10, step of Values", r => r.Levels.Values(r.Scaled).Count() == 1),
        ("int stored times 10, step of Split", r => r.Levels.Split(r.Scaled).Count() == 1),
        ("sum as a step", r => r.Levels.Values(r.Zero + r.Scaled).Count() == 1),
        ("TimeSpan stored doubled, step of Split", r => r.Shift.Split(r.Doubled).Count() == 2),
        ("int as text, the greater of two", r => r.Numbers.Contains(Math.Max(r.NumberByHand, r.NumberByHand))),
        ("decimal as a whole number, plus a fraction", r => r.Amounts.Contains(r.WholeAmount + 1.5m)),
        ("decimal as a whole number, divided", r => r.Amounts.Contains(r.WholeAmount / 2m)),
        ("decimal as a double", r => r.Amounts.Contains(r.AmountAsDouble)),
        ("double as text, cast to decimal", r => r.Amounts.Contains((decimal)r.DoubleText)),
        ("DateTimeOffset read with another offset, its hour", r => r.Numbers.Contains(r.AheadOfUtc.Hour)),
        ("DateTime as text, read as a moment", r => r.Window.Contains(r.ClockText)),
        ("a constant its converter changes", r => r.Numbers.Contains(r.LowerBothWays.IndexOf("B"))),
        ("lower-cased on read only", r => r.Tags.Contains(r.LowerOnRead)),
        // PostgreSQL reads text to the microsecond and stores an extreme of a range or set as infinity.
        ("DateOnly as ISO text without its extremes, set", r => r.Days.Contains(r.DayIsoFinite)),
        ("DateOnly as a DateTime in a date column without its extremes, range", r => r.Stay.Contains(r.DayInDateFinite)),
        ("DateTimeOffset as ISO text with seven digits, set", r => r.Moments.Contains(r.MomentSeven)),
        ("DateTimeOffset as ISO text with seven digits, set Add", r => r.Moments.Add(r.MomentSeven).Count == 1),
        ("TimeOnly as text with seven digits, set", r => r.Times.Contains(r.TimeSeven)),
        ("DateTime as text with seven digits, set", r => r.Clocks.Contains(r.ClockSeven)),
        ("LocalDate as ISO text without its extremes, range", r => r.LocalStay.Contains(r.LocalDayIsoFinite)),
        ("LocalDateTime as text with nine digits, set", r => r.LocalClocks.Contains(r.LocalClockNine)),
        ("Instant as text with nine digits, range", r => r.Instants.Contains(r.AtNine)),
        ("LocalTime as text with nine digits, set", r => r.LocalTimes.Contains(r.LocalTimeNine)),
        // Text orders 9 above 10, whichever picks the value.
        ("int as text of the consumer's own, the first by its order", r => r.Numbers.Contains(r.Others.OrderByDescending(o => o.NumberByHand).Select(o => o.NumberByHand).First())),
        ("int as text of the consumer's own, a row picked by its order", r => r.Numbers.Contains(r.Others.OrderByDescending(o => o.NumberByHand).Select(o => o.Scaled).First())),
        // The database computes with what the column stores, so only the column itself is asked about.
        ("DateTime as ISO text, as local time", r => r.Clocks.Contains(r.ClockIso.ToLocalTime())),
        ("DateTime as ISO text, as UTC", r => r.Clocks.Contains(r.ClockIso.ToUniversalTime())),
        ("LocalDateTime as a UTC DateTime, its hour", r => r.Numbers.Contains(r.LocalZoned.Hour)),
        ("LocalDateTime as a UTC DateTime, its time of day", r => r.LocalTimes.Contains(r.LocalZoned.TimeOfDay)),
        ("DateTimeOffset as a UTC DateTime, its hour", r => r.Numbers.Contains(r.UtcClock.Hour)),
        ("DateTimeOffset as a UTC DateTime, a month on", r => r.Moments.Contains(r.UtcClock.AddMonths(1))),
        ("wrapper over int as text, the greatest", r => r.Codes.Contains(r.Others.Max(o => o.CodeText))),
        ("wrapper over int as text, the first by its order", r => r.Codes.Contains(r.Others.OrderByDescending(o => o.CodeText).Select(o => o.CodeText).First())),
        ("int as text, the greater picked by a condition", r => r.Numbers.Contains(r.NumberByHand > r.NumberAgain ? r.NumberByHand : r.NumberAgain)),
        ("TimeOnly as a TimeSpan, hours on", r => r.Numbers.Contains(r.TimeAsSpan.AddHours(20).Hour)),
        ("TimeOnly as a TimeSpan, hours on, set", r => r.Times.Contains(r.TimeAsSpan.AddHours(20))),
        ("double as a decimal of the consumer's own, rounded", r => r.Doubles.Contains(Math.Round(r.DoubleAsDecimal))),
        ("double as a decimal of the consumer's own, cast to int", r => r.Numbers.Contains((int)r.DoubleAsDecimal)),
        ("int as a decimal of the consumer's own, ToString() of a sum", r => r.Tags.Contains((r.NumberAsDecimal + 1).ToString())),
        ("int as a decimal of the consumer's own, ToString()", r => r.Tags.Contains(r.NumberAsDecimal.ToString())),
        ("decimal as a whole number, plus a whole constant", r => r.Amounts.Contains(r.WholeAmount + 0m)),
        ("Guid as its own text, ToString()", r => r.Tags.Contains(r.GuidByHand.ToString())),
        ("decimal as a whole number, coalesced with a fraction", r => r.Amounts.Add(1.5m).Contains(r.MaybeWhole ?? 1.5m)),
        // PostgreSQL casts a double to 15 digits, writes a numeric with its scale, and rounds a number into an integer.
        ("decimal as a double, read through its text", r => r.Amounts.Contains(r.AmountAsRoundTrip)),
        ("string as a decimal", r => r.Tags.Contains(r.MaybeNumeral ?? "7")),
        ("string held as a Guid by the consumer's own converter, set", r => r.Tags.Contains(r.TextAsGuid)),
        ("long as a double", r => r.Longs.Contains(r.LongAsDouble)),
        // NodaTime's types reach further than the BCL's, whose extremes are infinity: default(LocalDate) is stored as -infinity.
        ("string lower-cased on write and on read, concatenated", r => r.Tags.Contains(r.LowerBothWays + "b")),
        ("step of Split, an int as a double of the consumer's own", r => r.Levels.Split(r.NumberAsDouble).Count() == 2),
        ("int as a double of the consumer's own, range", r => r.Levels.Contains(r.NumberAsDouble)),
        ("step of Split, a Duration as a TimeSpan", r => r.Instants.Split(r.StepByHand).Count() == 2),
        ("LocalDate as a DateOnly, range", r => r.LocalStay.Contains(r.LocalDay)),
        ("Instant as a DateTimeOffset, range", r => r.Instants.Contains(r.At)),
        ("Instant as a DateTimeOffset, coalesced", r => r.Instants.Contains(r.MaybeAt ?? r.At)),
        ("LocalDate as ISO text, range", r => r.LocalStay.Contains(r.LocalDayIso)),
        ("LocalDate as ISO text, factory", r => LocalDateRange.CreateUnboundedEnd(r.LocalDayIso, true).Overlaps(r.LocalStay)),
        ("LocalTime as a TimeOnly, set", r => r.LocalTimes.Contains(r.LocalTimeAsTimeOnly)),
        ("LocalDateTime as a UTC DateTime, set", r => r.LocalClocks.Contains(r.LocalZoned)),
        ("LocalDateTime as a UTC DateTime, range", r => r.LocalShift.Contains(r.LocalZoned)),
        ("LocalDateTime as a UTC DateTime, coalesced", r => r.LocalClocks.Contains(r.MaybeLocalZoned ?? r.LocalZoned)),
        ("LocalDateTime as a UTC DateTime, coalesced, range", r => r.LocalShift.Contains(r.MaybeLocalZoned ?? r.LocalZoned)),
        ("LocalDateTime as a UTC DateTime, in a condition", r => r.LocalClocks.Contains(r.Id == 1 ? r.LocalZoned : r.LocalPlain)),
        ("LocalDateTime as a UTC DateTime, after a plain arm", r => r.LocalClocks.Contains(r.Id != 1 ? r.LocalPlain : r.LocalZoned)),
        ("LocalDateTime beside one as a UTC DateTime", r => r.LocalClocks.Contains(r.Id == 1 ? r.LocalPlain : r.LocalZoned)),
        ("LocalDateTime as a UTC DateTime, set Add", r => r.LocalClocks.Add(r.LocalZoned).Count == 1),
        ("parameter beside it", r => r.Scaled == Five && r.Levels.Contains(Five) && r.Levels.Contains(r.Scaled))
    ];

    [TestMethod]
    public async Task AConvertedElement_AnswersAsMemoryDoes_OrIsRefused()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("converted_elements");
        await using (var seed = new ConvertedContext(connectionString))
        {
            await seed.Database.EnsureCreatedAsync();
            await seed.Database.ExecuteSqlRawAsync("CREATE FUNCTION euro_of(cents bigint) RETURNS numeric IMMUTABLE LANGUAGE sql AS 'SELECT cents / 100.0'");
            seed.Rows.Add(new ConvertedRow { Id = 1, Others = [new ConvertedOther()] });
            await seed.SaveChangesAsync();
        }

        var differences = new List<string>();
        foreach (var options in Sessions)
        {
            await using var context = new ConvertedContext(new NpgsqlConnectionStringBuilder(connectionString) { Options = options }.ConnectionString);
            var row = await context.Rows.AsNoTracking().Include(r => r.Others).SingleAsync();

            foreach (var (name, where) in Accepted())
            {
                Assert.IsTrue(where.Compile()(row), $"{name}: the row is made to match");
                try { if (await context.Rows.CountAsync(where) != 1) differences.Add($"[{options}] {name}: no row, where memory matches"); }
                catch (Exception error) { differences.Add($"[{options}] {name}: {error.GetType().Name} {error.Message.Split('\n')[0]}"); }
            }

            foreach (var (name, where) in Refused())
            {
                try { differences.Add($"[{options}] {name}: answered {await context.Rows.CountAsync(where)}, where it must be refused"); }
                catch (InvalidOperationException error) when (error.Message.Contains("value converter", StringComparison.Ordinal) && error.Message.Contains("column '", StringComparison.Ordinal)) { }
                catch (Exception error) { differences.Add($"[{options}] {name}: {error.GetType().Name} {error.Message.Split('\n')[0]}"); }
            }
        }

        Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
    }

    [TestMethod]
    public async Task AConvertedElement_IsRefusedInExecuteUpdateAndExecuteDelete_BeforeAnyRowChanges()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("converted_elements_write");
        await using var context = new ConvertedContext(connectionString);
        await context.Database.EnsureCreatedAsync();
        context.Rows.Add(new ConvertedRow { Id = 1 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        // Clamp of a DateTime with a time zone runs in memory, where a converter that changes the value does no harm.
        Assert.AreEqual(new DateTime(2026, 1, 1, 16, 0, 0), await context.Rows.Select(r => r.Shift.Clamp(r.LateUtc)).SingleAsync());

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Rows.Where(r => !r.Price.Contains(r.Cents)).ExecuteDeleteAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Price, r => DecimalRange.CreateUnboundedEnd(r.Cents, true))));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Rows.Where(r => !r.Levels.Contains(r.Zero + r.Scaled)).ExecuteDeleteAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Longs, r => r.Longs.Add((long)r.Scaled + 0L))));
        await context.Rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Codes, r => r.Codes.Add(r.Code)));

        var row = await context.Rows.AsNoTracking().SingleAsync();
        Assert.AreEqual(new ConvertedRow().Price, row.Price);
        Assert.AreEqual(new ConvertedRow().Codes, row.Codes);
    }

    /// <summary>
    /// A year or a step computed over a number EF Core stores as a <c>decimal</c> is computed as one, 9 / 2 as 4.5: it fails
    /// in the database, and is not cast to the year or step it is not (#1073).
    /// </summary>
    [TestMethod]
    public async Task AYearComputedInTheStoredType_FailsInTheDatabase_AndIsNotRounded()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ConvertedContext(await CompositionDatabase.Create("converted_elements_year"));
        await context.Database.EnsureCreatedAsync();
        context.Rows.Add(new ConvertedRow { Id = 1 });
        await context.SaveChangesAsync();

        Assert.AreEqual(1, await context.Rows.CountAsync(r => DateRange.Year(r.YearAsNumeric).Contains(new DateOnly(2027, 3, 7))));
        var error = await Assert.ThrowsExactlyAsync<PostgresException>(() => context.Rows.CountAsync(r => DateRange.Year(1000 + r.YearAsNumeric / 2).Contains(new DateOnly(2013, 3, 7))));
        Assert.AreEqual("42883", error.SqlState);
    }

    /// <summary>
    /// A step 11.0.0 answers is sent as it was: cast to an integer, a step over a range the query captured is planned another
    /// way, and PostgreSQL 16 raises that it is not greater than zero (#1073). PostgreSQL 18 raises for the step as it is too,
    /// as it does for 11.0.0, so the answer is asked of an older server only.
    /// </summary>
    [TestMethod]
    public async Task AStepKeptAsAWiderNumber_IsSentAsItIsStored_OverACapturedRange()
    {
        ContainerLifecycle.RequireServer();
        await using var context = new ConvertedContext(await CompositionDatabase.Create("converted_elements_step"));
        await context.Database.EnsureCreatedAsync();
        context.Rows.Add(new ConvertedRow { Id = 1 });
        await context.SaveChangesAsync();
        await context.Database.OpenConnectionAsync();
        var old = ((NpgsqlConnection)context.Database.GetDbConnection()).PostgreSqlVersion.Major < 18;

        foreach (var (where, column) in new (Expression<Func<ConvertedRow, bool>>, string)[]
                 {
                     (r => Captured.Split(r.StepAsNumeric).Count() == 2, "StepAsNumeric"),
                     (r => Captured.Values(r.StepAsNumeric).Count() == 2, "StepAsNumeric"),
                     (r => CapturedLongs.Values(r.AsULong).Count() == 2, "AsULong")
                 })
        {
            var query = context.Rows.Where(where);
            StringAssert.Contains(query.ToQueryString(), $"r.\"{column}\"");
            Assert.DoesNotContain($"r.\"{column}\"::", query.ToQueryString(), "the step is cast");
            if (old) Assert.AreEqual(1, await query.CountAsync(), $"{where}");
        }
    }

    /// <summary>
    /// A converter to local time gives the same moment in every process zone, and a <see cref="DateTimeOffset"/> is compared
    /// by its moment. UTC, the zone of CI, would not tell.
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task ATimestampReadAsLocalTime_IsComparedAsTheMomentItIs_WhateverTheProcessZone()
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await CompositionDatabase.Create("converted_elements_zone");
        using var zone = LocalTimeZone.UseBerlin();
        foreach (var options in Sessions)
        {
            await using var context = new ConvertedContext(new NpgsqlConnectionStringBuilder(connectionString) { Options = options }.ConnectionString);
            if (await context.Database.EnsureCreatedAsync())
            {
                context.Rows.Add(new ConvertedRow { Id = 1 });
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();
            }

            var row = await context.Rows.AsNoTracking().SingleAsync();
            Assert.AreEqual(DateTimeKind.Local, row.LocalRead.Kind);
            Assert.AreEqual(12, row.LocalRead.Hour, "Berlin, an hour ahead");
            Assert.IsTrue(row.Window.Contains(row.LocalRead));

            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Window.Contains(r.LocalRead)), $"range [{options}]");
            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Moments.Contains(r.Id == 1 ? r.LocalRead : r.Utc)), $"set, in a condition [{options}]");

            // 11.0.0 answers it in every process zone; the samples' extremes once refused it in all but UTC (review of PR #1076).
            Assert.AreEqual(1, await context.Rows.CountAsync(r => r.Moments.Contains(r.LocalOnRead)), $"DateTimeOffset read as local time [{options}]");

            // Its hour is the process's in memory and UTC's in SQL.
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Rows.CountAsync(r => r.Numbers.Contains(((DateTimeOffset)r.LocalRead).Hour)));

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Rows.CountAsync(r => r.Clocks.Contains(((DateTimeOffset)r.LocalRead).UtcDateTime)));

            // As a DateTime it is a clock time, which the database does not have.
            var clocks = DateTimeSet.From(new DateTime(2026, 1, 1, 12, 30, 0));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.Rows.CountAsync(r => clocks.Contains(r.LocalRead)));
        }
    }

    private static SmallCode CodeOf(int value) => SmallCode.Parse(value.ToString(CultureInfo.InvariantCulture), null);

    private static int ValueOf(SmallCode code) => int.Parse(code.ToString(null, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Reverse(string value) => new([.. value.Reverse()]);

    public sealed class ConvertedRow
    {
        private static readonly Guid Some = new("0f8fad5b-d9cb-469f-a165-70867728950e");

        public int Id { get; set; }
        public DecimalRange Price { get; set; } = DecimalRange.CreateFinite(1m, 2m, true, false);
        public DecimalRangeSet Prices { get; set; } = DecimalRangeSet.From([DecimalRange.CreateFinite(1m, 2m, true, false)]);
        public DecimalSet Amounts { get; set; } = DecimalSet.From([1.25m, 7m]);
        public decimal Cents { get; set; } = 1.25m;
        public decimal? MaybeCents { get; set; } = 1.25m;
        public decimal Rounded { get; set; } = 1.25m;
        public decimal AmountText { get; set; } = 1.25m;
        public Float64Range Score { get; set; } = Float64Range.CreateFinite(0, 10, true, true);
        public double AsNumeric { get; set; } = 1.5;
        public Int32Range Levels { get; set; } = Int32Range.CreateFinite(1, 10, true, false);
        public int Scaled { get; set; } = 5;
        public int Plain { get; set; } = 5;
        public int Zero { get; set; }
        public int? Missing { get; set; }
        public int AsUInt { get; set; } = 5;
        public int AsUShort { get; set; } = 5;
        public int AsSByte { get; set; } = 5;
        public long AsULong { get; set; } = 5;
        public Int32Set Numbers { get; set; } = Int32Set.From([5]);
        public Int64Set Longs { get; set; } = Int64Set.From([5L]);
        public Finger Five { get; set; } = Finger.Little;
        public Finger FiveByHand { get; set; } = Finger.Little;
        public Finger StrictFive { get; set; } = Finger.Little;
        public double DoubleAsUInt { get; set; } = 5;
        public double DoubleAsUShort { get; set; } = 5;
        public Float64Set Doubles { get; set; } = Float64Set.From([1.5d, 5d]);
        public Finger FiveText { get; set; } = Finger.Little;
        public Finger ScaledFive { get; set; } = Finger.Little;
        public string Currency { get; set; } = "EUR";
        public int NumberAsDouble { get; set; } = 5;
        public int YearText { get; set; } = 2026;
        public int YearBuiltIn { get; set; } = 2026;
        public decimal AmountAsDouble { get; set; } = 1.25m;
        public double DoubleText { get; set; } = 1.25;
        public int NumberAsDecimal { get; set; } = 5;
        public InstantSet<EventInstant> EventSet { get; set; } = InstantSet<EventInstant>.From([EventInstant.Parse("2026-01-01T11:30:00Z", null)]);
        public EventInstant Event { get; set; } = EventInstant.Parse("2026-01-01T11:30:00Z", null);
        public LocalDateTimeSet<WallClockStamp> StampSet { get; set; } = LocalDateTimeSet<WallClockStamp>.From([WallClockStamp.Parse("2026-01-01T11:30:00", null)]);
        public WallClockStamp Stamp { get; set; } = WallClockStamp.Parse("2026-01-01T11:30:00", null);
        public LocalTimeSet<OpeningTime> OpeningSet { get; set; } = LocalTimeSet<OpeningTime>.From([OpeningTime.Parse("11:30:00", null)]);
        public OpeningTime Opening { get; set; } = OpeningTime.Parse("11:30:00", null);
        public Instant InstantSame { get; set; } = Instant.FromUtc(2026, 1, 1, 11, 30);
        public string? MaybeTrimmed { get; set; }
        public decimal? MaybeWhole { get; set; }
        public DateTime Minutes { get; set; } = new(2026, 1, 1, 11, 30, 0, DateTimeKind.Utc);
        public decimal AmountAsRoundTrip { get; set; } = 1.25m;
        public string? MaybeNumeral { get; set; }
        public long LongAsDouble { get; set; } = 5;
        public DateTimeOffset LocalOnRead { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public int StepAsNumeric { get; set; } = 5;
        public DateTime ClockIso { get; set; } = new(2026, 1, 1, 11, 30, 0);
        public int YearAsNumeric { get; set; } = 2027;
        public int NumberAgain { get; set; } = 4;
        public double DoubleAsDecimal { get; set; } = 2.5;
        public DateTimeOffset? MaybeUtcClock { get; set; }
        public DateTimeOffset OffsetOnRead { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public LocalDateTime LocalZoned { get; set; } = new(2026, 1, 1, 23, 30);
        public LocalDateTime LocalPlain { get; set; } = new(2026, 1, 1, 23, 30);
        public LocalDateTime? MaybeLocalZoned { get; set; }
        public LocalDateTimeSet LocalClocks { get; set; } = LocalDateTimeSet.From([new LocalDateTime(2026, 1, 1, 23, 30)]);
        public LocalDateTimeRange LocalShift { get; set; } = LocalDateTimeRange.CreateFinite(new LocalDateTime(2026, 1, 1, 23, 30), new LocalDateTime(2026, 1, 1, 23, 45), true, false);
        public LocalDate LocalDayIso { get; set; } = new(2026, 3, 7);
        public LocalDate LocalDayIsoFinite { get; set; } = new(2026, 3, 7);
        public LocalDateTime LocalClockNine { get; set; } = new(2026, 1, 1, 23, 30);
        public LocalTime LocalTimeNine { get; set; } = new(23, 30);
        public LocalTime LocalTimeAsTimeOnly { get; set; } = new(23, 30);
        public Instant AtNine { get; set; } = Instant.FromUtc(2026, 1, 1, 11, 30);
        public Instant? MaybeAt { get; set; }
        public LocalTimeSet LocalTimes { get; set; } = LocalTimeSet.From([new LocalTime(23, 30)]);
        public DateTimeOffset AheadOfUtc { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public DateTime ClockText { get; set; } = new(2026, 1, 1, 11, 30, 0);
        public TimeSpan Step { get; set; } = TimeSpan.FromHours(4);
        public TimeSpan Doubled { get; set; } = TimeSpan.FromHours(4);
        public Duration StepByHand { get; set; } = Duration.FromHours(1);
        public int StepSame { get; set; } = 5;
        public ConvertedDocument Doc { get; set; } = new();
        public List<ConvertedOther> Others { get; set; } = [];
        public DateTimeOffsetRange Window { get; set; } = DateTimeOffsetRange.CreateFinite(new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero), true, false);
        public DateTimeOffsetSet Moments { get; set; } = DateTimeOffsetSet.From([new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero)]);
        public DateTimeOffset Utc { get; set; } = new(2026, 1, 1, 12, 30, 0, TimeSpan.FromHours(1));
        public DateTimeRange Shift { get; set; } = DateTimeRange.CreateFinite(new(2026, 1, 1, 8, 0, 0), new(2026, 1, 1, 16, 0, 0), true, false);
        public DateTime Clock { get; set; } = new(2026, 1, 1, 9, 0, 0);
        public StringSet Tags { get; set; } = StringSet.From(["a", "ab", "7", "5", "EUR", "Little", Some.ToString()]);
        public string Lower { get; set; } = "A";
        public string Reversed { get; set; } = "ab";
        public string NumberText { get; set; } = "7";
        public Int32Set<SmallCode> Codes { get; set; } = Int32Set<SmallCode>.From([CodeOf(5), CodeOf(7)]);
        public SmallCode Code { get; set; } = CodeOf(5);
        public SmallCode ScaledCode { get; set; } = CodeOf(5);
        public GuidSet<TenantId> Tenants { get; set; } = GuidSet<TenantId>.From([TenantId.Parse(Some.ToString(), null)]);
        public TenantId Tenant { get; set; } = TenantId.Parse(Some.ToString(), null);
        public StringSet<TextKey> Keys { get; set; } = StringSet<TextKey>.From([TextKey.Parse("k", null)]);
        public TextKey Key { get; set; } = TextKey.Parse("k", null);
        public GuidSet Ids { get; set; } = GuidSet.From([Some]);
        public Guid GuidText { get; set; } = Some;
        public DateSet Days { get; set; } = DateSet.From([new DateOnly(2026, 3, 7)]);
        public DateRange Stay { get; set; } = DateRange.CreateFinite(new(2026, 3, 1), new(2026, 4, 1), true, false);
        public DateOnly DayUs { get; set; } = new(2026, 3, 7);
        public DateOnly DayIso { get; set; } = new(2026, 3, 7);
        public DateTimeOffset UtcClock { get; set; } = new(2026, 1, 1, 12, 30, 0, TimeSpan.FromHours(1));
        public DateOnly DayAsDateTime { get; set; } = new(2026, 3, 7);
        public DateOnly DayAsTimestamp { get; set; } = new(2026, 3, 7);
        public DateOnly DayIsoByHand { get; set; } = new(2026, 3, 7);
        public DateOnly DayNumber { get; set; } = new(2026, 3, 7);
        public DateTimeOffset MomentIso { get; set; } = new(2026, 1, 1, 12, 30, 0, TimeSpan.FromHours(1));
        public DateTimeOffset MomentNoOffset { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public TimeSet Times { get; set; } = TimeSet.From([new TimeOnly(9, 30)]);
        public TimeOnly TimeAsSpan { get; set; } = new(9, 30);
        public LocalDateRange LocalStay { get; set; } = LocalDateRange.CreateFinite(new LocalDate(2026, 3, 1), new LocalDate(2026, 4, 1), true, false);
        public LocalDate LocalDay { get; set; } = new(2026, 3, 7);
        public InstantRange Instants { get; set; } = InstantRange.CreateFinite(Instant.FromUtc(2026, 1, 1, 10, 0), Instant.FromUtc(2026, 1, 1, 12, 0), true, false);
        public Instant At { get; set; } = Instant.FromUtc(2026, 1, 1, 11, 30);
        public decimal WholeAmount { get; set; } = 7m;
        public int NumberByHand { get; set; } = 5;
        public TenantId TenantText { get; set; } = TenantId.Parse(Some.ToString(), null);
        public SmallCode CodeText { get; set; } = CodeOf(5);
        public string LowerBothWays { get; set; } = "A";
        public string LowerOnRead { get; set; } = "A";
        public string TextAsGuid { get; set; } = Some.ToString();
        public DateTime LateUtc { get; set; } = new(2026, 1, 1, 18, 0, 0, DateTimeKind.Utc);
        public DateOnly Noon { get; set; } = new(2026, 3, 7);
        public DateOnly NoonInDate { get; set; } = new(2026, 3, 7);
        public DateOnly DayZoned { get; set; } = new(2026, 3, 7);
        public DateTimeOffset MomentUnzoned { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public Int32Set<OrderNumber> Orders { get; set; } = Int32Set<OrderNumber>.From([new OrderNumber(54321)]);
        public OrderNumber OrderLong { get; set; } = new(54321);
        public OrderNumber OrderText { get; set; } = new(54321);
        public Guid GuidByHand { get; set; } = Some;
        public Guid GuidPacked { get; set; } = Some;
        public int PaddedNumber { get; set; } = 5;
        public Finger Letter { get; set; } = Finger.Little;
        public string TrimmedOnRead { get; set; } = " ab";
        public DateTime SecondsOnWrite { get; set; } = new(2026, 1, 1, 9, 0, 0, 500);
        public DateTime SecondsOnRead { get; set; } = new(2026, 1, 1, 9, 0, 0, 500);
        public DateTime LocalRead { get; set; } = new(2026, 1, 1, 11, 30, 0, DateTimeKind.Utc);
        public string Padded { get; set; } = "ab";
        public int? MaybeKept { get; set; }
        public YearMonthRange Months { get; set; } = YearMonthRange.CreateFinite(new YearMonth(2026, 1), new YearMonth(2026, 6), true, true);
        public YearMonthSet MonthSet { get; set; } = YearMonthSet.From([new YearMonth(2026, 3)]);
        public YearMonth Month { get; set; } = new(2026, 3);
        public DateOnly DayIsoFinite { get; set; } = new(2026, 3, 7);
        public DateOnly DayInDateFinite { get; set; } = new(2026, 3, 7);
        public DateTimeOffset MomentSeven { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
        public TimeOnly TimeSeven { get; set; } = new(9, 30);
        public DateTimeSet Clocks { get; set; } = DateTimeSet.From([new DateTime(2026, 1, 1, 11, 30, 0)]);
        public DateTime ClockSeven { get; set; } = new(2026, 1, 1, 11, 30, 0);
        public decimal RoundedOnRead { get; set; } = 1.25m;
    }

    public enum Finger : byte { None, Thumb, Index, Middle, Ring, Little }

    /// <summary>An id that takes five digits only, so it rejects most numbers.</summary>
    public readonly record struct OrderNumber : IFormattable, IParsable<OrderNumber>, IComparable<OrderNumber>
    {
        public OrderNumber(int value) => Value = value is >= 10_000 and <= 99_999 ? value : throw new ArgumentOutOfRangeException(nameof(value));

        public int Value { get; }

        public static OrderNumber Parse(string s, IFormatProvider? provider) => new(int.Parse(s, CultureInfo.InvariantCulture));

        public static bool TryParse(string? s, IFormatProvider? provider, out OrderNumber result)
        {
            var parsed = int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value is >= 10_000 and <= 99_999;
            result = parsed ? new OrderNumber(value) : default;
            return parsed;
        }

        public int CompareTo(OrderNumber other) => Value.CompareTo(other.Value);

        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, CultureInfo.InvariantCulture);
    }

    public sealed class ConvertedDocument
    {
        public int Zero { get; set; }
        public int Scaled { get; set; } = 5;
    }

    public sealed class ConvertedOther
    {
        public int Id { get; set; }
        public int Zero { get; set; }
        public int Scaled { get; set; } = 5;
        public string Name { get; set; } = "a";
        public DateOnly DayText { get; set; } = new(2026, 3, 7);
        public int NumberByHand { get; set; } = 5;
        public int NumberBuiltIn { get; set; } = 5;
        public int Five { get; set; } = 5;
        public Guid Key { get; set; } = new("0f8fad5b-d9cb-469f-a165-70867728950e");
        public SmallCode CodeText { get; set; } = CodeOf(5);
        public DateTimeOffset UtcClock { get; set; } = new(2026, 1, 1, 11, 30, 0, TimeSpan.Zero);
    }

    private static readonly int[] Sought = [4, 5, 6];

    private static int Five => 5;

    private static string Seven => "7";

    private static Int32Range Captured => Int32Range.CreateFinite(1, 10, true, false);

    private static Int64Range CapturedLongs => Int64Range.CreateFinite(1, 10, true, false);

    private static string IsoClock(DateTime v) => v == DateTime.MaxValue ? "infinity" : v == DateTime.MinValue ? "-infinity" : v.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

    private static DateTime ClockOfIso(string v) => v switch { "infinity" => DateTime.MaxValue, "-infinity" => DateTime.MinValue, _ => DateTime.Parse(v, CultureInfo.InvariantCulture) };

    private static SmallCode CodeFive => CodeOf(5);

    /// <summary>The database's own <c>euro_of(bigint)</c>, which reads the cents.</summary>
    public static decimal EuroOf(decimal amount) => amount;

    private static Finger Defined(int value) => Enum.IsDefined((Finger)value) ? (Finger)value : throw new ArgumentOutOfRangeException(nameof(value));

    private static DateTime WholeMinutes(DateTime value) => new(value.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    private static DateTime WholeSeconds(DateTime value) => new(value.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);

    // A date or a moment as ISO text, and at its extremes as the infinity a range or set stores there.
    private static string IsoDay(DateOnly v) => v == DateOnly.MaxValue ? "infinity" : v == DateOnly.MinValue ? "-infinity" : v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly DayOfIso(string v) => v switch { "infinity" => DateOnly.MaxValue, "-infinity" => DateOnly.MinValue, _ => DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture) };

    private static string IsoMoment(DateTimeOffset v)
        => v == DateTimeOffset.MaxValue ? "infinity" : v == DateTimeOffset.MinValue ? "-infinity" : v.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);

    private static DateTimeOffset MomentOfIso(string v)
        => v switch { "infinity" => DateTimeOffset.MaxValue, "-infinity" => DateTimeOffset.MinValue, _ => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture) };

    // A day as a DateTime at a time of day, and at its upper extreme as the DateTime Npgsql writes as infinity. Such
    // converters keep the extremes, so the rows below that use them are refused for their own rule alone.
    private static DateTime DayAt(DateOnly v, TimeOnly time) => v == DateOnly.MaxValue ? DateTime.MaxValue : v.ToDateTime(time);

    private static string ThreeLetters(string code) => code.Length == 3 && code.All(char.IsUpper) ? code : throw new FormatException(code);

    private sealed class ConvertedContext(string connectionString) : DbContext
    {
        public DbSet<ConvertedRow> Rows => Set<ConvertedRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRangesNodaTime().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            var rows = modelBuilder.Entity<ConvertedRow>();
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.Property(r => r.Cents).HasConversion(v => (long)(v * 100m), v => v / 100m);
            rows.Property(r => r.MaybeCents).HasConversion(v => (long)(v!.Value * 100m), v => v / 100m);
            rows.Property(r => r.Rounded).HasConversion(v => Math.Round(v, 2), v => v);
            rows.Property(r => r.AmountText).HasConversion<string>();
            rows.Property(r => r.AsNumeric).HasConversion<decimal>();
            rows.Property(r => r.Scaled).HasConversion(v => v * 10, v => v / 10);
            rows.Property(r => r.AsUInt).HasConversion<uint>();
            rows.Property(r => r.AsUShort).HasConversion<ushort>();
            rows.Property(r => r.AsSByte).HasConversion<sbyte>();
            rows.Property(r => r.AsULong).HasConversion<ulong>();
            rows.Property(r => r.FiveByHand).HasConversion(v => (int)v, v => (Finger)v);
            rows.Property(r => r.StrictFive).HasConversion(v => (int)v, v => Defined(v));
            rows.Property(r => r.DoubleAsUInt).HasConversion<uint>();
            rows.Property(r => r.DoubleAsUShort).HasConversion<ushort>();
            modelBuilder.HasDbFunction(() => EuroOf(default)).HasName("euro_of");
            rows.Property(r => r.FiveText).HasConversion<string>();
            rows.Property(r => r.ScaledFive).HasConversion(v => (int)v * 10, v => (Finger)(v / 10));
            rows.Property(r => r.Currency).HasConversion(v => v, v => ThreeLetters(v));
            rows.Property(r => r.Doubled).HasConversion(v => v * 2, v => v / 2);
            rows.Property(r => r.StepByHand).HasConversion(v => v.ToTimeSpan(), v => Duration.FromTimeSpan(v));
            rows.Property(r => r.NumberAsDouble).HasConversion(v => (double)v, v => (int)v);
            rows.Property(r => r.YearText).HasConversion(v => v.ToString(CultureInfo.InvariantCulture), v => int.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.YearBuiltIn).HasConversion<string>();
            rows.Property(r => r.AmountAsDouble).HasConversion(v => (double)v, v => (decimal)v);
            rows.Property(r => r.DoubleText).HasConversion(v => v.ToString("R", CultureInfo.InvariantCulture), v => double.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.AheadOfUtc).HasConversion(v => v.UtcDateTime, v => new DateTimeOffset(v.Ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(2)));
            rows.Property(r => r.ClockText).HasConversion(v => v.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), v => DateTime.Parse(v, CultureInfo.InvariantCulture));
            modelBuilder.Entity<ConvertedOther>().Property(o => o.DayText).HasConversion(v => IsoDay(v), v => DayOfIso(v));
            modelBuilder.Entity<ConvertedOther>().Property(o => o.NumberByHand).HasConversion(v => v.ToString(CultureInfo.InvariantCulture), v => int.Parse(v, CultureInfo.InvariantCulture));
            modelBuilder.Entity<ConvertedOther>().Property(o => o.NumberBuiltIn).HasConversion<string>();
            modelBuilder.Entity<ConvertedOther>().Property(o => o.CodeText).HasConversion(v => v.ToString(null, CultureInfo.InvariantCulture), v => SmallCode.Parse(v, null));
            modelBuilder.Entity<ConvertedOther>().Property(o => o.UtcClock).HasConversion(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));
            rows.Property(r => r.NumberAsDecimal).HasColumnType("numeric(12,2)").HasConversion(v => (decimal)v, v => (int)v);
            rows.Property(r => r.Event).HasConversion(v => InstantPattern.ExtendedIso.Parse(v.ToString()).Value, v => EventInstant.Parse(InstantPattern.ExtendedIso.Format(v), null));
            rows.Property(r => r.Stamp).HasConversion(v => LocalDateTimePattern.ExtendedIso.Parse(v.ToString()).Value, v => WallClockStamp.Parse(LocalDateTimePattern.ExtendedIso.Format(v), null));
            rows.Property(r => r.Opening).HasConversion(v => LocalTimePattern.ExtendedIso.Parse(v.ToString()).Value, v => OpeningTime.Parse(LocalTimePattern.ExtendedIso.Format(v), null));
            rows.Property(r => r.InstantSame).HasConversion(v => v, v => v);
            rows.Property(r => r.MaybeTrimmed).HasConversion(v => v!.Trim(), v => v.Trim());
            rows.Property(r => r.MaybeWhole).HasConversion(v => (long)v!.Value, v => v);
            rows.Property(r => r.Minutes).HasColumnType("timestamp with time zone").HasConversion(v => WholeMinutes(v), v => WholeMinutes(v));
            rows.Property(r => r.AmountAsRoundTrip).HasConversion(v => (double)v, v => decimal.Parse(v.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture));
            rows.Property(r => r.MaybeNumeral).HasConversion(v => decimal.Parse(v!, CultureInfo.InvariantCulture), v => v.ToString(CultureInfo.InvariantCulture));
            rows.Property(r => r.LongAsDouble).HasConversion(v => (double)v, v => (long)v);
            rows.Property(r => r.LocalOnRead).HasConversion(v => v.ToUniversalTime(), v => v.ToLocalTime());
            modelBuilder.Entity<ConvertedOther>().Property(o => o.Key).HasConversion<string>();
            rows.Property(r => r.StepAsNumeric).HasConversion<decimal>();
            rows.Property(r => r.ClockIso).HasConversion(v => IsoClock(v), v => ClockOfIso(v));
            rows.Property(r => r.YearAsNumeric).HasConversion<decimal>();
            rows.Property(r => r.NumberAgain).HasConversion(v => v.ToString(CultureInfo.InvariantCulture), v => int.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.DoubleAsDecimal).HasConversion(v => (decimal)v, v => (double)v);
            rows.Property(r => r.MaybeUtcClock).HasConversion(v => v!.Value.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));
            rows.Property(r => r.OffsetOnRead).HasConversion(v => v.ToUniversalTime(), v => v.ToOffset(TimeSpan.FromHours(2)));
            rows.Property(r => r.LocalDayIso).HasConversion(v => IsoDay(v == LocalDate.MinIsoValue ? DateOnly.MinValue : v.ToDateOnly()), v => v == "-infinity" ? LocalDate.MinIsoValue : LocalDate.FromDateOnly(DayOfIso(v)));
            rows.Property(r => r.LocalDayIsoFinite).HasConversion(v => LocalDatePattern.Iso.Format(v), v => LocalDatePattern.Iso.Parse(v).Value);
            rows.Property(r => r.LocalClockNine).HasConversion(
                v => v == LocalDateTime.MaxIsoValue ? "infinity" : v == LocalDateTime.MinIsoValue ? "-infinity" : LocalDateTimePattern.ExtendedIso.Format(v),
                v => v == "infinity" ? LocalDateTime.MaxIsoValue : v == "-infinity" ? LocalDateTime.MinIsoValue : LocalDateTimePattern.ExtendedIso.Parse(v).Value);
            rows.Property(r => r.LocalTimeNine).HasConversion(v => LocalTimePattern.ExtendedIso.Format(v), v => LocalTimePattern.ExtendedIso.Parse(v).Value);
            rows.Property(r => r.LocalTimeAsTimeOnly).HasConversion(v => v.ToTimeOnly(), v => LocalTime.FromTimeOnly(v));
            rows.Property(r => r.AtNine).HasConversion(
                v => v == Instant.MaxValue ? "infinity" : v == Instant.MinValue ? "-infinity" : InstantPattern.ExtendedIso.Format(v),
                v => v == "infinity" ? Instant.MaxValue : v == "-infinity" ? Instant.MinValue : InstantPattern.ExtendedIso.Parse(v).Value);
            rows.Property(r => r.MaybeAt).HasConversion(v => v!.Value.ToDateTimeOffset(), v => Instant.FromDateTimeOffset(v));
            rows.Property(r => r.MaybeLocalZoned).HasConversion(v => DateTime.SpecifyKind(v!.Value.ToDateTimeUnspecified(), DateTimeKind.Utc), v => LocalDateTime.FromDateTime(v));
            rows.Property(r => r.LocalZoned).HasConversion(v => DateTime.SpecifyKind(v.ToDateTimeUnspecified(), DateTimeKind.Utc), v => LocalDateTime.FromDateTime(v));
            rows.Property(r => r.StepSame).HasConversion(v => v, v => v);
            rows.ComplexProperty(r => r.Doc, doc =>
            {
                doc.ToJson();
                doc.Property(d => d.Scaled).HasConversion(v => v * 10, v => v / 10);
            });
            modelBuilder.Entity<ConvertedOther>().Property(o => o.Scaled).HasConversion(v => v * 10, v => v / 10);
            rows.Property(r => r.Utc).HasConversion(v => v.ToUniversalTime(), v => v);
            rows.Property(r => r.Clock).HasColumnType("timestamp").HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Local));
            rows.Property(r => r.Lower).HasConversion(v => v.ToLowerInvariant(), v => v);
            rows.Property(r => r.Reversed).HasConversion(v => Reverse(v), v => Reverse(v));
            rows.Property(r => r.NumberText).HasConversion<int>();
            rows.Property(r => r.Code).HasConversion(v => ValueOf(v), v => CodeOf(v));
            rows.Property(r => r.ScaledCode).HasConversion(v => ValueOf(v) * 10, v => CodeOf(v / 10));
            rows.Property(r => r.Tenant).HasConversion(v => Guid.Parse(v.ToString(null, null)), v => TenantId.Parse(v.ToString(), null));
            rows.Property(r => r.Key).HasConversion(v => v.ToString(null, null), v => TextKey.Parse(v, null));
            rows.Property(r => r.GuidText).HasConversion<string>();
            rows.Property(r => r.UtcClock).HasConversion(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));
            rows.Property(r => r.DayAsDateTime).HasColumnType("date").HasConversion(v => DayAt(v, TimeOnly.MinValue), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.DayAsTimestamp).HasColumnType("timestamp without time zone").HasConversion(v => DayAt(v, TimeOnly.MinValue), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.DayIsoByHand).HasConversion(v => IsoDay(v), v => DayOfIso(v));
            rows.Property(r => r.DayIsoFinite).HasConversion(v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), v => DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture));
            rows.Property(r => r.DayInDateFinite).HasColumnType("date").HasConversion(v => v.ToDateTime(TimeOnly.MinValue), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.MomentSeven).HasConversion(v => v.ToString("O", CultureInfo.InvariantCulture), v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.TimeSeven).HasConversion(v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), v => TimeOnly.ParseExact(v, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
            rows.Property(r => r.ClockSeven).HasConversion(v => v.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture), v => DateTime.ParseExact(v, "yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
            rows.Property(r => r.RoundedOnRead).HasConversion(v => v, v => Math.Round(v, 2));
            rows.Property(r => r.DayNumber).HasConversion(v => v.DayNumber, v => DateOnly.FromDayNumber(v));
            rows.Property(r => r.MomentIso).HasConversion(v => IsoMoment(v), v => MomentOfIso(v));
            rows.Property(r => r.MomentNoOffset).HasConversion(
                v => v == DateTimeOffset.MaxValue ? "infinity" : v == DateTimeOffset.MinValue ? "-infinity" : v.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                v => v == "infinity" ? DateTimeOffset.MaxValue : v == "-infinity" ? DateTimeOffset.MinValue : DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal));
            rows.Property(r => r.TimeAsSpan).HasConversion(v => v.ToTimeSpan(), v => TimeOnly.FromTimeSpan(v));
            rows.Property(r => r.LocalDay).HasConversion(v => v.ToDateOnly(), v => LocalDate.FromDateOnly(v));
            rows.Property(r => r.At).HasConversion(v => v.ToDateTimeOffset(), v => Instant.FromDateTimeOffset(v));
            rows.Property(r => r.WholeAmount).HasConversion(v => (long)v, v => v);
            rows.Property(r => r.NumberByHand).HasConversion(v => v.ToString(CultureInfo.InvariantCulture), v => int.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.TenantText).HasConversion(v => v.ToString(null, null), v => TenantId.Parse(v, null));
            rows.Property(r => r.CodeText).HasConversion(v => v.ToString(null, CultureInfo.InvariantCulture), v => SmallCode.Parse(v, null));
            rows.Property(r => r.LowerBothWays).HasConversion(v => v.ToLowerInvariant(), v => v.ToLowerInvariant());
            rows.Property(r => r.LowerOnRead).HasConversion(v => v, v => v.ToLowerInvariant());
            rows.Property(r => r.TextAsGuid).HasConversion(v => Guid.Parse(v), v => v.ToString());
            rows.Property(r => r.LateUtc).HasConversion(v => v.AddHours(1), v => v.AddHours(-1));
            rows.Property(r => r.Noon).HasColumnType("timestamp without time zone").HasConversion(v => v == DateOnly.MinValue ? DateTime.MinValue : DayAt(v, new TimeOnly(12, 0)), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.NoonInDate).HasColumnType("date").HasConversion(v => v == DateOnly.MinValue ? DateTime.MinValue : DayAt(v, new TimeOnly(12, 0)), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.DayZoned).HasConversion(v => DateTime.SpecifyKind(DayAt(v, TimeOnly.MinValue), DateTimeKind.Utc), v => DateOnly.FromDateTime(v));
            rows.Property(r => r.MomentUnzoned).HasColumnType("timestamp without time zone").HasConversion(v => DateTime.SpecifyKind(v.UtcDateTime, DateTimeKind.Unspecified), v => new DateTimeOffset(v.Ticks, TimeSpan.Zero));
            rows.Property(r => r.OrderLong).HasConversion(v => (long)v.Value, v => new OrderNumber((int)v));
            rows.Property(r => r.OrderText).HasConversion(v => v.Value.ToString(CultureInfo.InvariantCulture), v => new OrderNumber(int.Parse(v, CultureInfo.InvariantCulture)));
            rows.Property(r => r.GuidByHand).HasConversion(v => v.ToString(), v => Guid.Parse(v));
            rows.Property(r => r.GuidPacked).HasConversion(v => v.ToString("N"), v => Guid.Parse(v));
            rows.Property(r => r.PaddedNumber).HasConversion(v => v.ToString("D5", CultureInfo.InvariantCulture), v => int.Parse(v, CultureInfo.InvariantCulture));
            rows.Property(r => r.Letter).HasConversion(v => v.ToString().Substring(0, 2), v => Enum.GetValues<Finger>().First(finger => finger.ToString().StartsWith(v)));
            rows.Property(r => r.TrimmedOnRead).HasConversion(v => v, v => v.Trim());
            rows.Property(r => r.SecondsOnWrite).HasColumnType("timestamp").HasConversion(v => WholeSeconds(v), v => v);
            rows.Property(r => r.SecondsOnRead).HasColumnType("timestamp").HasConversion(v => v, v => WholeSeconds(v));
            rows.Property(r => r.LocalRead).HasConversion(v => v.ToUniversalTime(), v => v.ToLocalTime());
            rows.Property(r => r.Padded).HasColumnType("character(5)").HasConversion(v => v.PadRight(5), v => v.TrimEnd());
            rows.Property(r => r.MaybeKept).HasConversion(v => v!.Value, v => v);
            rows.Property(r => r.DayUs).HasConversion(
                v => v.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
                v => DateOnly.ParseExact(v, "MM/dd/yyyy", CultureInfo.InvariantCulture));
            rows.Property(r => r.DayIso).HasConversion<string>();
            rows.Property(r => r.Month).HasConversion(v => v.OnDayOfMonth(1), v => v.ToYearMonth());
        }
    }
}
