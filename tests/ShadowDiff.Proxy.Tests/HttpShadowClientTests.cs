using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Shadowing;

namespace ShadowDiff.Proxy.Tests;

/// <summary>
/// <see cref="HttpShadowClient"/> over an in-memory stub handler (no sockets). The configured
/// <see cref="ShadowDiffOptions.ShadowTimeout"/> must bound the whole exchange, including body reads.
/// </summary>
public class HttpShadowClientTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WellUnderStall = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Body_stalling_after_headers_times_out_at_the_configured_shadow_timeout()
    {
        var client = CreateClient(new StubHandler(StallingBodyResponse), ShortTimeout);

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => client.SendAsync(TestJobs.Get(), CancellationToken.None));
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < WellUnderStall, $"Took {stopwatch.Elapsed}, expected about {ShortTimeout}.");
        Assert.Contains(ShortTimeout.ToString(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_stalling_before_headers_times_out_at_the_configured_shadow_timeout()
    {
        var client = CreateClient(new StubHandler(async ct =>
        {
            await Task.Delay(Stall, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), ShortTimeout);

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => client.SendAsync(TestJobs.Get(), CancellationToken.None));
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < WellUnderStall, $"Took {stopwatch.Elapsed}, expected about {ShortTimeout}.");
    }

    [Fact]
    public async Task Host_shutdown_during_a_stalled_body_propagates_as_cancellation_not_timeout()
    {
        var client = CreateClient(new StubHandler(StallingBodyResponse), TimeSpan.FromSeconds(30));
        using var shutdown = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(TestJobs.Get(), shutdown.Token));
        stopwatch.Stop();

        Assert.Equal(shutdown.Token, ex.CancellationToken);
        Assert.True(stopwatch.Elapsed < WellUnderStall, $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Prompt_response_is_returned_unchanged()
    {
        var client = CreateClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json"),
        })), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("""{"id":1}""", System.Text.Encoding.UTF8.GetString(response.Body.Span));
        Assert.False(response.BodyTooLarge);
    }

    [Fact]
    public async Task Head_response_advertising_a_huge_content_length_is_not_too_large_and_has_an_empty_body()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            content.Headers.ContentLength = 10L * 1024 * 1024 * 1024; // far above MaxBodyBytes; HEAD carries no body
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get() with { Method = "HEAD" }, CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.False(response.BodyTooLarge);
        Assert.True(response.Body.IsEmpty);
    }


    [Fact]
    public async Task No_content_response_advertising_a_huge_content_length_is_not_too_large()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentLength = 10L * 1024 * 1024 * 1024; // a 204 transfers no body, whatever it advertises
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent) { Content = content });
        }), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(204, response.StatusCode);
        Assert.False(response.BodyTooLarge);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Not_modified_response_advertising_a_huge_content_length_is_not_too_large()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentLength = 10L * 1024 * 1024 * 1024; // a 304 transfers no body, whatever it advertises
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified) { Content = content });
        }), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(304, response.StatusCode);
        Assert.False(response.BodyTooLarge);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Body_stream_failing_after_headers_returns_the_received_status_flagged_as_body_read_failed()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new ThrowingStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(500, response.StatusCode);
        Assert.True(response.BodyReadFailed);
        Assert.False(response.BodyTooLarge);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Body_stream_failing_after_headers_with_an_ok_status_is_flagged_not_thrown()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new ThrowingStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.True(response.BodyReadFailed);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Deadline_cancellation_surfacing_as_an_io_exception_still_times_out()
    {
        // The body read is aborted by the deadline, but the stream surfaces the abort as an
        // IOException rather than an OperationCanceledException. Attribution must follow the
        // token, not the exception type: this is a timeout, not a BodyReadFailed response.
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new CancelSurfacingAsIoStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), ShortTimeout);

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => client.SendAsync(TestJobs.Get(), CancellationToken.None));
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < WellUnderStall, $"Took {stopwatch.Elapsed}, expected about {ShortTimeout}.");
    }

    [Fact]
    public async Task Caller_cancellation_surfacing_as_an_io_exception_still_propagates_as_cancellation()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new CancelSurfacingAsIoStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), TimeSpan.FromSeconds(30));
        using var shutdown = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var stopwatch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(TestJobs.Get(), shutdown.Token));
        stopwatch.Stop();

        Assert.Equal(shutdown.Token, ex.CancellationToken);
        Assert.True(stopwatch.Elapsed < WellUnderStall, $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Body_read_failure_is_logged_with_its_exception_before_the_response_is_flagged()
    {
        // F3 discarded the read exception entirely: the worker counted Failed with no
        // diagnostic anywhere. The client must log the failure (with the exception) at
        // Warning when it flags a response BodyReadFailed.
        var logger = new CapturingLogger();
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new ThrowingStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), TimeSpan.FromSeconds(30), logger);

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.True(response.BodyReadFailed);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.IsType<IOException>(entry.Exception);
    }

    [Fact]
    public async Task Body_read_failure_log_names_the_path_but_never_the_query_string()
    {
        // Query strings carry credentials (api keys, signed tokens). Log templates bind
        // the path only: the raw query must never reach a log message.
        var logger = new CapturingLogger();
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new ThrowingStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30), logger);
        var job = TestJobs.Get() with { QueryString = "?api_key=SECRET-KEY-123" };

        var response = await client.SendAsync(job, CancellationToken.None);

        Assert.True(response.BodyReadFailed);
        var message = Assert.Single(logger.Messages);
        Assert.Contains("/orders/1", message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-KEY-123", message, StringComparison.Ordinal);
        Assert.DoesNotContain("api_key", message, StringComparison.Ordinal);
    }

    private static Task<HttpResponseMessage> StallingBodyResponse(CancellationToken cancellationToken)
    {
        var content = new StreamContent(new StallingStream(Stall));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    [Fact]
    public async Task Two_argument_constructor_still_compiles_and_sends()
    {
        // F8b added the logger parameter; the original two-argument constructor remains
        // as a forwarding overload so existing callers and binaries keep working.
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json"),
        }));
        var client = new HttpShadowClient(new StubFactory(handler), Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
        {
            ShadowBaseUrl = "http://shadow.test",
            ShadowTimeout = TimeSpan.FromSeconds(30),
        }));

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.False(response.BodyReadFailed);
    }

    private static HttpShadowClient CreateClient(HttpMessageHandler handler, TimeSpan shadowTimeout, ILogger<HttpShadowClient>? logger = null) =>
        new(new StubFactory(handler), Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
        {
            ShadowBaseUrl = "http://shadow.test",
            ShadowTimeout = shadowTimeout,
        }), logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<HttpShadowClient>.Instance);

    private sealed class CapturingLogger : ILogger<HttpShadowClient>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = new();
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, exception));
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        // Infinite client timeout: the test isolates the client's own per-job deadline.
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(cancellationToken);
    }

    /// <summary>Body stream that yields a few bytes, then fails every subsequent read.</summary>
    private sealed class ThrowingStream : Stream
    {
        private bool _yielded;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_yielded) throw new IOException("Simulated connection reset mid-body.");
            _yielded = true;
            var bytes = "{\"id\":1"u8;
            bytes.CopyTo(buffer.Span);
            return ValueTask.FromResult(bytes.Length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Body stream whose read waits for the read token to be cancelled and then surfaces the
    /// abort as an <see cref="IOException"/> — how real HTTP stacks report some aborted reads.
    /// </summary>
    private sealed class CancelSurfacingAsIoStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw new IOException("Simulated aborted read: the connection was closed.");
            }

            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Body stream whose reads stall (honouring cancellation) and then end the body.</summary>
    private sealed class StallingStream(TimeSpan stall) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(stall, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
