using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// Refuses to register the 10.x EF Core packages on an EF Core major other than 10 (#543).
/// </summary>
/// <remarks>
/// <para>
/// The packages depend on <c>Npgsql.EntityFrameworkCore.PostgreSQL</c> 10.0.0 or later, with no upper
/// bound, so an application that moves to EF Core 11 and keeps them restores and builds without a
/// warning. It then failed at the first context with a <see cref="TypeLoadException"/> naming an Npgsql
/// type, not this package and not the way out. An upper bound would not keep it out either: an EF Core
/// 11 prerelease sorts below 11.0.0 and is inside <c>[10.0.0, 11.0.0)</c>, and a direct reference to a
/// release wins over a transitive ceiling with NU1608, which is only a warning. So every registration
/// entry point calls <see cref="ThrowIfUnsupported"/> first, before it touches a provider type, and the
/// application fails at startup with the name of the packages that serve its EF Core.
/// </para>
/// <para>
/// The check is on EF Core's assembly major, never on the runtime: these <c>net10.0</c> packages install
/// into a <c>net11.0</c> application, and EF Core 10 on .NET 11 is a combination Microsoft supports.
/// </para>
/// </remarks>
internal static class EfCoreVersionGuard
{
    internal const int SupportedMajor = 10;

    private static readonly Version LoadedVersion = typeof(DbContext).Assembly.GetName().Version!;

    // Async-local rather than a plain static, so tests running in parallel each see their own.
    private static readonly AsyncLocal<Version?> Override = new();

    /// <summary>The EF Core version the guard checks: the loaded assembly's, unless a test fed one.</summary>
    internal static Version EfCoreVersion => Override.Value ?? LoadedVersion;

    /// <summary>
    /// Makes <see cref="EfCoreVersion"/> report <paramref name="version"/> on the current async flow
    /// until the returned scope is disposed. For tests only.
    /// </summary>
    internal static IDisposable UseVersion(Version version)
    {
        var previous = Override.Value;
        Override.Value = version;
        return new Scope(previous);
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> when EF Core's major version is not
    /// <see cref="SupportedMajor"/>.
    /// </summary>
    /// <remarks>
    /// Not inlined, so the caller's own references to provider types are not compiled into the same
    /// method body as the check.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowIfUnsupported()
    {
        var loaded = EfCoreVersion.Major;
        if (loaded == SupportedMajor)
            return;

        // The major alone: EF Core's assembly version is N.0.0.0 for every N.x release.
        var major     = loaded.ToString(CultureInfo.InvariantCulture);
        var supported = SupportedMajor.ToString(CultureInfo.InvariantCulture);
        throw new InvalidOperationException(
            $"CodoMetis.ValueRanges.EFCore.PostgreSQL {supported}.x supports EF Core {supported} only, but this "
          + $"application loaded EF Core {major}. NuGet does not stop this pairing: the package's dependency on "
          + $"Npgsql.EntityFrameworkCore.PostgreSQL has no upper bound. For EF Core {major}, use "
          + $"CodoMetis.ValueRanges.EFCore.PostgreSQL {major}.x, and "
          + $"CodoMetis.ValueRanges.EFCore.PostgreSQL.NodaTime {major}.x for the NodaTime types, "
          + "with the other CodoMetis.ValueRanges packages on the same version: "
          + "https://github.com/CaffeinatedCoder/CodoMetis.ValueRanges/blob/main/docs/migration.md#migration-from-v10x");
    }

    private sealed class Scope(Version? previous) : IDisposable
    {
        public void Dispose() => Override.Value = previous;
    }
}
