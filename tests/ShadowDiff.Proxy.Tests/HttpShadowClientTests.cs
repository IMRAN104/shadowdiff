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

