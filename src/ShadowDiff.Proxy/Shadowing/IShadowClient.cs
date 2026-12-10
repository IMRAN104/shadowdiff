using ShadowDiff.Proxy.Queueing;

namespace ShadowDiff.Proxy.Shadowing;

/// <summary>Replays a captured request against the shadow service.</summary>
public interface IShadowClient
{
    /// <summary>
    /// Sends the job's method, path, query, allow-listed headers and body to the shadow service.
    /// Throws on transport errors and timeouts; callers treat that as a failed job.
    /// </summary>
    Task<ShadowResponse> SendAsync(ShadowJob job, CancellationToken cancellationToken);
}

/// <summary>The shadow service's response, with the body capped at <c>MaxBodyBytes</c>.</summary>
/// <param name="StatusCode">HTTP status code.</param>
/// <param name="ContentType">Content-Type header, if any.</param>
/// <param name="ContentEncoding">Content-Encoding header, if any.</param>
/// <param name="Body">Body bytes; empty when <paramref name="BodyTooLarge"/> is set.</param>
/// <param name="BodyTooLarge">The body exceeded the cap and was not read to the end.</param>
/// <param name="BodyReadFailed">
/// The body read failed after the headers arrived (for example a connection reset mid-body).
/// The status and headers are real; the body is absent, so no body comparison is possible.
/// </param>
public sealed record ShadowResponse(
    int StatusCode,
    string? ContentType,
    string? ContentEncoding,
    ReadOnlyMemory<byte> Body,
    bool BodyTooLarge = false,
    bool BodyReadFailed = false);
