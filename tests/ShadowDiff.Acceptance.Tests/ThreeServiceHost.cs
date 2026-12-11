extern alias LegacyApi;
extern alias RewriteApi;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShadowDiff.Proxy.Dashboard;
using ShadowDiff.Proxy.Shadowing;
using Yarp.ReverseProxy.Forwarder;

namespace ShadowDiff.Acceptance.Tests;

/// <summary>How the rewrite side behaves for a given acceptance run.</summary>
internal enum RewriteMode
{
    /// <summary>The real RewriteApi answers every shadow request.</summary>
    Up,

    /// <summary>The rewrite is unreachable: every shadow send fails like a refused connection.</summary>
    Down,
}

/// <summary>
/// In-process acceptance host: the real demo LegacyApi and RewriteApi programs and the real ShadowDiff.Proxy
/// program, each hosted by <see cref="WebApplicationFactory{TEntryPoint}"/> on a TestServer, wired together with
/// in-memory transports only. This is not a Docker run: no containers, no sockets, no fixed ports.
/// <list type="bullet">
/// <item>The proxy's YARP forwarder uses the legacy TestServer handler (custom <see cref="IForwarderHttpClientFactory"/>).</item>
/// <item>The named <c>shadow</c> HttpClient uses the rewrite TestServer handler (<c>ConfigurePrimaryHttpMessageHandler</c>).</item>
/// </list>
/// Slow-body route: the demo apps are not edited. A delegating handler on the rewrite side
/// (<see cref="StallingBodyHandler"/>) lets the real RewriteApi answer, then returns its headers and a first chunk
/// and stalls the rest of the body for any request carrying <see cref="StallQueryMarker"/>.
/// </summary>
internal sealed class ThreeServiceHost : IAsyncDisposable
{
    public const string DiagnosticsKey = "acceptance-diagnostics-key";

    /// <summary>Query marker that makes the rewrite side stall its response body.</summary>
    public const string StallQueryMarker = "acceptance-stall=1";

    public static readonly TimeSpan StallDuration = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions StatsJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly WebApplicationFactory<LegacyApi::Program> _legacy;
    private readonly WebApplicationFactory<RewriteApi::Program> _rewrite;
    private readonly WebApplicationFactory<global::Program> _proxy;

    public ThreeServiceHost(RewriteMode mode, TimeSpan shadowTimeout)
    {
        _legacy = new WebApplicationFactory<LegacyApi::Program>();
        _rewrite = new WebApplicationFactory<RewriteApi::Program>();

        // Force both upstream TestServers to start before the proxy needs their handlers.
        var legacyServer = _legacy.Server;
        var rewriteServer = _rewrite.Server;

        _proxy = new WebApplicationFactory<global::Program>().WithWebHostBuilder(web =>
        {
            web.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Host names are placeholders: both transports are in-memory handlers, nothing is resolved.
                ["ReverseProxy:Clusters:legacy:Destinations:d1:Address"] = "http://legacy.acceptance/",
                ["ShadowDiff:ShadowBaseUrl"] = "http://rewrite.acceptance/",
                ["ShadowDiff:ShadowTimeout"] = shadowTimeout.ToString("c"),
                ["ShadowDiff:DiagnosticsKey"] = DiagnosticsKey,
                ["ShadowDiff:RetainExamples"] = "true",
            }));

            web.ConfigureTestServices(services =>
            {
                services.AddSingleton<IForwarderHttpClientFactory>(new InMemoryForwarderFactory(this, legacyServer));
                services.AddHttpClient(HttpShadowClient.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => mode == RewriteMode.Down
                        ? new UnreachableHandler()
                        : new StallingBodyHandler(this, rewriteServer.CreateHandler()));
            });
        });

        Client = _proxy.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    /// <summary>Client talking to the proxy (in-memory).</summary>
    public HttpClient Client { get; }

    /// <summary>Exact response bodies the legacy service returned to the proxy's forwarder, in order.</summary>
    public ConcurrentQueue<byte[]> LegacyResponseBodies { get; } = new();

    /// <summary>Completes when a stalled shadow body read was cancelled (after the headers and first chunk were delivered).</summary>
    public TaskCompletionSource StalledBodyReadCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Number of stalled responses whose headers and first chunk were handed to the shadow client.</summary>
    public int StalledResponsesStarted => Volatile.Read(ref _stalledStarted);

    private int _stalledStarted;

    public async Task<ShadowDiffStats> GetStatsAsync()
    {
        var (stats, _) = await GetStatsCoreAsync(Stopwatch.StartNew(), CancellationToken.None);
        return stats;
    }

    private async Task<(ShadowDiffStats Stats, TimeSpan ArrivedElapsed)> GetStatsCoreAsync(
        Stopwatch clock, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/shadowdiff/stats");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("acceptance:" + DiagnosticsKey)));
        using var response = await Client.SendAsync(request, cancellationToken);

        // Arrival is the moment the body has been fully received. SendAsync uses
        // ResponseContentRead, so the body is fully buffered when it returns: sample the
        // caller's monotonic clock HERE, before anything else — the ReadAsByteArrayAsync
        // below is only a copy of the buffered content, and time spent copying or parsing
        // a snapshot that arrived in time must never count against the deadline.
        var arrivedElapsed = clock.Elapsed;
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var stats = JsonSerializer.Deserialize<ShadowDiffStats>(payload, StatsJson);
        return (stats ?? throw new InvalidOperationException("Empty stats payload."), arrivedElapsed);
    }

    /// <summary>
    /// Polls the stats until <paramref name="condition"/> holds on a snapshot that ARRIVED by the
    /// deadline. Arrival is measured on a monotonic <see cref="Stopwatch"/> (immune to
    /// wall-clock adjustments) at the moment the response body has been fully received, before
    /// deserialization. A snapshot arriving after the deadline never counts, however well it
    /// matches: accepting one would let a late-arriving success pass a test whose deadline had
    /// already lapsed. The request itself is bound by the same deadline, so a stalled stats
    /// call fails at the deadline instead of hanging past it. Throws
    /// <see cref="TimeoutException"/> when no in-time snapshot satisfies the condition.
    /// </summary>
    public async Task<ShadowDiffStats> WaitForStatsAsync(Func<ShadowDiffStats, bool> condition, TimeSpan deadline)
    {
        var clock = Stopwatch.StartNew();
        using var deadlineCts = new CancellationTokenSource(deadline);
        ShadowDiffStats? last = null;
        try
        {
            while (true)
            {
                var (stats, arrived) = await GetStatsCoreAsync(clock, deadlineCts.Token);
                last = stats;
                if (arrived > deadline)
                {
                    throw new TimeoutException($"Condition not observed within {deadline}; last counters: {stats.Counters}.");
                }

                if (condition(stats))
                {
                    return stats;
                }

                await Task.Delay(50, deadlineCts.Token);
            }
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested)
        {
            throw new TimeoutException($"Condition not observed within {deadline}; last counters: {last?.Counters}.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _proxy.DisposeAsync();
        await _rewrite.DisposeAsync();
        await _legacy.DisposeAsync();
    }

    /// <summary>YARP forwarder transport: the legacy TestServer handler, recording each response body verbatim.</summary>
    private sealed class InMemoryForwarderFactory(ThreeServiceHost host, TestServer legacy) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            new(new RecordingHandler(host, legacy.CreateHandler()), disposeHandler: true);
    }

    private sealed class RecordingHandler(ThreeServiceHost host, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            host.LegacyResponseBodies.Enqueue(body);

            var replacement = new ByteArrayContent(body);
            foreach (var header in response.Content.Headers)
            {
                replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = replacement;
            return response;
        }
    }

    /// <summary>
    /// Rewrite transport: the rewrite TestServer handler. For requests carrying <see cref="StallQueryMarker"/> the real
    /// RewriteApi response is returned as headers plus a first chunk, after which the body stalls for
    /// <see cref="StallDuration"/> (honouring the reader's cancellation token).
    /// </summary>
    private sealed class StallingBodyHandler(ThreeServiceHost host, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri?.Query.Contains(StallQueryMarker, StringComparison.Ordinal) != true)
            {
                return response;
            }

            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var stalled = new StreamContent(new StallingStream(host, body, firstChunk: Math.Min(8, body.Length)));
            foreach (var header in response.Content.Headers)
            {
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    stalled.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            response.Content = stalled;
            Interlocked.Increment(ref host._stalledStarted);
            return response;
        }
    }

    private sealed class StallingStream(ThreeServiceHost host, byte[] body, int firstChunk) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < firstChunk)
            {
                var n = Math.Min(buffer.Length, firstChunk - _position);
                body.AsMemory(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            try
            {
                await Task.Delay(StallDuration, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                host.StalledBodyReadCancelled.TrySetResult();
                throw;
            }

            var rest = Math.Min(buffer.Length, body.Length - _position);
            body.AsMemory(_position, rest).CopyTo(buffer);
            _position += rest;
            return rest;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Rewrite down: every send fails the way a refused connection does.</summary>
    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException(
                "Connection refused (rewrite.acceptance:80)",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)));
    }
}
