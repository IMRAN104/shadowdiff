using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Dashboard;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Acceptance.Tests;

/// <summary>
/// In-process acceptance suite: the demo applications and proxy hosted via TestServer with
/// in-memory transports only (no Docker, no listening sockets, no fixed ports).
/// </summary>
public sealed class ThreeServiceAcceptanceTests
{
    private static readonly TimeSpan PollDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultShadowTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task InProcessAcceptance_P1_OrdersThroughProxy_ReturnsLegacyResponseByteForByte()
    {
        await using var host = new ThreeServiceHost(RewriteMode.Up, DefaultShadowTimeout);

        using var response = await host.Client.GetAsync("/orders/1");
        var clientBody = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var legacyBody = Assert.Single(host.LegacyResponseBodies);
        Assert.Equal(legacyBody, clientBody);

        using var json = JsonDocument.Parse(clientBody);
        Assert.Equal("42.75", json.RootElement.GetProperty("total").GetRawText());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("couponCode").ValueKind);
    }

    [Fact]
    public async Task InProcessAcceptance_P2_OrdersComparison_ReportsExactlyTotalAndCouponDiffs()
    {
        await using var host = new ThreeServiceHost(RewriteMode.Up, DefaultShadowTimeout);

        using var response = await host.Client.GetAsync("/orders/1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var stats = await host.WaitForStatsAsync(s => s.Counters.Completed >= 1, PollDeadline);
        Assert.True(stats.Counters.Completed >= 1, $"no completed comparison within {PollDeadline}: {stats.Counters}");

        var orders = Endpoint(stats, "GET /orders/{id}");
        Assert.Equal(2, orders.Diffs.Count);

        var total = Assert.Single(orders.Diffs, d => d.Path == "$.total");
        Assert.Equal(DiffKind.ValueMismatch, total.Kind);
        Assert.Equal("42.75", total.ExamplePrimary);
        Assert.Equal("43", total.ExampleShadow);

        var coupon = Assert.Single(orders.Diffs, d => d.Path == "$.couponCode");
        Assert.Equal(DiffKind.NullMismatch, coupon.Kind);
        Assert.Equal("null", coupon.ExamplePrimary);
        Assert.Equal("\"\"", coupon.ExampleShadow);

        // Verify the real proxy serializes DiffKind enums as strings on the wire.
        using var rawReq = new HttpRequestMessage(HttpMethod.Get, "/shadowdiff/stats");
        rawReq.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("acceptance:" + ThreeServiceHost.DiagnosticsKey)));
        using var rawResp = await host.Client.SendAsync(rawReq);
        Assert.Equal(HttpStatusCode.OK, rawResp.StatusCode);
        var rawJson = await rawResp.Content.ReadAsStringAsync();
        Assert.Contains("\"kind\":\"ValueMismatch\"", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"NullMismatch\"", rawJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InProcessAcceptance_P3_UsersThroughProxy_ReturnsLegacyOrder_AndReportsReversalDiffs()
    {
        await using var host = new ThreeServiceHost(RewriteMode.Up, DefaultShadowTimeout);

        using var response = await host.Client.GetAsync("/users");
        var clientBody = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Assert.Single(host.LegacyResponseBodies), clientBody);
        using (var json = JsonDocument.Parse(clientBody))
        {
            var ids = json.RootElement.EnumerateArray().Select(u => u.GetProperty("id").GetInt32()).ToArray();
            Assert.Equal([1, 2, 3, 4, 5], ids);
        }

        var stats = await host.WaitForStatsAsync(s => s.Counters.Completed >= 1, PollDeadline);
        Assert.True(stats.Counters.Completed >= 1, $"no completed comparison within {PollDeadline}: {stats.Counters}");

        var users = Endpoint(stats, "GET /users");
        // The complete expected set: the reversal moves every user except the middle one
        // (Grace Hopper stays at index 2), and id, name and email all differ per moved user.
        var expectedPaths = new[]
        {
            "$[0].id", "$[0].name", "$[0].email",
            "$[1].id", "$[1].name", "$[1].email",
            "$[3].id", "$[3].name", "$[3].email",
            "$[4].id", "$[4].name", "$[4].email",
        };
        Assert.Equal(expectedPaths.Order(), users.Diffs.Select(d => d.Path).Order());
        Assert.All(users.Diffs, d => Assert.Equal(DiffKind.ValueMismatch, d.Kind));
        var firstId = Assert.Single(users.Diffs, d => d.Path == "$[0].id");
        Assert.Equal("1", firstId.ExamplePrimary);
        Assert.Equal("5", firstId.ExampleShadow);
    }

    [Fact]
    public async Task InProcessAcceptance_P4_SlowShadowBody_TimesOutAcrossBodyRead_PrimaryUnaffected_WorkerNotWedged()
    {
        // ShadowTimeout 2 s; the rewrite side sends headers + a first chunk, then stalls the body for 30 s.
        await using var host = new ThreeServiceHost(RewriteMode.Up, TimeSpan.FromSeconds(2));

        var clock = Stopwatch.StartNew();
        using (var response = await host.Client.GetAsync("/orders/1?" + ThreeServiceHost.StallQueryMarker))
        {
            var clientBody = await response.Content.ReadAsByteArrayAsync();
            var primaryElapsed = clock.Elapsed;

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // Primary delivery must not wait on the shadow at all: the bound is the configured
            // ShadowTimeout (2 s) itself, so a regression coupling primary delivery to the full
            // shadow timeout fails here.
            Assert.True(primaryElapsed < TimeSpan.FromSeconds(2), $"primary response took {primaryElapsed}");
            Assert.Equal(Assert.Single(host.LegacyResponseBodies), clientBody);
            using var json = JsonDocument.Parse(clientBody);
            Assert.Equal("42.75", json.RootElement.GetProperty("total").GetRawText());
        }

        var failed = await host.WaitForStatsAsync(s => s.Counters.Failed >= 1, PollDeadline - clock.Elapsed);
        Assert.Equal(1, failed.Counters.Failed);
        Assert.Equal(0, failed.Counters.Completed);
        Assert.True(clock.Elapsed < PollDeadline, $"stalled job not resolved within {PollDeadline} (took {clock.Elapsed})");

        // Timeout across the body read, not at headers: the stalled response's headers and first chunk were
        // delivered to the shadow client, and it was the body read that got cancelled.
        Assert.Equal(1, host.StalledResponsesStarted);
        Assert.True(host.StalledBodyReadCancelled.Task.IsCompletedSuccessfully, "stalled body read was not cancelled");

        // The worker is not wedged: the next comparison completes.
        using (var next = await host.Client.GetAsync("/orders/1"))
        {
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        }

        var after = await host.WaitForStatsAsync(s => s.Counters.Completed >= 1, PollDeadline);
        Assert.Equal(1, after.Counters.Completed);
        Assert.Equal(1, after.Counters.Failed);
        Assert.Equal(2, Endpoint(after, "GET /orders/{id}").Diffs.Count);
    }

    [Fact]
    public async Task InProcessAcceptance_P5_ShadowDown_ClientStillGetsLegacyResponse_FailuresCountedOnly()
    {
        await using var host = new ThreeServiceHost(RewriteMode.Down, DefaultShadowTimeout);

        const int requests = 3;
        for (var i = 0; i < requests; i++)
        {
            using var response = await host.Client.GetAsync("/orders/1");
            var clientBody = await response.Content.ReadAsByteArrayAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(host.LegacyResponseBodies.TryDequeue(out var legacyBody));
            Assert.Equal(legacyBody, clientBody);
            using var json = JsonDocument.Parse(clientBody);
            Assert.Equal("42.75", json.RootElement.GetProperty("total").GetRawText());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("couponCode").ValueKind);
        }

        var stats = await host.WaitForStatsAsync(s => s.Counters.Failed >= requests, PollDeadline);
        Assert.Equal(requests, stats.Counters.Failed);
        Assert.Equal(0, stats.Counters.Completed);
        Assert.Empty(stats.Endpoints);
    }

    [Fact]
    public async Task InProcessAcceptance_DiagnosticsRoutes_ServeWithoutTrailingSlash_AndDoNotProxyUnmatchedPaths()
    {
        await using var host = new ThreeServiceHost(RewriteMode.Up, DefaultShadowTimeout);
        var auth = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("ops:" + ThreeServiceHost.DiagnosticsKey)));

        using (var anon = await host.Client.GetAsync("/shadowdiff"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        }

        using (var noSlash = new HttpRequestMessage(HttpMethod.Get, "/shadowdiff") { Headers = { Authorization = auth } })
        using (var response = await host.Client.SendAsync(noSlash))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("<title data-i18n=\"doc.title\">Response comparisons · ShadowDiff</title>", html, StringComparison.Ordinal);
        }

        using (var withSlash = new HttpRequestMessage(HttpMethod.Get, "/shadowdiff/") { Headers = { Authorization = auth } })
        using (var response = await host.Client.SendAsync(withSlash))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using (var unmatched = new HttpRequestMessage(HttpMethod.Get, "/shadowdiff/other") { Headers = { Authorization = auth } })
        using (var response = await host.Client.SendAsync(unmatched))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Empty(host.LegacyResponseBodies);
    }

    private static EndpointSnapshot Endpoint(ShadowDiffStats stats, string key) =>
        Assert.Single(stats.Endpoints, e => e.Endpoint == key);
}
