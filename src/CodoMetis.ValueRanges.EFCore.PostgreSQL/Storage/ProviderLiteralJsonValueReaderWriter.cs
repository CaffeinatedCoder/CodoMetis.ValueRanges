using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

// EF1001: ICompositeJsonValueReaderWriter is how EF Core asks a mapping's reader/writer for the one over its provider type.
// EF9100: ConstructorExpression is experimental until EF Core's Native AOT form is, and reading one is how another is built.
#pragma warning disable EF1001, EF9100

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>
/// Reads and writes the literal <paramref name="literal"/> keeps in a JSON document, from and to the value the column
/// mapping's converter sends to Npgsql.
/// </summary>
/// <remarks>
/// <para>
/// A property of the consumer's own type converted to a <c>DateRange</c> gets the range mapping with the two converters
/// composed, <c>Stay -&gt; DateRange -&gt; NpgsqlRange&lt;DateOnly&gt;</c>, and EF Core wraps the mapping's JSON
/// reader/writer in one that runs the composed converter. Its inner one is therefore handed an
/// <c>NpgsqlRange&lt;DateOnly&gt;</c>, as EF Core's own converted mappings expect: there the reader/writer is already a
/// wrapper around one for the provider type, and EF Core takes that out first. The library's was typed by the range and
/// said nothing, so <c>SaveChanges</c> threw <see cref="InvalidCastException"/> (#892).
/// </para>
/// <para>
/// So each reader/writer of the library says what it is, an <see cref="IJsonConvertedValueReaderWriter"/> over this one.
/// The document holds the same text as for a property of the library's type.
/// </para>
/// </remarks>
/// <typeparam name="TValue">The range, range set or value set type.</typeparam>
/// <typeparam name="TProvider">What its mapping's converter makes of it.</typeparam>
internal sealed class ProviderLiteralJsonValueReaderWriter<TValue, TProvider>(
    JsonValueReaderWriter<TValue>   literal,
    ValueConverter<TValue, TProvider> converter
) : JsonValueReaderWriter<TProvider>
{
    /// <inheritdoc />
    public override TProvider FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
        => (TProvider)converter.ConvertToProvider(literal.FromJsonTyped(ref manager))!;

    /// <inheritdoc />
    public override void ToJsonTyped(Utf8JsonWriter writer, TProvider value)
        => literal.ToJsonTyped(writer, (TValue)converter.ConvertFromProvider(value)!);

    /// <inheritdoc />
    public override Expression ConstructorExpression
        => Expression.Convert(
               Expression.Property(
                   Expression.Convert(literal.ConstructorExpression, typeof(ICompositeJsonValueReaderWriter)),
                   nameof(ICompositeJsonValueReaderWriter.InnerReaderWriter)),
               typeof(JsonValueReaderWriter<TProvider>));
}
