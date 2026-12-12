namespace ShadowDiff.Proxy.Capture;

/// <summary>
/// Pass-through request stream: every read is served from the inner request body as the downstream
/// pipeline asks for it, and a copy of up to <c>limit</c> bytes is kept for the shadow replay. It is the
/// read-side counterpart of <see cref="CapturingStream"/>. Nothing is read ahead, nothing is spooled to disk,
/// and the inner stream never has to be seekable.
/// </summary>
/// <remarks>
/// The copy starts at no more than 16 KiB and grows with the bytes actually read, never beyond <c>limit</c>.
/// Each read passed to the inner stream is at most 64 KiB (a short read is always legal for a stream). Once the
/// body grows past the limit the copy is released and reads continue to pass through untouched.
/// </remarks>
internal sealed class CapturingReadStream : Stream
{
    internal const int InitialBufferBytes = 16 * 1024;
    internal const int MaxReadBytes = 64 * 1024;

    private readonly Stream _inner;
    private readonly int _limit;
    private readonly long? _declaredLength;
    private byte[]? _buffer;
    private bool _endOfStream;

    /// <summary>
    /// Wraps <paramref name="inner"/> without taking ownership; the host/YARP owns the request stream,
    /// so this wrapper intentionally leaves it open and does not override disposal.
    /// </summary>
    public CapturingReadStream(Stream inner, int limit, long? declaredLength)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _limit = limit;
        _declaredLength = declaredLength;
    }

    /// <summary>Total bytes handed to the downstream reader.</summary>
    public long BytesRead { get; private set; }

    /// <summary><see langword="true"/> if the body grew past the limit.</summary>
    public bool Overflowed { get; private set; }

    /// <summary>
    /// <see langword="true"/> when the whole body was read without overflowing, so
    /// <see cref="Captured"/> is exactly the request body. When a length was declared, the
    /// declared length is the contract: end of stream before it means the body ended early
    /// and the capture is incomplete. Without a declared length, end of stream is the only
    /// completion signal.
    /// </summary>
    public bool Completed => !Overflowed
        && (_declaredLength is { } length ? BytesRead == length : _endOfStream);

    /// <summary>The bytes captured so far; empty when nothing was read or the body overflowed.</summary>
    public ReadOnlyMemory<byte> Captured =>
        _buffer is null ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, (int)BytesRead);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var target = Clamp(buffer);
        var read = _inner.Read(target);
        Copy(target[..read], requested: target.Length);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var target = buffer.Length > MaxReadBytes ? buffer[..MaxReadBytes] : buffer;
        var read = await _inner.ReadAsync(target, cancellationToken).ConfigureAwait(false);
        Copy(target.Span[..read], requested: target.Length);
        return read;
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private static Span<byte> Clamp(Span<byte> buffer) => buffer.Length > MaxReadBytes ? buffer[..MaxReadBytes] : buffer;

    private void Copy(ReadOnlySpan<byte> data, int requested)
    {
        if (data.IsEmpty)
        {
            _endOfStream |= requested > 0;
            return;
        }

        var start = BytesRead;
        BytesRead += data.Length;
        if (Overflowed)
        {
            return;
        }

        if (BytesRead > _limit)
        {
            Overflowed = true;
            _buffer = null;
            return;
        }

        var buffer = EnsureCapacity((int)BytesRead);
        data.CopyTo(buffer.AsSpan((int)start));
    }

    private byte[] EnsureCapacity(int needed)
    {
        // needed <= _limit is guaranteed by the caller, so the buffer never exceeds the limit.
        var buffer = _buffer ?? new byte[Math.Min(_limit, InitialBufferBytes)];
        if (buffer.Length < needed)
        {
            var grown = new byte[(int)Math.Min(_limit, Math.Max((long)buffer.Length * 2, needed))];
            buffer.AsSpan().CopyTo(grown);
            buffer = grown;
        }

        _buffer = buffer;
        return buffer;
    }
}
