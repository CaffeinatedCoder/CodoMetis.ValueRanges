using System.Globalization;

namespace CodoMetis.ValueRanges.Tests;

/// <summary>
/// An exception this package throws is the same exception with the same message under every current
/// culture (#552).
/// </summary>
/// <remarks>
/// The messages were built with <c>$"…{value}…"</c>, which formats the value with the current culture.
/// <c>ar-SA</c> uses the UmAlQura calendar, which covers 1900 to 2077 only, so formatting
/// <c>9999-12-31</c> threw <see cref="ArgumentOutOfRangeException"/> before the message existed:
/// <c>[2026-01-01,9999-12-29].Shift(1)</c> documents <see cref="OverflowException"/>, and a
/// <c>catch (OverflowException)</c> missed what it threw there. The other cultures wrote the day in
/// their own calendar and order. <c>InvariantTextConventionTests</c> holds the rule over the sources;
/// these rows are the behaviour.
/// </remarks>
[TestClass]
public sealed class MessageCultureTests
{
    private static readonly string[] Cultures = ["ar-SA", "th-TH", "fa-IR", "de-DE", "sv-SE"];

    [TestMethod]
    public void ShiftOntoTheInfinitySentinel_ThrowsOverflow_AndNamesTheDayAsItsLiteral()
    {
        // A closed date range keeps its exclusive end, so its last day stands for infinity one day early.
        var range = DateRange.Parse("[2026-01-01,9999-12-29]", CultureInfo.InvariantCulture);

        var message = SameUnderEveryCulture<OverflowException>(() => range.Shift(1));

        StringAssert.Contains(message, "would be 9999-12-30,");
    }

    [TestMethod]
    public void ExpandOntoTheInfinitySentinel_ThrowsOverflow_AndNamesTheDayAsItsLiteral()
    {
        var range = DateRange.Parse("[0001-01-03,2026-01-01]", CultureInfo.InvariantCulture);

        var message = SameUnderEveryCulture<OverflowException>(() => range.Expand(2));

        StringAssert.Contains(message, "would be 0001-01-01,");
    }

    [TestMethod]
    public void APeriodThatDoesNotHoldItsDay_NamesTheDayAsItsLiteral()
    {
        var range   = DateRange.Parse("[2026-01-10,2026-03-01]", CultureInfo.InvariantCulture);
        var january = DateRange.Parse("[2025-01-01,2025-01-31]", CultureInfo.InvariantCulture);

        var message = SameUnderEveryCulture<ArgumentException>(() => _ = range.Split(_ => january).ToList());

        StringAssert.Contains(message, "returned [2025-01-01,2025-01-31] for 2026-01-10;");
    }

    [TestMethod]
    public void ShiftingATimestampOntoTheInfinitySentinel_NamesTheInstantAsItsLiteral()
    {
        var range = DateTimeRange.CreateFinite(new DateTime(2026, 1, 1), DateTime.MaxValue.AddTicks(-10), true, false);

        var message = SameUnderEveryCulture<OverflowException>(() => range.Shift(TimeSpan.FromTicks(10)));

        StringAssert.Contains(message, "would be 9999-12-31T23:59:59.9999999,");
    }

    /// <summary>
    /// Runs <paramref name="action"/> under the invariant culture and under each of
    /// <see cref="Cultures"/>, and returns the message every run threw.
    /// </summary>
    private static string SameUnderEveryCulture<TException>(Action action)
        where TException : Exception
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = Assert.ThrowsExactly<TException>(action).Message;

            foreach (var culture in Cultures)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

                Exception? thrown = null;
                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    thrown = exception;
                }

                Assert.IsInstanceOfType<TException>(thrown, $"Under {culture}: {thrown}");
                Assert.AreEqual(expected, thrown.Message, $"Under {culture} the message is another text.");
            }

            return expected;
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
