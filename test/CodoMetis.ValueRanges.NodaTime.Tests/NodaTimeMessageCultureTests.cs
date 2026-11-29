using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodoMetis.ValueRanges.Core;
using NodaTime;

namespace CodoMetis.ValueRanges.NodaTime.Tests;

/// <summary>
/// An exception the NodaTime package throws is the same exception with the same message under every
/// current culture (#552).
/// </summary>
/// <remarks>
/// A NodaTime value in <c>$"…{value}…"</c> is written with the current culture's long date pattern, so
/// the messages named <c>Friday, 02 January 2026</c>, or the same day in German or Persian words,
/// where the range's literal says <c>2026-01-02</c>. They name the ISO text now, which is what a
/// reader compares with the literal. <c>InvariantTextConventionTests</c> holds the rule over the
/// sources; these rows are the behaviour.
/// </remarks>
[TestClass]
public sealed class NodaTimeMessageCultureTests
{
    private static readonly string[] Cultures = ["ar-SA", "th-TH", "fa-IR", "de-DE", "sv-SE"];

    [TestMethod]
    public void APartialMonth_NamesTheDayAsIsoText()
    {
        var late  = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 2), new LocalDate(2026, 3, 31), true, true);
        var early = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), new LocalDate(2026, 3, 30), true, true);

        StringAssert.Contains(SameUnderEveryCulture<InvalidOperationException>(() => late.ToYearMonthRange()),
                              "bound 2026-01-02 is not the first day of a month;");
        StringAssert.Contains(SameUnderEveryCulture<InvalidOperationException>(() => early.ToYearMonthRange()),
                              "bound 2026-03-30 is not the last day of a month;");
    }

    [TestMethod]
    public void ANonIsoDateInJson_IsNamedAsIsoText()
    {
        // A set holds ISO dates only, so the element converter is the one place a bare date in
        // another calendar reaches JSON.
        var converter = ElementConverter<LocalDateSet, LocalDate>();
        var coptic    = new LocalDate(1740, 10, 8, CalendarSystem.Coptic);

        var message = SameUnderEveryCulture<ArgumentException>(() =>
        {
            using var writer = new Utf8JsonWriter(new MemoryStream());
            converter.Write(writer, coptic, JsonSerializerOptions.Default);
        });

        StringAssert.Contains(message, "got 1740-10-08 in the Coptic calendar.");
    }

    [TestMethod]
    public void APeriodThatDoesNotHoldItsDay_NamesTheDayAsItsLiteral()
    {
        var range   = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 10), new LocalDate(2026, 3, 1), true, true);
        var january = LocalDateRange.CreateFinite(new LocalDate(2025, 1, 1), new LocalDate(2025, 1, 31), true, true);

        var message = SameUnderEveryCulture<ArgumentException>(() => _ = range.Split(_ => january).ToList());

        StringAssert.Contains(message, "returned [2025-01-01,2025-01-31] for 2026-01-10;");
    }

    [TestMethod]
    public void ShiftOntoTheInfinitySentinel_NamesTheDayAsItsLiteral()
    {
        var range = LocalDateRange.CreateFinite(new LocalDate(2026, 1, 1), new LocalDate(9999, 12, 29), true, true);

        var message = SameUnderEveryCulture<OverflowException>(() => range.Shift(Period.FromDays(1)));

        StringAssert.Contains(message, "would be 9999-12-30,");
    }

    private static JsonConverter<T> ElementConverter<TSet, T>()
        where TSet : IValueSetFactory<TSet, T>, IValueSet<T>
        where T : IEquatable<T>
        => TSet.ElementJsonConverter!;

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
