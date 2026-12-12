using Microsoft.AspNetCore.Http;
using ShadowDiff.Proxy.Queueing;

namespace ShadowDiff.Proxy.Tests;

public class ShadowHeadersTests
{
    private static HeaderDictionary Headers(params (string Name, string Value)[] headers)
    {
        var dictionary = new HeaderDictionary();
        foreach (var (name, value) in headers)
        {
            dictionary[name] = value;
        }

        return dictionary;
    }

    private static string[] CapturedNames(IReadOnlyList<KeyValuePair<string, string>> captured) =>
        captured.Select(h => h.Key).ToArray();

    [Fact]
    public void Only_the_allowlisted_content_negotiation_headers_are_captured()
    {
        var captured = ShadowHeaders.Capture(Headers(
            ("Accept", "application/json"),
            ("Accept-Language", "en"),
            ("Content-Type", "application/json"),
            ("User-Agent", "test-agent"),
            ("Authorization", "Bearer secret"),
            ("Cookie", "session=secret"),
            ("X-Api-Key", "secret")));

        Assert.Equal(["Accept", "Accept-Language", "Content-Type", "User-Agent"], CapturedNames(captured));
    }

    [Fact]
    public void A_header_nominated_by_the_connection_header_is_not_captured()
    {
        // RFC 9110 §7.6.1: a sender lists header fields in Connection to mark them
        // hop-by-hop for THIS connection; they must not be forwarded to the shadow even
        // when they are on the allowlist.
        var captured = ShadowHeaders.Capture(Headers(
            ("Accept", "application/json"),
            ("User-Agent", "test-agent"),
            ("Connection", "User-Agent")));

        Assert.Equal(["Accept"], CapturedNames(captured));
    }

    [Fact]
    public void Connection_nomination_is_case_insensitive_and_tolerates_lists_and_spaces()
    {
        var captured = ShadowHeaders.Capture(Headers(
            ("Accept", "application/json"),
            ("Accept-Language", "en"),
            ("Content-Type", "application/json"),
            ("User-Agent", "test-agent"),
            ("Connection", " keep-alive , accept-language ,USER-AGENT ")));

        Assert.Equal(["Accept", "Content-Type"], CapturedNames(captured));
    }

    [Fact]
    public void Connection_nominating_a_non_allowlisted_header_changes_nothing()
    {
        var captured = ShadowHeaders.Capture(Headers(
            ("Accept", "application/json"),
            ("Connection", "X-Custom-Hop")));

        Assert.Equal(["Accept"], CapturedNames(captured));
    }

    [Fact]
    public void Forwarded_and_captured_headers_cannot_be_mutated_via_downcast()
    {
        var captured = ShadowHeaders.Capture(Headers(("Accept", "application/json")));

        Assert.IsNotType<string[]>(ShadowHeaders.Forwarded);
        Assert.IsNotType<List<KeyValuePair<string, string>>>(captured);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)ShadowHeaders.Forwarded)[0] = "Authorization");
        Assert.Throws<NotSupportedException>(() => ((IList<KeyValuePair<string, string>>)captured).Clear());
    }
}
