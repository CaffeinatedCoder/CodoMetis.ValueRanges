using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodoMetis.ValueRanges.Conventions.Tests;

/// <summary>
/// The SQL guards fail closed (#871): where a guard sorts a store type, a value source, a statement or a mapping into
/// kinds, the arm for what it does not recognize tests the value or refuses the query. It never leaves the value alone
/// without a written reason.
/// </summary>
/// <remarks>
/// <para>
/// Every silent defect the sweep of 2026-12-14 found in the guards of the EF Core packages had one shape: a guard
/// decided by a stand-in, a node type (#849), the value's CLR type (#850, #867, #873), a store type's name (the
/// <c>Kind.Other</c> arm of a first form of the #850 fix) or the columns the model maps (#854), and where the stand-in
/// did not match, the value passed untested. The range engines have the same rule already (a shape dispatch's
/// <c>_</c> arm throws, <see cref="EngineDispatchConventionTests"/>), and the translators throw <c>MissingArm</c>.
/// </para>
/// <para>
/// <b>What a guard is</b> is discovered, not listed: the steps the SQL processor runs (every type a
/// <c>…ParameterBasedSqlProcessor</c> subclass calls), every <c>SaveChanges</c> interceptor, and every type of the
/// EF Core packages those call by name, transitively. A guard written tomorrow runs from one of the two, so it is
/// found.
/// </para>
/// <para>
/// <b>What a kind dispatch is</b>: a <c>switch</c> whose arms test a type (a SQL node, a table source, a CLR value),
/// a string constant (a store type or a function name) or a member of an enum named <c>…Kind</c>; and an early
/// <c>if (x is not …) return input;</c> or <c>x is … ? … : x</c>, which is the same decision with one arm. Its
/// <b>passing arm</b> is the discard or <c>default</c> arm, an arm for a kind named <c>Other</c> or <c>Unknown</c>, the
/// default a <c>switch</c> statement without one falls through to, and the one-armed form's other branch, unless it
/// throws, or only descends with <c>base.Visit…</c>.
/// </para>
/// <para>
/// Syntax cannot tell an arm that leaves a value alone from one that answers the testing side (<c>_ =&gt; false</c> for
/// "not stored"), so every passing arm is listed in <c>test/oracles/guard-dispatch-waivers.json</c> with a verdict and a
/// reason: <c>fails-closed</c> (the arm's answer leads to a test or a refusal), <c>descends</c> (it walks into every
/// child the node shows), <c>complete</c> (the kinds above it are all there are, and the reason says why),
/// <c>decided</c> (an exception the owner decided or the docs state), or <c>hole</c> (to be changed, with its issue).
/// </para>
/// </remarks>
[TestClass]
public sealed class GuardDispatchConventionTests
{
    private static readonly string[] Verdicts = ["fails-closed", "descends", "complete", "decided", "hole"];

    [TestMethod]
    public void EveryPassingArm_OfAGuardsKindDispatch_IsWaivedWithAReason()
    {
        var waivers = Waivers();
        var unwaived = Guards.PassingArms()
                             .Where(arm => !waivers.Any(waiver => waiver.Covers(arm)))
                             .Select(arm => $"{arm.File}:{arm.Line} {arm.Member} — `{arm.Text}`")
                             .ToList();

        Assert.AreEqual(0, unwaived.Count,
                        "A guard's kind dispatch has an arm that does not throw for what it does not recognize. Test the value or "
                      + "refuse the query with a message naming what was not recognized; where leaving it is right, list the arm "
                      + "in test/oracles/guard-dispatch-waivers.json with its verdict and reason (#871):"
                      + Environment.NewLine + string.Join(Environment.NewLine, unwaived));
    }

    [TestMethod]
    public void EveryWaiver_NamesAnArmThatExists_WithAVerdictAndAReason()
    {
        var arms = Guards.PassingArms();
        var problems = new List<string>();
        foreach (var waiver in Waivers())
        {
            if (!arms.Any(waiver.Covers)) problems.Add($"{waiver.File} {waiver.Member} `{waiver.Arm}`: no such passing arm, remove the waiver");
            if (!Verdicts.Contains(waiver.Verdict)) problems.Add($"{waiver.File} {waiver.Member} `{waiver.Arm}`: verdict '{waiver.Verdict}' is not one of {string.Join(", ", Verdicts)}");
            if (string.IsNullOrWhiteSpace(waiver.Reason)) problems.Add($"{waiver.File} {waiver.Member} `{waiver.Arm}`: no reason");
            if (waiver.Verdict == "hole" && waiver.Issue is null) problems.Add($"{waiver.File} {waiver.Member} `{waiver.Arm}`: a hole names its issue");
        }

        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    /// <summary>A rule that finds no guard passes for the wrong reason: if the processor or the interceptor moves, this says so.</summary>
    [TestMethod]
    public void TheGuardsAreFound_FromTheProcessorAndTheInterceptor()
    {
        var guards = Guards.Types();
        Assert.IsGreaterThanOrEqualTo(8, guards.Count, "Expected at least the processor's steps and the SaveChanges interceptor: " + string.Join(", ", guards));
        Assert.IsGreaterThanOrEqualTo(20, Guards.KindDispatches(), "Expected at least twenty kind dispatches in the guards.");
    }

    private static List<Waiver> Waivers()
    {
        var file = new FileInfo(Path.Combine(RepoLayout.Root.FullName, "test", "oracles", "guard-dispatch-waivers.json"));
        using var stream = file.OpenRead();
        return JsonSerializer.Deserialize<List<Waiver>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private sealed record Waiver(string File, string Member, string Arm, string Verdict, string Reason, int? Issue)
    {
        public bool Covers(PassingArm arm) => arm.File == File && arm.Member == Member && arm.Text == Arm;
    }

    internal sealed record PassingArm(string File, int Line, string Member, string Text);

    /// <summary>Finds the guards and their passing arms by parsing the EF Core packages' sources.</summary>
    internal static class Guards
    {
        private static readonly Lazy<Parsed> s_parsed = new(Parse);

        public static IReadOnlyList<string> Types() => [.. s_parsed.Value.Guards.Order(StringComparer.Ordinal)];

        public static int KindDispatches() => s_parsed.Value.Dispatches;

        public static IReadOnlyList<PassingArm> PassingArms() => s_parsed.Value.Arms;

        private sealed record Parsed(HashSet<string> Guards, int Dispatches, List<PassingArm> Arms);

        private static Parsed Parse()
        {
            var types = new Dictionary<string, List<(string File, TypeDeclarationSyntax Type)>>(StringComparer.Ordinal);
            foreach (var file in Sources())
            {
                var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file.FullName), new CSharpParseOptions(LanguageVersion.Preview)).GetRoot();
                foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>().Where(type => type.Parent is not TypeDeclarationSyntax))
                {
                    if (!types.TryGetValue(type.Identifier.Text, out var list)) types[type.Identifier.Text] = list = [];
                    list.Add((Path.GetRelativePath(RepoLayout.Root.FullName, file.FullName).Replace('\\', '/'), type));
                }
            }

            s_declared = types.Keys.ToHashSet(StringComparer.Ordinal);

            // Roots: what the SQL processor runs, and what SaveChanges runs.
            var guards = types.Where(pair => pair.Value.Any(entry => entry.Type.DescendantNodesAndSelf().OfType<TypeDeclarationSyntax>()
                                                                         .Any(nested => BaseNames(nested).Any(IsRoot))))
                              .Select(pair => pair.Key)
                              .ToHashSet(StringComparer.Ordinal);
            var roots = guards.ToList();

            // Everything they call by a type's name, transitively; the root types themselves only from their processor
            // or interceptor, so a factory's registration code does not pull in the service collection's users.
            var queue = new Queue<SyntaxNode>(roots.SelectMany(name => types[name])
                                                   .SelectMany(entry => entry.Type.DescendantNodesAndSelf().OfType<TypeDeclarationSyntax>())
                                                   .Where(nested => BaseNames(nested).Any(IsRoot)));
            while (queue.TryDequeue(out var node))
            {
                foreach (var name in node.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                                         .Select(access => access.Expression is IdentifierNameSyntax { Identifier.Text: var text } ? text
                                                         : access.Expression is GenericNameSyntax { Identifier.Text: var generic } ? generic : null)
                                         .OfType<string>()
                                         .Concat(node.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Select(creation => creation.Type.ToString())))
                {
                    if (types.TryGetValue(name, out var declared) && guards.Add(name))
                        foreach (var entry in declared) queue.Enqueue(entry.Type);
                }
            }

            var dispatches = 0;
            var arms = new List<PassingArm>();
            foreach (var (file, type) in guards.SelectMany(name => types[name]))
            {
                foreach (var node in type.DescendantNodes())
                {
                    switch (node)
                    {
                        case SwitchExpressionSyntax expression when expression.Arms.Any(arm => IsKind(arm.Pattern)):
                            dispatches++;
                            var narrowedByLookup = expression.Arms.Any(arm => arm.WhenClause is { } when && Looks(when)) || expression.Arms.Any(arm => ByName(arm.Pattern));
                            // A throwing arm fails closed whatever narrowed the others, as a throwing section of a switch statement does.
                            foreach (var arm in expression.Arms.Where(arm => Passing(arm.Pattern) && arm.Expression is not ThrowExpressionSyntax
                                                                          && !(IsBaseVisit(arm.Expression) && !narrowedByLookup)))
                                arms.Add(Arm(file, arm, $"{arm.Pattern}{(arm.WhenClause is null ? "" : " " + arm.WhenClause)} => {arm.Expression}"));
                            break;

                        case SwitchStatementSyntax statement when statement.Sections.SelectMany(section => section.Labels).Any(IsKind):
                            dispatches++;
                            var hasDefault = false;
                            var narrowed   = statement.Sections.SelectMany(section => section.Labels).OfType<CasePatternSwitchLabelSyntax>().Any(label => label.WhenClause is { } when && Looks(when))
                                          || statement.Sections.SelectMany(section => section.Labels).Any(ByName);
                            foreach (var section in statement.Sections)
                            {
                                var passing = section.Labels.Where(label => label is DefaultSwitchLabelSyntax
                                                                         || label is CasePatternSwitchLabelSyntax { WhenClause: null } pattern && Passing(pattern.Pattern)
                                                                         || label is CaseSwitchLabelSyntax constant && IsOtherKind(constant.Value)).ToList();
                                hasDefault |= section.Labels.Any(label => label is DefaultSwitchLabelSyntax
                                                                        || label is CasePatternSwitchLabelSyntax { WhenClause: null, Pattern: DiscardPatternSyntax or VarPatternSyntax });
                                if (passing.Count == 0 || Throws(section.Statements) || !narrowed && section.Statements.All(Descends)) continue;
                                arms.Add(Arm(file, section, string.Join(" ", passing.Select(label => label.ToString().Trim())) + " " + string.Join(" ", section.Statements.Select(Text))));
                            }

                            if (!hasDefault)
                                arms.Add(Arm(file, statement, $"no default: switch ({statement.Expression})"));
                            break;

                        // if (x is not Kind) return input; if (x is Kind || !Registry.TryGet…(…)) return input;
                        case IfStatementSyntax { Statement: var body } conditional
                            when (IsKindTest(conditional.Condition) || Looks(conditional.Condition)) && Returned(body) is { } returned && IsInput(conditional, returned):
                            dispatches++;
                            arms.Add(Arm(file, conditional, $"if ({conditional.Condition}) return {returned};"));
                            break;

                        // if (Registry.TryGet…(…)) { … } else if (…) { … } with no else: what no lookup knows falls through.
                        case IfStatementSyntax chain when chain.Parent is not ElseClauseSyntax && Links(chain).Any(link => Looks(link.Condition))
                                                       && Links(chain).Last().Else is null && !Links(chain).Any(link => Returned(link.Statement) is not null):
                            dispatches++;
                            arms.Add(Arm(file, chain, $"no else: if ({chain.Condition})"));
                            break;

                        // node is { Name: "to_jsonb" } ? … : base.Visit…(node): a dispatch by a name, whose miss only descends (#880).
                        case ConditionalExpressionSyntax byName
                            when ByName(byName.Condition) && byName.WhenFalse is var otherwise && IsBaseVisit(otherwise):
                            dispatches++;
                            arms.Add(Arm(file, byName, $"{byName.Condition} ? … : {byName.WhenFalse}"));
                            break;

                        // x is Kind ? … : input
                        case ConditionalExpressionSyntax ternary
                            when (IsKindTest(ternary.Condition) || Looks(ternary.Condition)) && IsInput(ternary, ternary.WhenFalse):
                            dispatches++;
                            arms.Add(Arm(file, ternary, $"{ternary.Condition} ? … : {ternary.WhenFalse}"));
                            break;
                    }
                }
            }

            return new Parsed(guards, dispatches, arms);
        }

        private static IEnumerable<FileInfo> Sources()
            => new DirectoryInfo(Path.Combine(RepoLayout.Root.FullName, "src"))
               .EnumerateDirectories("CodoMetis.ValueRanges.EFCore.PostgreSQL*")
               .SelectMany(project => project.EnumerateFiles("*.cs", SearchOption.AllDirectories)
                                             .Where(file => Path.GetRelativePath(project.FullName, file.FullName).Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj")))
               .OrderBy(file => file.FullName, StringComparer.Ordinal);

        private static bool IsRoot(string baseName)
            => baseName.EndsWith("ParameterBasedSqlProcessor", StringComparison.Ordinal) || baseName.EndsWith("SaveChangesInterceptor", StringComparison.Ordinal);

        private static IEnumerable<string> BaseNames(TypeDeclarationSyntax type)
            => type.BaseList?.Types.Select(baseType => baseType.Type switch
               {
                   GenericNameSyntax generic => generic.Identifier.Text,
                   QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                   var other => other.ToString()
               }) ?? [];

        /// <summary>A pattern that sorts by kind: a type, a string constant, or a member of a <c>…Kind</c> enum.</summary>
        private static bool IsKind(SyntaxNode pattern)
            => pattern.DescendantNodesAndSelf().Any(node => node switch
               {
                   TypePatternSyntax or DeclarationPatternSyntax => true,
                   RecursivePatternSyntax { Type: not null }     => true,
                   ConstantPatternSyntax { Expression: var constant } => IsStringOrKind(constant),
                   CaseSwitchLabelSyntax { Value: var constant }      => IsStringOrKind(constant),
                   _                                                  => false
               });

        /// <remarks>
        /// A bare name in a pattern, <c>is SqlParameterExpression or SqlConstantExpression</c> or <c>Name: CanonicalUnion</c>,
        /// parses as a constant pattern: it is a type or a named constant, and either one sorts by kind.
        /// </remarks>
        private static bool IsStringOrKind(ExpressionSyntax constant)
            => constant is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
            || constant is IdentifierNameSyntax or GenericNameSyntax or QualifiedNameSyntax
            || constant is MemberAccessExpressionSyntax { Expression: var owner } && owner.ToString().EndsWith("Kind", StringComparison.Ordinal);

        /// <summary>
        /// A test by a literal name, a function's (<c>{ Name: "to_jsonb" }</c>) or a store type's. A dispatch by name is
        /// one by a stand-in: what it does not name can still be what it looks for under another node, so a default that
        /// only descends does not settle it, as a JSON-to-JSON copy without <c>to_jsonb</c> showed (#880).
        /// </summary>
        private static bool ByName(SyntaxNode test)
            => test.DescendantNodesAndSelf().OfType<ConstantPatternSyntax>()
                   .Any(constant => constant.Expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            || test is CaseSwitchLabelSyntax { Value: LiteralExpressionSyntax label } && label.IsKind(SyntaxKind.StringLiteralExpression);

        /// <summary>
        /// The discard, a bare <c>var</c>, the arm of a kind named Other or Unknown, or a type every node of a guard's
        /// dispatch is, <c>case Expression other:</c>, which is a default by another name (the review of PR #874).
        /// </summary>
        private static bool Passing(PatternSyntax pattern)
            => pattern is DiscardPatternSyntax or VarPatternSyntax
            || pattern is ConstantPatternSyntax { Expression: var constant } && IsOtherKind(constant)
            || pattern is DeclarationPatternSyntax { Type: var declared } && IsEveryNode(declared)
            || pattern is TypePatternSyntax { Type: var typed } && IsEveryNode(typed)
            || pattern is ConstantPatternSyntax { Expression: IdentifierNameSyntax named } && IsEveryNode(named);

        /// <summary>The base types a guard dispatches over, which match every node it can be handed.</summary>
        private static bool IsEveryNode(TypeSyntax type)
            => type.ToString() is "object" or "Expression" or "SqlExpression" or "TableExpressionBase" or "SyntaxNode";

        private static bool IsOtherKind(ExpressionSyntax constant)
            => constant is MemberAccessExpressionSyntax { Name.Identifier.Text: "Other" or "Unknown" or "Unrecognized" };

        /// <summary>
        /// A section that leaves only by throwing: it holds a <c>throw</c> and no <c>return</c>, <c>break</c>,
        /// <c>continue</c>, <c>goto</c> or <c>yield</c> outside a lambda or local function. A <c>throw</c> behind
        /// <c>if (…) return operand;</c> does not make the section fail closed (the review of PR #874).
        /// </summary>
        private static bool Throws(SyntaxList<StatementSyntax> statements)
            => statements.Any(statement => statement.DescendantNodesAndSelf().OfType<ThrowStatementSyntax>().Any())
            && !statements.Any(statement => statement
                   .DescendantNodesAndSelf(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                   .Any(node => node is ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or GotoStatementSyntax or YieldStatementSyntax));

        private static bool Descends(StatementSyntax statement)
            => statement is ReturnStatementSyntax { Expression: { } returned } && IsBaseVisit(returned);

        private static bool IsBaseVisit(ExpressionSyntax expression)
            => expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.Text: var name } }
            && name.StartsWith("Visit", StringComparison.Ordinal);

        /// <summary><c>x is Kind</c> or <c>x is not Kind</c>, possibly among other conditions.</summary>
        private static bool IsKindTest(ExpressionSyntax condition)
            => condition.DescendantNodesAndSelf().OfType<IsPatternExpressionSyntax>().Any(test => IsKind(test.Pattern))
            || condition.DescendantNodesAndSelf().OfType<BinaryExpressionSyntax>().Any(test => test.IsKind(SyntaxKind.IsExpression));

        /// <summary>
        /// A lookup that sorts by what a registry knows, <c>RangeTypeRegistry.TryGetByClrType(value.Type, …)</c>: a kind
        /// dispatch over the registry's entries, whose miss is the passing arm (#850, #867, #873).
        /// </summary>
        private static bool Looks(SyntaxNode condition)
            => condition.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                        .Any(call => call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: var owner }, Name.Identifier.Text: var name }
                                  && name.StartsWith("TryGet", StringComparison.Ordinal) && s_declared.Contains(owner));

        /// <summary>The types the EF Core packages declare: a lookup is a static <c>TryGet…</c> on one of them, not a dictionary's.</summary>
        private static HashSet<string> s_declared = [];

        private static IEnumerable<IfStatementSyntax> Links(IfStatementSyntax chain)
        {
            for (var link = chain; link is not null; link = link.Else?.Statement as IfStatementSyntax) yield return link;
        }

        private static ExpressionSyntax? Returned(StatementSyntax body)
            => body switch
            {
                ReturnStatementSyntax { Expression: { } value }                          => value,
                BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } value }] } => value,
                _                                                                         => null
            };

        /// <summary>Whether <paramref name="returned"/> is a parameter of the enclosing method or lambda, handed back as it came.</summary>
        private static bool IsInput(SyntaxNode at, ExpressionSyntax returned)
        {
            if (returned is not IdentifierNameSyntax { Identifier.Text: var name }) return false;
            var parameters = at.Ancestors().SelectMany(ancestor => ancestor switch
            {
                BaseMethodDeclarationSyntax method           => method.ParameterList.Parameters.Select(parameter => parameter.Identifier.Text),
                LocalFunctionStatementSyntax local           => local.ParameterList.Parameters.Select(parameter => parameter.Identifier.Text),
                ParenthesizedLambdaExpressionSyntax lambda   => lambda.ParameterList.Parameters.Select(parameter => parameter.Identifier.Text),
                SimpleLambdaExpressionSyntax lambda          => [lambda.Parameter.Identifier.Text],
                _                                            => []
            });
            return parameters.Contains(name, StringComparer.Ordinal);
        }

        private static PassingArm Arm(string file, SyntaxNode node, string text)
            => new(file, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, Member(node), Normalize(text));

        /// <summary>The enclosing types and member, <c>FiniteFloatSql.ColumnDecider.Stored</c>.</summary>
        private static string Member(SyntaxNode node)
        {
            var member = node.Ancestors().FirstOrDefault(ancestor => ancestor is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or LocalFunctionStatementSyntax) switch
            {
                MethodDeclarationSyntax method          => method.Identifier.Text,
                LocalFunctionStatementSyntax local      => local.Identifier.Text,
                PropertyDeclarationSyntax property      => property.Identifier.Text,
                ConstructorDeclarationSyntax            => ".ctor",
                _                                       => "?"
            };
            var owners = node.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(type => type.Identifier.Text);
            return string.Join(".", owners.Append(member));
        }

        private static string Text(StatementSyntax statement) => statement.ToString();

        private static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").Trim();
    }
}
