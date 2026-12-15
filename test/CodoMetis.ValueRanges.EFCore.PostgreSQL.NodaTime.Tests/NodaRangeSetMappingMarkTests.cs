using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// Every registered range type's range set mapping, core and NodaTime, says that it writes a multirange
/// (<see cref="IMultirangeStoreMapping"/>). <c>ExecuteUpdate</c>'s last-day test reads a list of ranges only from
/// a mapping that says so (#975), so a set mapping without the mark is written past the last day, and the row no
/// longer loads. The definitions are discovered, so a new range type is held without an edit here.
/// </summary>
[TestClass]
public sealed class NodaRangeSetMappingMarkTests
{
    [TestMethod]
    public void EveryRangeSetMapping_SaysItWritesAMultirange()
    {
        using var context = new NodaTestDbContext();
        _ = context.Model;

        var definitions = RangeTypeRegistry.Definitions;
        Assert.IsTrue(definitions.Any(d => d.RangeSetTypeMapping.StoreType == "datemultirange" && d.ElementClrType.Namespace == "NodaTime"),
            "the NodaTime definitions are registered");

        var unmarked = definitions
            .SelectMany(d => new[] { d.RangeSetTypeMapping, d.ProviderRangeSetTypeMapping })
            .Where(m => m is not null and not IMultirangeStoreMapping)
            .Select(m => $"{m!.GetType().Name} ({m.StoreType})")
            .ToList();

        Assert.AreEqual(0, unmarked.Count, string.Join(", ", unmarked));
    }
}
