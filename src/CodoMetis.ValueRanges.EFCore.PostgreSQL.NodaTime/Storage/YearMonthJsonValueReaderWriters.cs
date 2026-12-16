using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.NodaTime.Internal;
using CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;
using Microsoft.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodaTime;
using NpgsqlTypes;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.NodaTime.Storage;

// EF1001: the core plugin's `EntityFrameworkCore.*.Internal` namespace, which this satellite builds on by design,
// and EF Core's own IJsonConvertedValueReaderWriter, which it asks a mapping's reader/writer for.
#pragma warning disable EF1001

// The YearMonth types are stored month-aligned (daterange, datemultirange, date[]), so inside an
// EF Core JSON column they are written in that same date form rather than their own "2026-01"
// literal: EF queries into a document by extracting the text and casting it to the store type,
// and PostgreSQL cannot read "2026-01" as a date. Reads validate month alignment through the same
// conversions the column mappings use. Public because the Native AOT form of a compiled model
// (--nativeaot) would re-create them through ConstructorExpression. That form is not supported and
// fails to generate (#209), so this has never run (#547); the standard compiled model never reads it.

/// <summary>
/// Reads and writes a <see cref="YearMonthRange"/> inside an EF Core JSON column as the
/// month-aligned <c>daterange</c> literal its column mapping stores, e.g. <c>[2026-01-01,2026-07-01)</c>.
/// </summary>
public sealed class YearMonthRangeJsonValueReaderWriter : JsonValueReaderWriter<YearMonthRange>, IJsonConvertedValueReaderWriter
{
    private static readonly PropertyInfo InstanceProperty =
        typeof(YearMonthRangeJsonValueReaderWriter).GetProperty(nameof(Instance))!;

    private YearMonthRangeJsonValueReaderWriter()
    {
    }

    /// <summary>The singleton instance.</summary>
    public static YearMonthRangeJsonValueReaderWriter Instance { get; } = new();

    /// <inheritdoc />
    public override YearMonthRange FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
        => StoreText<LocalDateRange>.ParseDocument(DocumentText.Read<YearMonthRange>(ref manager)).ToYearMonthRange();

    /// <inheritdoc />
    public override void ToJsonTyped(Utf8JsonWriter writer, YearMonthRange value)
        => writer.WriteStringValue(StoreText<LocalDateRange>.FormatDocument(YearMonthRangeConversion.DateForm(value)));

    /// <inheritdoc />
    public override Expression ConstructorExpression => Expression.Property(null, InstanceProperty);

    // What EF Core composes a consumer's converter over (#892, ProviderLiteralJsonValueReaderWriter).
    private static readonly ValueConverter<YearMonthRange, NpgsqlRange<LocalDate>> ProviderConverter =
        new(model => YearMonthRangeConversion.ToProvider(model), provider => YearMonthRangeConversion.FromProvider(provider));

    ValueConverter IJsonConvertedValueReaderWriter.Converter => ProviderConverter;

    JsonValueReaderWriter ICompositeJsonValueReaderWriter.InnerReaderWriter
        => new ProviderLiteralJsonValueReaderWriter<YearMonthRange, NpgsqlRange<LocalDate>>(this, ProviderConverter);
}

/// <summary>
/// Reads and writes a <see cref="RangeSet{TRange,T}"/> of <see cref="YearMonthRange"/> inside an
/// EF Core JSON column as the month-aligned <c>datemultirange</c> literal its column mapping stores.
/// </summary>
public sealed class YearMonthRangeSetJsonValueReaderWriter : JsonValueReaderWriter<RangeSet<YearMonthRange, YearMonth>>, IJsonConvertedValueReaderWriter
{
    private static readonly PropertyInfo InstanceProperty =
        typeof(YearMonthRangeSetJsonValueReaderWriter).GetProperty(nameof(Instance))!;

    private YearMonthRangeSetJsonValueReaderWriter()
    {
    }

    /// <summary>The singleton instance.</summary>
    public static YearMonthRangeSetJsonValueReaderWriter Instance { get; } = new();

    /// <inheritdoc />
    public override RangeSet<YearMonthRange, YearMonth> FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
        => RangeSet<YearMonthRange, YearMonth>.From(
               StoreText<RangeSet<LocalDateRange, LocalDate>>.ParseDocument(DocumentText.Read<RangeSet<YearMonthRange, YearMonth>>(ref manager))
                                                  .Select(range => range.ToYearMonthRange()));

    /// <inheritdoc />
    public override void ToJsonTyped(Utf8JsonWriter writer, RangeSet<YearMonthRange, YearMonth> value)
        => writer.WriteStringValue(StoreText<RangeSet<LocalDateRange, LocalDate>>.FormatDocument(YearMonthRangeConversion.DateForm(value)));

    /// <inheritdoc />
    public override Expression ConstructorExpression => Expression.Property(null, InstanceProperty);

    // What EF Core composes a consumer's converter over (#892, ProviderLiteralJsonValueReaderWriter).
    private static readonly ValueConverter<RangeSet<YearMonthRange, YearMonth>, NpgsqlRange<LocalDate>[]> ProviderConverter =
        new(model => YearMonthRangeConversion.ToProvider(model), provider => YearMonthRangeConversion.SetFromProvider(provider));

    ValueConverter IJsonConvertedValueReaderWriter.Converter => ProviderConverter;

    JsonValueReaderWriter ICompositeJsonValueReaderWriter.InnerReaderWriter
        => new ProviderLiteralJsonValueReaderWriter<RangeSet<YearMonthRange, YearMonth>, NpgsqlRange<LocalDate>[]>(this, ProviderConverter);
}

/// <summary>
/// Reads and writes a <see cref="YearMonthSet"/> inside an EF Core JSON column as the
/// first-of-month <c>date[]</c> literal its column mapping stores, e.g. <c>{2026-01-01,2026-06-01}</c>.
/// </summary>
public sealed class YearMonthSetJsonValueReaderWriter : JsonValueReaderWriter<YearMonthSet>, IJsonConvertedValueReaderWriter
{
    private static readonly PropertyInfo InstanceProperty =
        typeof(YearMonthSetJsonValueReaderWriter).GetProperty(nameof(Instance))!;

    private YearMonthSetJsonValueReaderWriter()
    {
    }

    /// <summary>The singleton instance.</summary>
    public static YearMonthSetJsonValueReaderWriter Instance { get; } = new();

    /// <inheritdoc />
    public override YearMonthSet FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
        => YearMonthSet.From(
               StoreText<LocalDateSet>.ParseDocument(DocumentText.Read<YearMonthSet>(ref manager))
                           .Values.Select(YearMonthSetTypeDefinition.FromPrimitive));

    /// <inheritdoc />
    public override void ToJsonTyped(Utf8JsonWriter writer, YearMonthSet value)
        => writer.WriteStringValue(
               StoreText<LocalDateSet>.FormatDocument(LocalDateSet.From(value.Values.Select(YearMonthSetTypeDefinition.ToPrimitive))));

    /// <inheritdoc />
    public override Expression ConstructorExpression => Expression.Property(null, InstanceProperty);

    // What EF Core composes a consumer's converter over (#892, ProviderLiteralJsonValueReaderWriter).
    ValueConverter IJsonConvertedValueReaderWriter.Converter => StoreText<YearMonthSet>.Converter;

    JsonValueReaderWriter ICompositeJsonValueReaderWriter.InnerReaderWriter => StoreText<YearMonthSet>.ProviderDocument(this);
}
