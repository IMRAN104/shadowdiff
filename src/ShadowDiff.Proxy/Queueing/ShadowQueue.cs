using System.Threading.Channels;
using Microsoft.Extensions.Options;
using ShadowDiff.Proxy.Options;

namespace ShadowDiff.Proxy.Queueing;

/// <summary>
/// Bounded hand-off between the request path (many writers) and <c>ShadowWorker</c> (one reader).
/// </summary>
/// <remarks>
/// <para>
/// The channel uses <see cref="BoundedChannelFullMode.DropWrite"/>: when it is full the newest job is
/// discarded, so the primary path never waits on the shadow side. Shedding the newest (rather than the
/// oldest) keeps already-queued work valid and costs nothing on the hot path.
/// </para>
/// <para>
/// In DropWrite mode <see cref="ChannelWriter{T}.TryWrite"/> returns <see langword="true"/> even for a dropped
/// item, so drops are detected through the channel's <c>itemDropped</c> callback, which the runtime invokes
/// synchronously inside <c>TryWrite</c>. The callback is the source of truth for the Dropped counter; a
/// thread-static marker lets <see cref="TryEnqueue"/> also report the outcome to its caller.
/// </para>
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "It is a queue; the name is part of the design vocabulary.")]
public sealed class ShadowQueue
{
    [ThreadStatic]
    private static ShadowJob? t_lastDropped;

    private readonly Channel<ShadowJob> _channel;
    private readonly ShadowMetrics _metrics;

    public ShadowQueue(IOptions<ShadowDiffOptions> options, ShadowMetrics metrics)
        : this(ExtractCapacity(options), metrics)
    {
    }

    public ShadowQueue(int capacity, ShadowMetrics metrics)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentNullException.ThrowIfNull(metrics);

        _metrics = metrics;
        Capacity = capacity;
        _channel = Channel.CreateBounded<ShadowJob>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            },
            OnItemDropped);
    }

    public int Capacity { get; }

    /// <summary>Jobs currently buffered.</summary>
    public int Count => _channel.Reader.Count;

    public ChannelReader<ShadowJob> Reader => _channel.Reader;

    /// <summary>
    /// Offers a job without waiting. Returns <see langword="false"/> if the queue was full (job dropped and
    /// counted) or has been completed.
    /// </summary>
    public bool TryEnqueue(ShadowJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        t_lastDropped = null;
        if (!_channel.Writer.TryWrite(job))
        {
            // Only after Complete(): the channel is closed, not full.
            return false;
        }

        if (ReferenceEquals(t_lastDropped, job))
        {
            t_lastDropped = null;
            return false;
        }

        _metrics.Enqueued();
        return true;
    }

    /// <summary>Stops accepting jobs; the reader drains what is buffered and then completes.</summary>
    public void Complete() => _channel.Writer.TryComplete();

    private static int ExtractCapacity(IOptions<ShadowDiffOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value ?? throw new ArgumentNullException(nameof(options));
        return value.QueueCapacity;
    }

    private void OnItemDropped(ShadowJob job)
    {
        t_lastDropped = job;
        _metrics.Dropped();
    }
}
