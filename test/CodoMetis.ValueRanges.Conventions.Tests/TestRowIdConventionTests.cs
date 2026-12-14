using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// No test makes a row id, a key, or a table, schema or database name from a value that differs in every
/// process (#865).
/// </summary>
/// <remarks>
/// <para>
/// <c>LastDateRefusalTests</c> gave each row the id <c>65_700 + |name.GetHashCode() % 1000|</c>. .NET seeds
/// string hashing anew in every process, so each run put the names into another arrangement of 1,000 slots,
/// the rows shared one table, and in about one run in 170 two names took one id and a test read the other's
/// row. Nothing in the source shows it: the test is green on almost every run.
/// </para>
/// <para>
/// So every source under <c>test/</c> is parsed, and a call that answers differently per process fails
/// where its value names an id: the variable it initializes, or the property or variable it is assigned
/// to, ends in <c>Id</c>, <c>Key</c>, <c>Table</c>, <c>Schema</c> or <c>Database</c> (with or without
/// <c>Name</c>). The calls are <c>GetHashCode</c>, <c>HashCode.Combine</c>, <c>new Random()</c> without a
/// seed and <c>Random.Shared</c>. A fresh <c>Guid</c> is not one of them: a database named
/// <c>…_{Guid.NewGuid():N}</c> is unique, which is the point. Give a row its place in its list, a fixed
/// id, or a hash of your own that does not change between processes.
/// </para>
/// </remarks>
[TestClass]
public sealed class TestRowIdConventionTests
{
    private static readonly Regex IdName = new(
        "^(?i:id|key|table|schema|database)(?i:name)?s?$|[a-z0-9](Id|ID|Key|Table|Schema|Database)(Name)?s?$|_(?i:id|key|table|schema)s?$",
        RegexOptions.CultureInvariant);

    [TestMethod]
    public void NoTestId_IsMadeFromAValueThatDiffersPerProcess()
    {
        var findings = TestSources().SelectMany(file => Findings(Relative(file), File.ReadAllText(file.FullName))).ToList();

        Assert.IsEmpty(
            findings,
            $"{findings.Count} test id(s) differ from one process to the next, so two rows can share one at random (#865). "
          + "Give each its place in its list or a fixed id:\n" + string.Join("\n", findings));
    }

    /// <summary>A sweep that sees no sources, or recognizes nothing, passes for the wrong reason.</summary>
    [TestMethod]
    public void TheSweep_SeesTheTestSources_AndRecognizesEachCall()
    {
        var files = TestSources().Select(Relative).ToList();
        CollectionAssert.Contains(
            files,
            Path.Combine("test", "CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests", "LastDateRefusalTests.cs"));
        Assert.IsGreaterThan(200, files.Count, "the sweep sees too few sources under test/");

        string[] refused =
        [
            "var id = 65_700 + Math.Abs(name.GetHashCode(StringComparison.Ordinal) % 1000);",
            "int rowId; rowId = HashCode.Combine(a, b);",
            "var row = new Row { Id = new Random().Next() };",
            "var tableName = $\"t_{Random.Shared.Next()}\";",
            "const string x = \"\"; var schema = \"s\" + x.GetHashCode();",
        ];
        foreach (var statement in refused)
            Assert.HasCount(1, Findings("probe.cs", Wrap(statement)), statement);

        string[] allowed =
        [
            "var id = 65_700 + index;",
            "var database = $\"db_{Guid.NewGuid():N}\";",
            "var random = new Random(275);",
            "var same = left.GetHashCode() == right.GetHashCode();",
            "var valid = name.GetHashCode() % 2;",
            "var odd = name.GetHashCode() % 2 == 0;",
        ];
        foreach (var statement in allowed)
            Assert.IsEmpty(Findings("probe.cs", Wrap(statement)), statement);
    }

    private static string Wrap(string statement) => $"class C {{ void M(string name, int a, int b, object left, object right, int index) {{ {statement} }} }}";

    private static IEnumerable<string> Findings(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        foreach (var node in root.DescendantNodes())
        {
            if (!DiffersPerProcess(node)) continue;
            var target = Target(node);
            if (target is not null && IdName.IsMatch(target))
                yield return $"{file}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {target} from {node}";
        }
    }

    private static bool DiffersPerProcess(SyntaxNode node) => node switch
    {
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "GetHashCode" } } => true,
        InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "GetHashCode" } } => true,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "HashCode" }, Name.Identifier.Text: "Combine" } } => true,
        ObjectCreationExpressionSyntax { Type: IdentifierNameSyntax { Identifier.Text: "Random" }, ArgumentList.Arguments.Count: 0 } => true,
        ImplicitObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } creation
            when creation.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type: IdentifierNameSyntax { Identifier.Text: "Random" } } } } => true,
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Random" }, Name.Identifier.Text: "Shared" } => true,
        _ => false,
    };

    // The name the value ends up in: the variable it initializes, or what it is assigned to. A comparison,
    // a condition or a call argument on the way stops the walk, since the id is not made of the value there.
    private static string? Target(SyntaxNode node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case VariableDeclaratorSyntax declarator:
                    return declarator.Identifier.Text;
                case AssignmentExpressionSyntax { Left: IdentifierNameSyntax name }:
                    return name.Identifier.Text;
                case AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax member }:
                    return member.Name.Identifier.Text;
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)
                                                     || binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                case StatementSyntax:
                case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } when !IsWrapping(call):
                case LambdaExpressionSyntax:
                case MemberDeclarationSyntax:
                    return null;
            }
        }

        return null;
    }

    // Math.Abs(hash % 1000) and friends carry the value through unchanged in kind.
    private static bool IsWrapping(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Math" } };

    private static IEnumerable<FileInfo> TestSources()
    {
        var test = new DirectoryInfo(Path.Combine(RepoLayout.Root.FullName, "test"));
        return test.EnumerateFiles("*.cs", SearchOption.AllDirectories)
                   .Where(file => !Path.GetRelativePath(test.FullName, file.FullName)
                                       .Split(Path.DirectorySeparatorChar)
                                       .Any(part => part is "bin" or "obj"));
    }

    private static string Relative(FileInfo file) => Path.GetRelativePath(RepoLayout.Root.FullName, file.FullName);
}
