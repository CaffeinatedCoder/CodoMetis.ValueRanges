using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

// EF1001: IJsonConvertedValueReaderWriter is how EF Core asks a mapping's reader/writer for the one over its provider type.
#pragma warning disable EF1001

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>
/// Reads and writes a range, multirange or value set inside an EF Core JSON column (a complex or
/// owned type mapped with <c>ToJson()</c>) as a string holding the literal of its store type, always
/// invariant. That is the type's own <c>ToString()</c> literal except where the store differs: a
/// temporal value is written at the store's resolution (see remarks), and the <c>YearMonth</c> types
/// as the month-aligned dates their column holds.
/// </summary>
/// <remarks>
/// <para>
/// EF Core writes each property inside a JSON column through its type mapping's
/// <see cref="JsonValueReaderWriter"/>. The plugin's mappings had none, so
/// <c>SaveChanges</c> failed with a bare <see cref="NullReferenceException"/> from EF's own
/// update pipeline for any of these types inside a JSON column.
/// </para>
/// <para>
/// The literal is also what PostgreSQL reads for the column's store type, so a value extracted
/// from the document as text casts to <c>daterange</c>, <c>text[]</c> and so on.
/// </para>
/// <para>
/// A temporal type is written at the store's resolution, as Npgsql would bind it — microseconds,
/// truncated toward 2000-01-01, with the extremes as <c>-infinity</c> / <c>infinity</c> — so the
/// value a query casts out of the document is the value a parameter or a native column holds. The
/// per-type text comes from <see cref="Internal.StoreText{TValue}"/>, which is static for the reason
/// below. A date of year 0 or earlier is written in PostgreSQL's era form (<c>0006-03-01 BC</c>), which
/// is what the cast reads; the reader accepts it and the ISO text written before (#712).
/// </para>
/// <para>
/// Public because the Native AOT form of a compiled model (<c>dotnet ef dbcontext optimize
/// --nativeaot</c>) would re-create the reader/writer through <see cref="ConstructorExpression"/>, which
/// generated code must be able to reference. That form is not supported (#209): it fails to generate,
/// because the plugin's type mappings have no static <c>Default</c>, so this has never run (#547). The
/// standard compiled model carries no type mappings and never reads it.
/// </para>
/// </remarks>
/// <typeparam name="TValue">The range, multirange or value set type.</typeparam>
public sealed class LiteralJsonValueReaderWriter<TValue> : JsonValueReaderWriter<TValue>, IJsonConvertedValueReaderWriter
    where TValue : IFormattable, IParsable<TValue>
{
    private static readonly PropertyInfo InstanceProperty =
        typeof(LiteralJsonValueReaderWriter<TValue>).GetProperty(nameof(Instance))!;

    private LiteralJsonValueReaderWriter()
    {
    }

    /// <summary>The singleton instance.</summary>
    public static LiteralJsonValueReaderWriter<TValue> Instance { get; } = new();

    /// <inheritdoc />
    public override TValue FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
        => Internal.StoreText<TValue>.ParseDocument(DocumentText.Read<TValue>(ref manager));

    /// <inheritdoc />
    public override void ToJsonTyped(Utf8JsonWriter writer, TValue value)
        => writer.WriteStringValue(Internal.StoreText<TValue>.FormatDocument(value));

    /// <inheritdoc />
    public override Expression ConstructorExpression => Expression.Property(null, InstanceProperty);

    // What EF Core composes a consumer's converter over (#892, ProviderLiteralJsonValueReaderWriter).
    ValueConverter IJsonConvertedValueReaderWriter.Converter => Internal.StoreText<TValue>.Converter;

    JsonValueReaderWriter ICompositeJsonValueReaderWriter.InnerReaderWriter => Internal.StoreText<TValue>.ProviderDocument(this);
}
