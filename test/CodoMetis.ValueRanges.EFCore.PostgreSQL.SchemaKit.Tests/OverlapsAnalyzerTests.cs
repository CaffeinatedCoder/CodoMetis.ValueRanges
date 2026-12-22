using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>
/// A lambda SchemaKit cannot write as SQL is an error where a consumer compiles it (#1141), in this
/// package's <c>Overlaps</c> as in SchemaKit's own: each lambda parameter carries the marker SchemaKit's
/// analyzer looks for, and the analyzer of the pinned version, run over a consumer's code compiled against
/// the built package, reports what the translator refuses and nothing else.
/// </summary>
[TestClass]
public class OverlapsAnalyzerTests
{
    private const string Model = """
        #nullable enable
        using System;
        using CodoMetis.EFCore.SchemaKit;
        using CodoMetis.EFCore.SchemaKit.PostgreSQL;
        using CodoMetis.ValueRanges;

        public sealed class Slot
        {
            public int RoomId { get; set; }
            public DateOnly From { get; set; }
            public DateOnly To { get; set; }
            public DateRange Period { get; set; } = DateRange.Empty;
            public DateRange Blocked { get; set; } = DateRange.Empty;
            public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
            public LocalDateRange? Stay { get; set; }
        }

        public static class Probe
        {
            public static object M() => EXPRESSION;

            private static readonly PgSchema<Slot> pg = PgSchema.For<Slot>();
        }
        """;

    /// <summary>The analyzer the csproj copies from the restored SchemaKit package.</summary>
    private static readonly Lazy<ImmutableArray<DiagnosticAnalyzer>> Analyzers = new(() =>
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "analyzers", "CodoMetis.EFCore.SchemaKit.Analyzers.dll"));
        return [.. assembly.GetExportedTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(DiagnosticAnalyzer)))
                           .Select(type => (DiagnosticAnalyzer)Activator.CreateInstance(type)!)];
    });

    private static CSharpCompilation Compilation(string expression)
        => ConsumerCompilation.Of(Model.Replace("EXPRESSION", expression, StringComparison.Ordinal));

    private static async Task<IReadOnlyList<Diagnostic>> Report(string expression)
    {
        var compilation = Compilation(expression);
        var compiler    = compilation.Complaints();
        Assert.AreEqual(0, compiler.Count, $"{expression} is refused by the compiler, not by the analyzer:{Environment.NewLine}{string.Join(Environment.NewLine, compiler)}");

        return await compilation.WithAnalyzers(Analyzers.Value).GetAnalyzerDiagnosticsAsync();
    }

    /// <summary>What the translator says of the same expression where the lambda is written: null when it takes it.</summary>
    private static NotSupportedException? Refusal(string expression)
    {
        using var stream = new MemoryStream();
        Assert.IsTrue(Compilation(expression).Emit(stream).Success);
        stream.Position = 0;

        var probe = new AssemblyLoadContext("probe", isCollectible: true).LoadFromStream(stream).GetType("Probe")!;
        try
        {
            probe.GetMethod("M")!.Invoke(null, null);
            return null;
        }
        catch (TargetInvocationException error) when (error.InnerException is NotSupportedException refusal)
        {
            return refusal;
        }
    }

    [TestMethod]
    // In each of the three places, over a range and a range set: a call SchemaKit has no SQL for.
    [DataRow("pg.Overlaps(s => DateRange.CreateFinite(s.From, s.To))")]
    [DataRow("pg.Overlaps(s => s.Period.Intersect(s.Blocked))")] // the page's example
    [DataRow("pg.Overlaps(s => s.Days.Union(s.Period))")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => DateRange.CreateFinite(s.From, s.To))")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Days.Union(s.Period))")]
    [DataRow("pg.Overlaps(s => s.Period).Overlaps(s => DateRange.CreateFinite(s.From, s.To))")]
    [DataRow("pg.Overlaps(s => s.Period).Overlaps(s => s.Days.Union(s.Period))")]
    public async Task ALambdaSchemaKitRefuses_IsAnError_WhereItIsCompiled(string expression)
    {
        Assert.IsNotNull(Refusal(expression), $"SchemaKit takes {expression}: the row shows nothing.");

        var reported = await Report(expression);
        Assert.HasCount(1, reported, $"{expression}: {string.Join(Environment.NewLine, reported)}");
        Assert.AreEqual("SK2005", reported[0].Id);
        Assert.AreEqual(DiagnosticSeverity.Error, reported[0].Severity);
    }

    [TestMethod]
    [DataRow("pg.Overlaps(s => s.Period)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Days)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Period).Overlaps(s => s.Stay)")]
    [DataRow("""pg.Equal(s => s.RoomId).Overlaps(s => Sql.Raw<DateRange>("daterange({From}, {To})"))""")]
    public async Task ALambdaSchemaKitTakes_IsNotReported(string expression)
    {
        Assert.IsNull(Refusal(expression), expression);

        var reported = await Report(expression);
        Assert.AreEqual(0, reported.Count, $"{expression}: {string.Join(Environment.NewLine, reported)}");
    }

    /// <summary>
    /// Every lambda parameter this package exports, so an overload added without the marker fails here:
    /// nothing else would notice one the analyzer passes over.
    /// </summary>
    [TestMethod]
    public void EveryLambdaParameter_CarriesTheMarker()
    {
        var parameters = typeof(PgSchemaOverlaps).Assembly.GetExportedTypes()
                                                 .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                                                 .SelectMany(method => method.GetParameters())
                                                 .Where(parameter => typeof(System.Linq.Expressions.LambdaExpression).IsAssignableFrom(parameter.ParameterType))
                                                 .ToList();

        // A floor: thirteen range types and thirteen range set types, in three places.
        Assert.IsGreaterThanOrEqualTo(78, parameters.Count);

        var unmarked = parameters.Where(parameter => !IsMarked(parameter)).Select(parameter => $"{parameter.Member.DeclaringType!.Name}: {parameter}").ToList();
        Assert.AreEqual(0, unmarked.Count, $"Without [DeclarationLambda(\"PostgreSQL\")]:{Environment.NewLine}{string.Join(Environment.NewLine, unmarked)}");

        static bool IsMarked(ParameterInfo parameter)
            => parameter.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == "DeclarationLambdaAttribute"
                                                                 && attribute.ConstructorArguments is [{ Value: "PostgreSQL" }]);
    }
}
