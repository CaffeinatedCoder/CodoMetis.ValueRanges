using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The text this package writes into SQL is the same under every current culture (#552).
/// </summary>
/// <remarks>
/// <para>
/// The message a calendar factory raises for a week past the last day was built with
/// <c>$"… ends after {DateOnly.MaxValue:yyyy-MM-dd}"</c>, which formats with the current culture.
/// Under <c>ar-SA</c> the UmAlQura calendar covers 1900 to 2077 only, so translation threw
/// <see cref="ArgumentOutOfRangeException"/> and <c>DateRange.IsoWeek</c> over a column never ran.
/// Under <c>th-TH</c> the SQL said <c>ends after 10542-12-31</c>. EF Core caches SQL per query shape,
/// not per culture, so whichever culture translated a shape first decided its text for all.
/// </para>
/// <para>
/// That cache is why each row here has a <c>Take</c> of its own: a shape already translated would come
/// from the cache and show nothing.
/// </para>
/// </remarks>
[TestClass]
public sealed class SqlTextCultureTests
{
    private static readonly string[] Cultures = ["ar-SA", "th-TH", "fa-IR", "de-DE", "sv-SE"];

    [TestMethod]
    public void IsoWeekOfADate_NamesTheLastDayAsIsoText()
        => UnderEveryCulture(
            (context, take) => context.Bookings.Select(b => DateRange.IsoWeek(b.Day)).Take(take).ToQueryString(),
            "' ends after 9999-12-31'", firstTake: 9100);

    [TestMethod]
    public void IsoWeekOfAWeekYearAndWeek_NamesTheLastDayAsIsoText()
        => UnderEveryCulture(
            (context, take) => context.Bookings.Select(b => DateRange.IsoWeek(b.Id, b.Seats.LowerBound()!.Value)).Take(take).ToQueryString(),
            "' ends after 9999-12-31'", firstTake: 9200);

    private static void UnderEveryCulture(Func<TestDbContext, int, string> sql, string expected, int firstTake)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            for (var index = 0; index < Cultures.Length; index++)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(Cultures[index]);
                using var context = new TestDbContext();

                string text;
                try
                {
                    text = sql(context, firstTake + index);
                }
                catch (Exception exception)
                {
                    Assert.Fail($"Under {Cultures[index]} the query does not translate: {exception}");
                    return;
                }

                StringAssert.Contains(text, expected, $"Under {Cultures[index]}.");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
