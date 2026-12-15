using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>docs/efcore.md#timerange-and-the-custom-timerange-type</c>: <c>HasPostgresRange("timerange",
/// "time")</c> generates <c>CREATE TYPE timerange AS RANGE (SUBTYPE = time)</c> in your migrations,
/// and the <c>TimeRange</c> and <c>RangeSet&lt;TimeRange, TimeOnly&gt;</c> columns are declared over
/// that type and the multirange PostgreSQL creates beside it.
/// </summary>
/// <remarks>
/// The services are the ones <c>dotnet ef migrations add</c> builds: <see cref="DesignTimeServicesBuilder"/>
/// over the context, which adds the provider's design-time services from its
/// <c>DesignTimeProviderServices</c> attribute. The scaffolder writes the migration file a consumer
/// checks in, and the differ and SQL generator of the same provider turn the model into the statements
/// that migration applies. No database is involved; the integration suite's
/// <c>CustomRangeCatalogueTests</c> reads the catalogue after the same SQL has run.
/// </remarks>
[TestClass]
public sealed class MigrationScaffoldTests
{
    [TestMethod]
    public void ScaffoldedMigration_DeclaresTheTimerangeType()
    {
        using var context = new TimeRangeMigrationContext();
        var migration = DesignTimeServices(context).GetRequiredService<IMigrationsScaffolder>()
                                                    .ScaffoldMigration("Initial", "Consumer.Migrations");

        // Npgsql's range annotation: "subtype,canonical,subtype opclass,collation,subtype diff".
        StringAssert.Contains(migration.MigrationCode, ".Annotation(\"Npgsql:Range:timerange\", \"time,,,,\")");
        StringAssert.Contains(migration.MigrationCode, "type: \"timerange\"");
        StringAssert.Contains(migration.MigrationCode, "type: \"timemultirange\"");
    }

    [TestMethod]
    public void MigrationSql_CreatesTheTimerangeType_AheadOfTheTableThatUsesIt()
    {
        var sql = MigrationSql();

        var createType  = Regex.Match(sql, @"CREATE TYPE timerange AS RANGE \(\s*subtype = time\b", RegexOptions.IgnoreCase);
        var createTable = sql.IndexOf("CREATE TABLE", StringComparison.Ordinal);

        Assert.IsTrue(createType.Success, $"The migration SQL creates no timerange type:{Environment.NewLine}{sql}");
        Assert.IsTrue(createTable > createType.Index, $"The timerange type is created after the table that uses it:{Environment.NewLine}{sql}");
    }

    [TestMethod]
    public void MigrationSql_DeclaresTheColumnsOverTheCreatedTypeAndItsMultirange()
    {
        var sql = MigrationSql();

        // PostgreSQL names the multirange of a range type by replacing its trailing "range" with
        // "multirange", so CREATE TYPE timerange is what makes timemultirange exist.
        StringAssert.Contains(sql, "\"OpeningHours\" timerange NOT NULL");
        StringAssert.Contains(sql, "\"OpeningWindows\" timemultirange NOT NULL");
    }

    /// <summary>
    /// <c>docs/migration.md#rename-rangesettrange-t-to-the-ranges-own-set-type</c>: a migration, its
    /// designer file and the model snapshot name the column's provider type and never a type of this
    /// package, in seed data too, so the rename from <c>RangeSet&lt;TRange, T&gt;</c> leaves them alone
    /// (#582). The guide said they needed the rename to compile.
    /// </summary>
    [TestMethod]
    public void ScaffoldedMigration_NamesTheProviderTypes_AndNoTypeOfThisPackage()
    {
        using var context = new SeededContext();
        var migration = DesignTimeServices(context).GetRequiredService<IMigrationsScaffolder>()
                                                    .ScaffoldMigration("Initial", "Consumer.Migrations");

        foreach (var (file, code) in new[] { ("migration", migration.MigrationCode), ("designer file", migration.MetadataCode), ("snapshot", migration.SnapshotCode) })
        {
            // The using for the context's own namespace names the package's root namespace; nothing else may.
            var named = Regex.Matches(code, @"\b(?:\w+Range(?:Set)?|\w+Set)\b(?!\s*=)")
                             .Select(match => match.Value)
                             .Where(name => name is not ("NpgsqlRange" or "DbSet") && !name.StartsWith("Has", StringComparison.Ordinal))
                             .Distinct()
                             .ToList();
            Assert.IsEmpty(named, $"The {file} names {string.Join(", ", named)}:{Environment.NewLine}{code}");
        }

        StringAssert.Contains(migration.SnapshotCode, "b.Property<NpgsqlRange<DateOnly>[]>(\"Blocked\")");
        StringAssert.Contains(migration.SnapshotCode, "b.Property<NpgsqlRange<DateOnly>>(\"Stay\")");
        StringAssert.Contains(migration.SnapshotCode, "b.Property<string[]>(\"Tags\")");
        StringAssert.Contains(migration.SnapshotCode, "Blocked = new[] { new NpgsqlTypes.NpgsqlRange<System.DateOnly>(");
        StringAssert.Contains(migration.MigrationCode, "migrationBuilder.InsertData(");
    }

    /// <summary>
    /// <c>docs/efcore.md#use-migrations-with-a-custom-range-type</c>, in a JSON column: with every custom
    /// range and range set in a <c>ToJson()</c> document, <c>migrations add</c>, <c>add</c> and <c>remove</c>
    /// restore the first snapshot, and the next <c>add</c> holds the change the removed one held (#1021).
    /// A snapshot writes a JSON property with no column type, and until then the provider's range type
    /// had no mapping without one, so <c>remove</c> threw after it had deleted the migration's files and
    /// the next migration was empty.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MigrationsRemove_RestoresTheSnapshot_OfACustomRangeInAJsonColumn(bool mapRange)
    {
        var directory = Directory.CreateTempSubdirectory("migrations-remove-").FullName;
        try
        {
            var first = Add(directory, "One", withNote: false, mapRange, migrations: null);
            var snapshotFile = Directory.EnumerateFiles(directory, "*ModelSnapshot.cs", SearchOption.AllDirectories).Single();
            var snapshotOne  = File.ReadAllText(snapshotFile);

            var second = Add(directory, "Two", withNote: true, mapRange, first);
            StringAssert.Contains(File.ReadAllText(snapshotFile), "Note");

            // What Database.Migrate() does before it opens a connection: build the model of every migration. With MapRange
            // left in and a range set in the document it threw "Cannot create multirange type mapping" on 10.7.0.
            using (var migrating = new JsonContext(mapRange, withNote: true, second))
                StringAssert.Contains(migrating.GetService<IMigrator>().GenerateScript(), "Note");

            using (var context = new JsonContext(mapRange, withNote: true, second))
                DesignTimeServices(context).GetRequiredService<IMigrationsScaffolder>()
                    .RemoveMigration(directory, rootNamespace: "Consumer", force: true, language: "C#", dryRun: false);

            // EF Core 10 writes the table of a snapshot it rebuilds as ToTable("T", (string)null); the model is the same.
            Assert.AreEqual(Normalized(snapshotOne), Normalized(File.ReadAllText(snapshotFile)), "The snapshot is not the one of the first migration.");

            var restored = CompileMigrations(directory);
            using var again = new JsonContext(mapRange, withNote: true, restored);
            var third = DesignTimeServices(again).GetRequiredService<IMigrationsScaffolder>().ScaffoldMigration("Three", "Consumer.Migrations");
            StringAssert.Contains(third.MigrationCode, "\"Note\"", $"The migration after the removal is empty:{Environment.NewLine}{third.MigrationCode}");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// <c>docs/efcore.md#use-migrations-with-a-custom-range-type</c>: a default value and a seed on a custom
    /// range or range set column scaffold without <c>MapRange</c>, and the snapshot they write leaves the
    /// model with nothing pending (#858). An empty range stays out: it is pending for ever (#857).
    /// </summary>
    [TestMethod]
    public void ADefaultAndASeed_OfEveryCustomRangeAndRangeSet_ScaffoldAndLeaveNothingPending()
    {
        using var context = new DefaultsContext();
        var (stored, code) = CustomRangeSnapshotTests.Snapshot(context);
        var current = context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var differ  = context.GetService<IMigrationsModelDiffer>();

        Assert.AreEqual(0, differ.GetDifferences(stored, current).Count, $"Up, snapshot to model:\n{code}");
        Assert.AreEqual(0, differ.GetDifferences(current, stored).Count, $"Down, model to snapshot:\n{code}");
    }

    /// <summary>
    /// The plugin is asked for every property of a consumer's model. A plain <c>NpgsqlRange&lt;double&gt;</c> property of theirs
    /// that they mapped with <c>MapRange</c> stays Npgsql's, under the store type they chose (#1021).
    /// </summary>
    [TestMethod]
    [DataRow("float8range")]
    [DataRow("myrange")]
    public void APlainProviderRange_MappedWithMapRange_KeepsTheConsumersMapping(string storeType)
    {
        using var context = new PlainRangeContext(storeType);
        var property = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(PlainRangeRow))!.FindProperty(nameof(PlainRangeRow.Value))!;
        var mapping  = property.GetRelationalTypeMapping();

        Assert.AreEqual(storeType, mapping.StoreType);
        StringAssert.StartsWith(mapping.GetType().Namespace, "Npgsql", $"The consumer's mapping was replaced by {mapping.GetType()}");
    }

    public sealed class PlainRangeRow
    {
        public int Id { get; set; }
        public NpgsqlTypes.NpgsqlRange<double> Value { get; set; }
    }

    private sealed class PlainRangeContext(string storeType) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql
                                                                                         .UseValueRanges()
                                                                                         .MapRange<double>(storeType)
                                                                                         .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<PlainRangeRow>();
    }

    /// <summary>
    /// The C# a default or a seed is scaffolded as is a constructor call for a range with bounds, the <c>Empty</c> field for
    /// the empty one, and an array of them for a set (#858). An empty range is also what #857 leaves pending, which is
    /// why the model-level test above leaves it out.
    /// </summary>
    [TestMethod]
    public void TheProviderMappings_WriteACodeLiteral_ForAFiniteAnEmptyAndASetOfRanges()
    {
        using var context = new TimeRangeMigrationContext();
        var source = context.GetService<IRelationalTypeMappingSource>();
        var range  = source.FindMapping(typeof(NpgsqlTypes.NpgsqlRange<TimeOnly>), "timerange")!;
        var set    = source.FindMapping(typeof(NpgsqlTypes.NpgsqlRange<TimeOnly>[]), "timemultirange")!;
        var finite = new NpgsqlTypes.NpgsqlRange<TimeOnly>(new TimeOnly(8, 0), new TimeOnly(17, 0));

        Assert.AreEqual(System.Linq.Expressions.ExpressionType.New, range.GenerateCodeLiteral(finite).NodeType);
        var empty = (System.Linq.Expressions.MemberExpression)range.GenerateCodeLiteral(NpgsqlTypes.NpgsqlRange<TimeOnly>.Empty);
        Assert.AreEqual("Empty", empty.Member.Name);
        Assert.AreEqual(System.Linq.Expressions.ExpressionType.NewArrayInit, set.GenerateCodeLiteral(new[] { finite }).NodeType);
    }

    private static string Normalized(string snapshot) => snapshot.Replace(", (string)null)", ")");

    private static Assembly Add(string directory, string name, bool withNote, bool mapRange, Assembly? migrations)
    {
        using var context = new JsonContext(mapRange, withNote, migrations);
        var scaffolder = DesignTimeServices(context).GetRequiredService<IMigrationsScaffolder>();
        scaffolder.Save(directory, scaffolder.ScaffoldMigration(name, "Consumer.Migrations"), outputDir: null);
        return CompileMigrations(directory);
    }

    /// <summary>The migrations of the directory as the assembly the tools load them from.</summary>
    private static Assembly CompileMigrations(string directory)
    {
        var trees = Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                             .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                         .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => a.Location))
                         .Distinct()
                         .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            $"Migrations_{Guid.NewGuid():N}", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.IsTrue(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        stream.Position = 0;
        return new AssemblyLoadContext("migrations", isCollectible: true).LoadFromStream(stream);
    }

    private static string MigrationSql()
    {
        using var context = new TimeRangeMigrationContext();
        var services   = DesignTimeServices(context);
        var model      = context.GetService<IDesignTimeModel>().Model;
        var operations = services.GetRequiredService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
        var commands   = services.GetRequiredService<IMigrationsSqlGenerator>().Generate(operations, model);

        return string.Join(Environment.NewLine, commands.Select(command => command.CommandText));
    }

    private static IServiceProvider DesignTimeServices(DbContext context)
    {
        var assembly = Assembly.GetExecutingAssembly();
        return new DesignTimeServicesBuilder(assembly, assembly, new OperationReporter(handler: null), [])
              .Build(context);
    }

    private sealed class OpeningSchedule
    {
        public int Id { get; set; }

        public TimeRange OpeningHours { get; set; } = TimeRange.Empty;

        public TimeRangeSet OpeningWindows { get; set; } = TimeRangeSet.Empty;
    }

    private sealed class SeededStay
    {
        public int Id { get; set; }

        public DateRange Stay { get; set; } = DateRange.Empty;

        public DateRangeSet Blocked { get; set; } = DateRangeSet.Empty;

        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    private sealed class SeededContext : DbContext
    {
        public DbSet<SeededStay> Stays => Set<SeededStay>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<SeededStay>().HasData(new SeededStay
            {
                Id      = 1,
                Stay    = DateRange.CreateFinite(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 5)),
                Blocked = DateRangeSet.From([DateRange.CreateFinite(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 3))]),
                Tags    = StringSet.From("a", "b")
            });
    }

    public sealed class JsonDocument
    {
        public TimeRange Time { get; set; } = TimeRange.Empty;
        public Float64Range Double { get; set; } = Float64Range.Empty;
        public Float32Range Single { get; set; } = Float32Range.Empty;
        public TimeRangeSet Times { get; set; } = TimeRangeSet.Empty;
        public Float64RangeSet Doubles { get; set; } = Float64RangeSet.Empty;
        public Float32RangeSet Singles { get; set; } = Float32RangeSet.Empty;
        public TimeRange? MaybeTime { get; set; }
        public Float64Range? MaybeDouble { get; set; }
        public Float32Range? MaybeSingle { get; set; }
        public TimeRangeSet? MaybeTimes { get; set; }
        public Float64RangeSet? MaybeDoubles { get; set; }
        public Float32RangeSet? MaybeSingles { get; set; }
    }

    public sealed class JsonEntity
    {
        public int Id { get; set; }
        public JsonDocument Doc { get; set; } = new();
        public string? Note { get; set; }
    }

    /// <summary>One entity with a <c>ToJson()</c> document of every custom range and range set, required and nullable.</summary>
    public sealed class JsonContext(bool mapRange, bool withNote, Assembly? migrations) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
              .EnableServiceProviderCaching(false)   // the model differs between two contexts of one type
              .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
              .UseNpgsql("Host=localhost;Database=design_time", npgsql =>
              {
                  npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes());
                  if (mapRange)
                      npgsql.MapRange<TimeOnly>("timerange").MapRange<double>("float8range").MapRange<float>("float4range");
                  if (migrations is not null)
                      npgsql.MigrationsAssembly(migrations);
              });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time").HasPostgresRange("float8range", "float8").HasPostgresRange("float4range", "float4");
            var entity = modelBuilder.Entity<JsonEntity>();
            entity.ComplexProperty(e => e.Doc, doc => doc.ToJson());
            if (!withNote)
                entity.Ignore(e => e.Note);
        }
    }

    private sealed class DefaultsRow
    {
        public int Id { get; set; }
        public TimeRange Time { get; set; } = TimeRange.Empty;
        public Float64Range Double { get; set; } = Float64Range.Empty;
        public Float32Range Single { get; set; } = Float32Range.Empty;
        public TimeRangeSet Times { get; set; } = TimeRangeSet.Empty;
        public Float64RangeSet Doubles { get; set; } = Float64RangeSet.Empty;
        public Float32RangeSet Singles { get; set; } = Float32RangeSet.Empty;
    }

    /// <summary>A default and a seed for each custom type, and no <c>MapRange</c>.</summary>
    private sealed class DefaultsContext : DbContext
    {
        private static readonly TimeRange Time = TimeRange.CreateFinite(new TimeOnly(8, 0), new TimeOnly(17, 0));
        private static readonly Float64Range Double = Float64Range.CreateFinite(1.5, 2.5);
        private static readonly Float32Range Single = Float32Range.CreateFinite(1.5f, 2.5f);

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql
                                                                                         .UseValueRanges()
                                                                                         .ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));

        private static DefaultsRow Row(int id, TimeRange time, Float64Range @double, Float32Range single)
            => new()
               {
                   Id = id, Time = time, Double = @double, Single = single,
                   Times = TimeRangeSet.From([time]), Doubles = Float64RangeSet.From([@double]), Singles = Float32RangeSet.From([single])
               };

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("timerange", "time").HasPostgresRange("float8range", "float8").HasPostgresRange("float4range", "float4");
            var row = modelBuilder.Entity<DefaultsRow>();
            row.Property(r => r.Time).HasDefaultValue(Time);
            row.Property(r => r.Double).HasDefaultValue(Double);
            row.Property(r => r.Single).HasDefaultValue(Single);
            row.Property(r => r.Times).HasDefaultValue(TimeRangeSet.From([Time]));
            row.Property(r => r.Doubles).HasDefaultValue(Float64RangeSet.From([Double]));
            row.Property(r => r.Singles).HasDefaultValue(Float32RangeSet.From([Single]));
            row.HasData(new DefaultsRow
            {
                Id = 1, Time = Time, Double = Double, Single = Single,
                Times = TimeRangeSet.From([Time]), Doubles = Float64RangeSet.From([Double]), Singles = Float32RangeSet.From([Single])
            },
            // An unbounded start, an unbounded end and the whole line: the bounds a code literal leaves out or marks infinite.
            Row(2, TimeRange.CreateUnboundedStart(new TimeOnly(9, 0)), Float64Range.CreateUnboundedStart(2.5), Float32Range.CreateUnboundedStart(2.5f)),
            Row(3, TimeRange.CreateUnboundedEnd(new TimeOnly(9, 0)), Float64Range.CreateUnboundedEnd(1.5), Float32Range.CreateUnboundedEnd(1.5f)),
            Row(4, TimeRange.Infinite, Float64Range.Infinite, Float32Range.Infinite));
        }
    }

    private sealed class TimeRangeMigrationContext : DbContext
    {
        public DbSet<OpeningSchedule> Schedules => Set<OpeningSchedule>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.HasPostgresRange("timerange", "time");
    }
}
