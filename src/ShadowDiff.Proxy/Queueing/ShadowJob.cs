namespace ShadowDiff.Proxy.Queueing;

/// <summary>
/// A captured primary exchange waiting to be replayed against the shadow service. Bodies are copies
/// owned by the job, so the job outlives the <see cref="HttpContext"/> it came from.
/// </summary>
/// <param name="Method">HTTP method (always idempotent; see <c>ShadowDiffOptions.IdempotentMethods</c>).</param>
/// <param name="Path">Decoded request path, without query string (used for diagnostics and logs).</param>
/// <param name="QueryString">Query string including the leading <c>?</c>, or empty.</param>
/// <param name="Headers">Allow-listed request headers to forward (see <see cref="ShadowHeaders"/>).</param>
/// <param name="RequestBody">Request body bytes (usually empty for idempotent methods).</param>
/// <param name="PrimaryStatusCode">Status code the legacy service returned.</param>
/// <param name="PrimaryBody">
/// Response body the legacy service returned; empty unless <paramref name="PrimaryBodyState"/> is
/// <see cref="Queueing.PrimaryBodyState.Comparable"/>.
/// </param>
/// <param name="PrimaryBodyState">
/// Whether the primary body was captured for comparison. Non-comparable jobs still carry the primary status so
/// the worker can compare statuses (a status mismatch is always recorded).
/// </param>
public sealed record ShadowJob(
    string Method,
    string Path,
    string QueryString,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    ReadOnlyMemory<byte> RequestBody,
    int PrimaryStatusCode,
    ReadOnlyMemory<byte> PrimaryBody,
    PrimaryBodyState PrimaryBodyState = PrimaryBodyState.Comparable)
{
    /// <summary>
    /// Percent-encoded request path captured from the incoming HTTP request target for shadow replay,
    /// or <see langword="null"/> when no raw target was captured.
    /// </summary>
    public string? EscapedPath { get; init; }

    public string PathAndQuery => Path + QueryString;
}

/// <summary>Whether the tee captured the primary response body for a JSON comparison.</summary>
public enum PrimaryBodyState
{
    /// <summary>The body (possibly empty) was captured and can be compared as JSON.</summary>
    Comparable,

    /// <summary>The response was not identity-encoded JSON; the body was not captured.</summary>
    NotJson,

    /// <summary>The body exceeded <c>MaxBodyBytes</c>; the body was not captured.</summary>
    TooLarge,
}
