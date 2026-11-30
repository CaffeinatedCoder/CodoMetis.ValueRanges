using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>
/// What a consumer's compiler says (#540): <c>Overlaps</c> compiles over a range or range set of these
/// packages, with nullable warnings on, beside SchemaKit's own <c>Overlaps</c> over <c>NpgsqlRange&lt;T&gt;</c>,
/// and does not compile over any other property, in each of its three places.
/// </summary>
[TestClass]
public class OverlapsCompilerTests
{
    private const string Model = """
        #nullable enable
        using CodoMetis.EFCore.SchemaKit.PostgreSQL;
        using CodoMetis.ValueRanges;
        using NpgsqlTypes;

        public sealed class Slot
        {
            public int RoomId { get; set; }
            public string Name { get; set; } = "";
            public DateRange Period { get; set; } = DateRange.Empty;
            public DateRangeSet Days { get; set; } = DateRangeSet.Empty;
            public LocalDateRange? Stay { get; set; }
            public YearMonthRangeSet Months { get; set; } = YearMonthRangeSet.Empty;
            public NpgsqlRange<int> Raw { get; set; }
            public Int32Set Tags { get; set; } = Int32Set.Empty;
        }

        public static class Probe
        {
            public static ExclusionElements<Slot> M(PgSchema<Slot> pg) => EXPRESSION;
        }
        """;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(
        () => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                                                                             .Select(path => MetadataReference.CreateFromFile(path))]);

    private static IReadOnlyList<Diagnostic> Compile(string expression)
    {
        var compilation = CSharpCompilation.Create(
            "OverlapsProbe",
            [CSharpSyntaxTree.ParseText(Model.Replace("EXPRESSION", expression, StringComparison.Ordinal), new CSharpParseOptions(LanguageVersion.Preview))],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        return [.. compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)];
    }

    [TestMethod]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Period)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Days)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Stay)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Months)")]
    [DataRow("pg.Overlaps(s => s.Period)")]
    [DataRow("pg.Overlaps(s => s.Stay)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Period).Overlaps(s => s.Stay)")]
    [DataRow("pg.Overlaps(s => s.Days).Overlaps(s => s.Months)")]
    // SchemaKit's own overloads still win for Npgsql's type: the package adds, it does not shadow.
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Raw)")]
    [DataRow("pg.Overlaps(s => s.Raw).Overlaps(s => s.Period)")]
    public void Overlaps_Compiles_OverARangeOrRangeSet(string expression)
    {
        var diagnostics = Compile(expression);
        Assert.AreEqual(0, diagnostics.Count, $"{expression}:{Environment.NewLine}{string.Join(Environment.NewLine, diagnostics)}");
    }

    [TestMethod]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Name)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.RoomId)")]
    [DataRow("pg.Equal(s => s.RoomId).Overlaps(s => s.Tags)")]
    [DataRow("pg.Overlaps(s => s.Name)")]
    [DataRow("pg.Overlaps(s => s.Tags)")]
    [DataRow("pg.Overlaps(s => s.Period).Overlaps(s => s.Name)")]
    public void Overlaps_DoesNotCompile_OverAnyOtherProperty(string expression)
    {
        var errors = Compile(expression).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.AreNotEqual(0, errors.Count, $"{expression} compiled.");

        // The refusal is about the operand, not a reference the probe failed to load.
        Assert.IsFalse(errors.Any(e => e.Id is "CS0012" or "CS0246" or "CS0234"), string.Join(Environment.NewLine, errors));
    }
}
