using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The compiler knows the five kinds of every range type are all there are (#149): what a consumer's
/// switch over them compiles to, measured by compiling one.
/// </summary>
/// <remarks>
/// <para>
/// Since 11.0.0 every range type is a <c>closed</c> record (C# 15). Until then the union was closed
/// only at run time, so a switch expression over the five kinds warned CS8509 and every consumer
/// wrote a last arm that throws. This class compiles consumer code against the built assemblies, for
/// every discovered range type, and holds what <c>docs/ranges.md#pattern-matching</c> and
/// <c>docs/migration.md</c> say about it:
/// </para>
/// <list type="bullet">
///   <item>A switch expression over the five kinds is complete, with no last arm.</item>
///   <item>One that leaves a kind out warns CS8509 and names the kind.</item>
///   <item>A last arm that throws still compiles beside the five, since it takes <see langword="null"/>.</item>
///   <item>Beside the five <b>and</b> a <see langword="null"/> arm it is an error, CS8510: nothing is
///   left for it. That is the one switch a consumer has to edit.</item>
///   <item>A type derived outside the assembly is an error, CS9382, where the copy constructor
///   refused it only at run time (<see cref="ClosedUnionContractTests"/>).</item>
///   <item>At C# 14, which a <c>net10.0</c> project uses unless it sets <c>LangVersion</c>, the
///   compiler does not read the mark: the five arms warn CS8509 as before, and the last arm compiles.</item>
/// </list>
/// <para>
/// The kinds are read by reflection, so a range type added later is compiled against with no edit
/// here, and one that is not marked <c>closed</c> fails the first row.
/// </para>
/// </remarks>
[TestClass]
public sealed class ClosedUnionCompilerTests
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(
        () => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                                                                             .Select(path => MetadataReference.CreateFromFile(path))]);

    [TestMethod]
    public void EveryRangeType_GivesAConsumersSwitchWhatTheDocsSay()
    {
        var failures = new List<string>();
        var unions   = RangeProbes.AllRangeTypes().Select(pair => pair.Range).ToList();

        foreach (var union in unions)
        {
            var name  = union.FullName!;
            var kinds = union.GetNestedTypes().Where(nested => nested.IsSubclassOf(union)).Select(nested => $"{name}.{nested.Name}").ToList();
            if (kinds.Count != 5)
            {
                failures.Add($"{union.Name}: {kinds.Count} kinds found, expected five.");
                continue;
            }

            var arms    = string.Join(", ", kinds.Select((kind, index) => $"{kind} => {index}"));
            var allButLast = string.Join(", ", kinds.SkipLast(1).Select((kind, index) => $"{kind} => {index}"));
            const string Throws = "_ => throw new System.InvalidOperationException()";

            void Expect(string what, LanguageVersion version, string member, params string[] expected)
            {
                var found = Compile(member, version);
                var ids   = found.Select(diagnostic => diagnostic.Id).ToArray();
                if (!ids.SequenceEqual(expected))
                    failures.Add($"{union.Name}, C# {version.ToDisplayString()}, {what}: "
                               + $"[{string.Join(", ", found.Select(d => $"{d.Id} {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"))}], "
                               + $"expected [{string.Join(", ", expected)}]");
            }

            // C# 15, the default of a net11.0 project.
            Expect("five arms", LanguageVersion.CSharp15, $"static int M({name} range) => range switch {{ {arms} }};");
            Expect("five arms and a last arm that throws", LanguageVersion.CSharp15,
                   $"static int M({name} range) => range switch {{ {arms}, {Throws} }};");
            Expect("a null arm and five arms", LanguageVersion.CSharp15,
                   $"static int M({name}? range) => range switch {{ null => -1, {arms} }};");
            Expect("a null arm, five arms and a last arm that throws", LanguageVersion.CSharp15,
                   $"static int M({name}? range) => range switch {{ null => -1, {arms}, {Throws} }};", "CS8510");
            Expect("a type derived outside the assembly", LanguageVersion.CSharp15,
                   $"sealed record Rogue({name} Seed) : {name}(Seed);", "CS9382");

            // The kind left out is named, so the warning says which arm to write.
            var missing = Compile($"static int M({name} range) => range switch {{ {allButLast} }};", LanguageVersion.CSharp15);
            if (missing is not [{ Id: "CS8509" } warning] || !warning.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains(kinds[^1].Split('.')[^1], StringComparison.Ordinal))
                failures.Add($"{union.Name}, four arms: [{string.Join(", ", missing.Select(d => $"{d.Id} {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"))}], "
                           + $"expected CS8509 naming {kinds[^1]}");

            // C# 14, the default of a net10.0 project: the mark is not read.
            Expect("five arms", LanguageVersion.CSharp14, $"static int M({name} range) => range switch {{ {arms} }};", "CS8509");
            Expect("a null arm, five arms and a last arm that throws", LanguageVersion.CSharp14,
                   $"static int M({name}? range) => range switch {{ null => -1, {arms}, {Throws} }};");
        }

        Assert.IsGreaterThanOrEqualTo(13, unions.Count, $"Only {unions.Count} range types were discovered.");
        Assert.AreEqual(0, failures.Count, $"{failures.Count} consumer compilations differ from what the docs say:\n" + string.Join("\n", failures));
    }

    /// <summary>The warnings and errors of <paramref name="member"/> compiled as a consumer would compile it.</summary>
    private static IReadOnlyList<Diagnostic> Compile(string member, LanguageVersion version)
    {
        var source = member.StartsWith("sealed record", StringComparison.Ordinal)
                         ? $"#nullable enable\n{member}"
                         : $"#nullable enable\nstatic class Consumer {{ {member} }}";

        var compilation = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(version))],
            References.Value,
            // CS1701 and CS1702 report a reference unified to a newer version of the same assembly;
            // MSBuild turns them off for every project, as here.
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithSpecificDiagnosticOptions(
                new Dictionary<string, ReportDiagnostic> { ["CS1701"] = ReportDiagnostic.Suppress, ["CS1702"] = ReportDiagnostic.Suppress }));

        return [.. compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)];
    }
}
