using System.Globalization;
using CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using Measure64 = CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.FiniteFloatOperandParityTests.Measure<double>;
using Measure32 = CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests.FiniteFloatOperandParityTests.Measure<float>;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.IntegrationTests;

// The model of the grid: one column per column mapping, holding the same value in every row, on every row source the
// value sources read from (the table, a TPC type, a navigation with a query filter, table-valued functions).
public sealed partial class SqlGuardGridTests
{
    /// <summary>
    /// The column mappings of a value, by the property that holds it. Every row source that has value columns has
    /// these, under these names, so a value source reads the cell's mapping by name wherever it reads from.
    /// </summary>
    internal static readonly IReadOnlyList<Mapping> Mappings =
    [
        new("double precision", typeof(double), nameof(GridValues.Own)),
        new("a converter to text", typeof(double), nameof(GridValues.AsText)),
        new("a converter to numeric", typeof(double), nameof(GridValues.AsNumeric)),
        new("the alias float", typeof(double), nameof(GridValues.AsFloat)),
        new("the alias float(53)", typeof(double), nameof(GridValues.AsFloat53)),
        new("a domain over double precision", typeof(double), nameof(GridValues.AsDomain)),
        new("a JSON property", typeof(double), "Doc.Own", Json: true),
        new("real", typeof(float), nameof(GridValues.Small)),
        new("a converter to text", typeof(float), nameof(GridValues.SmallText)),
        new("a converter to numeric", typeof(float), nameof(GridValues.SmallNumeric)),
        new("the alias float4", typeof(float), nameof(GridValues.SmallFloat4)),
        new("a domain over real", typeof(float), nameof(GridValues.SmallDomain)),
        new("a JSON property", typeof(float), "Doc.Small", Json: true),
        new("a consumer's type converted to double precision", typeof(Measure64), nameof(GridValues.Level)),
        new("a consumer's type converted to text", typeof(Measure64), nameof(GridValues.LevelText)),
        new("a consumer's type converted to real", typeof(Measure32), nameof(GridValues.Light)),
        new("text, the default collation", typeof(string), nameof(GridValues.Owner)),
        new("text, a case-insensitive collation", typeof(string), nameof(GridValues.OwnerCi)),
        new("text, the collation C", typeof(string), nameof(GridValues.OwnerC)),
        new("a case-insensitive domain over text", typeof(string), nameof(GridValues.OwnerDomain)),
        new("text COLLATE case-insensitive as its column type", typeof(string), nameof(GridValues.OwnerTyped)),
        new("a JSON property", typeof(string), "Doc.Owner", Json: true),
        new("a JSON property typed text COLLATE case-insensitive", typeof(string), "Doc.OwnerTyped", Json: true)
    ];

    /// <summary>A mapping of a value: its CLR type and the property path that holds it.</summary>
    /// <remarks><c>Json</c>: Whether the value sits inside the row's JSON document, which only the table and the navigation's rows have.</remarks>
    internal sealed record Mapping(string Name, Type Type, string Path, bool Json = false)
    {
        public override string ToString() => $"{Path} ({Name})";
    }

    /// <summary>The value columns every row source has, one per mapping (<see cref="Mappings"/>).</summary>
    public abstract class GridValues
    {
        public double Own { get; set; }

        public double AsText { get; set; }

        public double AsNumeric { get; set; }

        public double AsFloat { get; set; }

        public double AsFloat53 { get; set; }

        public double AsDomain { get; set; }

        public float Small { get; set; }

        public float SmallText { get; set; }

        public float SmallNumeric { get; set; }

        public float SmallFloat4 { get; set; }

        public float SmallDomain { get; set; }

        public Measure64 Level { get; set; }

        public Measure64 LevelText { get; set; }

        public Measure32 Light { get; set; }

        public string Owner { get; set; } = "";

        public string OwnerCi { get; set; } = "";

        public string OwnerC { get; set; } = "";

        public string OwnerDomain { get; set; } = "";

        public string OwnerTyped { get; set; } = "";
    }

    /// <summary>The table every statement of the grid reads, updates and deletes.</summary>
    public sealed class GridRow : GridValues
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float64RangeSet Bands { get; set; } = Float64RangeSet.Empty;

        public Float64Set Weights { get; set; } = Float64Set.Empty;

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public Float32RangeSet Spans { get; set; } = Float32RangeSet.Empty;

        public Float32Set Lights { get; set; } = Float32Set.Empty;

        public Float64Set<Measure64> Wrapped { get; set; } = Float64Set<Measure64>.Empty;

        public Float32Set<Measure32> WrappedLights { get; set; } = Float32Set<Measure32>.Empty;

        public StringSet Tags { get; set; } = StringSet.Empty;

        /// <summary>What an <c>ExecuteUpdate</c> filter changes.</summary>
        public int Note { get; set; }

        public double[] Arr { get; set; } = [];

        public float[] SmallArr { get; set; } = [];

        /// <summary>The control setter's target: a plain column no guard reads, so a cell EF Core cannot write shows there too.</summary>
        public double Copied { get; set; }

        // The targets of the element setters.
        public Float64Range Target { get; set; } = Float64Range.Empty;

        public Float32Range TargetRatio { get; set; } = Float32Range.Empty;

        public Float64Set TargetWeights { get; set; } = Float64Set.Empty;

        // A float range and a float set held by each column mapping a range or set can have, for the copy setters.
        public Float64Range RangeOwn { get; set; } = Float64Range.Empty;

        public Float64Range RangeText { get; set; } = Float64Range.Empty;

        public Float64Range RangeSame { get; set; } = Float64Range.Empty;

        public Interval RangeCustom { get; set; } = new(0, 0);

        public Float64Set SetOwn { get; set; } = Float64Set.Empty;

        public Float64Set SetText { get; set; } = Float64Set.Empty;

        public Bag SetCustom { get; set; } = new([]);

        public GridDoc Doc { get; set; } = new();

        /// <summary>A JSON collection of documents, which PostgreSQL reads through <c>jsonb_to_recordset</c>'s column list (#971).</summary>
        public List<GridDoc> Docs { get; set; } = [];

        public List<GridChild> Children { get; set; } = [];
    }

    /// <summary>A JSON column of the table and of the navigation's rows.</summary>
    /// <summary>A column type that declares a case-insensitive collation, which counts as the column's (#905).</summary>
    internal const string CaseInsensitiveText = "text COLLATE \"grid_case_insensitive\"";

    public sealed class GridDoc
    {
        public double Own { get; set; }

        public float Small { get; set; }

        public string Owner { get; set; } = "";

        public string OwnerTyped { get; set; } = "";

        public Float64Range Range { get; set; } = Float64Range.Empty;

        public Float64Set Set { get; set; } = Float64Set.Empty;

        public StringSet Tags { get; set; } = StringSet.Empty;
    }

    /// <summary>A row of a navigation the model filters: each table row has one shown and one hidden.</summary>
    public sealed class GridChild : GridValues
    {
        public int Id { get; set; }

        public int GridRowId { get; set; }

        public bool Hidden { get; set; }

        public GridDoc Doc { get; set; } = new();
    }

    /// <summary>A TPC hierarchy: only <see cref="GridDog"/> has the value columns, so EF Core fills the other arm with NULL.</summary>
    public abstract class GridAnimal
    {
        public int Id { get; set; }
    }

    public sealed class GridDog : GridAnimal
    {
        public double Own { get; set; }

        public double AsText { get; set; }

        public double AsNumeric { get; set; }

        public double AsFloat { get; set; }

        public double AsFloat53 { get; set; }

        public double AsDomain { get; set; }

        public float Small { get; set; }

        public float SmallText { get; set; }

        public float SmallNumeric { get; set; }

        public float SmallFloat4 { get; set; }

        public float SmallDomain { get; set; }

        public Measure64 Level { get; set; }

        public Measure64 LevelText { get; set; }

        public Measure32 Light { get; set; }

        public string Owner { get; set; } = "";

        public string OwnerCi { get; set; } = "";

        public string OwnerC { get; set; } = "";

        public string OwnerDomain { get; set; } = "";

        public string OwnerTyped { get; set; } = "";
    }

    public sealed class GridCat : GridAnimal
    {
        public int Lives { get; set; }
    }

    /// <summary>
    /// A table a function returns as its entity (<c>RETURNS SETOF "GridReadings"</c>). Not the grid's own table: EF Core
    /// 11 throws <see cref="NullReferenceException"/> building the shaper of an entity with a JSON property that a
    /// table-valued function returns (<c>GenerateComplexJsonShaper</c>), whatever the query asks.
    /// </summary>
    public sealed class GridReading : GridValues
    {
        public int Id { get; set; }
    }

    /// <summary>The row of a table-valued function that returns several columns, the value columns among them.</summary>
    public sealed class GridFnRow : GridValues
    {
        public int Id { get; set; }
    }

    /// <summary>The row of a table-valued function that returns one column.</summary>
    public sealed class GridFnValue
    {
        public double Value { get; set; }
    }

    public sealed class GridFnSmall
    {
        public float Value { get; set; }
    }

    public sealed class GridFnName
    {
        public string Name { get; set; } = "";
    }

    public sealed class GridFnNameRow
    {
        public string Name { get; set; } = "";

        public int Position { get; set; }
    }

    /// <summary>A consumer's own type that a value converter stores as a <c>float8range</c> (#867).</summary>
    public sealed record Interval(double From, double To);

    /// <summary>A consumer's own type that a value converter stores as a <c>double precision[]</c> (#867).</summary>
    public sealed record Bag(double[] Values)
    {
        public bool Equals(Bag? other) => other is not null && Values.SequenceEqual(other.Values);

        public override int GetHashCode() => Values.Length;
    }

    private sealed class UnhintedCast<T> : CastingConverter<T, decimal>
    {
        public override ConverterMappingHints? MappingHints => null;
    }

    internal sealed class GridContext(string connectionString) : DbContext
    {
        public DbSet<GridRow> Rows => Set<GridRow>();

        public DbSet<GridAnimal> Animals => Set<GridAnimal>();

        public DbSet<GridChild> Children => Set<GridChild>();

        public IQueryable<GridFnValue> ValueOf(int id) => FromExpression(() => ValueOf(id));

        public IQueryable<GridFnSmall> SmallOf(int id) => FromExpression(() => SmallOf(id));

        public IQueryable<GridFnRow> ValuesOf(int id) => FromExpression(() => ValuesOf(id));

        public IQueryable<GridReading> ReadingsOf(int id) => FromExpression(() => ReadingsOf(id));

        public IQueryable<GridFnName> NameOf(string owner) => FromExpression(() => NameOf(owner));

        public IQueryable<GridFnNameRow> NameRowsOf(string owner) => FromExpression(() => NameRowsOf(owner));

        public IQueryable<GridReading> ReadingsOwnedBy(string owner) => FromExpression(() => ReadingsOwnedBy(owner));

        /// <summary>Where the SQL of every command goes, for reproducing a cell by hand.</summary>
        public Action<string>? Log { get; init; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseValueRanges().ConfigureDataSource(dataSource => dataSource.EnableUnmappedTypes()));
            if (Log is { } log) optionsBuilder.LogTo(log, Microsoft.Extensions.Logging.LogLevel.Information);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision");
            modelBuilder.HasPostgresRange("float4range", "real");

            var rows = modelBuilder.Entity<GridRow>();
            rows.ToTable("GridRows");
            rows.Property(r => r.Id).ValueGeneratedNever();
            rows.ComplexProperty(r => r.Doc, doc => { doc.ToJson(); doc.Property(d => d.OwnerTyped).HasColumnType(CaseInsensitiveText); });
            rows.ComplexCollection(r => r.Docs, docs => { docs.ToJson(); docs.Property(d => d.OwnerTyped).Metadata.SetColumnType(CaseInsensitiveText); });
            rows.HasMany(r => r.Children).WithOne().HasForeignKey(c => c.GridRowId);
            rows.Property(r => r.RangeText).HasConversion(v => v.ToString(), v => Float64Range.Parse(v, null));
            rows.Property(r => r.RangeSame).HasConversion(v => v, v => v).HasColumnType("float8range");
            rows.Property(r => r.RangeCustom).HasConversion(new ValueConverter<Interval, Float64Range>(
                v => Float64Range.CreateFinite(v.From, v.To, true, true),
                v => new Interval(((Float64Range.Finite)v).Start, ((Float64Range.Finite)v).End))).HasColumnType("float8range");
            rows.Property(r => r.SetText).HasConversion(v => v.ToString(), v => Float64Set.Parse(v, null));
            rows.Property(r => r.SetCustom).HasConversion(new ValueConverter<Bag, Float64Set>(
                v => Float64Set.From(v.Values), v => new Bag(v.Values.ToArray()))).HasColumnType("double precision[]");
            Values(rows);

            var children = modelBuilder.Entity<GridChild>();
            children.ToTable("GridChildren");
            children.Property(c => c.Id).ValueGeneratedNever();
            children.HasQueryFilter(c => !c.Hidden);
            children.ComplexProperty(c => c.Doc, doc => { doc.ToJson(); doc.Property(d => d.OwnerTyped).HasColumnType(CaseInsensitiveText); });
            Values(children);

            modelBuilder.Entity<GridAnimal>().UseTpcMappingStrategy().Property(a => a.Id).ValueGeneratedNever();
            Values(modelBuilder.Entity<GridDog>().ToTable("GridDogs"));
            modelBuilder.Entity<GridCat>().ToTable("GridCats");

            var readings = modelBuilder.Entity<GridReading>();
            readings.ToTable("GridReadings");
            readings.Property(r => r.Id).ValueGeneratedNever();
            Values(readings);

            var fnRow = modelBuilder.Entity<GridFnRow>().HasNoKey();
            Values(fnRow);
            modelBuilder.Entity<GridFnValue>().HasNoKey();
            modelBuilder.Entity<GridFnSmall>().HasNoKey();
            modelBuilder.Entity<GridFnName>().HasNoKey();
            modelBuilder.Entity<GridFnNameRow>().HasNoKey();

            foreach (var (method, name) in new[]
                     {
                         (nameof(ValueOf), "grid_value_of"), (nameof(SmallOf), "grid_small_of"), (nameof(ValuesOf), "grid_values_of"),
                         (nameof(ReadingsOf), "grid_readings_of"), (nameof(NameOf), "grid_name_of"), (nameof(NameRowsOf), "grid_name_rows_of"),
                         (nameof(ReadingsOwnedBy), "grid_readings_owned_by")
                     })
                modelBuilder.HasDbFunction(typeof(GridContext).GetMethod(method)!).HasName(name);
        }

        /// <summary>The column mappings of <see cref="Mappings"/> on one row source, by property name.</summary>
        private static void Values<T>(EntityTypeBuilder<T> entity) where T : class
        {
            entity.Property<double>(nameof(GridValues.AsText)).HasConversion<string>();
            // EF Core's own converter without its mapping hints, numeric(38,17), which holds no infinity.
            entity.Property<double>(nameof(GridValues.AsNumeric)).HasConversion(new UnhintedCast<double>()).HasColumnType("numeric");
            entity.Property<double>(nameof(GridValues.AsFloat)).HasColumnType("float");
            entity.Property<double>(nameof(GridValues.AsFloat53)).HasColumnType("float(53)");
            entity.Property<double>(nameof(GridValues.AsDomain)).HasColumnType("grid_float8");
            entity.Property<float>(nameof(GridValues.SmallText)).HasConversion<string>();
            entity.Property<float>(nameof(GridValues.SmallNumeric)).HasConversion(new UnhintedCast<float>()).HasColumnType("numeric");
            entity.Property<float>(nameof(GridValues.SmallFloat4)).HasColumnType("float4");
            entity.Property<float>(nameof(GridValues.SmallDomain)).HasColumnType("grid_float4");
            entity.Property<Measure64>(nameof(GridValues.Level)).HasConversion(v => v.Value, v => new Measure64(v));
            entity.Property<Measure64>(nameof(GridValues.LevelText)).HasConversion(
                v => v.Value.ToString("R", CultureInfo.InvariantCulture), v => new Measure64(double.Parse(v, CultureInfo.InvariantCulture)));
            entity.Property<Measure32>(nameof(GridValues.Light)).HasConversion(v => v.Value, v => new Measure32(v));
            entity.Property<string>(nameof(GridValues.OwnerCi)).UseCollation("grid_case_insensitive");
            entity.Property<string>(nameof(GridValues.OwnerC)).UseCollation("C");
            entity.Property<string>(nameof(GridValues.OwnerDomain)).HasColumnType("grid_ci_text");
            entity.Property<string>(nameof(GridValues.OwnerTyped)).HasColumnType(CaseInsensitiveText);
        }
    }

    /// <summary>
    /// The value of row <paramref name="id"/> in every value column, by data set: numbers only, or what another tool
    /// stored, a <c>NaN</c> in row 1 and <c>-Infinity</c> in row 4.
    /// </summary>
    internal static double ValueOf(Data data, int id) => (data, id) switch
    {
        (Data.NotFinite, 1) => double.NaN,
        (Data.NotFinite, 4) => double.NegativeInfinity,
        (_, 4)              => -4,
        _                   => id
    };

    /// <summary>The owner of row <paramref name="id"/> in every string value column: rows 1 and 4 differ from their tag in case only.</summary>
    internal static string OwnerOf(int id) => id switch { 1 => "a", 2 => "b", 3 => "x", _ => "D" };

    internal static StringSet TagsOf(int id) => id switch { 1 => StringSet.From("A"), 2 => StringSet.From("b"), 3 => StringSet.From("C"), _ => StringSet.From("d") };

    /// <summary>The value an element setter's question writes from the parameter, by data set.</summary>
    internal static double ParameterOf(Data data) => data == Data.NotFinite ? double.NaN : 1.5;

    internal enum Data { Numbers, NotFinite }

    /// <summary>The rows as memory holds them, built from the data set rather than loaded: a stored NaN does not load.</summary>
    internal static List<GridRow> Rows(Data data)
        => [.. Enumerable.Range(1, 4).Select(id => Row(id, ValueOf(data, id)))];

    /// <remarks>
    /// The ranges put rows on both sides of every question, so that a statement that swaps the value it tests for
    /// another one, or a predicate that is always true or always false, cannot agree with memory by chance
    /// (<see cref="SqlGuardGridTests.EveryQuestion_SplitsTheRows_InMostOfItsCells"/>): row 2's range <c>[2.5,4]</c>
    /// and row 4's <c>(,-5]</c> leave out the row's own value, while row 1's <c>(0,)</c> and row 3's hold it, and
    /// row 1's leaves out <c>0</c>, which every other row's range answers for as for its own value; the joined row's
    /// value (row 3's <c>3</c> for row 2) falls on the other side; only row 2's range has a length, <c>1.5</c>, which
    /// its own value exceeds and the parameter's <c>1.5</c> does not. The navigation's hidden row holds <c>-99</c>,
    /// inside row 4's range and below every weight, where the shown row's value is outside and above one, so a
    /// statement that dropped the query filter answers otherwise.
    /// </remarks>
    private static GridRow Row(int id, double x)
    {
        var row = new GridRow
        {
            Id            = id,
            Score         = id switch { 1 => Float64Range.CreateUnboundedEnd(0, false), 2 => Float64Range.CreateFinite(2.5, 4, true, true), 3 => Float64Range.Infinite, _ => Float64Range.CreateUnboundedStart(-5, true) },
            Bands         = id switch
            {
                1 => Float64RangeSet.From([Float64Range.CreateUnboundedEnd(0)]),
                2 => Float64RangeSet.From([Float64Range.CreateFinite(0, 1), Float64Range.CreateFinite(2.5, 4, true, true)]),
                3 => Float64RangeSet.From([Float64Range.Infinite]),
                _ => Float64RangeSet.From([Float64Range.CreateUnboundedStart(-5, true)])
            },
            Weights       = Float64Set.From(id == 1 ? new[] { 1.0 } : [1.0, id]),
            Ratio         = id switch { 1 => Float32Range.CreateUnboundedEnd(0, false), 2 => Float32Range.CreateFinite(2.5f, 4, true, true), 3 => Float32Range.Infinite, _ => Float32Range.CreateUnboundedStart(-5, true) },
            Spans         = id switch
            {
                1 => Float32RangeSet.From([Float32Range.CreateUnboundedEnd(0)]),
                2 => Float32RangeSet.From([Float32Range.CreateFinite(0, 1), Float32Range.CreateFinite(2.5f, 4, true, true)]),
                3 => Float32RangeSet.From([Float32Range.Infinite]),
                _ => Float32RangeSet.From([Float32Range.CreateUnboundedStart(-5, true)])
            },
            Lights        = Float32Set.From(id == 1 ? new[] { 1f } : [1f, id]),
            Wrapped       = Float64Set<Measure64>.From(id == 1 ? new[] { new Measure64(1) } : [new Measure64(1), new Measure64(id)]),
            WrappedLights = Float32Set<Measure32>.From(id == 1 ? new[] { new Measure32(1) } : [new Measure32(1), new Measure32(id)]),
            Tags          = TagsOf(id),
            RangeOwn      = Float64Range.CreateFinite(id, id + 1, true, true),
            RangeText     = Float64Range.CreateFinite(id, id + 1, true, true),
            RangeSame     = Float64Range.CreateFinite(id, id + 1, true, true),
            RangeCustom   = new Interval(id, id + 1),
            SetOwn        = Float64Set.From([id, 7.0]),
            SetText       = Float64Set.From([id, 7.0]),
            SetCustom     = new Bag([id, 7.0]),
            Doc           = new GridDoc { Own = x, Small = (float)x, Owner = OwnerOf(id), OwnerTyped = OwnerOf(id), Range = Float64Range.CreateFinite(id, id + 1, true, true), Set = Float64Set.From([id, 7.0]), Tags = TagsOf(id) },
            Docs          = [new GridDoc { Own = id, Small = id, Owner = OwnerOf(id), OwnerTyped = OwnerOf(id), Range = Float64Range.CreateFinite(id, id + 1, true, true), Set = Float64Set.From([id, 7.0]), Tags = TagsOf(id) }],
            Arr           = [x],
            SmallArr      = [(float)x]
        };
        Fill(row, id, x);
        return row;
    }

    private static T Fill<T>(T values, int id, double x) where T : GridValues
    {
        (values.Own, values.AsText, values.AsNumeric, values.AsFloat, values.AsFloat53, values.AsDomain) = (x, x, x, x, x, x);
        (values.Small, values.SmallText, values.SmallNumeric, values.SmallFloat4, values.SmallDomain) = ((float)x, (float)x, (float)x, (float)x, (float)x);
        (values.Level, values.LevelText, values.Light) = (new Measure64(x), new Measure64(x), new Measure32((float)x));
        (values.Owner, values.OwnerCi, values.OwnerC, values.OwnerDomain, values.OwnerTyped) = (OwnerOf(id), OwnerOf(id), OwnerOf(id), OwnerOf(id), OwnerOf(id));
        return values;
    }

    /// <summary>
    /// A database holding <paramref name="data"/>: the table, the shown and hidden row of the navigation for each
    /// row, a dog for each row and a cat, and the functions. Values that do not load are written as another tool
    /// would, in SQL, after <c>SaveChanges</c> stored numbers.
    /// </summary>
    internal static async Task<string> Seed(string name, Data data)
    {
        var connectionString = await CompositionDatabase.Create(name);
#pragma warning disable EF1002, EF1003 // The literals below, never input.
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                """
                CREATE COLLATION grid_case_insensitive (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
                CREATE DOMAIN grid_float8 AS double precision;
                CREATE DOMAIN grid_float4 AS real;
                CREATE DOMAIN grid_ci_text AS text COLLATE grid_case_insensitive;
                """, connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var seed = new GridContext(connectionString);
        await seed.Database.EnsureCreatedAsync();
        foreach (var row in Rows(Data.Numbers))
        {
            row.Children =
            [
                Fill(new GridChild { Id = row.Id, Doc = new GridDoc { Own = row.Own, Small = row.Small, Owner = row.Owner, OwnerTyped = row.Owner } }, row.Id, row.Own),
                Fill(new GridChild { Id = 100 + row.Id, Hidden = true, Doc = new GridDoc { Own = -99, Small = -99, Owner = "hidden", OwnerTyped = "hidden" } }, 100 + row.Id, -99)
            ];
            seed.Rows.Add(row);
            seed.Animals.Add(Fill(new GridDogValues(), row.Id, row.Own).To(new GridDog { Id = row.Id }));
            seed.Add(Fill(new GridReading { Id = row.Id }, row.Id, row.Own));
        }

        seed.Animals.Add(new GridCat { Id = 5, Lives = 9 });
        await seed.SaveChangesAsync();

        await Execute(connectionString, 
            """
            CREATE FUNCTION grid_value_of(id integer) RETURNS TABLE("Value" double precision) LANGUAGE sql STABLE
                AS $$ SELECT "Own" FROM "GridRows" WHERE "Id" = id $$;
            CREATE FUNCTION grid_small_of(id integer) RETURNS TABLE("Value" real) LANGUAGE sql STABLE
                AS $$ SELECT "Small" FROM "GridRows" WHERE "Id" = id $$;
            CREATE FUNCTION grid_values_of(id integer) RETURNS TABLE(
                    "Id" integer, "Own" double precision, "AsText" text, "AsNumeric" numeric, "AsFloat" float, "AsFloat53" float(53),
                    "AsDomain" grid_float8, "Small" real, "SmallText" text, "SmallNumeric" numeric, "SmallFloat4" float4,
                    "SmallDomain" grid_float4, "Level" double precision, "LevelText" text, "Light" real,
                    "Owner" text, "OwnerCi" text, "OwnerC" text, "OwnerDomain" grid_ci_text, "OwnerTyped" text) LANGUAGE sql STABLE
                AS $$ SELECT "Id", "Own", "AsText", "AsNumeric", "AsFloat", "AsFloat53", "AsDomain", "Small", "SmallText", "SmallNumeric",
                             "SmallFloat4", "SmallDomain", "Level", "LevelText", "Light", "Owner", "OwnerCi", "OwnerC", "OwnerDomain", "OwnerTyped"
                      FROM "GridRows" WHERE "Id" = id $$;
            CREATE FUNCTION grid_readings_of(id integer) RETURNS SETOF "GridReadings" LANGUAGE sql STABLE
                AS $$ SELECT * FROM "GridReadings" WHERE "Id" = id $$;
            CREATE FUNCTION grid_name_of(owner text) RETURNS TABLE("Name" text) LANGUAGE sql STABLE AS $$ SELECT owner $$;
            CREATE FUNCTION grid_name_rows_of(owner text) RETURNS TABLE("Name" text, "Position" integer) LANGUAGE sql STABLE AS $$ SELECT owner, 1 $$;
            CREATE FUNCTION grid_readings_owned_by(owner text) RETURNS SETOF "GridReadings" LANGUAGE sql STABLE
                AS $$ SELECT * FROM "GridReadings" WHERE "Owner" = owner $$;
            """);

        if (data == Data.NotFinite)
        {
            foreach (var (id, x) in new[] { (1, "NaN"), (4, "-Infinity") })
            {
                var values = string.Join(", ", new[]
                {
                    "Own", "AsText", "AsNumeric", "AsFloat", "AsFloat53", "AsDomain", "Small", "SmallText", "SmallNumeric", "SmallFloat4",
                    "SmallDomain", "Level", "LevelText", "Light"
                }.Select(column => $"\"{column}\" = '{x}'"));
                // A range bound past the other is no range: -Infinity is the lower bound.
                var range = x == "NaN" ? "[0,NaN]" : "[-Infinity,0]";
                var set = "{1," + x + "}";
                var doc = "jsonb_set(jsonb_set(jsonb_set(jsonb_set(\"Doc\", '{Own}', '\"" + x + "\"'), '{Small}', '\"" + x + "\"'), "
                        + "'{Range}', '\"" + range + "\"'), '{Set}', '\"" + set + "\"')";
                var childDoc = "jsonb_set(jsonb_set(\"Doc\", '{Own}', '\"" + x + "\"'), '{Small}', '\"" + x + "\"')";
                await Execute(connectionString, 
                    $"UPDATE \"GridRows\" SET {values}, \"Arr\" = '{{{x}}}', \"SmallArr\" = '{{{x}}}', "
                  + $"\"RangeOwn\" = '{range}', \"RangeText\" = '{range}', \"RangeSame\" = '{range}', \"RangeCustom\" = '{range}', "
                  + $"\"SetOwn\" = '{set}', \"SetText\" = '{set}', \"SetCustom\" = '{set}', \"Doc\" = {doc} WHERE \"Id\" = {id}; "
                  + $"UPDATE \"GridChildren\" SET {values}, \"Doc\" = {childDoc} WHERE \"Id\" = {id}; "
                  + $"UPDATE \"GridDogs\" SET {values} WHERE \"Id\" = {id}; "
                  + $"UPDATE \"GridReadings\" SET {values} WHERE \"Id\" = {id};");
            }

            // The hidden row of every navigation holds a NaN: a statement that dropped the query filter would read it.
            await Execute(connectionString, """UPDATE "GridChildren" SET "Own" = 'NaN', "AsText" = 'NaN', "Small" = 'NaN' WHERE "Hidden" """);
        }
#pragma warning restore EF1002, EF1003

        return connectionString;
    }

    /// <summary>Runs SQL text as it is: EF Core's raw SQL reads braces as placeholders.</summary>
    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = true }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Copies the value columns onto a dog, which is not a <see cref="GridValues"/>.</summary>
    private sealed class GridDogValues : GridValues
    {
        public GridDog To(GridDog dog)
        {
            (dog.Own, dog.AsText, dog.AsNumeric, dog.AsFloat, dog.AsFloat53, dog.AsDomain) = (Own, AsText, AsNumeric, AsFloat, AsFloat53, AsDomain);
            (dog.Small, dog.SmallText, dog.SmallNumeric, dog.SmallFloat4, dog.SmallDomain) = (Small, SmallText, SmallNumeric, SmallFloat4, SmallDomain);
            (dog.Level, dog.LevelText, dog.Light) = (Level, LevelText, Light);
            (dog.Owner, dog.OwnerCi, dog.OwnerC, dog.OwnerDomain, dog.OwnerTyped) = (Owner, OwnerCi, OwnerC, OwnerDomain, OwnerTyped);
            return dog;
        }
    }
}
