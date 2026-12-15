using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using CodoMetis.ValueRanges.Oracles;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

/// <summary>
/// Arithmetic over a translated <c>Length</c> either answers what memory answers over the loaded rows or does not run
/// (#967): every form in <see cref="LengthArithmeticParityTests.Forms"/>, for every range type whose length runs as
/// SQL, in a projection, a filter and an <c>ExecuteUpdate</c> setter.
/// </summary>
/// <remarks>
/// <para>
/// <b>The grid.</b> 17 lengths by 23 factors, 391 rows. The lengths run from one microsecond to thousands of years
/// (under a day for a <see cref="TimeRange"/>), with a microsecond part in some and several above 2^53 ticks, where
/// a <see cref="long"/> no longer fits a <see cref="double"/>. The factors hold whole numbers, fractions, the very
/// large and the very small, negatives, zero, <c>NaN</c> and both infinities, as a <c>double</c>, a <c>float</c>,
/// an <c>int</c>, a <c>long</c> and a <c>decimal</c> column.
/// </para>
/// <para>
/// <b>The verdict per form and query context.</b> A form that <b>scales</b> a <see cref="TimeSpan"/> or
/// <see cref="Duration"/> length, multiplies or divides it by anything, must not run: this library refuses it
/// (<see cref="Disposition.Refused"/>), or Npgsql or EF Core cannot build it (<see cref="Disposition.Upstream"/>,
/// <see cref="Disposition.Untranslated"/>). PostgreSQL scales an interval at the microsecond, does not drift above
/// 2^53 ticks as memory's <see cref="double"/> arithmetic does, and returns a value where memory overflows, so no SQL
/// answers what memory answers. Any other form must not be refused: where it runs it is compared row by row, with
/// the same value or an exception on both sides. Its reference is memory, except for arithmetic on a length that is
/// a whole number of days or months, or on a <c>Total*</c> number, whose reference is the same arithmetic over a
/// column holding memory's value (<see cref="Form.Twin"/>): what PostgreSQL does with an <c>integer</c> or a
/// <c>double</c> it is handed (sort <c>NaN</c> above every number, raise on a division by zero or an overflow, keep 20
/// digits of a <c>numeric</c> quotient) is the same for any column, and is no answer about the length.
/// </para>
/// </remarks>
[TestClass]
public sealed class LengthArithmeticParityTests
{
    private const string Oracle = nameof(LengthArithmeticParityTests);

    /// <summary>What a query that holds the form does.</summary>
    internal enum Disposition
    {
        /// <summary>It runs as SQL and is compared row by row.</summary>
        Runs,

        /// <summary>This library refuses it while the command is built, and says to do the arithmetic in memory.</summary>
        Refused,

        /// <summary>
        /// The provider throws while the command is built: Npgsql's <see cref="InvalidCastException"/>
        /// (npgsql/efcore.pg#4189), or a number in front of a span, for which EF Core finds no conversion.
        /// </summary>
        Upstream,

        /// <summary>EF Core has no translation and says so.</summary>
        Untranslated,

        /// <summary>Anything else thrown while the command is built: never expected.</summary>
        Failed
    }

    /// <summary>One arithmetic form over a length.</summary>
    /// <param name="Name">The form as a reader would write it.</param>
    /// <param name="Lambda">The form over a row.</param>
    /// <param name="Scales">Whether it multiplies or divides a span length, and so must not run.</param>
    /// <param name="Twin">The same form over a column holding memory's value, its reference where it runs; memory where null.</param>
    /// <param name="NodaTime">Whether the form needs the NodaTime package.</param>
    /// <param name="MustRun">Whether it must run as SQL: a <c>Total*</c> member of a length, which the guide says runs.</param>
    internal sealed record Form(string Name, LambdaExpression Lambda, bool Scales, LambdaExpression? Twin = null, bool NodaTime = false, bool MustRun = false);

    private static readonly TimeSpan Microsecond = TimeSpan.FromMicroseconds(1);

    /// <summary>The lengths of the <see cref="TimeRange"/> rows.</summary>
    private static readonly TimeSpan[] TimeLengths =
    [
        Microsecond, 3 * Microsecond, 5 * Microsecond, 7 * Microsecond, 10 * Microsecond, TimeSpan.FromMilliseconds(1),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1) + Microsecond, new(0, 0, 0, 59, 999, 999), TimeSpan.FromMinutes(1),
        TimeSpan.FromHours(1), new(8, 30, 0), new TimeSpan(8, 30, 0) + Microsecond, TimeSpan.FromHours(12), TimeSpan.FromHours(23),
        new(0, 23, 59, 59, 999, 999), TimeSpan.Zero
    ];

    /// <summary>The lengths of the timestamp rows; 2^53 ticks are 10,424.99 days.</summary>
    private static readonly TimeSpan[] TimestampLengths =
    [
        Microsecond, 5 * Microsecond, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(1) + Microsecond,
        TimeSpan.FromDays(30), TimeSpan.FromDays(365), TimeSpan.FromDays(400), TimeSpan.FromDays(10_000), TimeSpan.FromDays(10_430),
        TimeSpan.FromDays(10_500) + Microsecond, TimeSpan.FromDays(30_000) + Microsecond, TimeSpan.FromDays(40_000),
        TimeSpan.FromDays(40_000) + 3 * Microsecond, TimeSpan.FromDays(1_000_000), TimeSpan.FromDays(3_000_000) + 7 * Microsecond
    ];

    /// <summary>The lengths of the date rows, in days, and of the month rows, in months.</summary>
    private static readonly int[] DayLengths = [1, 2, 3, 7, 10, 30, 31, 365, 366, 1000, 4096, 10_000, 36_525, 100_000, 1_000_000, 2_000_000, 3_000_000];

    private static readonly int[] MonthLengths = [1, 2, 3, 7, 12, 13, 24, 100, 120, 1000, 1200, 12_000, 50_000, 60_000, 100_000, 110_000, 119_000];

    private static readonly double[] Factors =
    [
        1, 2, 3, 7, 10, 0.5, 0.1, 0.3, 1.5, 1e-3, 1e-6, 1e-9, 1e3, 1e6, 1e12, 1e-300, 1e300, -1, -0.3, 0, double.NaN,
        double.PositiveInfinity, double.NegativeInfinity
    ];

    private static readonly int[] Counts =
        [1, 2, 3, 7, 10, -1, -2, 0, 100, 1000, 86_400, 1_000_000, int.MaxValue, int.MinValue, 5, 6, 9, 11, 13, 24, 60, 3600, -7];

    private static readonly long[] Bigs =
    [
        1, 2, 3, 7, 10, -1, -2, 0, 100, 1000, 86_400, 1_000_000, 1_000_000_000, 1_000_000_000_000, 1_000_000_000_000_000, (1L << 53) + 1,
        long.MaxValue, long.MinValue, 5, 6, 9, 24, -7
    ];

    private static readonly decimal[] Numbers =
    [
        1, 2, 3, 7, 10, 0.5m, 0.1m, 0.3m, 1.5m, 0.001m, 0.000001m, 1000, 1_000_000, 1_000_000_000_000, -1, -0.3m, 0,
        0.0000000000000000000000000001m, decimal.MaxValue, 1.0000000000000000000000000001m, 2.50m, 0.0000000001m, 12345.6789m
    ];

    private static readonly TimeSpan[] StoredSpans =
        [TimeSpan.FromHours(1), Microsecond, TimeSpan.FromDays(1.5), 7 * Microsecond, TimeSpan.Zero];

    private static readonly DateTime Epoch = new(2, 1, 1);

    // ── The forms ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every form, for every range type whose length it applies to.</summary>
    internal static IEnumerable<Form> Forms()
    {
        foreach (var form in SpanForms("r.Slot", r => r.Slot.Length!.Value, r => r.SlotSeconds)) yield return form;
        foreach (var form in SpanForms("r.Local", r => r.Local.Length!.Value, r => r.LocalSeconds)) yield return form;
        foreach (var form in SpanForms("r.Offset", r => r.Offset.Length!.Value, r => r.OffsetSeconds)) yield return form;
        foreach (var form in DurationForms("r.Window", r => r.Window!.Length!.Value, r => r.WindowSeconds)) yield return form;
        foreach (var form in CountForms("r.Days", r => r.Days.Length!.Value, r => r.DaysCopy, nodaTime: false)) yield return form;
        foreach (var form in CountForms("r.Dates", r => r.Dates!.Length!.Value, r => r.DatesCopy, nodaTime: true)) yield return form;
        foreach (var form in CountForms("r.Months", r => r.Months!.Length!.Value, r => r.MonthsCopy, nodaTime: true)) yield return form;
        foreach (var form in OtherForms()) yield return form;
    }

    /// <summary>The <c>Total*</c> members of a <see cref="TimeSpan"/> length that run as SQL (docs/efcore.md#what-runs-where).</summary>
    private static readonly HashSet<string> SpanTotalsRun =
        ["_.TotalDays", "_.TotalHours", "_.TotalMinutes", "_.TotalSeconds", "_.TotalMilliseconds"];

    /// <summary>The same for a <see cref="Duration"/> length, where Npgsql translates neither <c>TotalTicks</c> nor <c>TotalNanoseconds</c>.</summary>
    private static readonly HashSet<string> DurationTotalsRun =
        ["_.TotalDays", "_.TotalHours", "_.TotalMinutes", "_.TotalSeconds", "_.TotalMilliseconds", "_.TotalTicks", "_.TotalNanoseconds"];

    /// <summary>The forms over a <see cref="TimeSpan"/> length; <paramref name="seconds"/> holds memory's <c>TotalSeconds</c>.</summary>
    private static IEnumerable<Form> SpanForms(string range, Expression<Func<ScaleRow, TimeSpan>> length, Expression<Func<ScaleRow, double>> seconds)
    {
        var l = $"{range}.Length";

        Form Scaled<T>(string name, Expression<Func<TimeSpan, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(length, form), Scales: true);

        Form Of<T>(string name, Expression<Func<TimeSpan, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(length, form), Scales: false,
                   MustRun: SpanTotalsRun.Contains(name));

        Form OfSeconds<T>(string name, Expression<Func<double, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(Total(length), form), Scales: false, Twin: Compose(seconds, form));

        // Scaled by a number, in either order, by every numeric column type, an expression and a constant.
        yield return Scaled("_ / r.Factor", (l, r) => l / r.Factor);
        yield return Scaled("_ * r.Factor", (l, r) => l * r.Factor);
        yield return Scaled("r.Factor * _", (l, r) => r.Factor * l);
        yield return Scaled("_ / r.Single", (l, r) => l / r.Single);
        yield return Scaled("_ * r.Single", (l, r) => l * r.Single);
        yield return Scaled("_ / r.Count", (l, r) => l / r.Count);
        yield return Scaled("_ * r.Count", (l, r) => l * r.Count);
        yield return Scaled("_ / r.Big", (l, r) => l / r.Big);
        yield return Scaled("_ * r.Big", (l, r) => l * r.Big);
        yield return Scaled("_ / (double)r.Number", (l, r) => l / (double)r.Number);
        yield return Scaled("_ * (double)r.Number", (l, r) => l * (double)r.Number);
        yield return Scaled("_ / (r.Factor * r.Other)", (l, r) => l / (r.Factor * r.Other));
        yield return Scaled("_ * (r.Factor + r.Other)", (l, r) => l * (r.Factor + r.Other));
        yield return Scaled("_ / 2", (l, _) => l / 2);
        yield return Scaled("_ * 0.5", (l, _) => l * 0.5);
        yield return Scaled("_.Multiply(r.Factor)", (l, r) => l.Multiply(r.Factor));
        yield return Scaled("_.Divide(r.Factor)", (l, r) => l.Divide(r.Factor));
        yield return Scaled("(_ + r.Stored) / r.Factor", (l, r) => (l + r.Stored) / r.Factor);
        yield return Scaled("(_ / r.Factor).TotalSeconds", (l, r) => (l / r.Factor).TotalSeconds);
        yield return Scaled("_ / r.Factor > r.Stored", (l, r) => l / r.Factor > r.Stored);

        // A ratio of two spans.
        yield return Scaled("_ / r.Stored", (l, r) => l / r.Stored);
        yield return Scaled("r.Stored / _", (l, r) => r.Stored / l);
        yield return Scaled("_.Divide(r.Stored)", (l, r) => l.Divide(r.Stored));

        // Read as a number.
        yield return Of("_.Ticks", (l, _) => l.Ticks);
        yield return Of("_.TotalDays", (l, _) => l.TotalDays);
        yield return Of("_.TotalHours", (l, _) => l.TotalHours);
        yield return Of("_.TotalMinutes", (l, _) => l.TotalMinutes);
        yield return Of("_.TotalSeconds", (l, _) => l.TotalSeconds);
        yield return Of("_.TotalMilliseconds", (l, _) => l.TotalMilliseconds);
        yield return Of("_.TotalMicroseconds", (l, _) => l.TotalMicroseconds);
        yield return Of("_.TotalNanoseconds", (l, _) => l.TotalNanoseconds);
        yield return Of("_.Days", (l, _) => l.Days);
        yield return Of("_.Hours", (l, _) => l.Hours);
        yield return Of("_.Minutes", (l, _) => l.Minutes);
        yield return Of("_.Seconds", (l, _) => l.Seconds);
        yield return Of("_.Milliseconds", (l, _) => l.Milliseconds);
        yield return Of("_.Microseconds", (l, _) => l.Microseconds);
        yield return Of("_.Nanoseconds", (l, _) => l.Nanoseconds);
        yield return Of("(_ + r.Stored).TotalHours", (l, r) => (l + r.Stored).TotalHours);
        yield return Of("(r.Stored - _).TotalMinutes", (l, r) => (r.Stored - l).TotalMinutes);
        yield return OfSeconds("_.TotalSeconds / r.Factor", (t, r) => t / r.Factor);
        yield return OfSeconds("_.TotalSeconds * r.Count", (t, r) => t * r.Count);
        yield return OfSeconds("r.Factor / _.TotalSeconds", (t, r) => r.Factor / t);

        // Added to, subtracted from, negated.
        yield return Of("_ + r.Stored", (l, r) => l + r.Stored);
        yield return Of("_ - r.Stored", (l, r) => l - r.Stored);
        yield return Of("r.Stored - _", (l, r) => r.Stored - l);
        yield return Of("-_", (l, _) => -l);
        yield return Of("_.Add(r.Stored)", (l, r) => l.Add(r.Stored));
        yield return Of("_.Subtract(r.Stored)", (l, r) => l.Subtract(r.Stored));
        yield return Of("_.Negate()", (l, _) => l.Negate());
        yield return Of("_.Duration()", (l, _) => l.Duration());
    }

    private static Expression<Func<ScaleRow, double>> Total(Expression<Func<ScaleRow, TimeSpan>> length)
        => Expression.Lambda<Func<ScaleRow, double>>(Expression.Property(length.Body, nameof(TimeSpan.TotalSeconds)), length.Parameters);

    private static Expression<Func<ScaleRow, double>> Total(Expression<Func<ScaleRow, Duration>> length)
        => Expression.Lambda<Func<ScaleRow, double>>(Expression.Property(length.Body, nameof(Duration.TotalSeconds)), length.Parameters);

    /// <summary>The forms over a NodaTime <see cref="Duration"/> length; <paramref name="seconds"/> holds memory's <c>TotalSeconds</c>.</summary>
    private static IEnumerable<Form> DurationForms(string range, Expression<Func<ScaleRow, Duration>> length, Expression<Func<ScaleRow, double>> seconds)
    {
        var l = $"{range}.Length";

        Form Scaled<T>(string name, Expression<Func<Duration, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(length, form), Scales: true, NodaTime: true);

        Form Of<T>(string name, Expression<Func<Duration, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(length, form), Scales: false, NodaTime: true,
                   MustRun: DurationTotalsRun.Contains(name));

        Form OfSeconds<T>(string name, Expression<Func<double, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(Total(length), form), Scales: false, Twin: Compose(seconds, form), NodaTime: true);

        yield return Scaled("_ / r.Factor", (l, r) => l / r.Factor);
        yield return Scaled("_ * r.Factor", (l, r) => l * r.Factor);
        yield return Scaled("r.Factor * _", (l, r) => r.Factor * l);
        yield return Scaled("_ / r.Single", (l, r) => l / r.Single);
        yield return Scaled("_ * r.Single", (l, r) => l * r.Single);
        yield return Scaled("_ / r.Count", (l, r) => l / r.Count);
        yield return Scaled("_ * r.Count", (l, r) => l * r.Count);
        yield return Scaled("_ / r.Big", (l, r) => l / r.Big);
        yield return Scaled("_ * r.Big", (l, r) => l * r.Big);
        yield return Scaled("r.Big * _", (l, r) => r.Big * l);
        yield return Scaled("_ / (double)r.Number", (l, r) => l / (double)r.Number);
        yield return Scaled("_ * (r.Factor + r.Other)", (l, r) => l * (r.Factor + r.Other));
        yield return Scaled("_ / 2", (l, _) => l / 2);
        yield return Scaled("_ * 0.5", (l, _) => l * 0.5);
        yield return Scaled("Duration.Multiply(_, r.Factor)", (l, r) => Duration.Multiply(l, r.Factor));
        yield return Scaled("Duration.Multiply(_, r.Big)", (l, r) => Duration.Multiply(l, r.Big));
        yield return Scaled("Duration.Divide(_, r.Factor)", (l, r) => Duration.Divide(l, r.Factor));
        yield return Scaled("Duration.Divide(_, r.Big)", (l, r) => Duration.Divide(l, r.Big));
        yield return Scaled("(_ + r.StoredDuration) / r.Factor", (l, r) => (l + r.StoredDuration) / r.Factor);
        yield return Scaled("_ / r.StoredDuration", (l, r) => l / r.StoredDuration);
        yield return Scaled("r.StoredDuration / _", (l, r) => r.StoredDuration / l);
        yield return Scaled("Duration.Divide(_, r.StoredDuration)", (l, r) => Duration.Divide(l, r.StoredDuration));

        yield return Of("_.TotalDays", (l, _) => l.TotalDays);
        yield return Of("_.TotalHours", (l, _) => l.TotalHours);
        yield return Of("_.TotalMinutes", (l, _) => l.TotalMinutes);
        yield return Of("_.TotalSeconds", (l, _) => l.TotalSeconds);
        yield return Of("_.TotalMilliseconds", (l, _) => l.TotalMilliseconds);
        yield return Of("_.TotalTicks", (l, _) => l.TotalTicks);
        yield return Of("_.TotalNanoseconds", (l, _) => l.TotalNanoseconds);
        yield return Of("_.BclCompatibleTicks", (l, _) => l.BclCompatibleTicks);
        yield return Of("_.Days", (l, _) => l.Days);
        yield return Of("_.Hours", (l, _) => l.Hours);
        yield return Of("_.Minutes", (l, _) => l.Minutes);
        yield return Of("_.Seconds", (l, _) => l.Seconds);
        yield return Of("_.Milliseconds", (l, _) => l.Milliseconds);
        yield return Of("_.SubsecondTicks", (l, _) => l.SubsecondTicks);
        yield return Of("_.SubsecondNanoseconds", (l, _) => l.SubsecondNanoseconds);
        yield return Of("_.NanosecondOfDay", (l, _) => l.NanosecondOfDay);
        yield return Of("_.ToTimeSpan()", (l, _) => l.ToTimeSpan());
        yield return Of("(_ + r.StoredDuration).TotalHours", (l, r) => (l + r.StoredDuration).TotalHours);
        yield return Of("(r.StoredDuration - _).TotalMinutes", (l, r) => (r.StoredDuration - l).TotalMinutes);
        yield return OfSeconds("_.TotalSeconds / r.Factor", (t, r) => t / r.Factor);
        yield return OfSeconds("_.TotalSeconds * r.Count", (t, r) => t * r.Count);

        yield return Of("_ + r.StoredDuration", (l, r) => l + r.StoredDuration);
        yield return Of("_ - r.StoredDuration", (l, r) => l - r.StoredDuration);
        yield return Of("r.StoredDuration - _", (l, r) => r.StoredDuration - l);
        yield return Of("-_", (l, _) => -l);
        yield return Of("_.Plus(r.StoredDuration)", (l, r) => l.Plus(r.StoredDuration));
        yield return Of("_.Minus(r.StoredDuration)", (l, r) => l.Minus(r.StoredDuration));
        yield return Of("Duration.Add(_, r.StoredDuration)", (l, r) => Duration.Add(l, r.StoredDuration));
        yield return Of("Duration.Subtract(_, r.StoredDuration)", (l, r) => Duration.Subtract(l, r.StoredDuration));
    }

    /// <summary>The forms over a length that is a number of days or months; <paramref name="copy"/> holds memory's length.</summary>
    private static IEnumerable<Form> CountForms(
        string range, Expression<Func<ScaleRow, int>> length, Expression<Func<ScaleRow, int>> copy, bool nodaTime)
    {
        var l = $"{range}.Length";

        Form Of<T>(string name, Expression<Func<int, ScaleRow, T>> form)
            => new(name.Replace("_", l, StringComparison.Ordinal), Compose(length, form), Scales: false, Twin: Compose(copy, form), nodaTime);

        yield return Of("_", (l, _) => l);
        yield return Of("_ / r.Factor", (l, r) => l / r.Factor);
        yield return Of("_ * r.Factor", (l, r) => l * r.Factor);
        yield return Of("r.Factor / _", (l, r) => r.Factor / l);
        yield return Of("_ / r.Single", (l, r) => l / r.Single);
        yield return Of("_ * r.Single", (l, r) => l * r.Single);
        yield return Of("_ / r.Count", (l, r) => l / r.Count);
        yield return Of("_ * r.Count", (l, r) => l * r.Count);
        yield return Of("_ % r.Count", (l, r) => l % r.Count);
        yield return Of("_ / r.Big", (l, r) => l / r.Big);
        yield return Of("_ * r.Big", (l, r) => l * r.Big);
        yield return Of("_ / r.Number", (l, r) => l / r.Number);
        yield return Of("_ * r.Number", (l, r) => l * r.Number);
        yield return Of("_ / 2", (l, _) => l / 2);
        yield return Of("_ * 0.5", (l, _) => l * 0.5);
        yield return Of("_ / 2.0", (l, _) => l / 2.0);
        yield return Of("_ + r.Count", (l, r) => l + r.Count);
        yield return Of("_ - r.Count", (l, r) => l - r.Count);
        yield return Of("-_", (l, _) => -l);
        yield return Of("(double)_", (l, _) => (double)l);
        yield return Of("(long)_ * r.Big", (l, r) => (long)l * r.Big);
        yield return Of("Math.Abs(_ - r.Count)", (l, r) => Math.Abs(l - r.Count));
    }

    /// <summary>Forms that belong to one type only, or reach the length another way.</summary>
    private static IEnumerable<Form> OtherForms()
    {
        Form Scaled<T>(string name, Expression<Func<ScaleRow, T>> form, bool nodaTime = false) => new(name, form, Scales: true, NodaTime: nodaTime);

        Form Of<T>(string name, Expression<Func<ScaleRow, T>> form, bool nodaTime = false) => new(name, form, Scales: false, NodaTime: nodaTime);

        // The lifted operators over the nullable length itself.
        yield return Scaled("r.Slot.Length / r.Factor (lifted)", r => r.Slot.Length / r.Factor);
        yield return Scaled("r.Local.Length * r.Factor (lifted)", r => r.Local.Length * r.Factor);
        yield return Scaled("r.Offset.Length / 2 (lifted)", r => r.Offset.Length / 2);
        yield return Scaled("r.Window.Length / r.Factor (lifted)", r => r.Window!.Length / r.Factor, nodaTime: true);
        yield return Of("r.Slot.Length.Value.TotalHours (lifted)", r => r.Slot.Length!.Value.TotalHours);

        // Two lengths.
        yield return Scaled("r.Local.Length / r.Slot.Length", r => r.Local.Length!.Value / r.Slot.Length!.Value);
        yield return Scaled("r.Window.Length / r.Window.Length", r => r.Window!.Length!.Value / r.Window.Length!.Value, nodaTime: true);
        yield return Of("r.Local.Length + r.Slot.Length", r => r.Local.Length!.Value + r.Slot.Length!.Value);
        yield return Of("r.Local.Length - r.Offset.Length", r => r.Local.Length!.Value - r.Offset.Length!.Value);
        yield return Of("(r.Local.Length - r.Offset.Length + r.Slot.Length).TotalDays", r => (r.Local.Length!.Value - r.Offset.Length!.Value + r.Slot.Length!.Value).TotalDays);

        // A length behind a conditional and a coalesce, in either branch.
        yield return Scaled("(r.Id % 2 == 0 ? r.Slot.Length : r.Stored) / r.Factor", r => (r.Id % 2 == 0 ? r.Slot.Length!.Value : r.Stored) / r.Factor);
        yield return Scaled("(r.Id % 2 == 0 ? r.Stored : r.Local.Length) / r.Factor", r => (r.Id % 2 == 0 ? r.Stored : r.Local.Length!.Value) / r.Factor);
        yield return Scaled("(r.Missing ?? r.Slot.Length) * r.Factor", r => (r.Missing ?? r.Slot.Length!.Value) * r.Factor);
        yield return Of("(r.Id % 2 == 0 ? r.Slot.Length : r.Local.Length).TotalHours", r => (r.Id % 2 == 0 ? r.Slot.Length!.Value : r.Local.Length!.Value).TotalHours);
        yield return Of("(r.Missing ?? r.Offset.Length).TotalDays", r => (r.Missing ?? r.Offset.Length!.Value).TotalDays);
        // A length in an inline collection: Max() alone is GREATEST(…); a query over the collection reads it back from a
        // VALUES row, here the second one, whose column takes the first row's mapping.
        yield return Scaled("new[] { r.Local.Length, r.Stored }.Max() / r.Factor", r => new[] { r.Local.Length!.Value, r.Stored }.Max() / r.Factor);
        yield return Scaled("new[] { r.Stored, r.Offset.Length }.Max() * r.Factor", r => new[] { r.Stored, r.Offset.Length!.Value }.Max() * r.Factor);
        yield return Scaled("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).First() / r.Factor",
                            r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).First() / r.Factor);
        yield return Scaled("new[] { r.Stored, r.Offset.Length }.Where(x => x >= Zero).Max() * r.Factor",
                            r => new[] { r.Stored, r.Offset.Length!.Value }.Where(x => x >= TimeSpan.Zero).Max() * r.Factor);
        yield return Of("new[] { r.Slot.Length, r.Local.Length }.Max().TotalHours", r => new[] { r.Slot.Length!.Value, r.Local.Length!.Value }.Max().TotalHours);
        yield return Of("new[] { r.Slot.Length, r.Local.Length }.OrderBy(x => x).Last().TotalHours",
                        r => new[] { r.Slot.Length!.Value, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalHours);
        // Total* of a length read back from a VALUES row whose first row is a plain column: the column takes that row's
        // mapping, so the length is found by following it (#967 review).
        yield return Of("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).Last().TotalHours",
                        r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalHours);
        yield return Of("new[] { r.Stored, r.Offset.Length }.Where(x => x >= Zero).Max().TotalMinutes",
                        r => new[] { r.Stored, r.Offset.Length!.Value }.Where(x => x >= TimeSpan.Zero).Max().TotalMinutes);
        yield return Of("new[] { r.Local.Length, r.Stored }.OrderBy(x => x).Last().TotalDays",
                        r => new[] { r.Local.Length!.Value, r.Stored }.OrderBy(x => x).Last().TotalDays);
        // TotalSeconds divided by a constant that is the divisor of another Total* member, through an inline collection:
        // EF Core takes TotalSeconds into the VALUES subquery and divides outside it, so the division stays yours and
        // answers as memory's does (the Union cells of TotalsOfALengthThroughAColumn are where it does not, #967 review).
        yield return Of("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).Last().TotalSeconds / 3600.0",
                        r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalSeconds / 3600.0);
        yield return Of("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).Last().TotalSeconds / 60.0",
                        r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalSeconds / 60.0);
        yield return Of("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).Last().TotalSeconds / 86400.0",
                        r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalSeconds / 86400.0);
        yield return Of("new[] { r.Stored, r.Local.Length }.OrderBy(x => x).Last().TotalSeconds / 0.001",
                        r => new[] { r.Stored, r.Local.Length!.Value }.OrderBy(x => x).Last().TotalSeconds / 0.001);
        yield return Of("new[] { r.StoredDuration, r.Window.Length }.OrderBy(x => x).Last().TotalSeconds / 3600.0",
                        r => new[] { r.StoredDuration, r.Window!.Length!.Value }.OrderBy(x => x).Last().TotalSeconds / 3600.0, nodaTime: true);
        yield return Of("new[] { r.StoredDuration, r.Window.Length }.OrderBy(x => x).Last().TotalHours",
                        r => new[] { r.StoredDuration, r.Window!.Length!.Value }.OrderBy(x => x).Last().TotalHours, nodaTime: true);
        yield return Of("new[] { r.StoredDuration, r.Window.Length }.OrderBy(x => x).Last().TotalSeconds",
                        r => new[] { r.StoredDuration, r.Window!.Length!.Value }.OrderBy(x => x).Last().TotalSeconds, nodaTime: true);
        yield return Of("(r.Missing ?? r.Window.Length).TotalSeconds", r => (r.MissingDuration ?? r.Window!.Length!.Value).TotalSeconds, nodaTime: true);
    }

    private static LambdaExpression Compose<TLength, T>(Expression<Func<ScaleRow, TLength>> length, Expression<Func<TLength, ScaleRow, T>> form)
    {
        var row  = length.Parameters[0];
        var body = new Replace(form.Parameters[1], row).Visit(form.Body);
        body = new Replace(form.Parameters[0], length.Body).Visit(body);
        return Expression.Lambda<Func<ScaleRow, T>>(body, row);
    }

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    // ── The run ──────────────────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    [DataRow(false, DisplayName = "without the NodaTime package")]
    [DataRow(true, DisplayName = "with the NodaTime package")]
    public async Task ArithmeticOverALength_AnswersWhatMemoryAnswers_OrDoesNotRun(bool nodaTime)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var context = new ScaleContext(connectionString, nodaTime);
        var loaded = await context.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.HasCount(TimeLengths.Length * Factors.Length, loaded);

        var failures = new List<string>();
        var report   = new List<string>();
        foreach (var form in Forms().Where(f => nodaTime || !f.NodaTime))
        {
            var measure = typeof(LengthArithmeticParityTests)
                         .GetMethod(nameof(Measure), BindingFlags.NonPublic | BindingFlags.Static)!
                         .MakeGenericMethod(form.Lambda.ReturnType);
            await (Task)measure.Invoke(null, [form, connectionString, nodaTime, loaded, failures, report])!;
        }

        if (Environment.GetEnvironmentVariable("VALUERANGES_LENGTH_ARITHMETIC_REPORT") is { Length: > 0 } path)
            await File.WriteAllLinesAsync($"{path}.{(nodaTime ? "nodatime" : "bcl")}.txt", report);

        Candidates.Verdict(Oracle, failures, "Arithmetic over a translated Length against memory over the loaded rows",
                           method: nameof(ArithmeticOverALength_AnswersWhatMemoryAnswers_OrDoesNotRun));
    }

    /// <summary>
    /// <c>Total*</c> of a length that reaches it through a column of a row source: both arms of a <c>Union</c> and a
    /// <c>Concat</c>, in both orders, a subquery's projection, behind a <c>CASE</c> whose first branch is a plain column,
    /// and a <c>GroupBy</c> key. The column takes the mapping of the first arm, row or branch, so the length is found by
    /// following it into the row source (#967 review). Compared with memory as multisets, bit for bit.
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "without the NodaTime package")]
    [DataRow(true, DisplayName = "with the NodaTime package")]
    public async Task TotalsOfALengthThroughAColumn_AnswerWhatMemoryAnswers(bool nodaTime)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();

        await using var db = new ScaleContext(connectionString, nodaTime);
        var loaded = await db.Rows.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var rows   = db.Rows.AsNoTracking();

        var failures = new List<string>();
        var compared = 0;

        async Task Agree(string name, IQueryable<double> query, IEnumerable<double> memory)
        {
            List<double> server;
            try { server = await query.ToListAsync(); }
            catch (Exception e) { failures.Add($"{name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}"); return; }

            var expected = memory.Select(BitConverter.DoubleToInt64Bits).Order().ToList();
            var actual   = server.Select(BitConverter.DoubleToInt64Bits).Order().ToList();
            compared++;
            if (expected.SequenceEqual(actual)) return;

            var missing = expected.Except(actual).Take(2).Select(b => BitConverter.Int64BitsToDouble(b).ToString("R", CultureInfo.InvariantCulture));
            var extra   = actual.Except(expected).Take(2).Select(b => BitConverter.Int64BitsToDouble(b).ToString("R", CultureInfo.InvariantCulture));
            failures.Add($"{name}: {expected.Count} values in memory, {actual.Count} in the database; memory has {string.Join(", ", missing)}, the database {string.Join(", ", extra)}");
        }

        var lengths = loaded.Select(r => r.Local.Length!.Value).ToList();
        var stored  = loaded.Select(r => r.Stored).ToList();

        await Agree("Stored.Union(Local.Length).TotalHours",
                    rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalHours),
                    stored.Union(lengths).Select(x => x.TotalHours));
        await Agree("Local.Length.Union(Stored).TotalHours",
                    rows.Select(r => r.Local.Length!.Value).Union(rows.Select(r => r.Stored)).Select(x => x.TotalHours),
                    lengths.Union(stored).Select(x => x.TotalHours));
        await Agree("Stored.Concat(Local.Length).TotalMinutes",
                    rows.Select(r => r.Stored).Concat(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalMinutes),
                    stored.Concat(lengths).Select(x => x.TotalMinutes));
        await Agree("Local.Length.Concat(Stored).TotalDays",
                    rows.Select(r => r.Local.Length!.Value).Concat(rows.Select(r => r.Stored)).Select(x => x.TotalDays),
                    lengths.Concat(stored).Select(x => x.TotalDays));
        // A divisor bound as a parameter is the consumer's TotalSeconds divided; a constant one is read as the member whose
        // divisor it is, as the guide says, so its documented answer is that member's (#967 review).
        foreach (var (divisor, name) in new[] { (3600.0, "3600.0"), (60.0, "60.0"), (86400.0, "86400.0"), (0.001, "0.001") })
            await Agree($"Stored.Union(Local.Length).TotalSeconds / @divisor ({name})",
                        rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalSeconds / divisor),
                        stored.Union(lengths).Select(x => x.TotalSeconds / divisor));
        await Agree("Stored.Union(Local.Length).TotalSeconds / 3600.0, read as TotalHours",
                    rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalSeconds / 3600.0),
                    stored.Union(lengths).Select(x => x.TotalHours));
        await Agree("Stored.Union(Local.Length).TotalSeconds / 60.0, read as TotalMinutes",
                    rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalSeconds / 60.0),
                    stored.Union(lengths).Select(x => x.TotalMinutes));
        await Agree("Stored.Union(Local.Length).TotalSeconds / 86400.0, read as TotalDays",
                    rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalSeconds / 86400.0),
                    stored.Union(lengths).Select(x => x.TotalDays));
        await Agree("Stored.Union(Local.Length).TotalSeconds / 0.001, read as TotalMilliseconds",
                    rows.Select(r => r.Stored).Union(rows.Select(r => r.Local.Length!.Value)).Select(x => x.TotalSeconds / 0.001),
                    stored.Union(lengths).Select(x => x.TotalMilliseconds));

        await Agree("Select(Local.Length).Distinct().TotalMilliseconds",
                    rows.Select(r => new { r.Id, L = r.Local.Length!.Value }).Distinct().Select(x => x.L.TotalMilliseconds),
                    loaded.Select(r => r.Local.Length!.Value.TotalMilliseconds));
        await Agree("Select(Id % 2 == 0 ? Stored : Offset.Length).Distinct().TotalHours",
                    rows.Select(r => new { r.Id, L = r.Id % 2 == 0 ? r.Stored : r.Offset.Length!.Value }).Distinct().Select(x => x.L.TotalHours),
                    loaded.Select(r => (r.Id % 2 == 0 ? r.Stored : r.Offset.Length!.Value).TotalHours));
        await Agree("GroupBy(Local.Length).Key.TotalHours",
                    rows.GroupBy(r => r.Local.Length!.Value).Select(g => g.Key.TotalHours),
                    lengths.Distinct().Select(x => x.TotalHours));
        await Agree("GroupBy(Id % 2 == 0 ? Stored : Local.Length).Key.TotalSeconds",
                    rows.GroupBy(r => r.Id % 2 == 0 ? r.Stored : r.Local.Length!.Value).Select(g => g.Key.TotalSeconds),
                    loaded.Select(r => r.Id % 2 == 0 ? r.Stored : r.Local.Length!.Value).Distinct().Select(x => x.TotalSeconds));

        // An element of a projected array (#1014).
        await Agree("new[] { Stored, Local.Length }[1].TotalHours",
                    rows.Select(r => new { r.Id, Spans = new[] { r.Stored, r.Local.Length!.Value } }).Distinct().Select(x => new { x.Id, Span = x.Spans[1] + TimeSpan.Zero }).Select(x => x.Span.TotalHours),
                    lengths.Select(x => x.TotalHours));
        await Agree("new[] { Stored, Local.Length }[Id % 2].TotalDays",
                    rows.Select(r => new { r.Id, Spans = new[] { r.Stored, r.Local.Length!.Value } }).Distinct().Select(x => new { x.Id, Span = x.Spans[x.Id % 2] }).Distinct().Select(x => x.Span.TotalDays),
                    loaded.Select(r => (r.Id % 2 == 0 ? r.Stored : r.Local.Length!.Value).TotalDays));

        if (nodaTime)
        {
            var windows   = loaded.Select(r => r.Window!.Length!.Value).ToList();
            var durations = loaded.Select(r => r.StoredDuration).ToList();
            await Agree("StoredDuration.Union(Window.Length).TotalHours",
                        rows.Select(r => r.StoredDuration).Union(rows.Select(r => r.Window!.Length!.Value)).Select(x => x.TotalHours),
                        durations.Union(windows).Select(x => x.TotalHours));
            await Agree("StoredDuration.Concat(Window.Length).TotalSeconds",
                        rows.Select(r => r.StoredDuration).Concat(rows.Select(r => r.Window!.Length!.Value)).Select(x => x.TotalSeconds),
                        durations.Concat(windows).Select(x => x.TotalSeconds));
            await Agree("GroupBy(Window.Length).Key.TotalMinutes",
                        rows.GroupBy(r => r.Window!.Length!.Value).Select(g => g.Key.TotalMinutes),
                        windows.Distinct().Select(x => x.TotalMinutes));
        }

        Assert.IsGreaterThan(0, compared, "No query ran.");
        Candidates.Verdict(Oracle, failures, "Total* of a length reached through a column, against memory",
                           method: nameof(TotalsOfALengthThroughAColumn_AnswerWhatMemoryAnswers));
    }

    /// <summary>
    /// A length multiplied or divided is refused whatever row source it comes through (#1014): a list in a <c>VALUES</c>,
    /// an element of a projected array, a subquery's projection, either arm of a set operation, a <c>GroupBy</c> key. The
    /// array element ran: the search for the length stopped at the array. A stored span through the same sources is
    /// Npgsql's own to scale and still runs.
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "without the NodaTime package")]
    [DataRow(true, DisplayName = "with the NodaTime package")]
    public async Task ALengthScaledThroughARowSource_IsRefused_AndAStoredSpanIsNot(bool nodaTime)
    {
        ContainerLifecycle.RequireServer();
        var connectionString = await Seed();
        await using var db = new ScaleContext(connectionString, nodaTime);
        var rows = db.Rows.AsNoTracking();

        var failures = new List<string>();
        var judged   = 0;

        void Judge<T>(string carrier, IQueryable<Spanned<T>> source, Func<IQueryable<Spanned<T>>, (string Op, IQueryable Query)[]> scaled, bool refused)
        {
            foreach (var (op, query) in scaled(source))
            {
                judged++;
                Disposition disposition;
                string? why = null;
                try { _ = query.ToQueryString(); disposition = Disposition.Runs; }
                catch (Exception e) when (e is not AssertFailedException) { (disposition, why) = Classify(Unwrap(e)); }
                // A list, two arms or rows hold the length beside another span, and the message does not say which was scaled.
                if (disposition == Disposition.Refused && (carrier.Contains("array", StringComparison.Ordinal) || carrier == "Concat, last")
                 && why?.Contains("read from a list or a set operation that holds", StringComparison.Ordinal) != true)
                    failures.Add($"{typeof(T).Name} {op} through {carrier}: the message names the length alone: {why}");
                if (disposition != (refused ? Disposition.Refused : Disposition.Runs))
                    failures.Add($"{typeof(T).Name} {op} through {carrier}, {(refused ? "a length" : "a stored span")}: {disposition} {why}");
            }
        }

        void Carriers<T>(
            Expression<Func<ScaleRow, T>> length, Expression<Func<ScaleRow, T>> stored, Func<IQueryable<Spanned<T>>, (string, IQueryable)[]> scaled)
        {
            foreach (var (value, refused) in new[] { (length, true), (stored, false) })
            {
                Expression<Func<ScaleRow, TResult>> With<TResult>(Expression<Func<T, T, ScaleRow, TResult>> form)
                {
                    var row  = value.Parameters[0];
                    var body = new Replace(form.Parameters[2], row).Visit(form.Body);
                    body = new Replace(form.Parameters[0], value.Body).Visit(body);
                    body = new Replace(form.Parameters[1], new Replace(stored.Parameters[0], row).Visit(stored.Body)).Visit(body);
                    return Expression.Lambda<Func<ScaleRow, TResult>>(body, row);
                }

                var own   = rows.Select(With((v, s, r) => new Spanned<T> { Id = r.Id, Factor = r.Factor, Span = v }));
                var other = rows.Select(With((v, s, r) => new Spanned<T> { Id = r.Id, Factor = r.Factor, Span = s }));

                Judge("a projection, limited", own.OrderBy(x => x.Id).Take(5), scaled, refused);
                Judge("a projection, Distinct", own.Distinct(), scaled, refused);
                Judge("Concat, first", own.Concat(other), scaled, refused);
                Judge("Concat, last", other.Concat(own), scaled, refused);
                Judge("Union, last", other.Union(own), scaled, refused);
                Judge("Except, last", other.Except(own), scaled, refused);
                Judge("a GroupBy key", rows.GroupBy(With((v, s, r) => new { r.Id, r.Factor, Span = v }))
                                           .Select(g => new Spanned<T> { Id = g.Key.Id, Factor = g.Key.Factor, Span = g.Key.Span }), scaled, refused);

                var arrays = rows.Select(With((v, s, r) => new { r.Id, r.Factor, Spans = new[] { s, v } }));
                Judge("an array element, Distinct", arrays.Distinct().Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Spans[1] }), scaled, refused);
                Judge("an array element by a column", arrays.Distinct().Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Spans[x.Id % 2] }), scaled, refused);
                Judge("an array element, limited", arrays.OrderBy(x => x.Id).Take(5).Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Spans[1] }), scaled, refused);
                Judge("an array element two tables deep",
                      arrays.Distinct().OrderBy(x => x.Id).Take(5).Select(x => new { x.Id, x.Factor, x.Spans }).Distinct()
                            .Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Spans[1] }), scaled, refused);
                Judge("an array element, Concat, last",
                      rows.Select(With((v, s, r) => new { r.Id, r.Factor, Spans = new[] { s, s } })).Concat(arrays)
                          .Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Spans[1] }), scaled, refused);
                Judge("a VALUES list",
                      rows.Select(With((v, s, r) => new { r.Id, r.Factor, Span = new[] { s, v }.OrderBy(x => x).First() }))
                          .Select(x => new Spanned<T> { Id = x.Id, Factor = x.Factor, Span = x.Span }), scaled, refused);
            }
        }

        Carriers(r => r.Local.Length!.Value, r => r.Stored, q => [("/", q.Select(x => x.Span / x.Factor)), ("*", q.Select(x => x.Span * x.Factor)), ("/ in a filter", q.Where(x => x.Span / x.Factor > SpanPivot))]);
        Carriers(r => r.Offset.Length!.Value, r => r.Stored, q => [("/", q.Select(x => x.Span / x.Factor)), ("*", q.Select(x => x.Span * x.Factor))]);
        Carriers(r => r.Slot.Length!.Value, r => r.Stored, q => [("/", q.Select(x => x.Span / x.Factor)), ("*", q.Select(x => x.Span * x.Factor))]);
        if (nodaTime)
            Carriers(r => r.Window!.Length!.Value, r => r.StoredDuration, q => [("/", q.Select(x => x.Span / x.Factor)), ("*", q.Select(x => x.Span * x.Factor)), ("/ in a filter", q.Where(x => x.Span / x.Factor > DurationPivot))]);

        // A stored span in a list beside a length is refused with it; as a column of its own it runs.
        var mixed = rows.Select(r => new { r.Id, r.Factor, r.Stored, Spans = new[] { r.Stored, r.Local.Length!.Value } }).Distinct();
        var e = Assert.ThrowsExactly<InvalidOperationException>(() => mixed.Select(x => x.Spans[0] / x.Factor).ToQueryString());
        StringAssert.StartsWith(e.Message, "A TimeSpan read from a list or a set operation that holds DateTimeRange.Length is divided in a query");
        StringAssert.Contains(e.Message, "project it as a column of its own");
        _ = mixed.Select(x => x.Stored / x.Factor).ToQueryString();

        Assert.IsGreaterThan(0, judged, "No query was judged.");
        Assert.IsEmpty(failures, $"{failures.Count} of {judged}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    /// <summary>A span a row source carried, and the factor beside it.</summary>
    private sealed class Spanned<T>
    {
        public int Id { get; set; }

        public double Factor { get; set; }

        public T Span { get; set; } = default!;
    }

    private enum Context
    {
        Select,
        Where,
        Setter
    }

    /// <summary>One side's answer for one row.</summary>
    private readonly record struct Answer(bool Threw, object? Value, string? Error)
    {
        public static Answer Of(object? value) => new(false, value, null);

        public static Answer Failed(Exception exception)
            => Unwrap(exception) switch
            {
                PostgresException postgres => new(true, null, $"PostgresException {postgres.SqlState}"),
                var e                      => new(true, null, $"{e.GetType().Name}: {FirstLine(e)}")
            };
    }

    private static async Task Measure<T>(Form form, string connectionString, bool nodaTime, List<ScaleRow> loaded, List<string> failures, List<string> report)
    {
        var lambda   = (Expression<Func<ScaleRow, T>>)form.Lambda;
        var compiled = lambda.Compile();

        foreach (var context in Enum.GetValues<Context>())
        {
            if (context != Context.Select && Target<T>() is null) continue;

            var cell = $"{form.Name} [{context}]";
            await using var db = new ScaleContext(connectionString, nodaTime);

            var memory = new Dictionary<int, Answer>();
            foreach (var row in loaded)
            {
                try { memory[row.Id] = Answer.Of(Expect(context, compiled(row))); }
                catch (Exception e) { memory[row.Id] = Answer.Failed(e); }
            }

            var (disposition, why) = Translate(db, lambda, context);
            var wrong = form.Scales
                            ? disposition is Disposition.Runs or Disposition.Failed
                            : form.MustRun ? disposition is not Disposition.Runs : disposition is Disposition.Refused or Disposition.Failed;
            if (wrong)
                failures.Add($"{cell}: {disposition}{(why is null ? "" : $" ({why})")}, where a form that "
                           + (form.Scales ? "scales a length must not run"
                              : form.MustRun ? "is a Total* member of a length must run as SQL"
                              : "does not scale a length must not be refused"));
            if (disposition != Disposition.Runs)
            {
                report.Add($"{cell}	{disposition}	{why}");
                continue;
            }

            var database  = await Answers(db, lambda, context, loaded);
            var reference = form.Twin is null ? memory : await Answers(db, (Expression<Func<ScaleRow, T>>)form.Twin, context, loaded);

            var examples = new List<string>();
            foreach (var row in loaded)
            {
                var (r, d) = (reference[row.Id], database[row.Id]);
                var kind = (r.Threw, d.Threw) switch
                {
                    (true, true)   => null,
                    (true, false)  => form.Twin is null ? "memory throws, the database answers" : "the column raises, the length answers",
                    (false, true)  => form.Twin is null ? "the database raises, memory answers" : "the length raises, the column answers",
                    _              => Same(r.Value, d.Value) ? null : "differs"
                };
                if (kind is null) continue;

                var line = $"{cell}: {kind}, row {row.Id} ({Describe(row)}): {(form.Twin is null ? "memory" : "over the column")} {Show(r)}, "
                         + $"database {Show(d)}";
                if (examples.Count < 3) examples.Add(line);
                failures.Add(line);
            }

            report.Add($"{cell}	Runs	{Tally(memory, database)}{(form.Twin is null ? "" : $"; against the column: {Tally(reference, database)}")}"
                     + string.Concat(examples.Select(e => $"\n\t\t{e}")));
        }
    }

    /// <summary>The database's answer for every row, in groups, and one by one for a group that raises.</summary>
    private static async Task<Dictionary<int, Answer>> Answers<T>(ScaleContext db, Expression<Func<ScaleRow, T>> lambda, Context context, List<ScaleRow> loaded)
    {
        var answers = new Dictionary<int, Answer>();
        foreach (var group in loaded.GroupBy(r => r.Id % 100))
        {
            var ids = group.Select(r => r.Id).ToArray();
            try
            {
                foreach (var (id, value) in await Run(db, lambda, context, ids)) answers[id] = Answer.Of(value);
            }
            catch (Exception e) when (e is not AssertFailedException)
            {
                foreach (var id in ids)
                {
                    try { answers[id] = Answer.Of((await Run(db, lambda, context, [id])).Single().Value); }
                    catch (Exception one) when (one is not AssertFailedException) { answers[id] = Answer.Failed(one); }
                }
            }
        }

        return answers;
    }

    /// <summary>How the database's answers compare with memory's, for the report.</summary>
    private static string Tally(Dictionary<int, Answer> memory, Dictionary<int, Answer> database)
    {
        int same = 0, differs = 0, silent = 0, loud = 0, both = 0;
        foreach (var (id, m) in memory)
        {
            var d = database[id];
            if (m.Threw && d.Threw) both++;
            else if (m.Threw) silent++;
            else if (d.Threw) loud++;
            else if (Same(m.Value, d.Value)) same++;
            else differs++;
        }

        return $"same {same}, differs {differs}, memory throws and the database answers {silent}, "
             + $"the database raises and memory answers {loud}, both throw {both}";
    }

    /// <summary>What memory's value is once it has been where the context puts it: a setter stores it in a column.</summary>
    private static object? Expect<T>(Context context, T value) => context switch
    {
        Context.Where  => Passes(value),
        Context.Setter => Stored(value),
        _              => value
    };

    /// <summary>The filter each form is put in: the value above a pivot of its type.</summary>
    private static bool Passes<T>(T value) => value switch
    {
        null       => false,
        TimeSpan v => v > SpanPivot,
        Duration v => v > DurationPivot,
        double v   => v > NumberPivot,
        float v    => v > NumberPivot,
        decimal v  => v > (decimal)NumberPivot,
        long v     => v > NumberPivot,
        int v      => v > NumberPivot,
        _          => throw new NotSupportedException(typeof(T).Name)
    };

    private static readonly TimeSpan SpanPivot = TimeSpan.FromHours(1);

    private static readonly Duration DurationPivot = Duration.FromHours(1);

    private const int NumberPivot = 1;

    /// <summary>A column holds a microsecond: Npgsql drops what is below it when it sends a value.</summary>
    private static object? Stored<T>(T value) => value switch
    {
        TimeSpan v => TimeSpan.FromTicks(v.Ticks - v.Ticks % 10),
        Duration v => Duration.FromNanoseconds(v.ToBigIntegerNanoseconds() - v.ToBigIntegerNanoseconds() % 1000),
        _          => value
    };

    private static Expression<Func<ScaleRow, bool>> Filter<T>(Expression<Func<ScaleRow, T>> lambda)
    {
        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        object pivot = type == typeof(TimeSpan) ? SpanPivot
                     : type == typeof(Duration) ? DurationPivot
                     : Convert.ChangeType(NumberPivot, type, CultureInfo.InvariantCulture);

        // A captured value, as a consumer's variable is.
        Expression captured = Expression.Convert(Expression.Field(Expression.Constant(new Holder { Value = pivot }), nameof(Holder.Value)), type);
        if (typeof(T) != type) captured = Expression.Convert(captured, typeof(T));
        return Expression.Lambda<Func<ScaleRow, bool>>(Expression.GreaterThan(lambda.Body, captured), lambda.Parameters);
    }

    private sealed class Holder
    {
        public object Value = null!;
    }

    /// <summary>The column a setter writes a value of <typeparamref name="T"/> to, or null where the row has none.</summary>
    private static LambdaExpression? Target<T>()
    {
        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return type == typeof(TimeSpan) ? (Expression<Func<ScaleRow, TimeSpan?>>)(r => r.Result)
             : type == typeof(Duration) ? (Expression<Func<ScaleRow, Duration?>>)(r => r.ResultDuration)
             : type == typeof(double)   ? (Expression<Func<ScaleRow, double?>>)(r => r.ResultNumber)
             : type == typeof(float)    ? (Expression<Func<ScaleRow, float?>>)(r => r.ResultSingle)
             : type == typeof(decimal)  ? (Expression<Func<ScaleRow, decimal?>>)(r => r.ResultDecimal)
             : type == typeof(long)     ? (Expression<Func<ScaleRow, long?>>)(r => r.ResultBig)
             : type == typeof(int)      ? (Expression<Func<ScaleRow, int?>>)(r => r.ResultCount)
             : null;
    }

    /// <summary>Builds the command without sending it, and says what became of the form.</summary>
    private static (Disposition, string?) Translate<T>(ScaleContext db, Expression<Func<ScaleRow, T>> lambda, Context context)
    {
        try
        {
            return Translated(db, lambda, context);
        }
        catch (TargetInvocationException e)
        {
            return Classify(Unwrap(e));
        }
        catch (Exception e) when (e is not AssertFailedException)
        {
            return Classify(e);
        }
    }

    private static (Disposition, string?) Classify(Exception e) => e switch
    {
        InvalidCastException                                                                          => (Disposition.Upstream, FirstLine(e)),
        InvalidOperationException when e.Message.StartsWith("No coercion operator", StringComparison.Ordinal) => (Disposition.Upstream, FirstLine(e)),
        InvalidOperationException when e.Message.Contains("could not be translated", StringComparison.Ordinal) => (Disposition.Untranslated, null),
        InvalidOperationException when e.Message.Contains("in memory", StringComparison.Ordinal)        => (Disposition.Refused, FirstLine(e)),

        // The setter is tried by running it: a server error is the database's answer, measured per row.
        PostgresException                                                                             => (Disposition.Runs, null),
        _                                                                                             => (Disposition.Failed, $"{e.GetType().Name}: {FirstLine(e)}")
    };

    private static (Disposition, string?) Translated<T>(ScaleContext db, Expression<Func<ScaleRow, T>> lambda, Context context)
    {
        {
            var ids = new[] { 101 };
            _ = context switch
            {
                // Ordered by the value, so EF Core cannot compute the projection on the client and call that running.
                Context.Select => db.Rows.Where(r => ids.Contains(r.Id)).Select(lambda).OrderBy(v => v).ToQueryString(),
                Context.Where  => db.Rows.Where(r => ids.Contains(r.Id)).Where(Filter(lambda)).Select(r => r.Id).ToQueryString(),

                // An ExecuteUpdate has no text to ask for without running it: an id no row has.
                _ => Update(db, lambda, [-1]).GetAwaiter().GetResult().ToString(CultureInfo.InvariantCulture)
            };
            return (Disposition.Runs, null);
        }
    }

    private static string FirstLine(Exception e)
    {
        var line = e.Message.Split('\n')[0].Trim();
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    private static Exception Unwrap(Exception e)
        => e is TargetInvocationException { InnerException: { } inner } ? Unwrap(inner)
         : e is AggregateException { InnerExceptions: [var only] } ? Unwrap(only)
         : e;

    private static async Task<List<(int Id, object? Value)>> Run<T>(ScaleContext db, Expression<Func<ScaleRow, T>> lambda, Context context, int[] ids)
    {
        switch (context)
        {
            case Context.Select:
                var values = await db.Rows.Where(r => ids.Contains(r.Id)).OrderBy(r => r.Id).Select(lambda).ToListAsync();
                return ids.Order().Zip(values, (id, value) => (id, (object?)value)).ToList();

            case Context.Where:
                var passing = await db.Rows.Where(r => ids.Contains(r.Id)).Where(Filter(lambda)).Select(r => r.Id).ToListAsync();
                return ids.Select(id => (id, (object?)passing.Contains(id))).ToList();

            default:
                await db.Database.ExecuteSqlRawAsync(
                    """
                    UPDATE "Rows" SET "Result" = NULL, "ResultDuration" = NULL, "ResultNumber" = NULL, "ResultSingle" = NULL,
                                      "ResultDecimal" = NULL, "ResultBig" = NULL, "ResultCount" = NULL
                    WHERE "Id" = ANY({0})
                    """,
                    ids);
                Assert.AreEqual(ids.Length, await Update(db, lambda, ids), "Every row is written.");

                var column = Target<T>()!;
                var target = Expression.Lambda<Func<ScaleRow, object?>>(Expression.Convert(column.Body, typeof(object)), column.Parameters);
                var stored = await db.Rows.AsNoTracking().Where(r => ids.Contains(r.Id)).OrderBy(r => r.Id).Select(target).ToListAsync();
                return ids.Order().Zip(stored, (id, value) => (id, (object?)value)).ToList();
        }
    }

    private static Task<int> Update<T>(ScaleContext db, Expression<Func<ScaleRow, T>> lambda, int[] ids)
    {
        var nullable = typeof(Nullable<>).MakeGenericType(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
        var update = typeof(LengthArithmeticParityTests)
                    .GetMethod(nameof(UpdateTyped), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(nullable);
        var value = Expression.Lambda(Expression.Convert(lambda.Body, nullable), lambda.Parameters);
        return (Task<int>)update.Invoke(null, [db, Target<T>(), value, ids])!;
    }

    private static Task<int> UpdateTyped<TColumn>(
        ScaleContext db, Expression<Func<ScaleRow, TColumn>> target, Expression<Func<ScaleRow, TColumn>> value, int[] ids)
        => db.Rows.Where(r => ids.Contains(r.Id)).ExecuteUpdateAsync(s => s.SetProperty(target, value));

    private static bool Same(object? memory, object? database) => (memory, database) switch
    {
        (double m, double d) => BitConverter.DoubleToInt64Bits(m) == BitConverter.DoubleToInt64Bits(d) || (double.IsNaN(m) && double.IsNaN(d)),
        (float m, float d)   => BitConverter.SingleToInt32Bits(m) == BitConverter.SingleToInt32Bits(d) || (float.IsNaN(m) && float.IsNaN(d)),
        _                    => Equals(memory, database)
    };

    private static string Show(Answer answer) => answer.Threw
        ? answer.Error!
        : answer.Value switch
        {
            null       => "null",
            TimeSpan v => $"{v:c} ({v.Ticks.ToString(CultureInfo.InvariantCulture)} ticks)",
            double v   => v.ToString("R", CultureInfo.InvariantCulture),
            float v    => v.ToString("R", CultureInfo.InvariantCulture),
            var v      => Convert.ToString(v, CultureInfo.InvariantCulture)!
        };

    private static string Describe(ScaleRow row)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"Slot {row.Slot.Length:c}, Local {row.Local.Length:c}, Days {row.Days.Length}, Months {row.Months?.Length}, Factor {row.Factor:R}, Single {row.Single:R}, Count {row.Count}, Big {row.Big}, Number {row.Number}, Stored {row.Stored:c}");

    // ── The rows ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A database per run, since the setters write to it: row <c>100 * (l + 1) + f</c> holds length <c>l</c> and
    /// factor <c>f</c>.
    /// </summary>
    private static async Task<string> Seed()
    {
        {
            var connectionString = await CompositionDatabase.Create("length_arithmetic");
            await using var seed = new ScaleContext(connectionString, nodaTime: true);
            await seed.Database.EnsureCreatedAsync();

            for (var l = 0; l < TimeLengths.Length; l++)
            for (var f = 0; f < Factors.Length; f++)
            {
                var start  = new DateOnly(2, 1, 1);
                var stored = StoredSpans[(l + f) % StoredSpans.Length];
                var month  = new YearMonth(2, 1);
                seed.Rows.Add(new ScaleRow
                {
                    Id     = 100 * (l + 1) + f,
                    Slot   = TimeLengths[l] == TimeSpan.Zero
                                 ? TimeRange.Empty
                                 : TimeRange.CreateFinite(TimeOnly.MinValue, TimeOnly.FromTimeSpan(TimeLengths[l]), true, false),
                    Local  = DateTimeRange.CreateFinite(Epoch, Epoch + TimestampLengths[l], true, false),
                    Offset = DateTimeOffsetRange.CreateFinite(
                        new DateTimeOffset(Epoch, TimeSpan.Zero), new DateTimeOffset(Epoch + TimestampLengths[l], TimeSpan.Zero), true, false),
                    Window = InstantRange.CreateFinite(
                        Instant.FromDateTimeUtc(DateTime.SpecifyKind(Epoch, DateTimeKind.Utc)),
                        Instant.FromDateTimeUtc(DateTime.SpecifyKind(Epoch + TimestampLengths[l], DateTimeKind.Utc)), true, false),
                    Days   = DateRange.CreateFinite(start, start.AddDays(DayLengths[l]), true, false),
                    Dates  = LocalDateRange.CreateFinite(LocalDate.FromDateOnly(start), LocalDate.FromDateOnly(start.AddDays(DayLengths[l])), true, false),
                    Months = YearMonthRange.CreateFinite(month, month.PlusMonths(MonthLengths[l]), true, false),
                    Factor = Factors[f],
                    Single = (float)Factors[f],
                    Count  = Counts[f],
                    Big    = Bigs[f],
                    Number = Numbers[f],
                    Other  = f % 3 + 0.5,
                    Stored = stored,
                    StoredDuration = Duration.FromTimeSpan(stored)
                });
            }

            await seed.SaveChangesAsync();

            // The columns a whole-number or Total* form is judged against hold what memory reads.
            foreach (var row in seed.Rows.Local)
            {
                row.SlotSeconds   = row.Slot.Length!.Value.TotalSeconds;
                row.LocalSeconds  = row.Local.Length!.Value.TotalSeconds;
                row.OffsetSeconds = row.Offset.Length!.Value.TotalSeconds;
                row.WindowSeconds = row.Window!.Length!.Value.TotalSeconds;
                row.DaysCopy      = row.Days.Length!.Value;
                row.DatesCopy     = row.Dates!.Length!.Value;
                row.MonthsCopy    = row.Months!.Length!.Value;
            }

            await seed.SaveChangesAsync();
            return connectionString;
        }
    }

    public sealed class ScaleRow
    {
        public int Id { get; set; }

        public TimeRange Slot { get; set; } = TimeRange.Empty;

        public DateTimeRange Local { get; set; } = DateTimeRange.Empty;

        public DateTimeOffsetRange Offset { get; set; } = DateTimeOffsetRange.Empty;

        public DateRange Days { get; set; } = DateRange.Empty;

        /// <summary>The NodaTime columns are not mapped without the NodaTime package; required in the table.</summary>
        public InstantRange? Window { get; set; }

        public LocalDateRange? Dates { get; set; }

        public YearMonthRange? Months { get; set; }

        public double Factor { get; set; }

        public float Single { get; set; }

        public int Count { get; set; }

        public long Big { get; set; }

        public decimal Number { get; set; }

        public double Other { get; set; }

        public TimeSpan Stored { get; set; }

        public Duration StoredDuration { get; set; }

        /// <summary>Always NULL.</summary>
        public TimeSpan? Missing { get; set; }

        /// <summary>Always NULL.</summary>
        public Duration? MissingDuration { get; set; }

        /// <summary>Memory's <c>TotalSeconds</c> of each span length and each whole-number length, written after loading.</summary>
        public double SlotSeconds { get; set; }

        public double LocalSeconds { get; set; }

        public double OffsetSeconds { get; set; }

        public double WindowSeconds { get; set; }

        public int DaysCopy { get; set; }

        public int DatesCopy { get; set; }

        public int MonthsCopy { get; set; }

        public TimeSpan? Result { get; set; }

        public Duration? ResultDuration { get; set; }

        public double? ResultNumber { get; set; }

        public float? ResultSingle { get; set; }

        public decimal? ResultDecimal { get; set; }

        public long? ResultBig { get; set; }

        public int? ResultCount { get; set; }
    }

    private sealed class ScaleContext(string connectionString, bool nodaTime) : DbContext
    {
        public DbSet<ScaleRow> Rows => Set<ScaleRow>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => (nodaTime ? npgsql.UseValueRangesNodaTime() : npgsql.UseValueRanges())
                         .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            var row = modelBuilder.Entity<ScaleRow>();
            row.Property(r => r.Id).ValueGeneratedNever();

            if (nodaTime)
            {
                row.Property(r => r.Window).IsRequired();
                row.Property(r => r.Dates).IsRequired();
                row.Property(r => r.Months).IsRequired();
                return;
            }

            row.Ignore(r => r.Window).Ignore(r => r.Dates).Ignore(r => r.Months)
               .Ignore(r => r.StoredDuration).Ignore(r => r.ResultDuration)
               .Ignore(r => r.MissingDuration);
        }
    }
}
