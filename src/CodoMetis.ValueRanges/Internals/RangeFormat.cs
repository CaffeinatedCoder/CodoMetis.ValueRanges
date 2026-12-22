using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CodoMetis.ValueRanges.Core;

namespace CodoMetis.ValueRanges.Internals;

internal static class RangeFormat
{
    /// <summary>The range's <see cref="IFormattable.ToString(string, IFormatProvider)"/> text into <paramref name="destination"/>, whole or not at all.</summary>
    internal static bool TryFormat<TRange, T>(
        IRange<T> range, Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        charsWritten = 0;
        var literal = new LiteralWriter(stackalloc char[SpanLiteral.StackChars], destination.Length);
        try
        {
            return TryAppend<TRange, T>(ref literal, range, format, provider) && literal.TryCopyTo(destination, out charsWritten);
        }
        finally
        {
            literal.Return();
        }
    }

    /// <summary>The same text as UTF-8, whole or not at all.</summary>
    internal static bool TryFormat<TRange, T>(
        IRange<T> range, Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        bytesWritten = 0;
        var literal = new LiteralWriter(stackalloc char[SpanLiteral.StackChars], utf8Destination.Length);
        try
        {
            return TryAppend<TRange, T>(ref literal, range, format, provider) && literal.TryCopyTo(utf8Destination, out bytesWritten);
        }
        finally
        {
            literal.Return();
        }
    }

    /// <summary>
    /// Appends the range's literal: the text of <c>IRangeFactory</c>'s <c>ToString</c>, by its rule. No format
    /// asks for the literal, which is invariant whatever <paramref name="provider"/> is passed.
    /// </summary>
    internal static bool TryAppend<TRange, T>(
        ref LiteralWriter literal, IRange<T> range, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (format.IsEmpty) provider = CultureInfo.InvariantCulture;

        return range switch
        {
            IEmptyRange<T>    => literal.TryAppend("empty"),
            IInfinityRange<T> => literal.TryAppend("(,)"),
            IFiniteRange<T> f => literal.TryAppend(f.StartInclusive ? '[' : '(')
                              && TryAppendBound<TRange, T>(ref literal, f.Start, format, provider)
                              && literal.TryAppend(',')
                              && TryAppendBound<TRange, T>(ref literal, f.End, format, provider)
                              && literal.TryAppend(f.EndInclusive ? ']' : ')'),
            IUnboundedStartRange<T> us => literal.TryAppend("(,")
                                       && TryAppendBound<TRange, T>(ref literal, us.End, format, provider)
                                       && literal.TryAppend(us.EndInclusive ? ']' : ')'),
            IUnboundedEndRange<T> ue => literal.TryAppend(ue.StartInclusive ? '[' : '(')
                                     && TryAppendBound<TRange, T>(ref literal, ue.Start, format, provider)
                                     && literal.TryAppend(",)"),
            _ => throw new InvalidOperationException($"Unknown range variant: {range.GetType()}.")
        };
    }

    private static bool TryAppendBound<TRange, T>(
        ref LiteralWriter literal, T value, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        int written;
        while (!TRange.TryFormatValue(value, literal.Free, out written, format, provider))
            if (!literal.TryGrow()) return false;

        literal.Advance(written);
        return true;
    }

    // `provider` arrives through the IParsable signatures and is deliberately unused: the literal is
    // invariant (see ParseBound). Do not thread it back to the element parser.
    internal static TRange Parse<TRange, T>(ReadOnlySpan<char> s, IFormatProvider? provider)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        // Every refusal underneath, with its message, as a LiteralFormatException holding the whole input (#44).
        try
        {
            return ParseLiteral<TRange, T>(s);
        }
        catch (FormatException ex)
        {
            throw LiteralFormatException.For(ex, s, typeof(TRange));
        }
    }

    private static TRange ParseLiteral<TRange, T>(ReadOnlySpan<char> s)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        s = LiteralWhiteSpace.Trim(s);

        if (s.Equals("empty", StringComparison.OrdinalIgnoreCase))
            return TRange.Empty;

        if (s.Length < 3)
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range literal.");

        var startBracket = s[0];
        var endBracket   = s[^1];

        if (startBracket is not '[' and not '(')
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range literal.");
        if (endBracket is not ']' and not ')')
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range literal.");

        var startInclusive = startBracket == '[';
        var endInclusive   = endBracket   == ']';

        var inner    = s[1..^1];
        var position = 0;

        var startPart = ScanBound(inner, ref position, s);
        if (position == inner.Length || inner[position] != ',')
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range literal: missing comma after the lower bound.");

        position++;
        var endPart = ScanBound(inner, ref position, s);
        if (position != inner.Length)
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range literal: unexpected '{inner[position]}' in the upper bound.");

        return (startPart, endPart) switch
        {
            (null, null) => TRange.Infinite,
            (null, _)    => TRange.CreateUnboundedStart(ParseBound<TRange, T>(endPart,   s), endInclusive),
            (_,    null) => TRange.CreateUnboundedEnd  (ParseBound<TRange, T>(startPart, s), startInclusive),
            _            => Finite<TRange, T>(
                ParseBound<TRange, T>(startPart, s),
                ParseBound<TRange, T>(endPart,   s),
                startInclusive,
                endInclusive,
                s)
        };
    }

    /// <summary>
    /// A finite literal, refused when its lower bound is greater than its upper bound, as PostgreSQL's
    /// <c>range_in</c> refuses it (<c>range lower bound must be less than or equal to range upper
    /// bound</c>). Equal bounds that are not both inclusive are the empty range on both sides.
    /// </summary>
    /// <remarks>
    /// The comparison is of the bounds as written, before a discrete type closes them: <c>(1,2)</c>
    /// over integers is empty, not inverted, in PostgreSQL too. <see cref="IRangeFactory{TRange,T}.CreateFinite"/>
    /// keeps its own rule (inverted bounds are the empty range), because a factory call has computed
    /// bounds. Until 10.0.0 the literal went through that rule, so <c>[5,1)</c> read as <c>empty</c>
    /// and an inverted element vanished from a multirange literal, silently.
    /// </remarks>
    private static TRange Finite<TRange, T>(T start, T end, bool startInclusive, bool endInclusive, ReadOnlySpan<char> literal)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        if (start.CompareTo(end) > 0)
            throw new FormatException(
                $"The input string '{LiteralExcerpt.Of(literal)}' is not a valid range literal: "
              + "the lower bound is greater than the upper bound.");

        return TRange.CreateFinite(start, end, startInclusive, endInclusive);
    }

    /// <summary>
    /// One bound, read as PostgreSQL's <c>range_in</c> reads it: <see langword="null"/> when the bound
    /// is <em>absent</em> — the next character is the comma or the end — and its text otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only an absent bound is infinite. A quoted <c>""</c>, or a bound of only whitespace, is a
    /// present bound whose text is empty, which the element parser refuses for every type here — as
    /// PostgreSQL does (<c>invalid input syntax for type integer: ""</c>). Until 9.0.0 the bound was
    /// unquoted first and then tested for emptiness, so <c>["",5)</c> read as <c>(,4]</c>, silently.
    /// </para>
    /// <para>
    /// Within a bound, a double quote opens or closes a quoted section anywhere (<c>"1"2</c> is
    /// <c>12</c>), a doubled quote inside one is a literal quote, and a backslash takes the next
    /// character literally, inside quotes or out. An unquoted, unescaped comma, <c>)</c> or <c>]</c>
    /// ends the bound. Whitespace at either end of the bound text is dropped once the bound is read,
    /// whether it was quoted, escaped or neither: PostgreSQL keeps it all and hands it to the
    /// element's input function, and every input function behind these types strips it (measured
    /// for all seven range types, #45). That is ASCII whitespace only (<see cref="LiteralWhiteSpace"/>):
    /// a no-break space stays in the bound, where the element parser refuses it as PostgreSQL's does.
    /// Until 9.1.0 only unquoted whitespace was dropped, so <c>[" 2026-01-01",2026-02-01)</c> threw.
    /// </para>
    /// </remarks>
    private static string? ScanBound(ReadOnlySpan<char> inner, ref int position, ReadOnlySpan<char> literal)
    {
        var start    = position;
        var sb       = new StringBuilder();
        var inQuotes = false;

        while (position < inner.Length && (inQuotes || inner[position] is not (',' or ')' or ']')))
        {
            var c = inner[position++];

            if (c == '\\')
            {
                if (position == inner.Length)
                    throw new FormatException($"The input string '{LiteralExcerpt.Of(literal)}' is not a valid range literal: unterminated escape.");

                sb.Append(inner[position++]);
            }
            else if (c == '"')
            {
                if (!inQuotes)
                {
                    inQuotes = true;
                }
                else if (position < inner.Length && inner[position] == '"')
                {
                    sb.Append('"');
                    position++;
                }
                else
                {
                    inQuotes = false;
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        if (inQuotes)
            throw new FormatException($"The input string '{LiteralExcerpt.Of(literal)}' is not a valid range literal: unterminated quoted bound.");

        if (position == start) return null;

        return LiteralWhiteSpace.Trim(sb.ToString()).ToString();
    }

    /// <summary>
    /// A bound through the element parser, with its failure re-thrown as a bounded message. The
    /// element parser is not chained as the inner exception: the BCL's format error embeds the
    /// whole offending text, which is exactly what <see cref="LiteralExcerpt"/> exists to cut.
    /// Its reason survives as an excerpt. Overflow is left alone — the BCL message names the type,
    /// not the input.
    /// </summary>
    /// <remarks>
    /// Always the invariant culture, whatever provider the caller handed <c>Parse</c>: the literal is
    /// a wire format. Before 9.0.0 the provider reached the element parser, so <c>th-TH</c> read
    /// <c>2026-01-01</c> as a Buddhist-era date (Gregorian 1483) and <c>de-DE</c> read <c>1.5</c>
    /// as fifteen — silently.
    /// </remarks>
    private static T ParseBound<TRange, T>(ReadOnlySpan<char> part, ReadOnlySpan<char> literal)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        try
        {
            return TRange.ParseValue(part, CultureInfo.InvariantCulture);
        }
        // An element too large for its type is a refused literal too (#737): it escaped Parse and JSON bare.
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatException(
                $"The bound '{LiteralExcerpt.Of(part)}' in the range literal '{LiteralExcerpt.Of(literal)}' "
              + $"is not a valid {typeof(T).Name}: {LiteralExcerpt.Of(ex.Message)}");
        }
    }

    internal static bool TryParse<TRange, T>(
        ReadOnlySpan<char> s,
        IFormatProvider? provider,
        out TRange result)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
    {
        try
        {
            result = Parse<TRange, T>(s, provider);
            return true;
        }
        catch
        {
            result = TRange.Empty;
            return false;
        }
    }

    /// <summary>
    /// A literal read as one shape: the range it names when that range is a <typeparamref name="TVariant"/>,
    /// and a <see cref="FormatException"/> naming the shape it is otherwise. Behind every variant's
    /// <c>Parse</c> and its <c>TypeConverter</c>.
    /// </summary>
    internal static TVariant ParseVariant<TRange, T, TVariant>(string? s)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        where TVariant : class, TRange
    {
        try
        {
            var parsed = Parse<TRange, T>(s.AsSpan(), CultureInfo.InvariantCulture);

            return parsed as TVariant
                ?? throw new FormatException(
                       $"Cannot read '{LiteralExcerpt.Of(s.AsSpan())}' as {typeof(TRange).Name}.{typeof(TVariant).Name}: "
                     + $"the literal is a {parsed.GetType().Name}.");
        }
        catch (FormatException ex)
        {
            throw LiteralFormatException.For(ex, s.AsSpan(), typeof(TVariant));
        }
    }

    /// <summary>
    /// <see cref="ParseVariant{TRange,T,TVariant}"/> as a <c>TryParse</c>: <see langword="false"/> for
    /// a literal that does not parse or names another shape.
    /// </summary>
    /// <remarks>
    /// This is what binds a minimal-API parameter typed as one shape. Without it the binder found
    /// the union's inherited <c>TryParse</c>, which succeeds, and then could not assign its result
    /// to the parameter: a valid literal bound <see langword="null"/> and the request answered 200
    /// (#116).
    /// </remarks>
    internal static bool TryParseVariant<TRange, T, TVariant>(string? s, [NotNullWhen(true)] out TVariant? result)
        where TRange : IRangeFactory<TRange, T>
        where T : struct, IComparable<T>, IEquatable<T>
        where TVariant : class, TRange
    {
        if (TryParse<TRange, T>(s.AsSpan(), CultureInfo.InvariantCulture, out var parsed) && parsed is TVariant variant)
        {
            result = variant;
            return true;
        }

        result = null;
        return false;
    }

    /// <summary>
    /// Splits a range set literal such as <c>{[1,5],[7,10]}</c> into its component range literal strings.
    /// Returns an empty list for <c>{}</c>.
    /// </summary>
    internal static IReadOnlyList<string> SplitSetLiterals(ReadOnlySpan<char> s)
    {
        s = LiteralWhiteSpace.Trim(s);

        if (s.Length < 2 || s[0] != '{' || s[^1] != '}')
            throw new FormatException($"The input string '{LiteralExcerpt.Of(s)}' is not a valid range set literal.");

        var inner  = LiteralWhiteSpace.Trim(s[1..^1]);
        var result = new List<string>();

        if (inner.IsEmpty)
            return result;

        var depth    = 0;
        var start    = 0;
        var inQuotes = false;

        // Brackets and commas inside a quoted or escaped bound are bound text, not structure.
        for (var i = 0; i < inner.Length; i++)
        {
            switch (inner[i])
            {
                case '\\':
                    i++;
                    break;
                case '"':
                    inQuotes = !inQuotes;
                    break;
                case '[' or '(' when !inQuotes:
                    depth++;
                    break;
                case ']' or ')' when !inQuotes:
                    depth--;
                    break;
                case ',' when depth == 0 && !inQuotes:
                    result.Add(LiteralWhiteSpace.Trim(inner[start..i]).ToString());
                    start = i + 1;
                    break;
            }
        }

        result.Add(LiteralWhiteSpace.Trim(inner[start..]).ToString());
        return result;
    }
}
