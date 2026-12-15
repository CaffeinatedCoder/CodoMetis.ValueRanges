using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.Json;

namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Storage;

/// <summary>The text a range, range set or value set has inside a JSON document, as its reader finds it.</summary>
internal static class DocumentText
{
    /// <summary>
    /// The string <paramref name="manager"/> stands on. EF Core reads JSON <c>null</c> itself where the property is nullable
    /// and hands it over only for a required one, so it is refused here, in one message for every type (#789): a range's
    /// parser named an empty string the document does not hold, and the date types failed on it with a bare
    /// <see cref="NullReferenceException"/>, in the step that reads PostgreSQL's era form.
    /// </summary>
    internal static string Read<TValue>(ref Utf8JsonReaderManager manager)
        => manager.CurrentReader.TokenType != JsonTokenType.Null
               ? manager.CurrentReader.GetString()!
               : throw new InvalidOperationException(
                     $"The JSON document holds null where the model requires a value of type '{Name(typeof(TValue))}'. "
                   + "Write a value into the document, or make the property nullable.");

    private static string Name(Type type)
        => type.IsGenericType
               ? type.Name[..type.Name.IndexOf('`')] + "<" + string.Join(", ", type.GetGenericArguments().Select(Name)) + ">"
               : type.Name;
}
