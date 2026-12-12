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
    private readonly TimeProvider _time;
    private readonly ILogger<ShadowTeeMiddleware> _logger;
    private readonly int _maxBodyBytes;
    private readonly IReadOnlySet<string> _shadowedMethods;
    private readonly string? _diagnosticsKey;

    public ShadowTeeMiddleware(
        RequestDelegate next,
        ShadowQueue queue,
        ShadowMetrics metrics,
        IOptions<ShadowDiffOptions> options,
        TimeProvider time,
        ILogger<ShadowTeeMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        var value = options.Value ?? throw new ArgumentNullException(nameof(options));
        _next = next;
        _queue = queue;
        _metrics = metrics;
        _time = time;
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
        var capture = new CapturingStream(originalBody, _maxBodyBytes, () => IsComparableJson(response));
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
            var job = new ShadowJob(
                request.Method,
                request.Path.Value ?? "/",
                request.QueryString.Value ?? string.Empty,
                ShadowHeaders.Capture(request.Headers),
                requestBody,
                context.Response.StatusCode,
                context.Response.ContentType,
                bodyState == PrimaryBodyState.Comparable ? capture.Captured : ReadOnlyMemory<byte>.Empty,
                _time.GetUtcNow(),
                bodyState);

            _queue.TryEnqueue(job); // Drops are counted by the queue.
        }
#pragma warning disable CA1031 // The primary response is already sent; a tee failure must not surface to the client.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogTeeFailed(_logger, ex);
        }
    }

    internal static bool IsComparableJson(HttpResponse response)
    {
        var encoding = response.Headers.ContentEncoding.ToString();
        if (encoding.Length > 0 && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsJsonContentType(response.ContentType);
    }

    internal static bool IsJsonContentType(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var media))
        {
            return false;
        }

        var type = media.MediaType;
        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (type.StartsWith("application/", StringComparison.OrdinalIgnoreCase)
                && type.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Shadow tee failed; primary response unaffected.")]
    private static partial void LogTeeFailed(ILogger logger, Exception exception);
}
