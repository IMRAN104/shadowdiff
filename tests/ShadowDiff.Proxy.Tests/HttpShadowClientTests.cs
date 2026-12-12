using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Shadowing;
using ShadowDiff.Proxy.Storage;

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
        var time = new FakeTimeProvider();
        var bodyReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new BlockingStream(bodyReadStarted));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), ShortTimeout, time: time);

        var sendTask = client.SendAsync(TestJobs.Get(), CancellationToken.None);
        await bodyReadStarted.Task.WaitAsync(WellUnderStall);

        time.Advance(ShortTimeout - TimeSpan.FromMilliseconds(1));
        await Task.Yield();
        Assert.False(sendTask.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(1));
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => sendTask.WaitAsync(WellUnderStall));
        Assert.Contains(ShortTimeout.ToString(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_stalling_before_headers_times_out_at_the_configured_shadow_timeout()
    {
        var time = new FakeTimeProvider();
        var sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CreateClient(new StubHandler(async ct =>
        {
            sendStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), ShortTimeout, time: time);

        var sendTask = client.SendAsync(TestJobs.Get(), CancellationToken.None);
        await sendStarted.Task.WaitAsync(WellUnderStall);

        time.Advance(ShortTimeout - TimeSpan.FromMilliseconds(1));
        await Task.Yield();
        Assert.False(sendTask.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(1));
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => sendTask.WaitAsync(WellUnderStall));
        Assert.Contains(ShortTimeout.ToString(), ex.Message, StringComparison.Ordinal);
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
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(response.Body.Span));
        Assert.False(response.BodyTooLarge);
    }

    [Fact]
    public async Task Three_argument_constructor_overload_is_preserved_for_binary_compatibility()
    {
        var ctor = typeof(HttpShadowClient).GetConstructor([
            typeof(IHttpClientFactory),
            typeof(IOptions<ShadowDiffOptions>),
            typeof(ILogger<HttpShadowClient>),
        ]);
        Assert.NotNull(ctor);

        var client = new HttpShadowClient(
            new StubFactory(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json"),
            }))),
            Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow.test",
                ShadowTimeout = TimeSpan.FromSeconds(30),
            }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HttpShadowClient>.Instance);

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("""{"ok":true}""", Encoding.UTF8.GetString(response.Body.Span));
    }

    [Fact]
    public async Task Advertised_content_length_above_cap_returns_body_too_large_without_reading_stream()
    {
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new ThrowingStream());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            content.Headers.ContentLength = 100;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30), maxBodyBytes: 10);

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.True(response.BodyTooLarge);
        Assert.False(response.BodyReadFailed);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Streamed_body_exceeding_cap_returns_body_too_large()
    {
        // Non-seekable stream so StreamContent leaves Content-Length unset and ReadCappedAsync enforces the cap.
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new NonSeekableMemoryStream(new byte[25]));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30), maxBodyBytes: 10);

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.True(response.BodyTooLarge);
        Assert.False(response.BodyReadFailed);
        Assert.True(response.Body.IsEmpty);
    }

    [Fact]
    public async Task Body_at_exact_cap_is_accepted()
    {
        var payload = "0123456789"u8.ToArray();
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new MemoryStream(payload));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }), TimeSpan.FromSeconds(30), maxBodyBytes: payload.Length);

        var response = await client.SendAsync(TestJobs.Get(), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.False(response.BodyTooLarge);
        Assert.Equal(payload, response.Body.ToArray());
    }

    [Fact]
    public async Task Outgoing_request_preserves_method_base_path_query_headers_and_body()
    {
        HttpRequestMessage? captured = null;
        string? capturedBody = null;
        var handler = new CapturingHandler(async (req, ct) =>
        {
            captured = req;
            capturedBody = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");
        var job = new ShadowJob(
            "GET",
            "/orders/7",
            "?expand=items",
            [
                new KeyValuePair<string, string>("Accept", "application/json"),
                new KeyValuePair<string, string>("Content-Type", "application/json; charset=utf-8"),
                new KeyValuePair<string, string>("User-Agent", "shadowdiff-test/1.0"),
            ],
            """{"filter":true}"""u8.ToArray(),
            200,
            "{}"u8.ToArray());

        await client.SendAsync(job, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Get, captured!.Method);
        Assert.Equal(new Uri("http://shadow.test/v2/orders/7?expand=items"), captured.RequestUri);
        Assert.Equal("application/json", captured.Headers.Accept.ToString());
        Assert.Equal("shadowdiff-test/1.0", captured.Headers.UserAgent.ToString());
        Assert.Equal("application/json; charset=utf-8", captured.Content?.Headers.ContentType?.ToString());
        Assert.Equal("""{"filter":true}""", capturedBody);
    }

    [Theory]
    [InlineData("/orders/foo#bar", "?expand=1", "http://shadow.test/v2/orders/foo%23bar?expand=1")]
    [InlineData("/orders/foo?bar", "?k=v", "http://shadow.test/v2/orders/foo%3Fbar?k=v")]
    [InlineData("/orders/a b", "", "http://shadow.test/v2/orders/a%20b")]
    [InlineData("/items/a%23b", "?expand=1", "http://shadow.test/v2/items/a%2523b?expand=1")]
    public async Task Outgoing_request_encodes_reserved_characters_in_decoded_path(string path, string query, string expectedUri)
    {
        Uri? capturedUri = null;
        var handler = new CapturingHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");
        var job = TestJobs.Get(path) with { QueryString = query };

        await client.SendAsync(job, CancellationToken.None);

        Assert.NotNull(capturedUri);
        Assert.Equal(expectedUri, capturedUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("/items/a%2523b?expand=1", "/items/a%23b", "?expand=1", "http://shadow.test/v2/items/a%2523b?expand=1")]
    [InlineData("/items/a%23b?expand=1", "/items/a#b", "?expand=1", "http://shadow.test/v2/items/a%23b?expand=1")]
    [InlineData("/items/a%2Fb", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%2Fb")]
    [InlineData("/items/a%252Fb", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%252Fb")]
    [InlineData("http://proxy.test/items/a%2523b?expand=1", "/items/a%23b", "?expand=1", "http://shadow.test/v2/items/a%2523b?expand=1")]
    public async Task Captured_request_preserves_escaped_path_for_replay_and_decoded_path_for_diagnostics(
        string rawTarget, string decodedPath, string query, string expectedUri)
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = new PathString(decodedPath);
        context.Request.QueryString = new QueryString(query.Length == 0 ? null : query);
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
        context.Response.Body = new MemoryStream();

        var middleware = new ShadowTeeMiddleware(
            async ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Body.WriteAsync("{}"u8.ToArray());
            },
            queue,
            metrics,
            Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow.test/v2/",
            }),
            NullLogger<ShadowTeeMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(decodedPath, job!.Path);
        Assert.NotNull(job.EscapedPath);

        Uri? capturedUri = null;
        var handler = new CapturingHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");

        await client.SendAsync(job, CancellationToken.None);

        Assert.NotNull(capturedUri);
        Assert.Equal(expectedUri, capturedUri!.AbsoluteUri);

        // Diagnostics keep the decoded path rather than the wire-escaped target.
        var store = new InMemoryDiffStore();
        store.Record(job.Method, job.Path, [new JsonDiff("$.x", DiffKind.ValueMismatch, "1", "2")], TestJobs.Epoch);
        var endpoint = Assert.Single(store.GetSnapshot().Endpoints);
        Assert.Equal("GET " + decodedPath, endpoint.Endpoint);
    }

    [Fact]
    public async Task Captured_request_strips_path_base_from_raw_target_and_falls_back_when_path_was_rewritten()
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        var middleware = new ShadowTeeMiddleware(
            async ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Body.WriteAsync("{}"u8.ToArray());
            },
            queue,
            metrics,
            Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow.test/v2/",
            }),
            NullLogger<ShadowTeeMiddleware>.Instance);

        // Mounted under a PathBase: only the path relative to PathBase should be replayed.
        var pathBaseContext = new DefaultHttpContext();
        pathBaseContext.Request.Method = "GET";
        pathBaseContext.Request.PathBase = new PathString("/api");
        pathBaseContext.Request.Path = new PathString("/items/a%23b");
        pathBaseContext.Request.QueryString = new QueryString("?expand=1");
        pathBaseContext.Features.Get<IHttpRequestFeature>()!.RawTarget = "/api/items/a%2523b?expand=1";
        pathBaseContext.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(pathBaseContext);

        // Earlier middleware rewrote Path without updating RawTarget: replay follows Path.
        var rewrittenContext = new DefaultHttpContext();
        rewrittenContext.Request.Method = "GET";
        rewrittenContext.Request.Path = new PathString("/rewritten/a%23b");
        rewrittenContext.Features.Get<IHttpRequestFeature>()!.RawTarget = "/original/a%2523b";
        rewrittenContext.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(rewrittenContext);

        // Earlier middleware turned an encoded slash into a path separator without updating RawTarget:
        // raw target must be discarded because segment boundaries no longer match.
        var slashRewrittenContext = new DefaultHttpContext();
        slashRewrittenContext.Request.Method = "GET";
        slashRewrittenContext.Request.Path = new PathString("/items/a/b");
        slashRewrittenContext.Features.Get<IHttpRequestFeature>()!.RawTarget = "/items/a%2Fb";
        slashRewrittenContext.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(slashRewrittenContext);

        Assert.True(queue.Reader.TryRead(out var pathBaseJob));
        Assert.True(queue.Reader.TryRead(out var rewrittenJob));
        Assert.True(queue.Reader.TryRead(out var slashRewrittenJob));
        Assert.Null(slashRewrittenJob!.EscapedPath);

        var capturedUris = new List<string>();
        var handler = new CapturingHandler((req, _) =>
        {
            capturedUris.Add(req.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");

        await client.SendAsync(pathBaseJob!, CancellationToken.None);
        await client.SendAsync(rewrittenJob!, CancellationToken.None);
        await client.SendAsync(slashRewrittenJob, CancellationToken.None);

        Assert.Equal("http://shadow.test/v2/items/a%2523b?expand=1", capturedUris[0]);
        Assert.Equal("http://shadow.test/v2/rewritten/a%2523b", capturedUris[1]);
        Assert.Equal("http://shadow.test/v2/items/a/b", capturedUris[2]);
    }

    [Theory]
    [InlineData("/%61pi/items/a%2Fb?expand=1", "/api", "/items/a%2Fb", "?expand=1", "http://shadow.test/v2/items/a%2Fb?expand=1")]
    [InlineData("/%61pi/v%31/items/a%252Fb", "/api/v1", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%252Fb")]
    [InlineData("http://proxy.test/%61pi/items/a%2Fb", "/api", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%2Fb")]
    [InlineData("/api//items/a%2Fb?expand=1", "/api/", "/items/a%2Fb", "?expand=1", "http://shadow.test/v2/items/a%2Fb?expand=1")]
    [InlineData("/%61pi//items/a%252Fb", "/api/", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%252Fb")]
    [InlineData("//items/a%2Fb", "/", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%2Fb")]
    [InlineData("http://proxy.test//items/a%252Fb", "/", "/items/a%2Fb", "", "http://shadow.test/v2/items/a%252Fb")]
    public async Task Captured_request_matches_path_base_and_preserves_raw_suffix(
        string rawTarget, string pathBase, string decodedPath, string query, string expectedUri)
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.PathBase = new PathString(pathBase);
        context.Request.Path = new PathString(decodedPath);
        context.Request.QueryString = new QueryString(query.Length == 0 ? null : query);
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
        context.Response.Body = new MemoryStream();

        var middleware = new ShadowTeeMiddleware(
            async ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Body.WriteAsync("{}"u8.ToArray());
            },
            queue,
            metrics,
            Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow.test/v2/",
            }),
            NullLogger<ShadowTeeMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(decodedPath, job!.Path);
        Assert.NotNull(job.EscapedPath);

        Uri? capturedUri = null;
        var handler = new CapturingHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");

        await client.SendAsync(job, CancellationToken.None);

        Assert.NotNull(capturedUri);
        Assert.Equal(expectedUri, capturedUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("/api/items/a%2Fb", "/api/", "/items/a%2Fb", "http://shadow.test/v2/items/a%252Fb")]
    [InlineData("/items/a%2Fb", "/", "/items/a%2Fb", "http://shadow.test/v2/items/a%252Fb")]
    public async Task Captured_request_discards_raw_target_when_trailing_slash_path_base_does_not_align(
        string rawTarget, string pathBase, string decodedPath, string expectedUri)
    {
        var metrics = new ShadowMetrics();
        var queue = new ShadowQueue(10, metrics);
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.PathBase = new PathString(pathBase);
        context.Request.Path = new PathString(decodedPath);
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = rawTarget;
        context.Response.Body = new MemoryStream();

        var middleware = new ShadowTeeMiddleware(
            async ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Body.WriteAsync("{}"u8.ToArray());
            },
            queue,
            metrics,
            Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
            {
                ShadowBaseUrl = "http://shadow.test/v2/",
            }),
            NullLogger<ShadowTeeMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(decodedPath, job!.Path);
        Assert.Null(job.EscapedPath);

        Uri? capturedUri = null;
        var handler = new CapturingHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30), baseUrl: "http://shadow.test/v2/");

        await client.SendAsync(job, CancellationToken.None);

        Assert.NotNull(capturedUri);
        Assert.Equal(expectedUri, capturedUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Response_content_encoding_is_preserved_and_unparseable_request_content_type_is_ignored()
    {
        HttpRequestMessage? captured = null;
        var handler = new CapturingHandler((req, _) =>
        {
            captured = req;
            var content = new ByteArrayContent([0x1f, 0x8b]);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        var client = CreateClient(handler, TimeSpan.FromSeconds(30));
        var job = new ShadowJob(
            "GET",
            "/orders/1",
            string.Empty,
            [new KeyValuePair<string, string>("Content-Type", "not a valid media type///")],
            """{"a":1}"""u8.ToArray(),
            200,
            "{}"u8.ToArray());

        var response = await client.SendAsync(job, CancellationToken.None);

        Assert.Equal("gzip", response.ContentEncoding);
        Assert.NotNull(captured?.Content);
        Assert.Null(captured!.Content!.Headers.ContentType);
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
        var time = new FakeTimeProvider();
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new CancelSurfacingAsIoStream(readStarted));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), ShortTimeout, time: time);

        var sendTask = client.SendAsync(TestJobs.Get(), CancellationToken.None);
        await readStarted.Task.WaitAsync(WellUnderStall);

        time.Advance(ShortTimeout - TimeSpan.FromMilliseconds(1));
        await Task.Yield();
        Assert.False(sendTask.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => sendTask.WaitAsync(WellUnderStall));
    }

    [Fact]
    public async Task Caller_cancellation_surfacing_as_an_io_exception_still_propagates_as_cancellation()
    {
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CreateClient(new StubHandler(_ =>
        {
            var content = new StreamContent(new CancelSurfacingAsIoStream(readStarted));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        }), TimeSpan.FromSeconds(30));
        using var shutdown = new CancellationTokenSource();

        var sendTask = client.SendAsync(TestJobs.Get(), shutdown.Token);
        await readStarted.Task.WaitAsync(WellUnderStall);
        await shutdown.CancelAsync();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sendTask.WaitAsync(WellUnderStall));

        Assert.Equal(shutdown.Token, ex.CancellationToken);
    }

    [Fact]
    public async Task Body_read_failure_is_logged_with_its_exception_before_the_response_is_flagged()
    {
        // When a body read fails after headers, log the exception at Warning before
        // flagging the response BodyReadFailed so the cause is not lost.
        var logger = new CapturingLogger<HttpShadowClient>();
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
        var logger = new CapturingLogger<HttpShadowClient>();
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

    private static HttpShadowClient CreateClient(
        HttpMessageHandler handler,
        TimeSpan shadowTimeout,
        ILogger<HttpShadowClient>? logger = null,
        int maxBodyBytes = 1024 * 1024,
        string baseUrl = "http://shadow.test",
        TimeProvider? time = null) =>
        new(new StubFactory(handler), Microsoft.Extensions.Options.Options.Create(new ShadowDiffOptions
        {
            ShadowBaseUrl = baseUrl,
            ShadowTimeout = shadowTimeout,
            MaxBodyBytes = maxBodyBytes,
        }), logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<HttpShadowClient>.Instance, time);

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

    private sealed class CapturingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class BlockingStream(TaskCompletionSource readStarted) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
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
    private sealed class CancelSurfacingAsIoStream(TaskCompletionSource readStarted) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted.TrySetResult();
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

    private sealed class NonSeekableMemoryStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
