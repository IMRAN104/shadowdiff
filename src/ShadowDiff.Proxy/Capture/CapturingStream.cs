namespace ShadowDiff.Proxy.Capture;

/// <summary>
/// Write-through response stream: every write goes to the client stream first, and a copy of up to
/// <c>limit</c> bytes is kept for the shadow comparison. Capture stops (and the copy is released) as
/// soon as the limit is exceeded or <c>shouldCapture</c> says the response is not worth keeping.
/// </summary>
internal sealed class CapturingStream : Stream
{
    private readonly Stream _inner;
    private readonly Func<bool> _shouldCapture;
    private readonly CappedBodyBuffer _buffer;
    private bool _decided;

    /// <summary>
    /// Wraps <paramref name="inner"/> without taking ownership; the host/YARP owns the response stream,
    /// so this wrapper intentionally leaves it open and does not override disposal.
    /// </summary>
    public CapturingStream(Stream inner, int limit, Func<bool> shouldCapture)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(shouldCapture);
        _inner = inner;
        _buffer = new CappedBodyBuffer(limit);
        _shouldCapture = shouldCapture;
    }

    /// <summary><see langword="true"/> if the body grew past the limit.</summary>
    public bool Overflowed => _buffer.Overflowed;

    /// <summary><see langword="true"/> if the first write found the response not capturable (e.g. not JSON).</summary>
    public bool Declined { get; private set; }

    /// <summary>The captured body; empty when nothing was written, declined or overflowed.</summary>
    public ReadOnlyMemory<byte> Captured => _buffer.WrittenMemory;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _inner.Write(buffer);
        Copy(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        Copy(buffer.Span);
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void Copy(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        if (!_decided)
        {
            // Headers are fixed by the first body write, so this is the earliest point the
            // content type is reliably known.
            _decided = true;
            Declined = !_shouldCapture();
        }

        if (Declined)
        {
            return;
        }

        _buffer.TryAppend(data);
    }
}
