using System.Globalization;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The 10.x packages refuse another EF Core major at every registration entry point, naming the
/// packages that serve it (#543). Without the check, an application on EF Core 11 restored and built
/// without a warning and failed at the first context with a <see cref="TypeLoadException"/> naming an
/// Npgsql type. The test project stays on EF Core 10, so the major is fed to the guard.
/// </summary>
[TestClass]
public sealed class EfCoreVersionGuardTests
{
    [TestMethod]
    public void TheLoadedEfCore_IsTheSupportedMajor()
        => Assert.AreEqual(EfCoreVersionGuard.SupportedMajor, typeof(DbContext).Assembly.GetName().Version!.Major);

    [TestMethod]
    [DataRow(11)]
    [DataRow(12)]
    public void UseValueRanges_OnAnotherMajor_NamesThePackagesForIt(int major)
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(major, 0, 0, 0));

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => new DbContextOptionsBuilder().UseNpgsql("Host=localhost", npgsql => npgsql.UseValueRanges()));

        AssertNamesTheWayOut(thrown, major);
    }

    [TestMethod]
    public void AddEntityFrameworkNpgsqlValueRanges_OnAnotherMajor_Throws()
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(11, 0, 0, 0));

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => new ServiceCollection().AddEntityFrameworkNpgsqlValueRanges());

        AssertNamesTheWayOut(thrown, 11);
    }

    [TestMethod]
    public void UseValueRanges_OnTheSupportedMajor_Registers()
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(10, 0, 0, 0));
        using var context = new TestDbContext();

        Assert.IsNotNull(context.Model.FindEntityType(typeof(Booking)));
    }

    [TestMethod]
    [DataRow("ar-SA")]
    [DataRow("th-TH")]
    [DataRow("fa-IR")]
    public void TheMessage_IsTheSameUnderEveryCulture(string culture)
    {
        using var _ = EfCoreVersionGuard.UseVersion(new Version(11, 0, 0, 0));
        var invariant = Message();

        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.AreEqual(invariant, Message());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        static string Message() => Assert.ThrowsExactly<InvalidOperationException>(EfCoreVersionGuard.ThrowIfUnsupported).Message;
    }

    internal static void AssertNamesTheWayOut(InvalidOperationException thrown, int major)
    {
        Assert.Contains($"loaded EF Core {major}", thrown.Message);
        Assert.Contains($"CodoMetis.ValueRanges.EFCore.PostgreSQL {major}.x", thrown.Message);
        Assert.Contains($"CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime {major}.x", thrown.Message);
        Assert.Contains("docs/migration.md#migration-from-v10x", thrown.Message);
    }
}
