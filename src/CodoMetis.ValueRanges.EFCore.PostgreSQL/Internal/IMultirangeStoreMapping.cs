namespace CodoMetis.ValueRanges.EntityFrameworkCore.PostgreSQL.Internal;

/// <summary>
/// Marks a mapping of this library that writes a list of Npgsql's ranges as one multirange: the range set mappings.
/// </summary>
/// <remarks>
/// On the 11 line the mappings say so with Npgsql's <c>INpgsqlRangeTypeMapping</c>, which EF Core 10's provider does
/// not have. <c>LastDateUpdateRefusal</c> reads it to tell a multirange from an array of ranges, which Npgsql's array
/// mapping writes from the same CLR type into a <c>daterange[]</c> column (#975). A mapping cloned for a consumer's
/// value converter keeps its class, and so the mark.
/// </remarks>
internal interface IMultirangeStoreMapping;
