using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>docs/efcore.md#map-a-custom-range-type-for-migrations</c>: with <c>MapRange</c> beside
/// <c>UseValueRanges()</c>, a model with a custom range column and its own migration snapshot differ in
/// nothing, so <c>migrations add</c> works a second time. Without it the snapshot fails as the target of
/// a diff, and for a range set column of a custom type it fails with the call too (#561).
/// </summary>
/// <remarks>
/// <para>
/// A snapshot records a property under its provider type: a <c>TimeRange</c> column is
/// <c>Property&lt;NpgsqlRange&lt;TimeOnly&gt;&gt;("Value").HasColumnType("timerange")</c>. When EF Core
/// builds the snapshot's model it asks the context for a mapping of that pair. This package maps
/// <c>TimeRange</c> and Npgsql knows no <c>timerange</c>, so the column has none, and EF Core's differ
/// throws once it reads it: as the target of a diff, which is the Down of every <c>migrations add</c>
/// whose Up has an operation. <c>MapRange</c> gives Npgsql the pair for a range. It gives it none for the
/// multirange: Npgsql's provider builds no multirange mapping over a range it was handed that way.
/// </para>
/// <para>
/// The snapshot is the one <c>dotnet ef migrations add</c> writes (the scaffolder of
/// <see cref="DesignTimeServicesBuilder"/>), compiled and initialized as the tools do it, and the differ
/// is EF Core's own. No database is involved.
/// </para>
/// </remarks>
[TestClass]
public sealed class CustomRangeSnapshotTests
{
    private static readonly Type[] CustomRanges = [typeof(TimeRange), typeof(Float64Range), typeof(Float32Range)];

    private static readonly Type[] CustomRangeSets =
        [typeof(RangeSet<TimeRange, TimeOnly>), typeof(RangeSet<Float64Range, double>), typeof(RangeSet<Float32Range, float>)];

    public static IEnumerable<object[]> RangeColumns => CustomRanges.Select(type => new object[] { type });

    public static IEnumerable<object[]> RangeSetColumns => CustomRangeSets.Select(type => new object[] { type });

    public static IEnumerable<object[]> Columns => RangeColumns.Concat(RangeSetColumns);

    [TestMethod]
    [DynamicData(nameof(RangeColumns))]
    public void WithMapRange_AModelAndItsOwnSnapshot_DifferInNothing(Type column)
    {
        using var mapped = Context(typeof(Mapped<>), column);
        var (stored, code) = Snapshot(mapped);
        var current = mapped.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = mapped.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, $"Up, snapshot to model:\n{code}");
        Assert.AreEqual(0, differ.GetDifferences(current, stored).Count, $"Down, model to snapshot:\n{code}");
    }

    /// <summary>
    /// The call changes nothing else: the model's own property keeps this package's mapping, and the
    /// first migration is statement for statement the one of the context without it.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Columns))]
    public void WithMapRange_TheModelsOwnColumn_KeepsThisPackagesMapping_AndTheSameMigration(Type column)
    {
        using var mapped = Context(typeof(Mapped<>), column);
        using var plain  = Context(typeof(Plain<>), column);

        var mapping = mapped.GetService<IDesignTimeModel>().Model.GetEntityTypes().Single().FindProperty("Value")!.GetRelationalTypeMapping();
        StringAssert.StartsWith(mapping.GetType().Namespace, "CodoMetis.ValueRanges", $"{column.Name} is mapped by {mapping.GetType()}");

        Assert.AreEqual(MigrationSql(plain), MigrationSql(mapped));
    }

    /// <summary>
    /// The defect the documented step is for (#561). When this fails because nothing is thrown, the
    /// package maps the snapshot's property itself: delete this test, and take the step out of
    /// <c>docs/efcore.md#map-a-custom-range-type-for-migrations</c> and its claims.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Columns))]
    public void WithoutMapRange_TheSnapshotOfACustomRangeColumn_FailsAsTheTargetOfADiff(Type column)
    {
        using var plain = Context(typeof(Plain<>), column);
        var (stored, code) = Snapshot(plain);
        var current = plain.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = plain.GetService<IMigrationsModelDiffer>();

        // As the source of a diff the snapshot is read without its mapping, so a first look finds nothing wrong.
        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, code);

        var thrown = Assert.ThrowsExactly<NullReferenceException>(() => differ.GetDifferences(current, stored), code);
        Assert.AreEqual("Microsoft.EntityFrameworkCore.Relational", thrown.TargetSite?.DeclaringType?.Assembly.GetName().Name, thrown.ToString());
    }

    /// <summary>
    /// The call does not reach a range set column: its snapshot property is <c>NpgsqlRange&lt;T&gt;[]</c>
    /// with the multirange's name, and Npgsql maps no multirange over a range it knows through
    /// <c>MapRange</c>. So this column has no way round #561, and the page says so. It goes with the test
    /// above when the defect does.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(RangeSetColumns))]
    public void WithMapRange_TheSnapshotOfACustomRangeSetColumn_StillFailsAsTheTargetOfADiff(Type column)
    {
        using var mapped = Context(typeof(Mapped<>), column);
        var (stored, code) = Snapshot(mapped);
        var current = mapped.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = mapped.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, code);
        Assert.ThrowsExactly<NullReferenceException>(() => differ.GetDifferences(current, stored), code);
    }

    /// <summary>A built-in range needs no call: Npgsql maps <c>NpgsqlRange&lt;DateOnly&gt;</c> with <c>daterange</c> itself.</summary>
    [TestMethod]
    public void WithoutMapRange_ABuiltInRangeColumnAndItsSnapshot_DifferInNothing()
    {
        using var plain = Context(typeof(Plain<>), typeof(DateRange));
        var (stored, code) = Snapshot(plain);
        var current = plain.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = plain.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, code);
        Assert.AreEqual(0, differ.GetDifferences(current, stored).Count, code);
    }

    private static DbContext Context(Type open, Type column) => (DbContext)Activator.CreateInstance(open.MakeGenericType(column))!;

    private static string MigrationSql(DbContext context)
    {
        var model      = context.GetService<IDesignTimeModel>().Model;
        var operations = context.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
        var commands   = DesignTimeServices(context).GetRequiredService<IMigrationsSqlGenerator>().Generate(operations, model);

        return string.Join(Environment.NewLine, commands.Select(command => command.CommandText));
    }

    /// <summary>The snapshot <c>migrations add</c> writes for the context, as the model the tools build from it.</summary>
    private static (IRelationalModel Stored, string Code) Snapshot(DbContext context)
    {
        var code = DesignTimeServices(context).GetRequiredService<IMigrationsScaffolder>()
                                              .ScaffoldMigration("Initial", "Consumer.Migrations").SnapshotCode;

        // The [DbContext(typeof(…))] attribute names a private context of this class; the model needs none of it.
        var compilable = Regex.Replace(code, @"^\s*\[DbContext\(typeof\([^\n]*\)\)\]\s*$", "", RegexOptions.Multiline);

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                         .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => a.Location))
                         .Distinct()
                         .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            $"Snapshot_{Guid.NewGuid():N}", [CSharpSyntaxTree.ParseText(compilable)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.IsTrue(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) + "\n" + code);

        stream.Position = 0;
        var assembly = new AssemblyLoadContext("snapshot", isCollectible: true).LoadFromStream(stream);
        var snapshot = (ModelSnapshot)Activator.CreateInstance(assembly.GetTypes().Single(type => typeof(ModelSnapshot).IsAssignableFrom(type)))!;

        var stored = context.GetService<IModelRuntimeInitializer>().Initialize(snapshot.Model, designTime: true, validationLogger: null);
        return (stored.GetRelationalModel(), code);
    }

    private static IServiceProvider DesignTimeServices(DbContext context)
    {
        var assembly = Assembly.GetExecutingAssembly();
        return new DesignTimeServicesBuilder(assembly, assembly, new OperationReporter(handler: null), [])
              .Build(context);
    }

    public sealed class Row<TValue> where TValue : class
    {
        public int Id { get; set; }

        public TValue Value { get; set; } = null!;
    }

    /// <summary>The setup of <c>docs/efcore.md#custom-range-types</c>, with the three types created.</summary>
    private abstract class CustomRangeContext<TValue> : DbContext where TValue : class
    {
        public DbSet<Row<TValue>> Rows => Set<Row<TValue>>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time");
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");
        }
    }

    private sealed class Plain<TValue> : CustomRangeContext<TValue> where TValue : class
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql => npgsql
                                                                 .UseValueRanges()
                                                                 .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
    }

    /// <summary>The same, with the call of <c>docs/efcore.md#map-a-custom-range-type-for-migrations</c>, written as the page writes it.</summary>
    private sealed class Mapped<TValue> : CustomRangeContext<TValue> where TValue : class
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql => npgsql
                                                                 .UseValueRanges()
                                                                 .MapRange<TimeOnly>("timerange")
                                                                 .MapRange<double>("float8range")
                                                                 .MapRange<float>("float4range")
                                                                 .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
    }
}
