using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>docs/efcore.md#use-migrations-with-a-custom-range-type</c>: a model with a custom range or range
/// set column and its own migration snapshot differ in nothing, so <c>migrations add</c> works a second
/// time with no extra call (#561).
/// </summary>
/// <remarks>
/// <para>
/// A snapshot records a property under its provider type: a <c>TimeRange</c> column is
/// <c>Property&lt;NpgsqlRange&lt;TimeOnly&gt;&gt;("Value").HasColumnType("timerange")</c>, and a range set
/// column the array with the multirange's name. When EF Core builds the snapshot's model it asks the
/// context for a mapping of that pair. Npgsql maps it for a built-in range and knows no custom one, and
/// until 10.4.0 and 11.0.0-preview.1 this package mapped only its own types, so the snapshot's column
/// had no mapping and EF Core's differ threw a <see cref="NullReferenceException"/> once the snapshot
/// was the target of a diff: the Down of every <c>migrations add</c> whose Up has an operation.
/// <c>ValueRangesTypeMappingSourcePlugin</c> now maps the pair.
/// </para>
/// <para>
/// The columns are discovered: every range type of the registry whose store type Npgsql alone does not
/// map, and its range set. A fourth custom type is covered when it is registered. The snapshot is the
/// one <c>dotnet ef migrations add</c> writes (the scaffolder of <see cref="DesignTimeServicesBuilder"/>),
/// compiled and initialized as the tools do it, and the differ is EF Core's own. No database is involved;
/// <c>ProviderTypedCustomRangeTests</c> in the integration suite runs the mapping against a server.
/// </para>
/// </remarks>
[TestClass]
public sealed class CustomRangeSnapshotTests
{
    /// <summary>The definitions whose range type PostgreSQL does not ship: Npgsql without this package has no mapping for the name.</summary>
    private static readonly IReadOnlyList<IRangeTypeDefinition> Custom = DiscoverCustom();

    private static IReadOnlyList<IRangeTypeDefinition> DiscoverCustom()
    {
        using var bare = new BareNpgsqlContext();
        var npgsql = bare.GetService<IRelationalTypeMappingSource>();
        return [.. RangeTypeRegistry.Definitions.Where(definition => npgsql.FindMapping(definition.RangeStoreType) is null)];
    }

    public static IEnumerable<object[]> Columns
        => Custom.SelectMany(definition => new[] { new object[] { definition.RangeClrType }, [definition.RangeSetClrType] });

    public static IEnumerable<object[]> Definitions => Custom.Select(definition => new object[] { definition.RangeClrType });

    [TestMethod]
    public void TheDiscovery_FindsTheCustomRangeTypes()
    {
        var names = Custom.Select(definition => definition.RangeStoreType).Order(StringComparer.Ordinal).ToList();
        CollectionAssert.IsSubsetOf(new[] { "float4range", "float8range", "timerange" }, names, string.Join(", ", names));
        Assert.IsFalse(names.Contains("daterange"), "A built-in range was taken for a custom one: the discovery is broken.");
    }

    [TestMethod]
    [DynamicData(nameof(Columns))]
    public void AModelAndItsOwnSnapshot_DifferInNothing(Type column)
    {
        using var context = Context(typeof(Plain<>), column);
        var (stored, code) = Snapshot(context);
        var current = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = context.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, $"Up, snapshot to model:\n{code}");
        Assert.AreEqual(0, differ.GetDifferences(current, stored).Count, $"Down, model to snapshot:\n{code}");
    }

    /// <summary>
    /// <c>MapRange</c> beside <c>UseValueRanges()</c> was the way round the defect for a range column, and
    /// the page told a reader of 10.4.0 and 11.0.0-preview.1 to add it. A project that did keeps working,
    /// for the range set columns too.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Columns))]
    public void WithMapRangeToo_AModelAndItsOwnSnapshot_DifferInNothing(Type column)
    {
        using var context = Context(typeof(Mapped<>), column);
        var (stored, code) = Snapshot(context);
        var current = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = context.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, $"Up, snapshot to model:\n{code}");
        Assert.AreEqual(0, differ.GetDifferences(current, stored).Count, $"Down, model to snapshot:\n{code}");
    }

    /// <summary>
    /// What the snapshot's column is mapped as: the provider's type with the custom store type, by this
    /// package. The model's own column keeps the range type, and the first migration is statement for
    /// statement the one of a context with <c>MapRange</c>.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Definitions))]
    public void TheProvidersTypeWithACustomStoreType_IsMappedByThisPackage(Type range)
    {
        var definition = Custom.Single(d => d.RangeClrType == range);
        var provider   = typeof(NpgsqlRange<>).MakeGenericType(definition.ElementClrType);

        using var context = Context(typeof(Plain<>), range);
        var source = context.GetService<IRelationalTypeMappingSource>();

        var asRange = source.FindMapping(provider, definition.RangeStoreType);
        Assert.IsNotNull(asRange, $"{provider.Name} with {definition.RangeStoreType} has no mapping.");
        Assert.AreEqual(provider, asRange.ClrType);
        Assert.AreEqual(definition.RangeStoreType, asRange.StoreType);
        Assert.IsNull(asRange.Converter, "The provider's type needs no converter.");

        var asSet = source.FindMapping(provider.MakeArrayType(), definition.MultirangeStoreType);
        Assert.IsNotNull(asSet, $"{provider.Name}[] with {definition.MultirangeStoreType} has no mapping.");
        Assert.AreEqual(provider.MakeArrayType(), asSet.ClrType);
        Assert.AreEqual(definition.MultirangeStoreType, asSet.StoreType);

        // The model's own property is still this package's range type.
        var own = context.GetService<IDesignTimeModel>().Model.GetEntityTypes().Single().FindProperty("Value")!.GetRelationalTypeMapping();
        Assert.AreEqual(range, own.ClrType);

        using var mapped = Context(typeof(Mapped<>), range);
        Assert.AreEqual(MigrationSql(context), MigrationSql(mapped));
    }

    /// <summary>
    /// The pair is the only thing added. This package leaves a provider type whose element is another
    /// type's alone, and a custom store type under a CLR type that is neither the range nor the
    /// provider's; a built-in range stays Npgsql's.
    /// </summary>
    [TestMethod]
    public void OnlyTheMatchingPair_IsMapped_AndABuiltInRangeStaysNpgsqls()
    {
        using var context = Context(typeof(Plain<>), typeof(TimeRange));
        var source = context.GetService<IRelationalTypeMappingSource>();

        // Whatever answers for these, if anything, is not this package: Npgsql maps NpgsqlRange<int> by its CLR type alone.
        NotOurs(typeof(NpgsqlRange<int>), "timerange", "NpgsqlRange<int> is not timerange's provider type");
        NotOurs(typeof(NpgsqlRange<TimeOnly>), "float8range", "NpgsqlRange<TimeOnly> is not float8range's provider type");
        NotOurs(typeof(NpgsqlRange<TimeOnly>[]), "timerange", "an array is not the range's provider type");
        NotOurs(typeof(NpgsqlRange<TimeOnly>), "timemultirange", "a range is not the multirange's provider type");

        void NotOurs(Type clrType, string storeType, string because)
        {
            var mapping = source.FindMapping(clrType, storeType);
            Assert.IsFalse(mapping?.GetType().Namespace?.StartsWith("CodoMetis", StringComparison.Ordinal) ?? false, $"{because}, and is mapped by {mapping?.GetType()}");
        }

        var builtIn = source.FindMapping(typeof(NpgsqlRange<DateOnly>), "daterange");
        Assert.IsNotNull(builtIn);
        StringAssert.StartsWith(builtIn.GetType().Namespace, "Npgsql", $"daterange over NpgsqlRange<DateOnly> is mapped by {builtIn.GetType()}");
    }

    /// <summary>A built-in range needed nothing before either: Npgsql maps <c>NpgsqlRange&lt;DateOnly&gt;</c> with <c>daterange</c> itself.</summary>
    [TestMethod]
    public void ABuiltInRangeColumnAndItsSnapshot_DifferInNothing()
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
    internal static (IRelationalModel Stored, string Code) Snapshot(DbContext context)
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

    private sealed class BareNpgsqlContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=unused");
    }

    /// <summary>The setup of <c>docs/efcore.md#custom-range-types</c>, with every custom type created.</summary>
    private abstract class CustomRangeContext<TValue> : DbContext where TValue : class
    {
        public DbSet<Row<TValue>> Rows => Set<Row<TValue>>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var definition in Custom)
                modelBuilder.HasPostgresRange(definition.RangeStoreType, definition.ElementStoreType);
        }
    }

    private sealed class Plain<TValue> : CustomRangeContext<TValue> where TValue : class
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql => npgsql
                                                                 .UseValueRanges()
                                                                 .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
    }

    /// <summary>The same with <c>MapRange</c> for every custom type, the step the page gave for 10.4.0 and 11.0.0-preview.1.</summary>
    private sealed class Mapped<TValue> : CustomRangeContext<TValue> where TValue : class
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql =>
            {
                npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                foreach (var definition in Custom)
                    npgsql.MapRange(definition.RangeStoreType, definition.ElementClrType);
            });
    }
}
