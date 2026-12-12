using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Shadowing;
using ShadowDiff.Proxy.Storage;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ShadowDiff.Proxy.Tests;

public class ConstructorGuardTests
{
    private static readonly RequestDelegate Next = _ => Task.CompletedTask;
    private static readonly ShadowMetrics Metrics = new();
    private static readonly ShadowQueue Queue = new(1, Metrics);
    private static readonly IOptions<ShadowDiffOptions> Options = MsOptions.Create(new ShadowDiffOptions
    {
        ShadowBaseUrl = "http://shadow.test",
    });

    [Fact]
    public void ShadowTeeMiddleware_guards_all_parameters_and_options_value()
    {
        var logger = NullLogger<ShadowTeeMiddleware>.Instance;
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(null!, Queue, Metrics, Options, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(Next, null!, Metrics, Options, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(Next, Queue, null!, Options, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(Next, Queue, Metrics, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(Next, Queue, Metrics, new NullValueOptions(), logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowTeeMiddleware(Next, Queue, Metrics, Options, null!));
    }

    [Fact]
    public void ShadowWorker_guards_all_parameters()
    {
        var client = new FakeShadowClient(_ => TestJobs.Json("{}"));
        var store = new InMemoryDiffStore();
        var logger = NullLogger<ShadowWorker>.Instance;
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(null!, client, store, Metrics, DiffRules.Default, TimeProvider.System, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, null!, store, Metrics, DiffRules.Default, TimeProvider.System, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, client, null!, Metrics, DiffRules.Default, TimeProvider.System, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, client, store, null!, DiffRules.Default, TimeProvider.System, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, client, store, Metrics, null!, TimeProvider.System, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, client, store, Metrics, DiffRules.Default, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new ShadowWorker(Queue, client, store, Metrics, DiffRules.Default, TimeProvider.System, null!));
    }

    [Fact]
    public void HttpShadowClient_guards_all_parameters_and_options_value()
    {
        var factory = new DummyFactory();
        var logger = NullLogger<HttpShadowClient>.Instance;
        Assert.Throws<ArgumentNullException>(() => new HttpShadowClient(null!, Options, logger));
        Assert.Throws<ArgumentNullException>(() => new HttpShadowClient(factory, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new HttpShadowClient(factory, new NullValueOptions(), logger));
        Assert.Throws<ArgumentNullException>(() => new HttpShadowClient(factory, Options, null!));
    }

    [Fact]
    public void ShadowQueue_options_constructor_guards_options_and_value()
    {
        Assert.Throws<ArgumentNullException>(() => new ShadowQueue(null!, Metrics));
        Assert.Throws<ArgumentNullException>(() => new ShadowQueue(new NullValueOptions(), Metrics));
        Assert.Throws<ArgumentNullException>(() => new ShadowQueue(Options, null!));
    }

    [Fact]
    public void Capturing_streams_guard_null_and_negative_arguments()
    {
        using var inner = new MemoryStream();
        Assert.Throws<ArgumentNullException>(() => new CapturingStream(null!, 16, () => true));
        Assert.Throws<ArgumentNullException>(() => new CapturingStream(inner, 16, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CapturingStream(inner, -1, () => true));
        Assert.Throws<ArgumentNullException>(() => new CapturingReadStream(null!, 16, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CapturingReadStream(inner, -1, null));
    }

    [Fact]
    public async Task Capturing_read_stream_flush_async_honors_cancellation()
    {
        using var inner = new MemoryStream();
        using var stream = new CapturingReadStream(inner, 16, null);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.FlushAsync(cts.Token));
    }

    private sealed class NullValueOptions : IOptions<ShadowDiffOptions>
    {
        public ShadowDiffOptions Value => null!;
    }

    private sealed class DummyFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
