using System.Linq.Expressions;
using System.Reflection;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

using CodoMetis.ValueRanges;

/// <summary>
/// Model mapping and LINQ-to-SQL translation for the NodaTime value set types — the
/// definitions registered by <c>UseValueRangesNodaTime()</c> flow through the same registry,
/// mappings, and translators as the BCL set types.
/// </summary>
[TestClass]
public sealed class NodaSetTests
{
    private static readonly LocalDateSet SomeDays =
        LocalDateSet.From(new LocalDate(2024, 1, 1), new LocalDate(2024, 12, 24));

    private static string ColumnTypeOf(string propertyName)
    {
        using var context = new NodaTestDbContext();
        var property = context.Model.FindEntityType(typeof(Reservation))!.FindProperty(propertyName)!;
        return property.GetColumnType();
    }

    private static string Sql(Func<NodaTestDbContext, IQueryable<object?>> query)
    {
        using var context = new NodaTestDbContext();
        return query(context).ToQueryString();
    }

    // -------------------------------------------------------------------------
    // Model mapping
    // -------------------------------------------------------------------------

    [TestMethod]
    public void LocalDateSet_MapsTo_DateArray()
        => Assert.AreEqual("date[]", ColumnTypeOf(nameof(Reservation.Holidays)));

    [TestMethod]
    public void LocalDateTimeSet_MapsTo_TimestampArray()
        => Assert.AreEqual("timestamp without time zone[]", ColumnTypeOf(nameof(Reservation.WallClockMarks)));

    [TestMethod]
    public void InstantSet_MapsTo_TimestamptzArray()
        => Assert.AreEqual("timestamp with time zone[]", ColumnTypeOf(nameof(Reservation.Occurrences)));

    [TestMethod]
    public void LocalTimeSet_MapsTo_TimeArray()
        => Assert.AreEqual("time without time zone[]", ColumnTypeOf(nameof(Reservation.Slots)));

    [TestMethod]
    public void YearMonthSet_MapsTo_DateArray()
        => Assert.AreEqual("date[]", ColumnTypeOf(nameof(Reservation.BillingMonths)));

    [TestMethod]
    public void BclStringSet_CoexistsInTheSameModel()
        => Assert.AreEqual("text[]", ColumnTypeOf(nameof(Reservation.Tags)));

    // -------------------------------------------------------------------------
    // Translation
    // -------------------------------------------------------------------------

    [TestMethod]
    public void LocalDateSet_Contains_Constant()
    {
        // The element renders through the definition's ISO literal formatter, the same way set
        // operands do (see LocalDateSet_Overlaps_Constant) — the array cast types it.
        var sql = Sql(db => db.Reservations.Where(r => r.Holidays.Contains(new LocalDate(2024, 6, 15))));
        StringAssert.Contains(sql, "r.\"Holidays\" @> ARRAY['2024-06-15']::date[]");
    }

    [TestMethod]
    public void LocalDateSet_Contains_NormalizesNonIsoProbeToIso()
    {
        // Without normalization the Coptic year/month/day (1740-09-24) bind as if they were
        // ISO, silently querying 284 years off. A captured local binds as a parameter, whose
        // converted value ToQueryString reports in the leading comment.
        var coptic = new LocalDate(2024, 6, 15).WithCalendar(CalendarSystem.Coptic);
        var sql    = Sql(db => db.Reservations.Where(r => r.Holidays.Contains(coptic)));

        StringAssert.Contains(sql, "r.\"Holidays\" @> ARRAY[@");
        StringAssert.Contains(sql, "2024");
        Assert.IsFalse(sql.Contains("1740"), "the probe bound its Coptic fields instead of the ISO date");
    }

    [TestMethod]
    public void LocalDateSet_Contains_Column()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.Holidays.Contains(r.Day)));
        StringAssert.Contains(sql, "r.\"Holidays\" @> ARRAY[r.\"Day\"]::date[]");
    }

    [TestMethod]
    public void LocalDateSet_Overlaps_Constant()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.Holidays.Overlaps(SomeDays)));
        StringAssert.Contains(sql, "r.\"Holidays\" && ARRAY['2024-01-01','2024-12-24']::date[]");
    }

    [TestMethod]
    public void LocalDateSet_IsSubsetOf_Parameter()
    {
        var other = LocalDateSet.From(new LocalDate(2024, 1, 1));
        var sql = Sql(db => db.Reservations.Where(r => r.Holidays.IsSubsetOf(other)));
        StringAssert.Contains(sql, "r.\"Holidays\" <@ @");
    }

    [TestMethod]
    public void LocalDateSet_Count_TranslatesToCardinality()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.Holidays.Count > 1));
        StringAssert.Contains(sql, "cardinality(r.\"Holidays\") > 1");
    }

    [TestMethod]
    public void InstantSet_Contains_Parameter()
    {
        var at = Instant.FromUtc(2024, 6, 1, 12, 30);
        var sql = Sql(db => db.Reservations.Where(r => r.Occurrences.Contains(at)));
        StringAssert.Contains(sql, "r.\"Occurrences\" @> ARRAY[@");
    }

    [TestMethod]
    public void LocalTimeSet_IsEmpty_TranslatesToCardinalityZero()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.Slots.IsEmpty));
        StringAssert.Contains(sql, "cardinality(r.\"Slots\") = 0");
    }

    // -------------------------------------------------------------------------
    // YearMonthSet — month elements travel as first-of-month dates
    // -------------------------------------------------------------------------

    [TestMethod]
    public void YearMonthSet_Contains_Constant_RendersFirstOfMonthDate()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.BillingMonths.Contains(new YearMonth(2024, 6))));
        StringAssert.Contains(sql, "r.\"BillingMonths\" @> ARRAY[DATE '2024-06-01']::date[]");
    }

    [TestMethod]
    public void YearMonthSet_Contains_Parameter()
    {
        var month = new YearMonth(2024, 6);
        var sql = Sql(db => db.Reservations.Where(r => r.BillingMonths.Contains(month)));
        StringAssert.Contains(sql, "r.\"BillingMonths\" @> ARRAY[@");
    }

    [TestMethod]
    public void YearMonthSet_Contains_RejectsNonIsoProbe()
    {
        // A bare operand never passes YearMonthSet.From, so the element mapping is the only
        // place left to reject it — otherwise the Coptic year and month bind as if ISO.
        var coptic = new LocalDate(2024, 6, 1).WithCalendar(CalendarSystem.Coptic).ToYearMonth();

        Assert.ThrowsExactly<ArgumentException>(
            () => Sql(db => db.Reservations.Where(r => r.BillingMonths.Contains(coptic))));
    }

    /// <summary>
    /// A stored array that holds a day other than a first of the month is refused with the day as ISO
    /// text under every culture (#552): interpolated with the current one, NodaTime wrote it in that
    /// culture's long date pattern and words.
    /// </summary>
    [TestMethod]
    public void ACorruptYearMonthArray_IsRefusedWithTheSameMessageUnderEveryCulture()
    {
        using var context = new NodaTestDbContext();
        var entity   = context.Model.FindEntityType(typeof(Reservation))!;
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in (string[])["", "ar-SA", "th-TH", "fa-IR", "de-DE", "sv-SE"])
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);

                foreach (var name in (string[])[nameof(Reservation.BillingMonths), nameof(Reservation.WrappedMonths)])
                {
                    var converter = entity.FindProperty(name)!.GetTypeMapping().Converter!;
                    var error     = Assert.ThrowsExactly<InvalidOperationException>(
                        () => converter.ConvertFromProvider(new[] { new LocalDate(2024, 6, 2) }), $"{name} under '{culture}'.");
                    StringAssert.Contains(error.Message, "must hold first-of-month dates; got 2024-06-02.", $"{name} under '{culture}'.");
                }
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    [TestMethod]
    public void YearMonthSet_ConstantSet_RendersDateArrayLiteral()
    {
        var sql = Sql(db => db.Reservations.Where(r => r.BillingMonths.IsSupersetOf(Months)));
        StringAssert.Contains(sql, "r.\"BillingMonths\" @> ARRAY['2024-01-01','2024-06-01']::date[]");
    }

    private static readonly YearMonthSet Months = YearMonthSet.From(new YearMonth(2024, 1), new YearMonth(2024, 6));
}

/// <summary>
/// The NodaTime sets canonicalize <c>Union</c>, <c>Add</c>, <c>Intersect</c> and <c>Except</c> in SQL as
/// the BCL sets do (#478): their definitions reach the same guard through the same registry, so every
/// set column of the model is asked, the arities and the month-aligned <c>YearMonthSet</c> included.
/// </summary>
[TestClass]
public sealed class NodaCanonicalSetTranslationTests
{
    private static IEnumerable<PropertyInfo> SetColumns
        => typeof(Reservation).GetProperties()
                              .Where(p => p.PropertyType.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValueSet<>))
                                       && p.PropertyType != typeof(StringSet));

    [TestMethod]
    public void EveryNodaTimeSet_Canonicalizes()
    {
        var columns = SetColumns.ToList();
        Assert.AreEqual(10, columns.Count, "the five NodaTime sets and their five arities");

        using var db = new NodaTestDbContext();
        foreach (var column in columns)
        foreach (var operation in new[] { "Union", "Intersect", "Except" })
        {
            var r       = Expression.Parameter(typeof(Reservation), "r");
            var set     = Expression.Property(r, column);
            var element = column.PropertyType.GetInterfaces()
                                .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IValueSet<>))
                                .GetGenericArguments()[0];
            var method  = typeof(ValueSetExtensions).GetMethods()
                                                    .Single(m => m.Name == operation && m.GetParameters().Length == 2)
                                                    .MakeGenericMethod(column.PropertyType, element);
            var count   = Expression.GreaterThan(
                Expression.Property(Expression.Call(method, set, set), "Count"),
                Expression.Constant(1));

            var sql = db.Reservations.Where(Expression.Lambda<Func<Reservation, bool>>(count, r)).ToQueryString();
            StringAssert.Contains(sql, "SELECT DISTINCT ON (vr0.x) vr0.x", $"{column.Name}.{operation}");
        }
    }

    [TestMethod]
    public void Add_OnAYearMonthSet_BindsTheMonthAsItsFirstDay()
    {
        var month = new YearMonth(2026, 3);

        using var db = new NodaTestDbContext();
        var sql = db.Reservations.Where(r => r.BillingMonths.Add(month).Count > 1).Select(r => r.Id).ToQueryString();

        StringAssert.Contains(sql, "FROM unnest(array_cat(r.\"BillingMonths\", ARRAY[@month]::date[])) WITH ORDINALITY AS vr0(x)");
    }
}
