using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// A set built inline in a query from an array, <c>Int32Set.From(new[] { 1, 2 })</c> (#583). Since C# 14
/// an array converts to a span implicitly, so the call binds <c>From(params ReadOnlySpan&lt;T&gt;)</c> and
/// the expression tree holds <c>ReadOnlySpan&lt;T&gt;.op_Implicit(array)</c>, which the LINQ interpreter
/// EF Core evaluates query parameters with cannot run: the query threw "An exception was thrown while
/// attempting to evaluate a LINQ query parameter expression". It now gives the SQL of the same set built
/// inline through <c>From(IEnumerable&lt;T&gt;)</c>.
/// </summary>
/// <remarks>
/// The tree is built here as the C# 14 compiler writes it, for every set and range set column of
/// <see cref="Booking"/>, so a set type added later is covered without an edit.
/// </remarks>
[TestClass]
public sealed class InlineSetFromArrayTests
{
    // Tried in order; the first an element type parses is its sample.
    private static readonly string[] SampleTexts =
    [
        "1", "00000000-0000-0000-0000-000000000001", "2026-01-01", "10:30", "2026-01-01 10:30:00",
        "2026-01-01 10:30:00+00", "[1,5)", "[2026-01-01,2026-01-03)", "[10:00,11:00)", "[1.5,2.5)"
    ];

    public static IEnumerable<object[]> SetColumns
        => typeof(Booking).GetProperties()
                          .Select(p => p.PropertyType)
                          .Where(t => SpanFrom(t) is not null && EnumerableFrom(t) is not null)
                          .Distinct()
                          .Select(t => new object[] { t });

    [TestMethod]
    public void EverySetColumn_IsCovered()
        => Assert.IsGreaterThan(20, SetColumns.Count());

    [TestMethod]
    [DynamicData(nameof(SetColumns))]
    public void FromAnInlineArray_TranslatesAsTheSetItBuilds(Type setType)
    {
        var element = SpanFrom(setType)!.GetParameters()[0].ParameterType.GetGenericArguments()[0];
        var sample  = Sample(element);
        var array   = Expression.NewArrayInit(element, Expression.Constant(sample, element));

        // ReadOnlySpan<T>.op_Implicit(T[]), the conversion C# 14 writes for From(new[] { x }).
        var toSpan = typeof(ReadOnlySpan<>).MakeGenericType(element)
                                           .GetMethod("op_Implicit", [element.MakeArrayType()])!;
        var inline = Expression.Call(SpanFrom(setType)!, Expression.Call(toSpan, array));

        var values = Array.CreateInstance(element, 1);
        values.SetValue(sample, 0);
        var expected = Expression.Constant(EnumerableFrom(setType)!.Invoke(null, [values]), setType);

        Assert.AreEqual(Where(setType, expected), Where(setType, inline));
    }

    /// <summary>The tree the compiler writes, rather than one built here, so the shape above is the real one.</summary>
    [TestMethod]
    public void AsWrittenInCSharp()
    {
        using var db = new TestDbContext();

        Assert.AreEqual(
            db.Bookings.Where(b => b.Codes == Int32Set.Parse("{1,2}", null)).ToQueryString(),
            db.Bookings.Where(b => b.Codes == Int32Set.From(new[] { 2, 1, 2 })).ToQueryString());
    }

    /// <summary>
    /// A column in the array leaves the call to the rest of the query: a final projection reads the array
    /// and builds the set in memory, through <c>From</c>, so it is canonical.
    /// </summary>
    [TestMethod]
    public void AnArrayReadingAColumn_RunsInTheProjection()
    {
        using var db = new TestDbContext();

        StringAssert.Contains(
            db.Bookings.Select(b => Int32Set.From(new[] { b.Id, 1 })).ToQueryString(),
            "ARRAY[b.\"Id\",1]::integer[]");
    }

    /// <summary>
    /// Captured variables are bound when the query runs, after the rewrite, so the call cannot be built; it
    /// is refused with the spellings that work, where EF Core's interpreter failed without naming either.
    /// </summary>
    [TestMethod]
    public void AnArrayOfCapturedVariables_IsRefusedWithTheWayOut()
    {
        using var db = new TestDbContext();
        var (first, second) = (1, 2);

        var error = Assert.ThrowsExactly<InvalidOperationException>(
            () => db.Bookings.Where(b => b.Codes == Int32Set.From(new[] { first, second })).ToQueryString());

        StringAssert.Contains(error.Message, "Int32Set.From(new[] { … })");
        StringAssert.Contains(error.Message, "IEnumerable<Int32>");
    }

    private static string Where(Type setType, Expression operand)
    {
        using var db = new TestDbContext();
        var booking  = Expression.Parameter(typeof(Booking), "b");
        var column   = Expression.Property(booking, typeof(Booking).GetProperties().First(p => p.PropertyType == setType));
        var lambda   = Expression.Lambda<Func<Booking, bool>>(Expression.Equal(column, operand), booking);
        var sql      = db.Bookings.Where(lambda).ToQueryString();

        return sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..].Trim();
    }

    private static MethodInfo? SpanFrom(Type setType)
        => setType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                  .FirstOrDefault(m => m is { Name: "From" }
                                    && m.GetParameters() is [{ ParameterType: { IsGenericType: true } p }]
                                    && p.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>));

    private static MethodInfo? EnumerableFrom(Type setType)
        => setType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                  .FirstOrDefault(m => m is { Name: "From" }
                                    && m.GetParameters() is [{ ParameterType: { IsGenericType: true } p }]
                                    && p.GetGenericTypeDefinition() == typeof(IEnumerable<>));

    private static object Sample(Type element)
    {
        if (element == typeof(string)) return "a";

        var parse = element.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(IFormatProvider)])!;

        foreach (var text in SampleTexts)
        {
            try { return parse.Invoke(null, [text, CultureInfo.InvariantCulture])!; }
            catch (TargetInvocationException) { }
        }

        throw new AssertFailedException($"No sample text parses as {element}.");
    }
}
