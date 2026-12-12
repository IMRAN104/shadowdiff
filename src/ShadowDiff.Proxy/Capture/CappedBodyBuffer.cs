namespace ShadowDiff.Proxy.Capture;

/// <summary>
/// Bounded incremental byte buffer capped at <c>limit</c> bytes. Starts at no more than
/// <see cref="InitialBufferBytes"/>, grows up to <c>limit</c>, and releases its backing array
/// as soon as a write would exceed the cap.
/// </summary>
internal sealed class CappedBodyBuffer
{
    internal const int InitialBufferBytes = 16 * 1024;

    private readonly int _limit;
    private byte[]? _buffer;
    private int _written;

    public CappedBodyBuffer(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        _limit = limit;
    }

    public bool Overflowed { get; private set; }

    public ReadOnlyMemory<byte> WrittenMemory =>
        _buffer is null ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, _written);

    public bool TryAppend(ReadOnlySpan<byte> data)
    {
        if (Overflowed)
        {
            return false;
        }

        if (data.IsEmpty)
        {
            return true;
        }

        var needed = (long)_written + data.Length;
        if (needed > _limit)
        {
            Overflowed = true;
            _buffer = null;
            _written = 0;
            return false;
        }

        var buffer = EnsureCapacity((int)needed);
        data.CopyTo(buffer.AsSpan(_written));
        _written = (int)needed;
        return true;
    }

    private byte[] EnsureCapacity(int needed)
    {
        // needed <= _limit is guaranteed by TryAppend, so the buffer never exceeds the limit.
        var buffer = _buffer ?? new byte[Math.Min(_limit, InitialBufferBytes)];
        if (buffer.Length < needed)
        {
            var grown = new byte[(int)Math.Min(_limit, Math.Max((long)buffer.Length * 2, needed))];
            buffer.AsSpan(0, _written).CopyTo(grown);
            buffer = grown;
        }

        _buffer = buffer;
        return buffer;
    }
}
