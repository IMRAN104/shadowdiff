using Microsoft.Net.Http.Headers;

namespace ShadowDiff.Proxy.Queueing;

/// <summary>
/// Header forwarding policy. Only content-negotiation headers are copied to the shadow: credentials
/// (<c>Authorization</c>, <c>Cookie</c>) and hop-by-hop headers are never captured, so secrets are not held
/// in the queue or sent to a service that may not be production-grade yet. A header named by the
/// request's <c>Connection</c> header is hop-by-hop for that request (RFC 9110 §7.6.1) and is dropped
/// even when it is on the allowlist.
/// </summary>
public static class ShadowHeaders
{
    public static readonly IReadOnlyList<string> Forwarded =
    [
        HeaderNames.Accept,
        HeaderNames.AcceptLanguage,
        HeaderNames.ContentType,
        HeaderNames.UserAgent,
    ];

    public static IReadOnlyList<KeyValuePair<string, string>> Capture(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        // RFC 9110 §7.6.1: header fields named by the Connection header are hop-by-hop for
        // this connection and must not be forwarded — even when they are on the allowlist.
        var connectionSpecific = ConnectionTokens(headers);

        var captured = new List<KeyValuePair<string, string>>(Forwarded.Count);
        foreach (var name in Forwarded)
        {
            if (connectionSpecific.Contains(name))
            {
                continue;
            }

            if (headers.TryGetValue(name, out var values) && values.Count > 0)
            {
                captured.Add(new(name, values.ToString()));
            }
        }

        return captured.AsReadOnly();
    }

    private static HashSet<string> ConnectionTokens(IHeaderDictionary headers)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (headers.TryGetValue(HeaderNames.Connection, out var values))
        {
            foreach (var value in values)
            {
                if (value is null)
                {
                    continue;
                }

                foreach (var token in value.Split(','))
                {
                    var trimmed = token.Trim();
                    if (trimmed.Length > 0)
                    {
                        tokens.Add(trimmed);
                    }
                }
            }
        }

        return tokens;
    }
}
