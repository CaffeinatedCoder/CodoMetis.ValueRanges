using System.Globalization;
using CodoMetis.ValueRanges.Core;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NodaTime;
using NodaTime.Text;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

using CodoMetis.ValueRanges;

/// <summary>
/// <c>YearMonthSet&lt;T&gt;</c> stores a first-of-month <c>date</c> while its element wraps a
/// <see cref="YearMonth"/>: an element's <see cref="IStoredValueRebuild{TSelf,TPrimitive}"/> is handed
/// the month, not the date (#488), and a set inside a JSON document, which the family reads through
/// its own store text, is still parsed.
/// </summary>
[TestClass]
public sealed class NodaStoredRebuildTests
{
    private static readonly LegacyMonth Old = LegacyMonth.FromStored(new YearMonth(1999, 12));

    private static RelationalTypeMapping Mapping()
    {
        using var context = new NodaTestDbContext();
        return context.GetService<IRelationalTypeMappingSource>().FindMapping(typeof(YearMonthSet<LegacyMonth>))!;
    }

    [TestMethod]
    public void Read_LoadsAMonthItsParseNowRefuses()
        => Assert.AreEqual(
            YearMonthSet<LegacyMonth>.From([Old]),
            Mapping().Converter!.ConvertFromProvider(new[] { new LocalDate(1999, 12, 1) }));

    [TestMethod]
    public void Write_SavesAMonthItsParseNowRefuses()
        => CollectionAssert.AreEqual(
            new[] { new LocalDate(1999, 12, 1) },
            (LocalDate[])Mapping().Converter!.ConvertToProvider(YearMonthSet<LegacyMonth>.From([Old]))!);

    [TestMethod]
    public void Output_WritesAMonthItsParseNowRefuses()
    {
        // The NodaTime arities never read an element back through Parse on the way out, so they hold #1115 as they are.
        var set = YearMonthSet<LegacyMonth>.From([Old]);

        Assert.AreEqual("{1999-12}", set.ToString());
        Assert.AreEqual("[\"1999-12\"]", System.Text.Json.JsonSerializer.Serialize(set));
    }

    [TestMethod]
    public void Input_TheLiteralAndAJsonDocument_StillRefuseTheMonth()
    {
        Assert.ThrowsExactly<LiteralFormatException>(() => YearMonthSet<LegacyMonth>.Parse("{1999-12}", CultureInfo.InvariantCulture));

        // The family's store text, which a set inside a JSON column is read from: dates, read back
        // through the strict leg rather than the rebuild.
        var parseStoreText = Mapping().GetType().GetMethod("ParseStoreText")!;
        var ex = Assert.ThrowsExactly<System.Reflection.TargetInvocationException>(
            () => parseStoreText.Invoke(Mapping(), ["{1999-12-01}"]));
        Assert.IsInstanceOfType<FormatException>(ex.InnerException);
    }

    /// <summary>Months before 2000 are refused by <c>Parse</c> now.</summary>
    public readonly record struct LegacyMonth
        : IFormattable, IParsable<LegacyMonth>, IComparable<LegacyMonth>, IStoredValueRebuild<LegacyMonth, YearMonth>
    {
        private readonly YearMonth _value;

        private LegacyMonth(YearMonth value) => _value = value;

        public static LegacyMonth Parse(string s, IFormatProvider? provider)
            => YearMonthPattern.Iso.Parse(s).GetValueOrThrow() is var value && value.Year >= 2000
                   ? new LegacyMonth(value)
                   : throw new FormatException($"'{s}' is no longer a valid month.");

        public static bool TryParse(string? s, IFormatProvider? provider, out LegacyMonth result)
        {
            try
            {
                result = Parse(s!, provider);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentNullException)
            {
                result = default;
                return false;
            }
        }

        public static LegacyMonth FromStored(YearMonth stored) => new(stored);

        public int CompareTo(LegacyMonth other) => _value.CompareTo(other._value);

        public string ToString(string? format, IFormatProvider? formatProvider)
            => _value.ToString(format, formatProvider ?? CultureInfo.InvariantCulture);

        public override string ToString() => YearMonthPattern.Iso.Format(_value);
    }
}
