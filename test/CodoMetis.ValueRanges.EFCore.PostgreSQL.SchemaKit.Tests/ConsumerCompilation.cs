using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>A consumer's source compiled as its project would: against the built packages, nullable on, with the SDK's own suppressions.</summary>
internal static class ConsumerCompilation
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(
        () => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                                                                             .Select(path => MetadataReference.CreateFromFile(path))]);

    public static CSharpCompilation Of(string source)
        => CSharpCompilation.Create(
            $"ConsumerProbe_{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            References.Value,
            // The SDK's default NoWarn: a package compiled against a lower version of a dependency than the one restored.
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
               .WithSpecificDiagnosticOptions([new("CS1701", ReportDiagnostic.Suppress), new("CS1702", ReportDiagnostic.Suppress)]));

    /// <summary>What the compiler itself says, warnings and errors.</summary>
    public static IReadOnlyList<Diagnostic> Complaints(this CSharpCompilation compilation)
        => [.. compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)];
}
