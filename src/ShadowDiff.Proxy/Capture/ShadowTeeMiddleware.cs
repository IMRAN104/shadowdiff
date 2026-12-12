using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;

namespace ShadowDiff.Proxy.Capture;

/// <summary>
/// Tees proxied exchanges into the shadow queue. Runs inside the YARP pipeline, ahead of forwarding.
/// </summary>
/// <remarks>
/// The primary path is never made to wait on shadow work: the response is written through to the client
/// as YARP produces it, and the job is handed off with a non-blocking <see cref="ShadowQueue.TryEnqueue"/>.
/// The request body is never read ahead of forwarding: <see cref="CapturingReadStream"/> copies it as the
/// downstream pipeline reads it, so there is no pre-read latency, no disk spooling and no rewind. The added cost
/// is one in-memory copy of each body (request and response, each capped at <c>MaxBodyBytes</c>); a request body
/// that overflows the cap or is not read to the end is not shadowed.
/// Exceptions from the rest of the pipeline propagate untouched; failures in the tee itself are logged and
/// swallowed so they cannot fail a primary request.
/// </remarks>
public sealed partial class ShadowTeeMiddleware
{
    public const string DiagnosticsPathPrefix = "/shadowdiff";

    private readonly RequestDelegate _next;
    private readonly ShadowQueue _queue;
    private readonly ShadowMetrics _metrics;
    private readonly ILogger<ShadowTeeMiddleware> _logger;
    private readonly int _maxBodyBytes;
    private readonly IReadOnlySet<string> _shadowedMethods;
    private readonly string? _diagnosticsKey;

    public ShadowTeeMiddleware(
        RequestDelegate next,
        ShadowQueue queue,
        ShadowMetrics metrics,
        IOptions<ShadowDiffOptions> options,
        ILogger<ShadowTeeMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        var value = options.Value ?? throw new ArgumentNullException(nameof(options));
        _next = next;
        _queue = queue;
        _metrics = metrics;
        _logger = logger;
        _maxBodyBytes = value.MaxBodyBytes;
        _shadowedMethods = value.EffectiveShadowedMethods;
        _diagnosticsKey = value.DiagnosticsKey;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;

        if (DiagnosticsAuthorization.ContainsCredential(request, _diagnosticsKey))
        {
            // The diagnostics credential is not an upstream credential. A browser that answered the
            // dashboard's Basic challenge may attach it to ordinary requests or unmatched /shadowdiff/*
            // paths on this origin (RFC 7617 protection space); never let it ride through YARP to the primary.
            request.Headers.Remove(HeaderNames.Authorization);
        }

        if (request.Path.StartsWithSegments(DiagnosticsPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (!_shadowedMethods.Contains(request.Method))
        {
            _metrics.SkippedNonIdempotent();
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (request.ContentLength > _maxBodyBytes)
        {
            _metrics.SkippedOversize();
            await _next(context).ConfigureAwait(false);
            return;
        }

        var originalRequestBody = request.Body;
        var requestCapture = MayHaveBody(context)
            ? new CapturingReadStream(originalRequestBody, _maxBodyBytes, request.ContentLength)
            : null;
        var response = context.Response;
        var originalBody = response.Body;
        var capture = new CapturingStream(originalBody, _maxBodyBytes, () => SafeShouldCapture(response));
        if (requestCapture is not null)
        {
            request.Body = requestCapture;
        }

        response.Body = capture;
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            response.Body = originalBody;
            request.Body = originalRequestBody;
        }

        if (requestCapture is null)
        {
            TryEnqueue(context, ReadOnlyMemory<byte>.Empty, capture);
        }
        else if (requestCapture.Overflowed)
        {
            _metrics.SkippedOversize();
        }
        else if (requestCapture.Completed)
        {
            TryEnqueue(context, requestCapture.Captured, capture);
        }

        // Otherwise the body was not read to the end, so the capture is not the exact request: no job.
    }

    /// <summary>
    /// Whether the request may carry a body. The server's body-detection feature is authoritative when present
    /// (it is true for unknown-length bodies, e.g. HTTP/2 without END_STREAM); otherwise a positive
    /// Content-Length or a Transfer-Encoding header.
    /// </summary>
    private static bool MayHaveBody(HttpContext context)
    {
        var request = context.Request;
        if (request.ContentLength is { } length)
        {
            return length != 0;
        }

        return context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? request.Headers.ContainsKey(HeaderNames.TransferEncoding);
    }

    private void TryEnqueue(HttpContext context, ReadOnlyMemory<byte> requestBody, CapturingStream capture)
    {
        try
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                return; // Partial response; nothing meaningful to compare.
            }

            // A non-comparable primary body still yields a status-only job: the worker compares statuses and
            // counts the skip itself when they are equal.
            var bodyState = capture.Overflowed ? PrimaryBodyState.TooLarge
                : capture.Declined ? PrimaryBodyState.NotJson
                : PrimaryBodyState.Comparable;

            var request = context.Request;
            var decodedPath = request.Path.Value ?? "/";
            var job = new ShadowJob(
                request.Method,
                decodedPath,
                request.QueryString.Value ?? string.Empty,
                ShadowHeaders.Capture(request.Headers),
                requestBody,
                context.Response.StatusCode,
                bodyState == PrimaryBodyState.Comparable ? capture.Captured : ReadOnlyMemory<byte>.Empty,
                bodyState)
            {
                EscapedPath = CaptureEscapedPath(context, decodedPath),
            };

            _queue.TryEnqueue(job); // Drops are counted by the queue.
        }
#pragma warning disable CA1031 // The primary response is already sent; a tee failure must not surface to the client.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogTeeFailed(_logger, ex);
        }
    }

    private static string? CaptureEscapedPath(HttpContext context, string decodedPath)
    {
        var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(rawTarget))
        {
            return null;
        }

        var rawPath = ExtractRawPath(rawTarget);
        if (rawPath is null)
        {
            return null;
        }

        var pathBase = context.Request.PathBase;
        if (pathBase.HasValue && !TryStripPathBase(rawPath, pathBase, out rawPath))
        {
            return null;
        }

        return MatchesDecodedPath(rawPath, decodedPath) ? rawPath : null;
    }

    private static bool TryStripPathBase(string rawPath, PathString pathBase, out string strippedRawPath)
    {
        var baseValue = pathBase.Value;
        if (string.IsNullOrEmpty(baseValue))
        {
            strippedRawPath = rawPath;
            return true;
        }

        if (baseValue[0] != '/' || rawPath.Length == 0 || rawPath[0] != '/')
        {
            strippedRawPath = string.Empty;
            return false;
        }

        int rawIndex;
        if (baseValue.Length == 1)
        {
            rawIndex = 1;
        }
        else
        {
            var requireTrailingSlash = baseValue[^1] == '/';
            var baseEnd = requireTrailingSlash ? baseValue.Length - 1 : baseValue.Length;
            var baseIndex = 1;
            rawIndex = 1;

            while (true)
            {
                var nextBaseSlash = baseValue.IndexOf('/', baseIndex, baseEnd - baseIndex);
                var baseSegmentEnd = nextBaseSlash >= 0 ? nextBaseSlash : baseEnd;
                var baseSegment = baseValue[baseIndex..baseSegmentEnd];

                var nextRawSlash = rawPath.IndexOf('/', rawIndex);
                var rawSegmentEnd = nextRawSlash >= 0 ? nextRawSlash : rawPath.Length;
                var rawSegment = rawPath[rawIndex..rawSegmentEnd];

                if (!MatchesUnescapedPreservingSlashes(rawSegment, baseSegment, StringComparison.OrdinalIgnoreCase))
                {
                    strippedRawPath = string.Empty;
                    return false;
                }

                rawIndex = rawSegmentEnd;
                if (nextBaseSlash < 0)
                {
                    break;
                }

                if (nextRawSlash < 0)
                {
                    strippedRawPath = string.Empty;
                    return false;
                }

                baseIndex = nextBaseSlash + 1;
                rawIndex = nextRawSlash + 1;
            }

            if (requireTrailingSlash)
            {
                if (rawIndex == rawPath.Length || rawPath[rawIndex] != '/')
                {
                    strippedRawPath = string.Empty;
                    return false;
                }

                rawIndex++;
            }
        }

        if (rawIndex == rawPath.Length)
        {
            strippedRawPath = "/";
            return true;
        }

        if (rawPath[rawIndex] != '/')
        {
            strippedRawPath = string.Empty;
            return false;
        }

        strippedRawPath = rawPath[rawIndex..];
        return true;
    }

    private static bool MatchesUnescapedPreservingSlashes(string rawValue, string decodedValue, StringComparison comparison)
    {
        var unescaped = rawValue.Contains('%', StringComparison.Ordinal)
            ? UnescapePreservingEncodedSlashes(rawValue)
            : rawValue;
        return string.Equals(unescaped, decodedValue, comparison);
    }

    private static string? ExtractRawPath(string rawTarget)
    {
        var end = rawTarget.IndexOfAny(['?', '#']);
        var targetWithoutQuery = end >= 0 ? rawTarget[..end] : rawTarget;
        if (targetWithoutQuery.Length == 0)
        {
            return null;
        }

        if (targetWithoutQuery[0] == '/')
        {
            return targetWithoutQuery;
        }

        var schemeEnd = targetWithoutQuery.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0 || !Uri.CheckSchemeName(targetWithoutQuery[..schemeEnd]))
        {
            return null;
        }

        var pathStart = targetWithoutQuery.IndexOf('/', schemeEnd + 3);
        return pathStart >= 0 ? targetWithoutQuery[pathStart..] : "/";
    }

    private static bool MatchesDecodedPath(string rawPath, string decodedPath) =>
        // Preserve %2F/%2f so raw and decoded paths must agree on segment boundaries.
        MatchesUnescapedPreservingSlashes(rawPath, decodedPath, StringComparison.Ordinal);

    private static string UnescapePreservingEncodedSlashes(string rawPath)
    {
        StringBuilder? sb = null;
        var segmentStart = 0;
        for (var i = 0; i < rawPath.Length; i++)
        {
            if (rawPath[i] != '%' || i + 2 >= rawPath.Length)
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(rawPath[i + 1]) || !char.IsAsciiHexDigit(rawPath[i + 2]))
            {
                continue;
            }

            if (rawPath[i + 1] == '2' && (rawPath[i + 2] is 'F' or 'f'))
            {
                sb ??= new StringBuilder(rawPath.Length);
                if (i > segmentStart)
                {
                    sb.Append(Uri.UnescapeDataString(rawPath[segmentStart..i]));
                }

                sb.Append(rawPath, i, 3);
                segmentStart = i + 3;
            }

            // Skip past the %XX triplet so sequences like %252F decode as % + 2F rather than %2F.
            i += 2;
        }

        if (sb is null)
        {
            return Uri.UnescapeDataString(rawPath);
        }

        if (segmentStart < rawPath.Length)
        {
            sb.Append(Uri.UnescapeDataString(rawPath[segmentStart..]));
        }

        return sb.ToString();
    }

    private bool SafeShouldCapture(HttpResponse response)
    {
        try
        {
            return ResponseComparability.IsComparableJson(response);
        }
#pragma warning disable CA1031 // Tee failures must never fail the primary response write.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogTeeFailed(_logger, ex);
            return false;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Shadow tee failed; primary response unaffected.")]
    private static partial void LogTeeFailed(ILogger logger, Exception exception);
}
