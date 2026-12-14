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
/// This is a heuristic over syntax, one file at a time. Every source under <c>test/</c> is parsed, and each
/// of these is followed from where it is written:
/// </para>
/// <list type="bullet">
/// <item><c>GetHashCode</c>, <c>HashCode.Combine</c> and <c>ToHashCode</c>;</item>
/// <item><c>new Random()</c> without a seed, or with a seed that is itself one of these, and <c>Random.Shared</c>,
/// qualified (<c>System.Random</c>) or not;</item>
/// <item><c>RandomNumberGenerator</c>, <c>Environment.TickCount</c>, <c>TickCount64</c> and <c>ProcessId</c>,
/// <c>Process.GetCurrentProcess()</c>, <c>DateTime</c> and <c>DateTimeOffset</c>'s <c>Now</c>, <c>UtcNow</c>
/// and <c>Today</c>, and <c>Stopwatch</c> (<c>GetTimestamp</c>, <c>StartNew</c>, <c>new Stopwatch()</c>).</item>
/// </list>
/// <para>
/// The value is carried through arithmetic, casts, parentheses, <c>checked</c>, <c>??</c>, a conditional's
/// branches, a <c>switch</c> arm, string interpolation, a member or call on it (<c>rng.Next()</c>,
/// <c>DateTime.Now.Ticks</c>), and the wrappers <c>Math.*</c>, <c>int.*</c>, <c>long.*</c> and
/// <c>Convert.*</c>. When it lands in a local, a field or a property whose name is not an id, the uses of that
/// name in its method (a local) or its type (a field or property) are followed in turn, so
/// <c>static readonly Random Rng = new();</c> and <c>var n = name.GetHashCode();</c> are seen where they are
/// used. A comparison, a condition, a lambda, a <c>return</c> and an argument of any other call stop it.
/// </para>
/// <para>
/// It fails where the value lands in a name that ends in <c>Id</c>, <c>Key</c>, <c>Table</c>,
/// <c>Schema</c>, <c>Database</c>, <c>Db</c>, <c>Slot</c> or <c>ConnectionString</c> (with or without
/// <c>Name</c>, a plural <c>s</c> or digits): a local, a field, a property, an assignment, an object
/// initializer, or a named argument (<c>Insert(id: …)</c>); and where it is passed to a constructor
/// (<c>new Row(name.GetHashCode())</c>). It does not see a value that reaches an id through a helper method
/// (<c>65_700 + Hash(name)</c>), through another file, or under a name that is not in the list. A fresh
/// <c>Guid</c> is not followed: a database named <c>…_{Guid.NewGuid():N}</c> is unique, which is the point.
/// Give a row its place in its list, a fixed id, or a hash of your own that does not change between
/// processes.
/// </para>
/// </remarks>
[TestClass]
public sealed class TestRowIdConventionTests
{
    private static readonly Regex IdName = new(
        "^(?i:id|key|table|schema|database|db|slot|connectionstring)(?i:name)?s?\\d*$"
      + "|[a-z0-9_](Id|ID|Key|Table|Schema|Database|Db|DB|Slot|ConnectionString)(Name)?s?\\d*$"
      + "|_(?i:id|key|table|schema|db)s?\\d*$",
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
    public void TheSweep_SeesTheTestSources()
    {
        var files = TestSources().Select(Relative).ToList();
        CollectionAssert.Contains(
            files,
            Path.Combine("test", "CodoMetis.ValueRanges.EFCore.PostgreSQL.InfinityDisabled.IntegrationTests", "LastDateRefusalTests.cs"));
        Assert.IsGreaterThan(200, files.Count, "the sweep sees too few sources under test/");
    }

    /// <summary>Each form the remarks name, written as a test would write it, is refused once.</summary>
    [TestMethod]
    [DataRow("var id = 65_700 + Math.Abs(name.GetHashCode(StringComparison.Ordinal) % 1000);")]
    [DataRow("int rowId; rowId = HashCode.Combine(a, b);")]
    [DataRow("var h = new HashCode(); h.Add(a); var key = h.ToHashCode();")]
    [DataRow("var row = new Row { Id = new Random().Next() };")]
    [DataRow("var tableName = $\"t_{Random.Shared.Next()}\";")]
    [DataRow("const string x = \"\"; var schema = \"s\" + x.GetHashCode();")]
    [DataRow("var id = new System.Random().Next();")]
    [DataRow("var id = System.Random.Shared.Next();")]
    [DataRow("var rng = new Random(); var id = rng.Next(1000);")]
    [DataRow("Random random = new(); var id = random.Next();")]
    [DataRow("var id = new Random(Environment.TickCount).Next();")]
    [DataRow("var n = name.GetHashCode(); var id = 100 + n;")]
    [DataRow("var id = int.Abs(name.GetHashCode() % 1000);")]
    [DataRow("var id = Convert.ToInt32(name.GetHashCode());")]
    [DataRow("var id = (int)(name.GetHashCode() & 0xFFFF);")]
    [DataRow("var id = a > 0 ? name.GetHashCode() : 1;")]
    [DataRow("var row = new Row(name.GetHashCode());")]
    [DataRow("Insert(id: name.GetHashCode());")]
    [DataRow("var id1 = name.GetHashCode();")]
    [DataRow("var db = $\"db_{name.GetHashCode()}\";")]
    [DataRow("var connectionString = $\"Database=db_{name.GetHashCode()}\";")]
    [DataRow("var id = Environment.TickCount;")]
    [DataRow("var id = Environment.TickCount64 % 1000;")]
    [DataRow("var id = Environment.ProcessId;")]
    [DataRow("var id = System.Diagnostics.Process.GetCurrentProcess().Id;")]
    [DataRow("var id = DateTime.Now.Ticks;")]
    [DataRow("var id = (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 1000);")]
    [DataRow("var id = Stopwatch.GetTimestamp();")]
    [DataRow("var id = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1000);")]
    public void TheSweep_RefusesAStatement(string statement) =>
        Assert.HasCount(1, Findings("probe.cs", WrapStatement(statement)), statement);

    /// <summary>Fields and properties are followed through the type that declares them.</summary>
    [TestMethod]
    [DataRow("static readonly Random Rng = new(); void N() { var id = Rng.Next(); }")]
    [DataRow("static readonly System.Random Rng = new System.Random(); int N() { return Insert(rowId: Rng.Next()); }")]
    [DataRow("static Random Rng { get; } = new(); void N() { var key = Rng.Next(); }")]
    [DataRow("static readonly int Salt = Environment.TickCount; void N() { var id = 100 + Salt; }")]
    public void TheSweep_RefusesAMember(string members) =>
        Assert.HasCount(1, Findings("probe.cs", $"class C {{ int Insert(int rowId) => rowId; {members} }}"), members);

    [TestMethod]
    [DataRow("var id = 65_700 + index;")]
    [DataRow("var database = $\"db_{Guid.NewGuid():N}\";")]
    [DataRow("var random = new Random(275); var id = random.Next();")]
    [DataRow("var same = left.GetHashCode() == right.GetHashCode();")]
    [DataRow("var valid = name.GetHashCode() % 2;")]
    [DataRow("var odd = name.GetHashCode() % 2 == 0;")]
    [DataRow("var isKey = name.GetHashCode() > 0;")]
    [DataRow("var n = name.GetHashCode(); Assert.AreNotEqual(0, n);")]
    [DataRow("Assert.AreEqual(left.GetHashCode(), right.GetHashCode());")]
    [DataRow("var clock = Stopwatch.StartNew(); Assert.IsLessThan(5, clock.Elapsed.TotalSeconds);")]
    [DataRow("var id = a > 0 ? 1 : (name.GetHashCode() > 0 ? 2 : 3);")]
    [DataRow("Func<string, bool> f = t => t.GetHashCode() % 2 == 0; var id = 3;")]
    public void TheSweep_AllowsAStatement(string statement) =>
        Assert.IsEmpty(Findings("probe.cs", WrapStatement(statement)), statement);

    private static string WrapStatement(string statement) =>
        $"class C {{ void Insert(int id) {{ }} void M(string name, int a, int b, object left, object right, int index) {{ {statement} }} }}";

    private static IEnumerable<string> Findings(string file, string text)
    {
        var root     = CSharpSyntaxTree.ParseText(text).GetRoot();
        var work     = new Queue<(SyntaxNode Node, string Source)>(root.DescendantNodes().Where(DiffersPerProcess).Select(n => (n, n.ToString())));
        var followed = new HashSet<(SyntaxNode Scope, string Name)>();
        var findings = new SortedDictionary<int, string>();

        while (work.TryDequeue(out var item))
        {
            switch (Follow(item.Node))
            {
                case (SyntaxNode at, string target, null):
                    var line = at.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    findings.TryAdd(at.SpanStart, $"{file}:{line}: {target} from {item.Source}");
                    break;
                case (null, string name, SyntaxNode scope) when followed.Add((scope, name)):
                    foreach (var use in scope.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.Text == name))
                        work.Enqueue((use, $"{item.Source} through {name}"));
                    break;
            }
        }

        return findings.Values;
    }

    private static readonly HashSet<string> ClockMembers = ["Now", "UtcNow", "Today"];

    private static bool DiffersPerProcess(SyntaxNode node) => node switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.Text: "GetHashCode" or "ToHashCode" } => true,
        IdentifierNameSyntax { Identifier.Text: "GetHashCode", Parent: InvocationExpressionSyntax } => true,
        MemberAccessExpressionSyntax m when Last(m.Expression) is { } owner && Is(owner, m.Name.Identifier.Text) => true,
        ObjectCreationExpressionSyntax { Type: var type, ArgumentList: null or { Arguments.Count: 0 } } => Last(type) is "Random" or "Stopwatch",
        ImplicitObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } creation => DeclaredType(creation) is "Random" or "Stopwatch",
        _ => false,
    };

    private static bool Is(string owner, string member) => owner switch
    {
        "HashCode"                     => member == "Combine",
        "Random"                       => member == "Shared",
        "RandomNumberGenerator"        => true,
        "Environment"                  => member is "TickCount" or "TickCount64" or "ProcessId",
        "Process"                      => member == "GetCurrentProcess",
        "DateTime" or "DateTimeOffset" => ClockMembers.Contains(member),
        "Stopwatch"                    => member is "GetTimestamp" or "StartNew",
        _                              => false,
    };

    // The type a target-typed new() makes: the declared type of the local, field or property it initializes.
    private static string? DeclaredType(ImplicitObjectCreationExpressionSyntax creation) => creation.Parent switch
    {
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } } => Last(declaration.Type),
        EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => Last(property.Type),
        _ => null,
    };

    private static string? Last(SyntaxNode node) => node switch
    {
        IdentifierNameSyntax name          => name.Identifier.Text,
        GenericNameSyntax name             => name.Identifier.Text,
        QualifiedNameSyntax name           => name.Right.Identifier.Text,
        AliasQualifiedNameSyntax name      => name.Name.Identifier.Text,
        MemberAccessExpressionSyntax name  => name.Name.Identifier.Text,
        PredefinedTypeSyntax type          => type.Keyword.Text,
        _                                  => null,
    };

    private static readonly HashSet<SyntaxKind> Carrying =
    [
        SyntaxKind.AddExpression, SyntaxKind.SubtractExpression, SyntaxKind.MultiplyExpression, SyntaxKind.DivideExpression,
        SyntaxKind.ModuloExpression, SyntaxKind.BitwiseAndExpression, SyntaxKind.BitwiseOrExpression, SyntaxKind.ExclusiveOrExpression,
        SyntaxKind.LeftShiftExpression, SyntaxKind.RightShiftExpression, SyntaxKind.UnsignedRightShiftExpression, SyntaxKind.CoalesceExpression,
    ];

    // Where the value goes: (the node, the id it lands in, null) for a finding; (null, a name, its scope) for a
    // local, field or property whose uses are followed next; (null, null, null) where it stops.
    private static (SyntaxNode? At, string? Target, SyntaxNode? Scope) Follow(SyntaxNode node)
    {
        for (var current = node; current.Parent is { } parent; current = parent)
        {
            switch (parent)
            {
                case ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax
                  or InterpolationSyntax or InterpolatedStringExpressionSyntax or ConditionalAccessExpressionSyntax:
                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression or (int)SyntaxKind.UnaryPlusExpression or (int)SyntaxKind.BitwiseNotExpression }:
                case BinaryExpressionSyntax binary when Carrying.Contains(binary.Kind()):
                case ConditionalExpressionSyntax conditional when conditional.Condition != current:
                case SwitchExpressionArmSyntax arm when arm.Expression == current:
                case SwitchExpressionSyntax switchExpression when switchExpression.GoverningExpression != current:
                case MemberAccessExpressionSyntax access when access.Expression == current:
                case InvocationExpressionSyntax invocation when invocation.Expression == current:
                case InvocationExpressionSyntax wrapper when wrapper.ArgumentList == current && IsWrapper(wrapper):
                case ObjectCreationExpressionSyntax { Type: var type } when Last(type) is "Random":
                case ArgumentListSyntax:
                    continue;
                case ArgumentSyntax { NameColon: { } nameColon } when IdName.IsMatch(nameColon.Name.Identifier.Text):
                    return (parent, nameColon.Name.Identifier.Text, null);
                case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } when IsWrapper(call):
                case ArgumentSyntax { Parent.Parent: ObjectCreationExpressionSyntax { Type: var seeded } } when Last(seeded) is "Random":
                    continue;
                case ArgumentSyntax { Parent.Parent: ObjectCreationExpressionSyntax { Type: var created } } when Last(created) is not "Random":
                    return (parent, $"an argument of new {created}", null);
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
                    return Landed(declarator, declarator.Identifier.Text,
                                  declarator.Parent?.Parent is BaseFieldDeclarationSyntax ? declarator.FirstAncestorOrSelf<TypeDeclarationSyntax>() : Method(declarator));
                case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property }:
                    return Landed(property, property.Identifier.Text, property.FirstAncestorOrSelf<TypeDeclarationSyntax>());
                case AssignmentExpressionSyntax assignment when assignment.Right == current:
                    var name = assignment.Left switch
                    {
                        IdentifierNameSyntax identifier   => identifier.Identifier.Text,
                        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
                        _                                 => null,
                    };
                    if (name is null) return (null, null, null);
                    if (assignment.Parent is InitializerExpressionSyntax) return IdName.IsMatch(name) ? (assignment, name, null) : (null, null, null);
                    return Landed(assignment, name, Method(assignment));
                default:
                    return (null, null, null);
            }
        }

        return (null, null, null);
    }

    private static (SyntaxNode?, string?, SyntaxNode?) Landed(SyntaxNode at, string name, SyntaxNode? scope) =>
        IdName.IsMatch(name) ? (at, name, null) : (null, name, scope ?? at.SyntaxTree.GetRoot());

    private static SyntaxNode? Method(SyntaxNode node) =>
        node.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax
                                                or PropertyDeclarationSyntax or GlobalStatementSyntax)
     ?? node.FirstAncestorOrSelf<TypeDeclarationSyntax>();

    // Math.Abs(hash % 1000), int.Abs(…), Convert.ToInt32(…) carry the value through unchanged in kind.
    private static bool IsWrapper(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Expression: var owner }
     && Last(owner) is "Math" or "int" or "long" or "uint" or "ulong" or "Int32" or "Int64" or "Convert";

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
