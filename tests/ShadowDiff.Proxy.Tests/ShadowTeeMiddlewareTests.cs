using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ShadowDiff.Proxy.Tests;

public class ShadowTeeMiddlewareTests
{
    private const string OrderJson = """{"id":7,"total":42.75}""";

    private readonly ShadowMetrics _metrics = new();
    private readonly FakeTimeProvider _time = new(TestJobs.Epoch);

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
        Assert.Equal("application/json", job.PrimaryContentType);
        Assert.Equal(OrderJson, Encoding.UTF8.GetString(job.PrimaryBody.Span));
        Assert.Equal(PrimaryBodyState.Comparable, job.PrimaryBodyState);
        Assert.Equal(TestJobs.Epoch, job.CapturedAt);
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
    public async Task Small_request_body_is_captured_and_rewound_for_upstream()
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
        Assert.Equal(expected, ShadowTeeMiddleware.IsJsonContentType(contentType));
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
    public async Task Request_body_is_not_read_before_downstream_is_invoked()
    {
        // Astra Major 6, target 1: zero request-body reads before the downstream pipeline runs.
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

