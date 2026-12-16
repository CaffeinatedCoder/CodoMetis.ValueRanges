namespace CodoMetis.ValueRanges.EFCore.PostgreSQL.Tests;

/// <summary>
/// The SQL an empty captured collection of ranges or value sets reads no rows through.
/// </summary>
/// <remarks>
/// EF Core writes a table-less <c>SELECT NULL AS "Value" WHERE FALSE</c> for it (dotnet/efcore#37216), and the plugin casts
/// the bare <c>NULL</c> to the column's store type, since PostgreSQL types it as <c>text</c> otherwise and fails the operator
/// on it (#302).
/// </remarks>
internal static class EmptyCollectionSql
{
    /// <summary>
    /// The <c>FROM … WHERE …</c> of the subquery that reads no rows, as <c>ToQueryString</c> prints it with
    /// line breaks replaced by one space: the typed <c>NULL</c> is <c>NULL::<paramref name="storeType"/></c>,
    /// and <paramref name="predicate"/> is what reads it.
    /// </summary>
    public static string FromNoRows(string storeType, string predicate)
        => $"FROM (         SELECT NULL::{storeType} AS \"Value\"         WHERE FALSE     ) AS w     WHERE {predicate}";
}
