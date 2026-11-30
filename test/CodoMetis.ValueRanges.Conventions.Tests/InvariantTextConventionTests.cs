using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// No shipping code turns a number, a date or time, or a value of unknown type into text with the
/// current culture (#552).
/// </summary>
/// <remarks>
/// <para>
/// A message built with <c>$"…{value}…"</c> formats <c>value</c> with the current culture. Under
/// <c>ar-SA</c> the UmAlQura calendar covers 1900 to 2077 only, so formatting <c>9999-12-31</c> throws
/// <see cref="ArgumentOutOfRangeException"/> before the message exists: <c>DateRange.IsoWeek</c> over a
/// column did not translate, and <c>Shift</c> onto the infinity sentinel threw another exception than
/// the documented <see cref="OverflowException"/>. Under <c>th-TH</c> the SQL said
/// <c>ends after 10542-12-31</c>, and EF Core caches SQL per query shape, not per culture.
/// </para>
/// <para>
/// So the sources under <c>src/</c> are compiled here, in memory, and every place that makes text of
/// a value is checked by the value's type: an interpolation hole, an operand of a string <c>+</c>, a
/// <c>ToString</c> call without a provider, and an argument of <c>string.Format</c>,
/// <c>string.Concat</c> or a <c>StringBuilder</c> append. Text of these types is the same under every
/// culture and passes: <see cref="string"/>, <see cref="char"/>, <see cref="bool"/>, an enum, a
/// <see cref="Type"/>, a span of characters, a <c>StringBuilder</c>, and this package's own types that
/// override <c>ToString</c> (a range, a range set and a value set write their literal, which
/// <c>LiteralCultureContractTests</c> holds invariant). Every other type fails unless the text is
/// built by <c>string.Create(CultureInfo.InvariantCulture, $"…")</c>: an integer writes its sign with
/// the culture (U+2212 under <c>sv-SE</c>), a float its decimal separator and its NaN, a date its
/// calendar, and a type parameter may be any of them.
/// </para>
/// <para>
/// The usual way to pass is to hand the hole a string: <c>TRange.FormatValue(value, null,
/// CultureInfo.InvariantCulture)</c> for an element, which is its literal text, or a NodaTime ISO
/// pattern. <c>string.Join</c> is not checked.
/// </para>
/// <para>
/// Everything is discovered (projects by globbing <c>src/</c>), so a new package is covered with no
/// edit here.
/// </para>
/// </remarks>
[TestClass]
public sealed class InvariantTextConventionTests
{
    // What <ImplicitUsings>enable</ImplicitUsings> gives a Microsoft.NET.Sdk project. A project that
    // adds its own <Using> fails TheSweep_CompilesEverySource until it is added here.
    private const string ImplicitUsings =
        """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static readonly Lazy<IReadOnlyList<Source>> Sources = new(Compile);

    [TestMethod]
    public void NoText_IsMadeOfANumberADateOrAnUnknownValue_WithTheCurrentCulture()
    {
        var findings = Sources.Value.SelectMany(Findings).ToList();

        Assert.IsEmpty(
            findings,
            $"{findings.Count} place(s) under src/ format a value with the current culture. Hand the text a string "
          + "(TRange.FormatValue(value, null, CultureInfo.InvariantCulture), a NodaTime ISO pattern, "
          + "ToString(CultureInfo.InvariantCulture)) or build it with string.Create(CultureInfo.InvariantCulture, $\"…\"):\n"
          + string.Join("\n", findings));
    }

    /// <summary>
    /// A sweep over sources that do not compile knows no types and finds nothing: it would pass for
    /// the wrong reason. So does one that no longer sees the packages or their interpolations.
    /// </summary>
    [TestMethod]
    public void TheSweep_CompilesEverySource()
    {
        Assert.IsTrue(Sources.Value.Count >= 5, $"Expected the five shipping projects, found {Sources.Value.Count}.");

        foreach (var source in Sources.Value)
        {
            var errors = source.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.IsEmpty(
                errors,
                $"{source.Name} does not compile in memory, so the sweep cannot tell a value's type:\n"
              + string.Join("\n", errors.Take(10)));

        }

        // Counted over all of them: the SchemaKit satellite makes no text at all (#540), so a package
        // without an interpolation is no sign of a blind sweep, and none in every package is.
        var holes = Sources.Value.Sum(source => source.Trees.Sum(tree => tree.GetRoot().DescendantNodes().OfType<InterpolationSyntax>().Count()));
        Assert.IsTrue(holes > 0, "No package has an interpolated string; the sweep is not reading their sources.");
    }

    private static IEnumerable<string> Findings(Source source)
    {
        foreach (var tree in source.Trees)
        {
            var model = source.Compilation.GetSemanticModel(tree);

            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                foreach (var (expression, what) in TextMadeOf(node, model))
                {
                    var type = model.GetTypeInfo(expression).Type;
                    if (IsCultureFree(type)) continue;

                    var position = tree.GetLineSpan(expression.Span).StartLinePosition;
                    var path     = Path.GetRelativePath(RepoLayout.Root.FullName, tree.FilePath);
                    yield return $"  {path}:{position.Line + 1}: {what} `{expression}` of type {Describe(type)}";
                }
            }
        }
    }

    /// <summary>The expressions <paramref name="node"/> turns into text with the current culture, if it is one of the checked shapes.</summary>
    private static IEnumerable<(ExpressionSyntax Expression, string What)> TextMadeOf(SyntaxNode node, SemanticModel model)
    {
        switch (node)
        {
            case InterpolationSyntax hole when !IsInvariant((InterpolatedStringExpressionSyntax)hole.Parent!, model):
                yield return (hole.Expression, "the interpolation hole");
                break;

            case BinaryExpressionSyntax add when add.IsKind(SyntaxKind.AddExpression) && IsString(model.GetTypeInfo(add).Type):
                yield return (add.Left, "the + operand");
                yield return (add.Right, "the + operand");
                break;

            case AssignmentExpressionSyntax append when append.IsKind(SyntaxKind.AddAssignmentExpression) && IsString(model.GetTypeInfo(append.Left).Type):
                yield return (append.Right, "the += operand");
                break;

            case InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method && !TakesAProvider(method):
                if (method is { Name: "ToString", IsStatic: false } && call.Expression is MemberAccessExpressionSyntax access)
                {
                    yield return (access.Expression, $"the receiver of {method.Name}({string.Join(", ", method.Parameters.Select(p => p.Type.Name))})");
                }
                else if (IsString(method.ContainingType) && method.Name is "Format" or "Concat"
                      || method.ContainingType.Name == "StringBuilder" && method.Name is "Append" or "AppendFormat" or "AppendLine" or "Insert")
                {
                    foreach (var argument in call.ArgumentList.Arguments)
                    {
                        // An interpolated string handed to Append is checked hole by hole above.
                        if (argument.Expression is InterpolatedStringExpressionSyntax) continue;
                        if (model.GetTypeInfo(argument.Expression).Type is { SpecialType: SpecialType.System_Int32 } && method.Name == "Insert") continue;
                        yield return (argument.Expression, $"the argument of {method.ContainingType.Name}.{method.Name}");
                    }
                }

                break;
        }
    }

    /// <summary><c>string.Create(CultureInfo.InvariantCulture, $"…")</c> and <c>FormattableString.Invariant($"…")</c>.</summary>
    private static bool IsInvariant(InterpolatedStringExpressionSyntax text, SemanticModel model)
    {
        if (text.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } arguments }) return false;
        if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return false;

        if (method is { Name: "Invariant", ContainingType.Name: "FormattableString" }) return true;

        return method.Name == "Create"
            && IsString(method.ContainingType)
            && arguments.Arguments.Count >= 2
            && model.GetSymbolInfo(arguments.Arguments[0].Expression).Symbol is IPropertySymbol { Name: "InvariantCulture", ContainingType.Name: "CultureInfo" };
    }

    private static bool TakesAProvider(IMethodSymbol method)
        => method.Parameters.Any(parameter => parameter.Type.Name is "IFormatProvider" or "CultureInfo");

    private static bool IsString(ITypeSymbol? type) => type?.SpecialType == SpecialType.System_String;

    /// <summary>Whether text of a value of <paramref name="type"/> is the same under every culture.</summary>
    private static bool IsCultureFree(ITypeSymbol? type)
    {
        switch (type)
        {
            case null:
                return false;

            case INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable:
                return IsCultureFree(nullable.TypeArguments[0]);

            // A type parameter is whatever its constraints make it: `TRange : IRange<T>` is a range.
            case ITypeParameterSymbol parameter:
                return parameter.ConstraintTypes.Any(IsCultureFree);
        }

        if (type.SpecialType is SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean) return true;
        if (type.TypeKind == TypeKind.Enum) return true;

        var name = type.OriginalDefinition.ToDisplayString();
        if (name is "System.Text.StringBuilder" or "System.ReadOnlySpan<T>" or "System.Span<T>" or "System.ReadOnlyMemory<T>")
            return name == "System.Text.StringBuilder" || ((INamedTypeSymbol)type).TypeArguments[0].SpecialType == SpecialType.System_Char;

        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == "System.Type") return true;

        return IsOwn(type) && (type.TypeKind == TypeKind.Interface || OverridesToString(type));
    }

    /// <summary>
    /// This package's own interfaces are implemented by its own types only (the sealed-variant rule),
    /// and an own class or struct counts once it writes its own text: a record's generated
    /// <c>ToString</c> prints its members with the current culture.
    /// </summary>
    private static bool IsOwn(ITypeSymbol type)
        => type.ContainingAssembly?.Name.StartsWith("CodoMetis.ValueRanges", StringComparison.Ordinal) == true;

    private static bool OverridesToString(ITypeSymbol type)
    {
        for (var current = type; current is not null && IsOwn(current); current = current.BaseType)
            if (current.GetMembers("ToString").OfType<IMethodSymbol>().Any(m => m is { Parameters.Length: 0, IsImplicitlyDeclared: false }))
                return true;

        return false;
    }

    private static string Describe(ITypeSymbol? type)
        => type switch
        {
            null                 => "unknown",
            ITypeParameterSymbol => $"{type} (a type parameter)",
            _                    => type.ToDisplayString()
        };

    private static IReadOnlyList<Source> Compile()
    {
        // Every assembly this test process can load: the framework, the packages the shipping
        // projects reference, and the shipping assemblies themselves.
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var options  = new CSharpParseOptions(LanguageVersion.Preview);
        var usings   = CSharpSyntaxTree.ParseText(ImplicitUsings, options);

        return
        [
            .. RepoLayout.PackableProjects.Select(project =>
            {
                var name = Path.GetFileNameWithoutExtension(project.File.Name);

                var trees = project.Directory.EnumerateFiles("*.cs", SearchOption.AllDirectories)
                                   .Where(file => !InBuildOutput(project.Directory, file))
                                   .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file.FullName), options, file.FullName))
                                   .ToList();

                // The project is compiled from its sources under its own name, so the InternalsVisibleTo
                // of the projects it references applies, and its own built assembly is left out.
                var references = platform.Where(path => Path.GetFileNameWithoutExtension(path) != name)
                                         .Select(path => MetadataReference.CreateFromFile(path));

                var compilation = CSharpCompilation.Create(
                    name, trees.Append(usings), references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

                return new Source(name, compilation, trees);
            })
        ];
    }

    private static bool InBuildOutput(DirectoryInfo project, FileInfo file)
    {
        var first = Path.GetRelativePath(project.FullName, file.FullName).Split(Path.DirectorySeparatorChar)[0];
        return first is "bin" or "obj";
    }

    private sealed record Source(string Name, CSharpCompilation Compilation, IReadOnlyList<SyntaxTree> Trees);
}
