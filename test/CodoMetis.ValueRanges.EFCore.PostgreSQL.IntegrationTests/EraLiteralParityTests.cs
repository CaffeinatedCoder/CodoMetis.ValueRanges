using System.Linq.Expressions;
using CodoMetis.ValueRanges.Conventions.Tests;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// A NodaTime date or timestamp in year 1, 0, -1 or the lowest PostgreSQL accepts finds its row
/// written into the SQL as a constant, as it does bound as a parameter (#626). NodaTime's ISO text
/// counts years astronomically (<c>0000</c>, <c>-0001</c>), which PostgreSQL refuses with
/// <c>22008</c> or <c>22007</c>; a literal writes PostgreSQL's era form, <c>0001-12-01 BC</c>.
/// </summary>
/// <remarks>
/// Every NodaTime range, range set and value set over a date or timestamp, the YearMonth ones and the
/// wrapper arities included,
/// each compared with <c>==</c> and asked <c>Contains</c>, with the operand inlined by
/// <see cref="EF.Constant{T}(T)"/> and as a parameter. Year 1 is the control: it has always worked.
/// </remarks>
[TestClass]
public sealed class EraLiteralParityTests
{
    private const int FirstId = 62_600;

    /// <summary>Year 1, the two years PostgreSQL writes as BC, and the lowest year a <c>date</c> or <c>timestamp</c> holds, 4714 BC.</summary>
    private static readonly int[] Years = [1, 0, -1, -4713];

    // 4714 BC starts on 24 November in PostgreSQL; every other year starts on 1 January.
    private static LocalDate Day(int year) => year == -4713 ? new LocalDate(year, 11, 24) : new LocalDate(year, 1, 1);

    private static LocalDateTime Clock(int year) => Day(year).At(new LocalTime(12, 30));

    private static Instant Moment(int year) => Clock(year).InUtc().ToInstant();

    private static YearMonth Month(int year) => year == -4713 ? new YearMonth(year, 12) : new YearMonth(year, 1);

    [TestMethod]
    [DataRow(0, "LocalDateRange")]
    [DataRow(1, "LocalDateRangeSet")]
    [DataRow(2, "LocalDateSet")]
    [DataRow(3, "LocalDateTimeRange")]
    [DataRow(4, "LocalDateTimeSet")]
    [DataRow(5, "InstantRange")]
    [DataRow(6, "InstantRangeSet")]
    [DataRow(7, "InstantSet")]
    [DataRow(8, "YearMonthRange")]
    [DataRow(9, "YearMonthRangeSet")]
    [DataRow(10, "YearMonthSet")]
    [DataRow(11, "LocalDateTimeRangeSet")]
    [DataRow(12, "LocalDateSet<CalendarDay>")]
    [DataRow(13, "LocalDateTimeSet<WallClockStamp>")]
    [DataRow(14, "InstantSet<EventInstant>")]
    public async Task AYearBeforeOne_FindsItsRow_InlinedAsAsAParameter(int type, string name)
    {
        ContainerLifecycle.RequireDatabase();

        var failures = new List<string>();

        for (var index = 0; index < Years.Length; index++)
        {
            var year = Years[index];
            var id   = FirstId + type * 10 + index;
            var row  = new Reservation { Id = id };
            var checks = Checks(type, year, row);

            await using (var write = new IntegrationDbContext())
            {
                write.Reservations.Add(row);
                await write.SaveChangesAsync();
            }

            await using var read = new IntegrationDbContext();
            foreach (var (what, predicate) in checks)
            {
                try
                {
                    var count = await read.Reservations.Where(r => r.Id == id).CountAsync(predicate);
                    if (count != 1) failures.Add($"year {year}, {what}: {count} rows, expected 1");
                }
                catch (Exception exception)
                {
                    failures.Add($"year {year}, {what}: {exception.GetType().Name}: {exception.Message.Split('\n')[0]}");
                }
            }
        }

        Assert.AreEqual(0, failures.Count, $"{name}:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static List<(string What, Expression<Func<Reservation, bool>> Predicate)> Checks(int type, int year, Reservation row)
    {
        switch (type)
        {
            case 0:
            {
                var value = LocalDateRange.CreateFinite(Day(year), Day(year).PlusDays(20));
                var probe = Day(year).PlusDays(3);
                row.NodaPeriod = value;
                return [("== constant", r => r.NodaPeriod == EF.Constant(value)), ("== parameter", r => r.NodaPeriod == value),
                        ("Contains constant", r => r.NodaPeriod.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaPeriod.Contains(probe))];
            }
            case 1:
            {
                var value = RangeSet<LocalDateRange, LocalDate>.From([LocalDateRange.CreateFinite(Day(year), Day(year).PlusDays(20))]);
                var probe = Day(year).PlusDays(3);
                row.NodaBlockedDays = value;
                return [("== constant", r => r.NodaBlockedDays == EF.Constant(value)), ("== parameter", r => r.NodaBlockedDays == value),
                        ("Contains constant", r => r.NodaBlockedDays.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaBlockedDays.Contains(probe))];
            }
            case 2:
            {
                var probe = Day(year);
                var value = LocalDateSet.From([probe, Day(year).PlusDays(5)]);
                row.NodaHolidays = value;
                return [("== constant", r => r.NodaHolidays == EF.Constant(value)), ("== parameter", r => r.NodaHolidays == value),
                        ("Contains constant", r => r.NodaHolidays.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaHolidays.Contains(probe))];
            }
            case 3:
            {
                var value = LocalDateTimeRange.CreateFinite(Clock(year), Clock(year).PlusDays(20));
                var probe = Clock(year).PlusHours(5);
                row.NodaWallClock = value;
                return [("== constant", r => r.NodaWallClock == EF.Constant(value)), ("== parameter", r => r.NodaWallClock == value),
                        ("Contains constant", r => r.NodaWallClock.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaWallClock.Contains(probe))];
            }
            case 4:
            {
                var probe = Clock(year);
                var value = LocalDateTimeSet.From([probe, Clock(year).PlusDays(5)]);
                row.NodaMarks = value;
                return [("== constant", r => r.NodaMarks == EF.Constant(value)), ("== parameter", r => r.NodaMarks == value),
                        ("Contains constant", r => r.NodaMarks.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaMarks.Contains(probe))];
            }
            case 5:
            {
                var value = InstantRange.CreateFinite(Moment(year), Moment(year) + Duration.FromDays(20));
                var probe = Moment(year) + Duration.FromHours(5);
                row.NodaWindow = value;
                return [("== constant", r => r.NodaWindow == EF.Constant(value)), ("== parameter", r => r.NodaWindow == value),
                        ("Contains constant", r => r.NodaWindow.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaWindow.Contains(probe))];
            }
            case 6:
            {
                var value = RangeSet<InstantRange, Instant>.From([InstantRange.CreateFinite(Moment(year), Moment(year) + Duration.FromDays(20))]);
                var probe = Moment(year) + Duration.FromHours(5);
                row.NodaWindows = value;
                return [("== constant", r => r.NodaWindows == EF.Constant(value)), ("== parameter", r => r.NodaWindows == value),
                        ("Contains constant", r => r.NodaWindows.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaWindows.Contains(probe))];
            }
            case 7:
            {
                var probe = Moment(year);
                var value = InstantSet.From([probe, Moment(year) + Duration.FromDays(5)]);
                row.NodaOccurrences = value;
                return [("== constant", r => r.NodaOccurrences == EF.Constant(value)), ("== parameter", r => r.NodaOccurrences == value),
                        ("Contains constant", r => r.NodaOccurrences.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaOccurrences.Contains(probe))];
            }
            case 8:
            {
                var value = YearMonthRange.CreateFinite(Month(year), Month(year).PlusMonths(1));
                var probe = Month(year);
                row.BillingPeriod = value;
                return [("== constant", r => r.BillingPeriod == EF.Constant(value)), ("== parameter", r => r.BillingPeriod == value),
                        ("Contains constant", r => r.BillingPeriod.Contains(EF.Constant(probe))), ("Contains parameter", r => r.BillingPeriod.Contains(probe))];
            }
            case 9:
            {
                var value = RangeSet<YearMonthRange, YearMonth>.From([YearMonthRange.CreateFinite(Month(year), Month(year).PlusMonths(1))]);
                var probe = Month(year);
                row.BillingPeriods = value;
                return [("== constant", r => r.BillingPeriods == EF.Constant(value)), ("== parameter", r => r.BillingPeriods == value),
                        ("Contains constant", r => r.BillingPeriods.Contains(EF.Constant(probe))), ("Contains parameter", r => r.BillingPeriods.Contains(probe))];
            }
            case 10:
            {
                var probe = Month(year);
                var value = YearMonthSet.From([probe, Month(year).PlusMonths(1)]);
                row.BillingMonths = value;
                return [("== constant", r => r.BillingMonths == EF.Constant(value)), ("== parameter", r => r.BillingMonths == value),
                        ("Contains constant", r => r.BillingMonths.Contains(EF.Constant(probe))), ("Contains parameter", r => r.BillingMonths.Contains(probe))];
            }
            case 11:
            {
                var value = RangeSet<LocalDateTimeRange, LocalDateTime>.From([LocalDateTimeRange.CreateFinite(Clock(year), Clock(year).PlusDays(20))]);
                var probe = Clock(year).PlusHours(5);
                row.NodaWallClocks = value;
                return [("== constant", r => r.NodaWallClocks == EF.Constant(value)), ("== parameter", r => r.NodaWallClocks == value),
                        ("Contains constant", r => r.NodaWallClocks.Contains(EF.Constant(probe))), ("Contains parameter", r => r.NodaWallClocks.Contains(probe))];
            }
            case 12:
            {
                var probe = CalendarDay.Parse(LocalDatePattern.Iso.Format(Day(year)), null);
                var value = LocalDateSet<CalendarDay>.From([probe, CalendarDay.Parse(LocalDatePattern.Iso.Format(Day(year).PlusDays(5)), null)]);
                row.WrappedNodaDays = value;
                return [("Equals constant", r => r.WrappedNodaDays.Equals(EF.Constant(value))), ("Equals parameter", r => r.WrappedNodaDays.Equals(value)),
                        ("Contains constant", r => r.WrappedNodaDays.Contains(EF.Constant(probe))), ("Contains parameter", r => r.WrappedNodaDays.Contains(probe))];
            }
            case 13:
            {
                var probe = WallClockStamp.Parse(LocalDateTimePattern.ExtendedIso.Format(Clock(year)), null);
                var value = LocalDateTimeSet<WallClockStamp>.From([probe, WallClockStamp.Parse(LocalDateTimePattern.ExtendedIso.Format(Clock(year).PlusDays(5)), null)]);
                row.WrappedNodaMarks = value;
                return [("Equals constant", r => r.WrappedNodaMarks.Equals(EF.Constant(value))), ("Equals parameter", r => r.WrappedNodaMarks.Equals(value)),
                        ("Contains constant", r => r.WrappedNodaMarks.Contains(EF.Constant(probe))), ("Contains parameter", r => r.WrappedNodaMarks.Contains(probe))];
            }
            case 14:
            {
                var probe = EventInstant.Parse(InstantPattern.ExtendedIso.Format(Moment(year)), null);
                var value = InstantSet<EventInstant>.From([probe, EventInstant.Parse(InstantPattern.ExtendedIso.Format(Moment(year) + Duration.FromDays(5)), null)]);
                row.WrappedNodaMoments = value;
                return [("Equals constant", r => r.WrappedNodaMoments.Equals(EF.Constant(value))), ("Equals parameter", r => r.WrappedNodaMoments.Equals(value)),
                        ("Contains constant", r => r.WrappedNodaMoments.Contains(EF.Constant(probe))), ("Contains parameter", r => r.WrappedNodaMoments.Contains(probe))];
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }
}
