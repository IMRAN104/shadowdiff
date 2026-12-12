using ShadowDiff.Proxy.Queueing;

namespace ShadowDiff.Proxy.Tests;

public class ShadowQueueTests
{
    [Fact]
    public void Accepts_jobs_up_to_capacity_and_counts_them()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(3, metrics);

        for (var i = 0; i < 3; i++)
        {
            Assert.True(queue.TryEnqueue(TestJobs.Get($"/orders/{i}")));
        }

        Assert.Equal(3, queue.Count);
        Assert.Equal(3, metrics.Snapshot().ShadowJobsEnqueued);
        Assert.Equal(0, metrics.Snapshot().Dropped);
    }

    [Fact]
    public void Full_queue_rejects_further_jobs_and_counts_drops()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(2, metrics);
        queue.TryEnqueue(TestJobs.Get("/a"));
        queue.TryEnqueue(TestJobs.Get("/b"));

        Assert.False(queue.TryEnqueue(TestJobs.Get("/c")));
        Assert.False(queue.TryEnqueue(TestJobs.Get("/d")));

        var counters = metrics.Snapshot();
        Assert.Equal(2, counters.ShadowJobsEnqueued);
        Assert.Equal(2, counters.Dropped);
        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void Drop_write_keeps_the_oldest_jobs()
    {
        var queue = new ShadowQueue(2, new ShadowMetrics());
        queue.TryEnqueue(TestJobs.Get("/first"));
        queue.TryEnqueue(TestJobs.Get("/second"));
        queue.TryEnqueue(TestJobs.Get("/third"));

        Assert.True(queue.Reader.TryRead(out var a));
        Assert.True(queue.Reader.TryRead(out var b));
        Assert.False(queue.Reader.TryRead(out _));
        Assert.Equal("/first", a!.Path);
        Assert.Equal("/second", b!.Path);
    }

    [Fact]
    public void Draining_frees_capacity_again()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(1, metrics);
        queue.TryEnqueue(TestJobs.Get("/a"));
        Assert.False(queue.TryEnqueue(TestJobs.Get("/b")));

        Assert.True(queue.Reader.TryRead(out _));

        Assert.True(queue.TryEnqueue(TestJobs.Get("/c")));
        Assert.Equal(2, metrics.Snapshot().ShadowJobsEnqueued);
        Assert.Equal(1, metrics.Snapshot().Dropped);
    }

    [Fact]
    public async Task Concurrent_writers_on_a_full_queue_never_block_and_every_job_is_accounted_for()
    {
        const int capacity = 10;
        const int writers = 8;
        const int perWriter = 5_000;
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(capacity, metrics);
        var accepted = 0;

        // No reader: once full, every write must return immediately with false.
        var tasks = Enumerable.Range(0, writers).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < perWriter; i++)
            {
                if (queue.TryEnqueue(TestJobs.Get($"/w{w}/{i}")))
                {
                    Interlocked.Increment(ref accepted);
                }
            }
        }));
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        var counters = metrics.Snapshot();
        Assert.Equal(capacity, accepted);
        Assert.Equal(capacity, counters.ShadowJobsEnqueued);
        Assert.Equal((writers * perWriter) - capacity, counters.Dropped);
        Assert.Equal(capacity, queue.Count);
    }

    [Fact]
    public void Completed_queue_rejects_without_counting_a_drop()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(5, metrics);
        queue.Complete();

        Assert.False(queue.TryEnqueue(TestJobs.Get()));
        Assert.Equal(0, metrics.Snapshot().Dropped);
        Assert.Equal(0, metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public void Capacity_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShadowQueue(0, new ShadowMetrics()));
    }

    [Fact]
    public void Null_metrics_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new ShadowQueue(1, null!));
    }

    [Fact]
    public void Null_options_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(
            () => new ShadowQueue((Microsoft.Extensions.Options.IOptions<ShadowDiff.Proxy.Options.ShadowDiffOptions>)null!, new ShadowMetrics()));
    }

    [Fact]
    public async Task Completed_queue_still_drains_buffered_jobs_then_completes_the_reader()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(5, metrics);
        var first = TestJobs.Get("/orders/1");
        var second = TestJobs.Get("/orders/2");
        Assert.True(queue.TryEnqueue(first));
        Assert.True(queue.TryEnqueue(second));

        queue.Complete();

        Assert.False(queue.TryEnqueue(TestJobs.Get("/orders/3")));
        Assert.True(queue.Reader.TryRead(out var drainedFirst));
        Assert.Same(first, drainedFirst);
        Assert.True(queue.Reader.TryRead(out var drainedSecond));
        Assert.Same(second, drainedSecond);
        Assert.False(await queue.Reader.WaitToReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, metrics.Snapshot().ShadowJobsEnqueued);
        Assert.Equal(0, metrics.Snapshot().Dropped);
    }

    [Fact]
    public void Metrics_reject_negative_diff_counts()
    {
        var metrics = new ShadowMetrics();
        Assert.Throws<ArgumentOutOfRangeException>(() => metrics.Completed(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => metrics.Truncated(-1));
        Assert.Equal(0, metrics.Snapshot().Completed);
        Assert.Equal(0, metrics.Snapshot().Truncated);
        Assert.Equal(0, metrics.Snapshot().TotalDiffs);
    }
}
