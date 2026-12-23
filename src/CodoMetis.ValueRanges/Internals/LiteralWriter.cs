using System.Buffers;
using System.Runtime.CompilerServices;

namespace CodoMetis.ValueRanges.Internals;

/// <summary>
/// The scratch buffer a literal is written into on its way to a <c>TryFormat</c> destination: the caller's
/// stack buffer first, then arrays from the shared pool. The literal reaches the destination in one copy,
/// whole or not at all.
/// </summary>
/// <remarks>
/// <para>
/// Not straight into the destination, because whether the text fits is known only at its end, and a
/// destination that is too small has to be left as it was: a writer that finds out half way has already
/// overwritten it. A set element needs the detour anyway, since whether it is quoted is a question about its
/// whole text.
/// </para>
/// <para>
/// <paramref name="limit"/> is the destination's length, in chars or in bytes. No text that fits has more
/// chars than that (a char is at least one byte in UTF-8, a surrogate pair four), so the buffer never grows
/// past it, and an append that would need more answers <see langword="false"/>: the literal does not fit.
/// </para>
/// </remarks>
/// <param name="initial">The buffer to start with, on the caller's stack.</param>
/// <param name="limit">The length of the destination the literal is for.</param>
internal ref struct LiteralWriter(Span<char> initial, int limit)
{
    private Span<char> _buffer = initial;
    private char[]?    _rented;
    private int        _length;

    /// <summary>The number of chars written so far.</summary>
    internal readonly int Length => _length;

    /// <summary>The rest of the buffer, for a formatter to write into; <see cref="Advance"/> takes what it wrote.</summary>
    internal readonly Span<char> Free => _buffer[_length..];

    /// <summary>The text written since <paramref name="start"/>.</summary>
    internal readonly ReadOnlySpan<char> Written(int start) => _buffer[start.._length];

    internal void Advance(int charsWritten) => _length += charsWritten;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryAppend(char c)
    {
        var length = _length;
        if (length == _buffer.Length && !TryGrow()) return false;

        _buffer[length] = c;
        _length = length + 1;
        return true;
    }

    internal bool TryAppend(ReadOnlySpan<char> text)
    {
        while (!text.TryCopyTo(Free))
            if (!TryGrow()) return false;

        _length += text.Length;
        return true;
    }

    /// <summary>
    /// Puts the text written since <paramref name="start"/> into double quotes, with a backslash before each
    /// quote and backslash in it. In place, from the back.
    /// </summary>
    internal bool TryQuoteFrom(int start)
    {
        var added = 2;
        foreach (var c in _buffer[start.._length])
            if (c is '"' or '\\') added++;

        while (_buffer.Length - _length < added)
            if (!TryGrow()) return false;

        var write = _length + added;
        _buffer[--write] = '"';
        for (var read = _length - 1; read >= start; read--)
        {
            var c = _buffer[read];
            _buffer[--write] = c;
            if (c is '"' or '\\') _buffer[--write] = '\\';
        }

        _buffer[--write] = '"';
        _length += added;
        return true;
    }

    /// <summary>A larger buffer with the same text, or <see langword="false"/> when this one already holds all the destination could.</summary>
    internal bool TryGrow()
    {
        if (_buffer.Length >= limit) return false;

        var larger = ArrayPool<char>.Shared.Rent((int)Math.Min(2L * _buffer.Length, limit));
        _buffer[.._length].CopyTo(larger);
        Return();
        _buffer = _rented = larger;
        return true;
    }

    /// <summary>Copies the literal whole, or writes nothing and returns <see langword="false"/>.</summary>
    internal readonly bool TryCopyTo(Span<char> destination, out int charsWritten)
        => SpanLiteral.TryWrite(_buffer[.._length], destination, out charsWritten);

    /// <summary>Writes the literal as UTF-8 whole, or writes nothing and returns <see langword="false"/>.</summary>
    internal readonly bool TryCopyTo(Span<byte> utf8Destination, out int bytesWritten)
        => SpanLiteral.TryWriteUtf8(_buffer[.._length], utf8Destination, out bytesWritten);

    /// <summary>Gives a rented buffer back to the pool.</summary>
    internal void Return()
    {
        if (_rented is not { } rented) return;

        _rented = null;
        ArrayPool<char>.Shared.Return(rented);
    }
}
