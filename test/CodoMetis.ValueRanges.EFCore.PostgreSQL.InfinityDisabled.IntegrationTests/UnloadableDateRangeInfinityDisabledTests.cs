using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests;

/// <summary>
/// No write leaves a date range its type cannot load, and none that loads is refused, with Npgsql's infinity conversions
/// off: <see cref="UnloadableDateRangeGrid"/> asked over both ends and every carrier (#976, #1015, #1019).
/// </summary>
[TestClass]
public sealed class UnloadableDateRangeInfinityDisabledTests
{
    [TestMethod]
    public async Task EveryDateRange_IsRefusedExactlyWhereItsRowWouldNotLoad()
    {
        ContainerLifecycle.RequireDatabase();

        var (cells, refused, disagreements) = await UnloadableDateRangeGrid.Run(ContainerLifecycle.ConnectionString!);

        Console.WriteLine($"Unloadable date ranges: {cells} cells, {refused} refused, {disagreements.Count} disagreements");
        Assert.IsGreaterThan(0, refused);
        Assert.IsEmpty(disagreements, $"{disagreements.Count} of {cells} cells:\n{string.Join("\n", disagreements)}");
    }
}
