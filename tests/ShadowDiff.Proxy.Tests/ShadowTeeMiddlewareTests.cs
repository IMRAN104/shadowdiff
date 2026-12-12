using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ShadowDiff.Proxy.Tests;

public class ShadowTeeMiddlewareTests
{
    private const string OrderJson = """{"id":7,"total":42.75}""";

    private readonly ShadowMetrics _metrics = new();

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Non_idempotent_methods_pass_through_untouched_and_are_counted(string method)
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext(method, "/orders", requestBody: """{"total":1}""");
        var originalResponseBody = context.Response.Body;
        string? bodySeenByNext = null;
        var middleware = Create(queue, async ctx =>
        {
            Assert.Same(originalResponseBody, ctx.Response.Body); // response stream not wrapped
            bodySeenByNext = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            await WriteJson(ctx, OrderJson, StatusCodes.Status201Created);
        });

        await middleware.InvokeAsync(context);

        Assert.Equal("""{"total":1}""", bodySeenByNext);
        Assert.Equal(OrderJson, ResponseText(context));
        Assert.Equal(0, queue.Count);
        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedNonIdempotent);
        Assert.Equal(0, counters.ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Get_json_is_written_through_and_enqueued_with_captured_exchange()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7", query: "?expand=items");
        context.Request.Headers.Accept = "application/json";
        context.Request.Headers.Authorization = "Bearer secret";
        context.Request.Headers.Cookie = "session=abc";
        var middleware = Create(queue, ctx => WriteJson(ctx, OrderJson));

        await middleware.InvokeAsync(context);

        Assert.Equal(OrderJson, ResponseText(context));
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal("GET", job!.Method);
        Assert.Equal("/orders/7", job.Path);
        Assert.Equal("?expand=items", job.QueryString);
        Assert.Equal(200, job.PrimaryStatusCode);
        Assert.Equal(OrderJson, Encoding.UTF8.GetString(job.PrimaryBody.Span));
        Assert.Equal(PrimaryBodyState.Comparable, job.PrimaryBodyState);
        Assert.Contains(job.Headers, h => h.Key == "Accept" && h.Value == "application/json");
        Assert.DoesNotContain(job.Headers, h => h.Key is "Authorization" or "Cookie");
        Assert.Equal(1, _metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Full_queue_drops_the_job_but_the_primary_response_is_complete()
    {
        var queue = new ShadowQueue(1, _metrics);
        queue.TryEnqueue(TestJobs.Get());
        var context = NewContext("GET", "/orders/7");
        var middleware = Create(queue, ctx => WriteJson(ctx, OrderJson));

        await middleware.InvokeAsync(context);

        Assert.Equal(OrderJson, ResponseText(context));
        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal(1, _metrics.Snapshot().Dropped);
    }

    [Fact]
    public async Task Oversized_primary_response_is_fully_delivered_and_enqueues_a_TooLarge_status_only_job()
    {
        var queue = new ShadowQueue(10, _metrics);
        var big = "[" + string.Join(',', Enumerable.Repeat("1", 200)) + "]";
        var context = NewContext("GET", "/big");
        var middleware = Create(queue, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/json";
            // Several writes so the cap is crossed mid-stream.
            foreach (var chunk in big.Chunk(50))
            {
                await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(chunk));
            }
        }, maxBodyBytes: 100);

        await middleware.InvokeAsync(context);

        Assert.Equal(big, ResponseText(context));
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(PrimaryBodyState.TooLarge, job!.PrimaryBodyState);
        Assert.Equal(200, job.PrimaryStatusCode);
        Assert.True(job.PrimaryBody.IsEmpty);
        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.ShadowJobsEnqueued);
        Assert.Equal(0, counters.SkippedOversize); // decided by the worker, not the tee
    }

    [Fact]
    public async Task Oversize_request_body_is_not_shadowed_and_reaches_upstream_intact()
    {
        var queue = new ShadowQueue(10, _metrics);
        var payload = new string('x', 500);
        var context = NewContext("GET", "/search", requestBody: payload);
        string? seen = null;
        var middleware = Create(queue, async ctx =>
        {
            seen = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            await WriteJson(ctx, "{}");
        }, maxBodyBytes: 100);

        await middleware.InvokeAsync(context);

        Assert.Equal(payload, seen);
        Assert.Equal(0, queue.Count);
        Assert.Equal(1, _metrics.Snapshot().SkippedOversize);
    }

    [Fact]
    public async Task Small_request_body_is_captured_while_streaming_to_upstream()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/search", requestBody: "q=1");
        string? seen = null;
        var middleware = Create(queue, async ctx =>
        {
            seen = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            await WriteJson(ctx, "{}");
        });

        await middleware.InvokeAsync(context);

        Assert.Equal("q=1", seen);
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal("q=1", Encoding.UTF8.GetString(job!.RequestBody.Span));
    }

    [Theory]
    [InlineData("text/html", null)]
    [InlineData("application/json", "gzip")]
    public async Task Non_json_or_encoded_primary_response_enqueues_a_NotJson_status_only_job(string contentType, string? encoding)
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/page");
        var middleware = Create(queue, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            ctx.Response.ContentType = contentType;
            if (encoding is not null)
            {
                ctx.Response.Headers.ContentEncoding = encoding;
            }

            await ctx.Response.Body.WriteAsync("<html></html>"u8.ToArray());
        });

        await middleware.InvokeAsync(context);

        Assert.Equal("<html></html>", ResponseText(context));
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(PrimaryBodyState.NotJson, job!.PrimaryBodyState);
        Assert.Equal(404, job.PrimaryStatusCode);
        Assert.True(job.PrimaryBody.IsEmpty);
        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.ShadowJobsEnqueued);
        Assert.Equal(0, counters.SkippedNonJson); // decided by the worker, not the tee
    }

    [Fact]
    public async Task Identity_encoded_primary_response_is_captured_as_comparable()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var middleware = Create(queue, async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/json";
            ctx.Response.Headers.ContentEncoding = "identity";
            await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(OrderJson));
        });

        await middleware.InvokeAsync(context);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(PrimaryBodyState.Comparable, job!.PrimaryBodyState);
        Assert.Equal(OrderJson, Encoding.UTF8.GetString(job.PrimaryBody.Span));
    }

    [Fact]
    public async Task Diagnostics_paths_are_never_teed()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/shadowdiff/stats");
        var middleware = Create(queue, ctx => WriteJson(ctx, "{}"));

        await middleware.InvokeAsync(context);

        Assert.Equal(0, queue.Count);
        Assert.Equal(new ShadowCounters(0, 0, 0, 0, 0, 0, 0, 0, 0), _metrics.Snapshot());
    }

    [Fact]
    public async Task Exceptions_from_the_pipeline_propagate_and_restore_the_response_stream()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/boom");
        var original = context.Response.Body;
        var middleware = Create(queue, _ => throw new InvalidOperationException("upstream"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(context));

        Assert.Same(original, context.Response.Body);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task Configured_method_subset_is_respected()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("HEAD", "/orders/1");
        var middleware = Create(queue, _ => Task.CompletedTask, methods: ["GET"]);

        await middleware.InvokeAsync(context);

        Assert.Equal(1, _metrics.Snapshot().SkippedNonIdempotent);
    }

    [Theory]
    [InlineData("application/json", true)]
    [InlineData("application/json; charset=utf-8", true)]
    [InlineData("application/problem+json", true)]
    [InlineData("APPLICATION/JSON", true)]
    [InlineData("text/plain", false)]
    [InlineData("text/json+html", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void Json_content_type_detection(string? contentType, bool expected)
    {
        Assert.Equal(expected, ResponseComparability.IsJsonContentType(contentType));
    }

    [Fact]
    public async Task Diagnostics_key_credential_is_stripped_before_forwarding()
    {
        // A browser that answered the dashboard's Basic challenge may attach the diagnostics
        // credential to ordinary proxied requests (RFC 7617 protection space). It must never
        // reach the primary upstream.
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        context.Request.Headers.Authorization =
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:test-diagnostics-key"));
        string? seenByNext = null;
        var middleware = Create(queue, ctx =>
        {
            seenByNext = ctx.Request.Headers.Authorization.ToString();
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.Equal("", seenByNext);
    }

    [Fact]
    public async Task Other_basic_credentials_are_forwarded_untouched()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var header = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:her-real-password"));
        context.Request.Headers.Authorization = header;
        string? seenByNext = null;
        var middleware = Create(queue, ctx =>
        {
            seenByNext = ctx.Request.Headers.Authorization.ToString();
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.Equal(header, seenByNext);
    }

    [Fact]
    public async Task Diagnostics_key_credential_is_stripped_on_unmatched_diagnostics_path()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/shadowdiff/other");
        context.Request.Headers.Authorization =
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:test-diagnostics-key"));
        string? seenByNext = null;
        var middleware = Create(queue, ctx =>
        {
            seenByNext = ctx.Request.Headers.Authorization.ToString();
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.Equal("", seenByNext);
        Assert.Equal(0, queue.Count);
    }

    [Theory]
    [InlineData("Bearer test-diagnostics-key")]
    [InlineData("Basic !!!not-base64!!!")]
    [InlineData("Basic bm9jb2xvbg==")]
    public async Task Non_basic_or_malformed_authorization_headers_are_forwarded_untouched(string header)
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        context.Request.Headers.Authorization = header;
        string? seenByNext = null;
        var middleware = Create(queue, ctx =>
        {
            seenByNext = ctx.Request.Headers.Authorization.ToString();
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.Equal(header, seenByNext);
    }

    [Fact]
    public async Task Multi_value_authorization_header_containing_diagnostics_key_is_stripped_before_forwarding()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var diag = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:test-diagnostics-key"));
        context.Request.Headers.Authorization = new StringValues(["Bearer upstream-token", diag]);
        var hasAuthHeader = true;
        var middleware = Create(queue, ctx =>
        {
            hasAuthHeader = ctx.Request.Headers.ContainsKey(HeaderNames.Authorization);
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.False(hasAuthHeader);
    }

    [Fact]
    public async Task Comma_joined_authorization_header_containing_diagnostics_key_is_stripped_before_forwarding()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var diag = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:test-diagnostics-key"));
        context.Request.Headers.Authorization = $"Bearer upstream-token, {diag}";
        var hasAuthHeader = true;
        var middleware = Create(queue, ctx =>
        {
            hasAuthHeader = ctx.Request.Headers.ContainsKey(HeaderNames.Authorization);
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.False(hasAuthHeader);
    }

    [Fact]
    public async Task Multi_value_authorization_headers_without_diagnostics_key_are_forwarded_untouched()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var otherBasic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:her-real-password"));
        var expected = new StringValues(["Bearer upstream-token", otherBasic]);
        context.Request.Headers.Authorization = expected;
        StringValues seenByNext = default;
        var middleware = Create(queue, ctx =>
        {
            seenByNext = ctx.Request.Headers.Authorization;
            return WriteJson(ctx, OrderJson);
        }, diagnosticsKey: "test-diagnostics-key");

        await middleware.InvokeAsync(context);

        Assert.Equal(expected.ToArray(), seenByNext.ToArray());
    }

    [Fact]
    public async Task Request_body_is_not_read_before_downstream_is_invoked()
    {
        // Zero request-body reads before the downstream pipeline runs.
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/search");
        var payload = Encoding.UTF8.GetBytes("""{"q":"guarded"}""");
        var downstreamStarted = false;
        context.Request.Body = new GuardStream(new MemoryStream(payload), () => downstreamStarted);
        context.Request.ContentLength = payload.Length;
        string? seen = null;
        var middleware = Create(queue, async ctx =>
        {
            downstreamStarted = true;
            seen = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            await WriteJson(ctx, "{}");
        });

        await middleware.InvokeAsync(context);

        Assert.Equal("""{"q":"guarded"}""", seen);
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(payload, job!.RequestBody.ToArray());
    }

    [Fact]
    public async Task Request_capture_never_issues_a_read_larger_than_64_KiB_regardless_of_the_cap()
    {
        // Bounded incremental capture: no MaxBodyBytes-sized read for an unknown length.
        const int cap = 8 * 1024 * 1024;
        var queue = new ShadowQueue(10, _metrics);
        var payload = RandomBytes(100 * 1024, seed: 1);
        var context = NewChunkedContext("GET", "/search", out var recording, payload);
        var forwarded = new MemoryStream();
        var middleware = Create(queue, async ctx =>
        {
            await ctx.Request.Body.CopyToAsync(forwarded); // default copy buffer is 80 KiB
            await WriteJson(ctx, "{}");
        }, maxBodyBytes: cap);

        await middleware.InvokeAsync(context);

        Assert.InRange(recording.LargestReadRequest, 1, 64 * 1024);
        Assert.Equal(payload, forwarded.ToArray());
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(payload, job!.RequestBody.ToArray());
    }

    [Fact]
    public async Task Tiny_unknown_length_request_body_does_not_allocate_the_cap()
    {
        // The capture buffer starts at <= 16 KiB, not MaxBodyBytes + 1.
        var queue = new ShadowQueue(10, _metrics);
        var context = NewChunkedContext("GET", "/search", out _, "q=1"u8.ToArray());
        var middleware = Create(queue, async ctx =>
        {
            await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            await WriteJson(ctx, "{}");
        }, maxBodyBytes: 8 * 1024 * 1024);

        await middleware.InvokeAsync(context);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal("q=1", Encoding.UTF8.GetString(job!.RequestBody.Span));
        Assert.InRange(BackingArrayLength(job.RequestBody), 0, 16 * 1024);
    }

    [Fact]
    public async Task Request_capture_buffer_never_exceeds_MaxBodyBytes()
    {
        // A body of exactly the cap is captured without holding more than the cap.
        const int cap = 100_000;
        var queue = new ShadowQueue(10, _metrics);
        var payload = RandomBytes(cap, seed: 2);
        var context = NewChunkedContext("GET", "/search", out _, payload);
        var forwarded = new MemoryStream();
        var middleware = Create(queue, async ctx =>
        {
            await ctx.Request.Body.CopyToAsync(forwarded, 4096);
            await WriteJson(ctx, "{}");
        }, maxBodyBytes: cap);

        await middleware.InvokeAsync(context);

        Assert.Equal(payload, forwarded.ToArray());
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(payload, job!.RequestBody.ToArray());
        Assert.InRange(BackingArrayLength(job.RequestBody), cap, cap);
    }

    [Fact]
    public async Task Request_body_is_forwarded_byte_identical_and_complete_capture_enqueues_the_exact_body()
    {
        // Pass-through forwarding is byte-identical across uneven read sizes.
        var queue = new ShadowQueue(10, _metrics);
        var payload = RandomBytes(300 * 1024 + 17, seed: 3);
        var context = NewChunkedContext("GET", "/search", out _, payload);
        var forwarded = new MemoryStream();
        var middleware = Create(queue, async ctx =>
        {
            int[] sizes = [1, 7, 4096, 70_000, 333];
            var i = 0;
            int read;
            do
            {
                var buffer = new byte[sizes[i++ % sizes.Length]];
                read = await ctx.Request.Body.ReadAsync(buffer);
                forwarded.Write(buffer, 0, read);
            }
            while (read > 0);

            await WriteJson(ctx, "{}");
        }, maxBodyBytes: 1024 * 1024);

        await middleware.InvokeAsync(context);

        Assert.Equal(payload, forwarded.ToArray());
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(payload, job!.RequestBody.ToArray());
        Assert.Equal(1, _metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Unknown_length_request_body_over_the_cap_is_forwarded_intact_with_no_job_and_counted_oversize()
    {
        // Overflow discovered mid-stream still delivers the full body and skips shadowing.
        var queue = new ShadowQueue(10, _metrics);
        var payload = RandomBytes(500, seed: 4);
        var context = NewChunkedContext("GET", "/search", out _, payload);
        var forwarded = new MemoryStream();
        var middleware = Create(queue, async ctx =>
        {
            await ctx.Request.Body.CopyToAsync(forwarded, 64);
            await WriteJson(ctx, "{}");
        }, maxBodyBytes: 100);

        await middleware.InvokeAsync(context);

        Assert.Equal(payload, forwarded.ToArray());
        Assert.Equal(OrderJsonless, ResponseText(context));
        Assert.Equal(0, queue.Count);
        var counters = _metrics.Snapshot();
        Assert.Equal(1, counters.SkippedOversize);
        Assert.Equal(0, counters.ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Incompletely_read_request_body_produces_no_job()
    {
        // Without EOF the capture is not the exact body, so nothing is shadowed.
        var queue = new ShadowQueue(10, _metrics);
        var payload = RandomBytes(1000, seed: 5);
        var context = NewChunkedContext("GET", "/search", out _, payload);
        var middleware = Create(queue, async ctx =>
        {
            var partial = new byte[10];
            _ = await ctx.Request.Body.ReadAsync(partial);
            await WriteJson(ctx, "{}");
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(0, queue.Count);
        Assert.Equal(0, _metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Request_body_ending_before_its_declared_length_produces_no_job()
    {
        // End-of-stream before the declared Content-Length is an incomplete capture,
        // not a complete short body — the declared length is the completion contract.
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/search", requestBody: new string('x', 40));
        context.Request.ContentLength = 100; // the stream ends 60 bytes before the declared length
        var middleware = Create(queue, async ctx =>
        {
            await ctx.Request.Body.CopyToAsync(Stream.Null);
            await WriteJson(ctx, "{}");
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(0, queue.Count);
        Assert.Equal(0, _metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public async Task Comparability_check_failure_during_response_write_is_swallowed_and_primary_response_succeeds()
    {
        var logger = new CapturingLogger<ShadowTeeMiddleware>();
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(new ThrowingHeadersResponseFeature());
        var middleware = new ShadowTeeMiddleware(
            async ctx => await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(OrderJson)),
            queue,
            _metrics,
            MsOptions.Create(new ShadowDiffOptions { ShadowBaseUrl = "http://shadow", MaxBodyBytes = 1024 }),
            logger);

        await middleware.InvokeAsync(context);

        Assert.Equal(OrderJson, ResponseText(context));
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(PrimaryBodyState.NotJson, job!.PrimaryBodyState);
        Assert.True(job.PrimaryBody.IsEmpty);
        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Aborted_request_does_not_enqueue_a_job()
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        context.RequestAborted = aborted.Token;
        var middleware = Create(queue, ctx => WriteJson(ctx, OrderJson));

        await middleware.InvokeAsync(context);

        Assert.Equal(OrderJson, ResponseText(context));
        Assert.Equal(0, queue.Count);
        Assert.Equal(0, _metrics.Snapshot().ShadowJobsEnqueued);
    }

    [Fact]
    public async Task TryEnqueue_failure_is_logged_and_swallowed_without_affecting_primary_response()
    {
        var logger = new CapturingLogger<ShadowTeeMiddleware>();
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/orders/7");
        var middleware = new ShadowTeeMiddleware(
            async ctx =>
            {
                await WriteJson(ctx, OrderJson);
                // Replace request feature after response write so ShadowHeaders.Capture throws inside TryEnqueue.
                ctx.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>(new ThrowingHeadersRequestFeature());
            },
            queue,
            _metrics,
            MsOptions.Create(new ShadowDiffOptions { ShadowBaseUrl = "http://shadow", MaxBodyBytes = 1024 }),
            logger);

        await middleware.InvokeAsync(context);

        Assert.Equal(OrderJson, ResponseText(context));
        Assert.Equal(0, queue.Count);
        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Sync_stream_reads_and_writes_capture_exact_cap_bodies()
    {
        var queue = new ShadowQueue(10, _metrics);
        const string requestPayload = "1234567890";
        const string responsePayload = "{\"k\":1234}";
        var context = NewContext("GET", "/sync", requestBody: requestPayload);
        string? seenRequest = null;
        var middleware = Create(queue, ctx =>
        {
            var reqBuf = new byte[10];
            var read = ctx.Request.Body.Read(reqBuf, 0, reqBuf.Length);
            seenRequest = Encoding.UTF8.GetString(reqBuf, 0, read);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            var respBytes = Encoding.UTF8.GetBytes(responsePayload);
            ctx.Response.Body.Write(respBytes, 0, respBytes.Length);
            return Task.CompletedTask;
        }, maxBodyBytes: 10);

        await middleware.InvokeAsync(context);

        Assert.Equal(requestPayload, seenRequest);
        Assert.Equal(responsePayload, ResponseText(context));
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(requestPayload, Encoding.UTF8.GetString(job!.RequestBody.Span));
        Assert.Equal(responsePayload, Encoding.UTF8.GetString(job.PrimaryBody.Span));
        Assert.Equal(PrimaryBodyState.Comparable, job.PrimaryBodyState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Request_body_detection_feature_controls_request_stream_wrapping(bool canHaveBody)
    {
        var queue = new ShadowQueue(10, _metrics);
        var context = NewContext("GET", "/feature");
        context.Request.ContentLength = null;
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(
            new StubBodyDetectionFeature(canHaveBody));
        var originalRequestBody = context.Request.Body;
        Stream? seenRequestBody = null;
        var middleware = Create(queue, async ctx =>
        {
            seenRequestBody = ctx.Request.Body;
            if (canHaveBody)
            {
                await ctx.Request.Body.CopyToAsync(Stream.Null);
            }

            await WriteJson(ctx, "{}");
        });

        await middleware.InvokeAsync(context);

        if (canHaveBody)
        {
            Assert.NotSame(originalRequestBody, seenRequestBody);
        }
        else
        {
            Assert.Same(originalRequestBody, seenRequestBody);
        }

        Assert.Equal(1, queue.Count);
    }

    private sealed class StubBodyDetectionFeature(bool canHaveBody) : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }

    private sealed class ThrowingHeadersRequestFeature : Microsoft.AspNetCore.Http.Features.IHttpRequestFeature
    {
        public string Protocol { get; set; } = "HTTP/1.1";
        public string Scheme { get; set; } = "http";
        public string Method { get; set; } = "GET";
        public string PathBase { get; set; } = string.Empty;
        public string Path { get; set; } = "/orders/7";
        public string QueryString { get; set; } = string.Empty;
        public string RawTarget { get; set; } = "/orders/7";
        public IHeaderDictionary Headers
        {
            get => throw new InvalidOperationException("Simulated request header failure.");
            set => throw new NotSupportedException();
        }
        public Stream Body { get; set; } = Stream.Null;
    }

    private sealed class ThrowingHeadersResponseFeature : Microsoft.AspNetCore.Http.Features.IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers
        {
            get => throw new InvalidOperationException("Simulated response header failure.");
            set => throw new NotSupportedException();
        }
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private const string OrderJsonless = "{}";

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static int BackingArrayLength(ReadOnlyMemory<byte> memory) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory, out var segment)
            ? segment.Array!.Length
            : memory.Length;

    private static DefaultHttpContext NewChunkedContext(string method, string path, out RecordingStream recording, byte[] body)
    {
        var context = NewContext(method, path);
        recording = new RecordingStream(new MemoryStream(body));
        context.Request.Body = recording;
        context.Request.ContentLength = null;
        context.Request.Headers.TransferEncoding = "chunked";
        return context;
    }

    /// <summary>Throws if read before <c>allowed</c> returns true (i.e. before downstream runs).</summary>
    private sealed class GuardStream(Stream inner, Func<bool> allowed) : RecordingStream(inner)
    {
        protected override void OnRead(int count)
        {
            if (!allowed())
            {
                throw new InvalidOperationException("Request body was read before the downstream pipeline was invoked.");
            }

            base.OnRead(count);
        }
    }

    /// <summary>Non-seekable read-only stream that records the largest read request.</summary>
    private class RecordingStream(Stream inner) : Stream
    {
        public int LargestReadRequest { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        protected virtual void OnRead(int count) => LargestReadRequest = Math.Max(LargestReadRequest, count);

        public override int Read(byte[] buffer, int offset, int count)
        {
            OnRead(count);
            return inner.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            OnRead(buffer.Length);
            return inner.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            OnRead(count);
            return inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            OnRead(buffer.Length);
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private ShadowTeeMiddleware Create(ShadowQueue queue, RequestDelegate next, int maxBodyBytes = 1024, List<string>? methods = null, string? diagnosticsKey = null) =>
        new(
            next,
            queue,
            _metrics,
            MsOptions.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow",
                MaxBodyBytes = maxBodyBytes,
                ShadowedMethods = methods ?? [],
                DiagnosticsKey = diagnosticsKey,
            }),
            NullLogger<ShadowTeeMiddleware>.Instance);

    private static DefaultHttpContext NewContext(string method, string path, string query = "", string? requestBody = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query.Length == 0 ? null : query);
        if (requestBody is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(requestBody);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
        }

        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task WriteJson(HttpContext context, string json, int status = 200)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json));
    }

    private static string ResponseText(HttpContext context) =>
        Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
}
