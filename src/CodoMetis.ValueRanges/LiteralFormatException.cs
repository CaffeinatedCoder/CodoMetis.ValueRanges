namespace CodoMetis.ValueRanges;

/// <summary>
/// A literal of a range, a range set or a value set that could not be read: by <c>Parse</c>, by the JSON
/// converters (as the <see cref="Exception.InnerException"/> of their <c>JsonException</c>) and by the type
/// converters. It is a <see cref="FormatException"/>, so every <c>catch (FormatException)</c> still catches it.
/// </summary>
/// <remarks>
/// <para>
/// The message names at most 64 characters of the input, so a hostile megabyte never becomes a megabyte in
/// every log. <see cref="Input"/> holds all of it, for a caller that stores it somewhere bounded or looks for
/// the bad character itself. Logging it is that caller's decision.
/// </para>
/// <para>
/// Only the library throws it, so its message and its <see cref="Input"/> always describe the same refusal.
/// The refusal of the element or bound underneath, when there was one, is its
/// <see cref="Exception.InnerException"/>.
/// </para>
/// </remarks>
public sealed class LiteralFormatException : FormatException
{
    internal LiteralFormatException(string input, Type targetType, string message, Exception innerException)
        : base(message, innerException)
    {
        Input      = input;
        TargetType = targetType;
    }

    /// <summary>The whole rejected input, as it was handed to <c>Parse</c>, a JSON reader or a type converter.</summary>
    public string Input { get; }

    /// <summary>
    /// The type the input was read as: <c>DateRange</c>, <c>DateRange.Finite</c>, <c>Int32RangeSet</c>,
    /// <c>StringSet</c>, <c>Int32Set&lt;OrderId&gt;</c>, ….
    /// </summary>
    public Type TargetType { get; }

    /// <summary>
    /// <paramref name="refusal"/> as a <see cref="LiteralFormatException"/> for <paramref name="targetType"/>,
    /// with its message, unless it already is one for that type.
    /// </summary>
    internal static LiteralFormatException For(FormatException refusal, ReadOnlySpan<char> input, Type targetType)
        => refusal is LiteralFormatException literal && literal.TargetType == targetType
               ? literal
               : new LiteralFormatException(input.ToString(), targetType, refusal.Message, refusal);
}
