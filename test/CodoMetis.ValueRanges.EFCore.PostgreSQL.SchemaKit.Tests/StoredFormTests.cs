using CodoMetis.EFCore.SchemaKit;
using CodoMetis.EFCore.SchemaKit.PostgreSQL;
using Consumer.Migrations.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit.Tests;

/// <summary>
/// What a constraint declared with <c>Overlaps</c> leaves in a consumer's model snapshot (#1141). The stored
/// key and value are SchemaKit's file format, and the satellite pins one SchemaKit preview: when the pin
/// moves, a project that updates must scaffold nothing for the constraints it already has.
/// </summary>
/// <remarks>
/// <c>StoredByPreview5.cs</c> is the snapshot <c>migrations add</c> wrote for <see cref="StoredContext"/> with
/// <c>CodoMetis.ValueRanges.EFCore.PostgreSQL.SchemaKit</c> 11.0.0-preview.6 from nuget.org, which pins
/// SchemaKit 11.0.0-preview.5. The pin at preview.6 wrote the same, but for the migration's id. It is
/// evidence and is never edited: a difference is a change of the stored form, to read in SchemaKit's
/// changelog before the pin moves. No database is involved.
/// </remarks>
[TestClass]
public sealed class StoredFormTests
{
    private const string Key = "CodoMetis:Pg.Exclusion:";

    /// <summary>One for each of the 26 range and range set types, and the four other forms of <see cref="StoredContext"/>.</summary>
    private static readonly int Constraints = ValueRangesOverlapsSurfaceTests.RangeTypes.Count + ValueRangesOverlapsSurfaceTests.RangeSetTypes.Count + 4;

    [TestMethod]
    public void TheStoredModel_HasAConstraint_OverEveryRangeAndRangeSetType()
    {
        var expected = ValueRangesOverlapsSurfaceTests.RangeTypes.Concat(ValueRangesOverlapsSurfaceTests.RangeSetTypes).Select(type => type.Name);
        var columns  = typeof(StoredSpan).GetProperties().Where(p => p.PropertyType.Namespace == typeof(DateRange).Namespace).Select(p => p.PropertyType.Name);

        CollectionAssert.AreEquivalent(expected.ToList(), columns.ToList());
    }

    [TestMethod]
    public void EachConstraint_IsStored_AsTheEarlierPinStoredIt()
    {
        using var context = new StoredContext();
        var stored  = Declarations(new StoredContextModelSnapshot().Model);
        var current = Declarations(DesignTimeModel(context));

        Assert.HasCount(Constraints, stored);
        CollectionAssert.AreEqual(stored, current,
            $"Only in the snapshot:{Environment.NewLine}{string.Join(Environment.NewLine, stored.Except(current))}{Environment.NewLine}"
          + $"Only in the model:{Environment.NewLine}{string.Join(Environment.NewLine, current.Except(stored))}");
    }

    [TestMethod]
    public void AModel_AndTheSnapshotOfTheEarlierPin_DifferInNothing()
    {
        using var context = new StoredContext();
        var stored  = context.GetService<IModelRuntimeInitializer>()
                             .Initialize(new StoredContextModelSnapshot().Model, designTime: true, validationLogger: null).GetRelationalModel();
        var current = DesignTimeModel(context).GetRelationalModel();
        var differ  = context.GetService<IMigrationsModelDiffer>();

        // The control: from nothing, this differ creates every constraint, so its silence below says something.
        var created = differ.GetDifferences(null, stored);
        Assert.AreEqual(Constraints, Statements(created).Count(sql => sql.Contains("EXCLUDE USING gist", StringComparison.Ordinal)));

        AssertNone(differ.GetDifferences(stored, current), "Up, snapshot to model");
        AssertNone(differ.GetDifferences(current, stored), "Down, model to snapshot");

        static void AssertNone(IReadOnlyList<MigrationOperation> operations, string direction)
            => Assert.AreEqual(0, operations.Count, $"{direction}: {string.Join(", ", operations.Select(o => o.GetType().Name))}{Environment.NewLine}{string.Join(Environment.NewLine, Statements(operations))}");
    }

    /// <summary>
    /// The typed form is nothing but SchemaKit's own declaration: written as SchemaKit's records, each
    /// constraint is stored under the same key with the same value.
    /// </summary>
    [TestMethod]
    public void EachConstraint_IsStored_AsSchemaKitsRecordsAre()
    {
        using var typed   = new StoredContext();
        using var records = new RecordsContext();

        // The two with a condition are not written as records: their condition is SchemaKit's own part.
        var expected = Declarations(DesignTimeModel(records));
        Assert.HasCount(Constraints - 2, expected);
        CollectionAssert.AreEqual(expected, Declarations(DesignTimeModel(typed)).Where(line => !line.Contains("\"where\"", StringComparison.Ordinal)).ToList());
    }

    private static IModel DesignTimeModel(DbContext context) => context.GetService<IDesignTimeModel>().Model;

    /// <summary>Key and value of every stored exclusion constraint, in the order of the keys.</summary>
    private static List<string> Declarations(IModel model)
        => [.. model.GetEntityTypes().Single().GetAnnotations()
                    .Where(annotation => annotation.Name.StartsWith(Key, StringComparison.Ordinal))
                    .Select(annotation => $"{annotation.Name} = {annotation.Value}")
                    .Order(StringComparer.Ordinal)];

    private static IEnumerable<string> Statements(IEnumerable<MigrationOperation> operations)
        => operations.OfType<SqlOperation>().Select(operation => operation.Sql);

    /// <summary>The constraints of <see cref="StoredContext"/> that have no condition, written as SchemaKit's records.</summary>
    private sealed class RecordsContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=unused", npgsql =>
            {
                npgsql.UseValueRangesNodaTime();
                npgsql.UseSchemaKit();
            });

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            EntityTypeBuilder<StoredSpan> span = modelBuilder.Entity<StoredSpan>();

            span.DeclarePostgresUnchecked(
            [
                .. typeof(StoredSpan).GetProperties()
                                     .Where(p => p.PropertyType.Namespace == typeof(DateRange).Namespace)
                                     .Select(p => Gist(StoredContext.Name(p.Name), Column(nameof(StoredSpan.RoomId), "="), Column(p.Name, "&&"))),
                Gist(null, Column(nameof(StoredSpan.DateRange), "&&")),
                Gist("ex_day_and_hours", Column(nameof(StoredSpan.DateRange), "&&"), Column(nameof(StoredSpan.TimeRange), "&&"))
            ]);
        }

        private static PgExclusion.Gist Gist(string? name, params ExclusionElement[] elements) => new([.. elements]) { Name = name };

        private static ExclusionElement Column(string path, string @operator) => new(new KeyTarget.Column(path), new ExclusionOperator(@operator));
    }
}
