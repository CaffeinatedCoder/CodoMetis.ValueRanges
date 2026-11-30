using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime.Tests;

/// <summary>
/// <c>UseValueRangesNodaTime()</c> refuses another EF Core major before it registers a definition or
/// touches the Npgsql NodaTime plugin, naming the packages that serve that major (#543).
/// </summary>
[TestClass]
public sealed class NodaEfCoreVersionGuardTests
{
    [TestMethod]
    public void UseValueRangesNodaTime_OnAnotherMajor_NamesThePackagesForIt()
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(11, 0, 0, 0));

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => new DbContextOptionsBuilder().UseNpgsql("Host=localhost", npgsql => npgsql.UseValueRangesNodaTime()));

        Assert.Contains("loaded EF Core 11", thrown.Message);
        Assert.Contains("CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime 11.x", thrown.Message);
    }

    [TestMethod]
    public void UseValueRangesNodaTime_OnTheSupportedMajor_Registers()
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(10, 0, 0, 0));
        using var context = new NodaTestDbContext();

        Assert.IsNotNull(context.Model.FindEntityType(typeof(Reservation)));
    }
}
