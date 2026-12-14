using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Query;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// <c>Length</c> on <see cref="Float64Range"/> and <see cref="Float32Range"/> runs as SQL (#693): the IEEE
/// difference of the bounds, and <c>Infinity</c> where it overflows, which PostgreSQL raises as an error. Every
/// constant is typed as the element and written as <c>float8out</c> and <c>float4out</c> print it, so a
/// <c>float4range</c> is measured and compared in <c>real</c>. That the server's answers are memory's, bit for
/// bit, is <c>FloatLengthParityTests</c>' (integration) to show.
/// </summary>
[TestClass]
public sealed class FloatLengthTranslationTests
{
    private const string Halves8 =
        """greatest(upper(b."Score"), '1'::double precision) * '0.5'::double precision - least(lower(b."Score"), '-1'::double precision) * '0.5'::double precision""";

    private const string Float64Length =
        $"""
        CASE
            WHEN isempty(b."Score") THEN '0'::double precision
            WHEN {Halves8} >= '8.98846567431158e+307'::double precision AND {Halves8} <= '1.7976931348623157e+308'::double precision THEN 'Infinity'::double precision
            ELSE upper(b."Score") - lower(b."Score")
        END
        """;

    private const string Halves4 =
        """greatest(upper(b."Ratio"), '1'::real) * '0.5'::real - least(lower(b."Ratio"), '-1'::real) * '0.5'::real""";

    private const string Float32Length =
        $"""
        CASE
            WHEN isempty(b."Ratio") THEN '0'::real
            WHEN {Halves4} >= '1.7014118e+38'::real AND {Halves4} <= '3.4028235e+38'::real THEN 'Infinity'::real
            ELSE upper(b."Ratio") - lower(b."Ratio")
        END
        """;

    [TestMethod]
    public void FloatLength_InAProjection_IsTheDifference_InfinityWhereItOverflows()
    {
        using var context = new BandContext();

        var sql = context.Bands.Select(b => new { Score = b.Score.Length, Ratio = b.Ratio.Length }).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"SELECT {Float64Length} AS \"Score\", {Float32Length} AS \"Ratio\""));
    }

    [TestMethod]
    public void FloatLength_ComparedWithAConstant_ComparesWithATypedExactLiteral()
    {
        using var context = new BandContext();

        var sql = context.Bands.Where(b => b.Score.Length > 2.9802322387695312e-08 && b.Ratio.Length == 0.1f).Select(b => b.Id).ToQueryString();

        // '0.1'::real, not 0.1: PostgreSQL reads 0.1 as numeric and compares it with a real in float8, where it is
        // another number (#693).
        StringAssert.Contains(
            Normalize(sql),
            Normalize($"WHERE {Float64Length} > '2.9802322387695312e-08'::double precision AND {Float32Length} = '0.1'::real"));
    }

    [TestMethod]
    public void FloatLength_ComparedWithInfinity_IsTheInfinityMemoryAnswers()
    {
        using var context = new BandContext();

        var sql = context.Bands.Where(b => b.Score.Length == double.PositiveInfinity || b.Ratio.Length < float.PositiveInfinity)
                         .Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {Float64Length} = 'Infinity'::double precision OR {Float32Length} < 'Infinity'::real"));
    }

    [TestMethod]
    public void FloatLength_ComparedWithAParameter_BindsItAsTheElement()
    {
        using var context = new BandContext();
        var (wide, narrow) = (double.PositiveInfinity, 2.5f);

        var sql = context.Bands.Where(b => b.Score.Length == wide && b.Ratio.Length < narrow).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(sql), Normalize($"WHERE {Float64Length} = @wide AND {Float32Length} < @narrow"));
    }

    [TestMethod]
    public void FloatLength_ComparedWithNaN_IsRefused()
    {
        using var context = new BandContext();
        var (nan, nanf) = (double.NaN, float.NaN);

        foreach (var query in new[]
                 {
                     context.Bands.Where(b => b.Score.Length < nan).Select(b => b.Id),
                     context.Bands.Where(b => b.Ratio.Length < nanf).Select(b => b.Id),
                     context.Bands.Where(b => b.Score.Length < double.NaN).Select(b => b.Id)
                 })
        {
            var error = Assert.Throws<Exception>(() => query.ToQueryString());
            Assert.IsTrue(Chain(error).Any(ex => ex is ArgumentException && ex.Message.Contains("Length is compared with a number or an infinity only; got NaN.")),
                          error.ToString());
        }
    }

    [TestMethod]
    public void FloatLength_ComparedWithNaN_ThroughAWideningConversion_IsRefused()
    {
        // A float length compared with a double, or a double length with a float, is compared through a Convert EF Core
        // types as a plain double precision, so the length's mapping never reached the NaN (#734). The refusal names the
        // range type whose length it is, not the other operand's.
        using var context = new BandContext();
        var (nan, nanf, zero) = (double.NaN, float.NaN, 0.0);
        var values = new[] { double.NaN, 1.0 };

        foreach (var (range, query) in new (string, IQueryable<int>)[]
                 {
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < nan).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < double.NaN).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => nan >= b.Ratio.Length).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length == double.NaN).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => (double?)b.Ratio.Length + 0.0 < nan).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => -(b.Ratio.Length * 2.0) < nan).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length + nan < 1.0).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length + zero < nan).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < nanf).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length + 0.0 < nan).Select(b => b.Id)),
                     // A NaN chosen per row sits in a CASE or a COALESCE, on either side of the comparison (#788).
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < (b.Id > 0 ? nan : 1.0)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < (b.Id > 0 ? double.NaN : 1.0)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < (b.Id > 0 ? 1.0 : b.Id > -5 ? 2.0 : nan)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < (b.Weight ?? nan)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => ((double?)b.Ratio.Length ?? nan) > 1.0).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => (b.Id > 0 ? (double?)b.Ratio.Length : nan) > 1.0).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < (b.Id > 0 ? nanf : 1f)).Select(b => b.Id)),
                     // A NaN behind arithmetic on the other side, or an argument of Math.Max or Math.Min, is the value
                     // PostgreSQL then compares with (#793).
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < nan + b.Id).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < -(b.Id * nan)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < (b.Id > 0 ? nan + b.Id : 1.0)).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < nanf + b.Id).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => Math.Max(b.Ratio.Length!.Value, nan) > 1.0).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Min((double)b.Id, nan)).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => Math.Max(b.Score.Length!.Value, nan) > 1.0).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < Math.Max((double)b.Id, nan)).Select(b => b.Id)),
                     // A NaN behind any other function, or in a subquery, reaches the comparison too: the nodes it
                     // may sit under are not listed any more (#799).
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Abs(nan * b.Id)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Floor(nan + b.Id)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Round(nan + b.Id)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Sqrt(nan + b.Id)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => b.Ratio.Length < Math.Pow(nan, b.Id)).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < Math.Abs(nan * b.Id)).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < Math.Pow(b.Id, nan)).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < context.Bands.Max(o => nan + o.Id)).Select(b => b.Id)),
                     ("Float32Range", context.Bands.Where(b => Math.Abs((double)b.Ratio.Length!.Value) < nan).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => Math.Floor(b.Score.Length!.Value) < nan).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < values[b.Id % 4]).Select(b => b.Id)),
                     ("Float64Range", context.Bands.Where(b => b.Score.Length < values.Where(v => v > b.Id).Max()).Select(b => b.Id))
                 })
        {
            var error = Assert.Throws<Exception>(() => query.ToQueryString(), query.Expression.ToString());
            Assert.IsTrue(Chain(error).Any(ex => ex is ArgumentException
                                              && ex.Message.Contains($"A {range}.Length is compared with a number or an infinity only; got NaN.")),
                          $"{query.Expression}: {error}");
        }
    }

    [TestMethod]
    public void FloatLength_ComparedThroughAWideningConversion_WithANumber_StillTranslates()
    {
        using var context = new BandContext();
        var (wide, narrow) = (2.5, 2.5f);

        var sql = context.Bands.Where(b => b.Ratio.Length < wide || b.Ratio.Length > 0.1 || b.Score.Length < narrow).Select(b => b.Id).ToQueryString();

        // The widened comparison's operand is typed as the length meets it: a parameter, and a constant with the text
        // float8out prints, as for a double length (#693).
        StringAssert.Contains(Normalize(sql), "AS double precision) < @wide OR");
        StringAssert.Contains(Normalize(sql), "AS double precision) > '0.1'::double precision OR");
        StringAssert.Contains(Normalize(sql), "END < @p");
    }

    [TestMethod]
    public void FloatLength_ComparedThroughAWideningConversion_WithANumberChosenPerRow_StillTranslates()
    {
        using var context = new BandContext();
        var wide = 2.5;

        var sql = context.Bands.Where(b => b.Ratio.Length < (b.Id > 0 ? wide : 1.0) || b.Ratio.Length > (b.Weight ?? 0.1)).Select(b => b.Id).ToQueryString();

        // Each value the CASE or the COALESCE may return is typed as the length meets it, and a column stays as it is (#788).
        StringAssert.Contains(Normalize(sql), """AS double precision) < CASE WHEN b."Id" > 0 THEN @wide ELSE '1'::double precision END OR""");
        StringAssert.Contains(Normalize(sql), """AS double precision) > COALESCE(b."Weight", '0.1'::double precision)""");
    }

    [TestMethod]
    public void FloatLength_ComparedThroughAWideningConversion_WithANumberComputedPerRow_StillTranslates()
    {
        using var context = new BandContext();
        var wide = 2.5;

        var sql = context.Bands.Where(b => b.Ratio.Length < wide + b.Id || b.Ratio.Length > Math.Max((double)b.Id, 0.5) || Math.Min(b.Score.Length!.Value, wide) > 1.0)
                         .Select(b => b.Id).ToQueryString();

        // Each number the arithmetic or the function meets is typed as the length meets it, and a column stays as it is (#793).
        StringAssert.Contains(Normalize(sql), """AS double precision) < @wide + b."Id"::double precision OR""");
        StringAssert.Contains(Normalize(sql), """AS double precision) > GREATEST(b."Id"::double precision, '0.5'::double precision) OR""");
        StringAssert.Contains(Normalize(sql), """END, @wide) > '1'::double precision""");
    }

    [TestMethod]
    public void FloatLength_BesideAValueItIsNotComparedWith_LeavesThatValueItsMapping()
    {
        using var context = new BandContext();
        var wide = 1.5;

        // The NaN Npgsql writes for double.IsNaN is compared with the column, in a predicate of its own (#804).
        var isNaN = context.Bands.Where(b => (b.Score.Length > 1) == double.IsNaN(b.Scaled)
                                          || b.Ratio.Length > (double.IsNaN(b.Scaled) ? 1.0 : 3.0)).Select(b => b.Id).ToQueryString();
        StringAssert.Contains(Normalize(isNaN), """END = (b."Scaled" = 'NaN') OR""");
        StringAssert.Contains(Normalize(isNaN), """WHEN b."Scaled" = 'NaN' THEN '1'::double precision ELSE '3'::double precision END""");

        // A value compared with a converted property, in a CASE condition or a subquery's WHERE, is bound as the
        // column holds it: thousandths here. The CASE results are still typed as the length meets them.
        var condition = context.Bands.Where(b => b.Ratio.Length > (b.Scaled > 1.5 ? 1.0 : 3.0)
                                              || b.Score.Length > context.Bands.Count(o => o.Scaled > 2.5)).Select(b => b.Id).ToQueryString();
        StringAssert.Contains(Normalize(condition), """WHEN b."Scaled" > 1500.0 THEN '1'::double precision ELSE '3'::double precision END""");
        StringAssert.Contains(Normalize(condition), """WHERE b0."Scaled" > 2500.0)""");

        // A value that does reach the length, but took a property's mapping on the way, keeps that mapping.
        var result = context.Bands.Where(b => b.Ratio.Length > (b.Id > 0 ? b.Scaled : 1.5) || b.Score.Length > (b.Id > 0 ? b.Scaled : wide))
                            .Select(b => b.Id).ToQueryString();
        StringAssert.Contains(Normalize(result), """WHEN b."Id" > 0 THEN b."Scaled" ELSE 1500.0 END OR""");
        StringAssert.Contains(Normalize(result), """WHEN b."Id" > 0 THEN b."Scaled" ELSE @wide END""");
        StringAssert.Contains(result, "@wide='1500'");
    }

    [TestMethod]
    public void FloatLength_ComparedWithAValueWhoseMappingCannotBeChecked_IsRefused_NeverLeftAlone()
    {
        // No query is known to give a double the mapping of a property of another type, and the guard must not depend
        // on that: it left a double? property's mapping alone, and the NaN ran (#812).
        using var context = new BandContext();
        var source = context.GetService<IRelationalTypeMappingSource>();
        var number = source.FindMapping(typeof(double))!;
        var length = ValueRangesMemberTranslator.FloatLengthMapping(number, typeof(double))!;
        var guard  = new FloatLengthWidening.NaNGuard(source);

        var foreign = (RelationalTypeMapping)number.WithComposedConverter(new ValueConverter<decimal, double>(v => (double)v, v => (decimal)v));
        var error   = Assert.ThrowsExactly<InvalidOperationException>(() => guard.Guarded(foreign, length, typeof(double), length));
        StringAssert.Contains(error.Message, "A Float64Range.Length is compared with a value that took the type mapping of a Decimal property");

        // Every model type a float column can have is checked, and a number or a null still goes through the converter.
        foreach (var converter in new ValueConverter[]
                 {
                     new ValueConverter<double, double>(v => v * 1000, v => v / 1000),
                     new ValueConverter<double?, double?>(v => v * 1000, v => v / 1000),
                     new ValueConverter<float, double>(v => v * 1000, v => (float)(v / 1000)),
                     new ValueConverter<float?, double?>(v => v * 1000, v => (float?)(v / 1000))
                 })
        {
            var guarded = guard.Guarded((RelationalTypeMapping)number.WithComposedConverter(converter), length, converter.ModelClrType, length)!;
            Assert.AreEqual(1500d, guarded.Converter!.ConvertToProvider(1.5), converter.ModelClrType.ToString());
            Assert.IsNull(guarded.Converter!.ConvertToProvider(null), converter.ModelClrType.ToString());
            Assert.Throws<ArgumentException>(() => guarded.Converter!.ConvertToProvider(double.NaN), converter.ModelClrType.ToString());
        }
    }

    /// <summary>
    /// The check follows a column to the table it comes from, and the kinds of table are EF Core's and the provider's to
    /// add (#825). A new one counts every value in it until it is listed here with what <c>FloatLengthWidening</c> does
    /// with it, which is the moment to look at whether one of its columns deserves better.
    /// </summary>
    [TestMethod]
    public void EveryKindOfTable_IsFollowed_OrKnownToHoldNoValueOfTheApplications()
    {
        var known = new Dictionary<string, string>
        {
            ["SelectExpression"] = "followed to its projection", ["ValuesExpression"] = "followed to its rows or its parameter",
            ["UnionExpression"] = "followed in both arms", ["IntersectExpression"] = "followed in both arms", ["ExceptExpression"] = "followed in both arms",
            ["TableValuedFunctionExpression"] = "every argument counts", ["PgTableValuedFunctionExpression"] = "every argument counts",
            ["PgUnnestExpression"] = "every argument counts",
            ["TableExpression"] = "stored values", ["TpcTablesExpression"] = "the stored values of a hierarchy; every value in it counts",
            ["FromSqlExpression"] = "raw SQL, which docs/efcore.md excludes",
            ["InnerJoinExpression"] = "carries a table", ["LeftJoinExpression"] = "carries a table", ["RightJoinExpression"] = "carries a table",
            ["FullJoinExpression"] = "carries a table", ["CrossJoinExpression"] = "carries a table", ["CrossApplyExpression"] = "carries a table",
            ["OuterApplyExpression"] = "carries a table"
        };
        var found = new[] { typeof(TableExpressionBase).Assembly, typeof(NpgsqlDbContextOptionsBuilderExtensions).Assembly }
                   .SelectMany(assembly => assembly.GetTypes())
                   .Where(type => type.IsAssignableTo(typeof(TableExpressionBase)) && !type.IsAbstract)
                   .Select(type => type.Name)
                   .ToList();

        Assert.IsGreaterThanOrEqualTo(10, found.Count, "the discovery is broken");
        Assert.AreEqual("", string.Join(", ", found.Except(known.Keys)), "kinds of table nobody has looked at");
        Assert.AreEqual("", string.Join(", ", known.Keys.Except(found)), "kinds of table that are gone");
    }

    [TestMethod]
    public void FloatLength_ComparedWithAParameterUsedTwice_BindsItOnce()
    {
        using var context = new BandContext();
        var wide = 1.5;

        // The check is on every occurrence of the name, so the SQL still has one parameter per mapping (#813).
        var sql = context.Bands.Where(b => b.Scaled < wide && b.Score.Length < b.Scaled + wide).Select(b => b.Id).ToQueryString();

        Assert.AreEqual(1, sql.Split("-- @").Length - 1, sql);
        StringAssert.Contains(sql, "@wide='1500'");
    }

    [TestMethod]
    public void FloatLength_InANullTest_AndAnOrdering_IsTheSpan()
    {
        using var context = new BandContext();

        var filtered = context.Bands.Where(b => b.Score.Length == null || b.Ratio.Length == null).Select(b => b.Id).ToQueryString();
        var ordered  = context.Bands.OrderBy(b => b.Score.Length).ThenBy(b => b.Ratio.Length).Select(b => b.Id).ToQueryString();

        StringAssert.Contains(Normalize(filtered), Normalize($"WHERE {Float64Length} IS NULL OR {Float32Length} IS NULL"));
        StringAssert.Contains(Normalize(ordered), Normalize($"ORDER BY {Float64Length}, {Float32Length}"));
    }

    private static IEnumerable<Exception> Chain(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException) yield return exception;
    }

    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class Band
    {
        public int Id { get; set; }

        public Float64Range Score { get; set; } = Float64Range.Empty;

        public Float32Range Ratio { get; set; } = Float32Range.Empty;

        public double? Weight { get; set; }

        /// <summary>Stored as a <c>double precision</c> of thousandths, through a value converter.</summary>
        public double Scaled { get; set; }
    }

    private sealed class BandContext : DbContext
    {
        public DbSet<Band> Bands => Set<Band>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost;Database=design_time", npgsql => npgsql.UseValueRanges());

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresRange("float8range", "double precision").HasPostgresRange("float4range", "real");
            modelBuilder.Entity<Band>().Property(b => b.Scaled).HasConversion(v => v * 1000, v => v / 1000);
        }
    }
}
