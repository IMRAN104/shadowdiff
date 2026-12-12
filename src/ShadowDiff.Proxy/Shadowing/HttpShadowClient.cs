using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;

namespace ShadowDiff.Proxy.Shadowing;

/// <summary>
/// <see cref="IShadowClient"/> over the named <see cref="HttpClient"/> <see cref="ClientName"/>
/// (handler configured at registration; redirects are not followed so status codes compare like-for-like with
/// what YARP returned).
/// </summary>
/// <remarks>
/// Each call runs under one deadline of <see cref="ShadowDiffOptions.ShadowTimeout"/> covering the send, the
/// response headers and every body read. The named client has no timeout of its own (its
/// <see cref="HttpClient.Timeout"/> is set to <see cref="Timeout.InfiniteTimeSpan"/> at registration): the
/// per-call linked deadline is the only timer. Expiry surfaces as <see cref="TimeoutException"/>; cancellation
/// of the caller's token (host shutdown) propagates as <see cref="OperationCanceledException"/>.
/// </remarks>
public sealed partial class HttpShadowClient : IShadowClient
{
    public const string ClientName = "shadow";

    private readonly IHttpClientFactory _factory;
    private readonly string _baseUrl;
    private readonly int _maxBodyBytes;
    private readonly TimeSpan _timeout;
    private readonly ILogger<HttpShadowClient> _logger;
    private readonly TimeProvider _time;

    public HttpShadowClient(
        IHttpClientFactory factory,
        IOptions<ShadowDiffOptions> options,
        ILogger<HttpShadowClient> logger)
        : this(factory, options, logger, TimeProvider.System)
    {
    }

    public HttpShadowClient(
        IHttpClientFactory factory,
        IOptions<ShadowDiffOptions> options,
        ILogger<HttpShadowClient> logger,
        TimeProvider? time)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        var value = options.Value ?? throw new ArgumentNullException(nameof(options));
        _factory = factory;
        _baseUrl = value.ShadowBaseUrl.TrimEnd('/');
        _maxBodyBytes = value.MaxBodyBytes;
        _timeout = value.ShadowTimeout;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<ShadowResponse> SendAsync(ShadowJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        using var timer = new CancellationTokenSource(_timeout, _time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            return await SendCoreAsync(job, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Shadow exchange did not complete within ShadowTimeout {_timeout}.", ex);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            // Re-tie to the caller's token so shutdown is recognisable upstream.
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    private async Task<ShadowResponse> SendCoreAsync(ShadowJob job, CancellationToken cancellationToken)
    {
        // Concatenate rather than resolve, so a base path on ShadowBaseUrl is preserved.
        var encodedPath = EncodeReplayPath(job);
        using var request = new HttpRequestMessage(new HttpMethod(job.Method), new Uri(_baseUrl + encodedPath + job.QueryString, UriKind.Absolute));
        if (!job.RequestBody.IsEmpty)
        {
            request.Content = new ReadOnlyMemoryContent(job.RequestBody);
        }

        foreach (var (name, value) in job.Headers)
        {
            if (name.Equals(HeaderNames.ContentType, StringComparison.OrdinalIgnoreCase))
            {
                if (request.Content is not null && System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(value, out var mediaType))
                {
                    request.Content.Headers.ContentType = mediaType;
                }
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        var client = _factory.CreateClient(ClientName);
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        var contentType = response.Content.Headers.ContentType?.ToString();
        var contentEncoding = response.Content.Headers.ContentEncoding.Count > 0
            ? string.Join(", ", response.Content.Headers.ContentEncoding)
            : null;

        // A HEAD response advertises the GET body's length but transfers no body, and neither do
        // 204/304 responses whatever Content-Length they declare, so the shortcut does not apply.
        var transfersBody = request.Method != HttpMethod.Head
            && response.StatusCode is not (System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.NotModified);
        if (transfersBody && response.Content.Headers.ContentLength > _maxBodyBytes)
        {
            return new ShadowResponse((int)response.StatusCode, contentType, contentEncoding, ReadOnlyMemory<byte>.Empty, BodyTooLarge: true);
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var (body, tooLarge) = await ReadCappedAsync(stream, _maxBodyBytes, cancellationToken).ConfigureAwait(false);
                return new ShadowResponse((int)response.StatusCode, contentType, contentEncoding, body, tooLarge);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Attribution follows the token, not the exception type: if the linked deadline or
            // the caller fired during the read, an aborted read can surface as a plain
            // IOException — that is still the timeout/shutdown outcome, so rethrow as a
            // cancellation for SendAsync's filters to attribute. Only a read failure with no
            // cancellation behind it is a BodyReadFailed response.
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(ex.Message, ex, cancellationToken);
            }

            // The headers already arrived, so the status is a real observation: keep it and
            // flag the body as unreadable instead of discarding the whole response. Log the
            // failure here: the response carries no exception, so this is the only place the
            // reason survives (the worker counts the outcome but cannot see the cause).
            LogBodyReadFailed(_logger, job.Method, job.Path, (int)response.StatusCode, ex);
            return new ShadowResponse(
                (int)response.StatusCode, contentType, contentEncoding, ReadOnlyMemory<byte>.Empty,
                BodyTooLarge: false, BodyReadFailed: true);
        }
    }

    private static string EncodeReplayPath(ShadowJob job)
    {
        if (!string.IsNullOrEmpty(job.EscapedPath))
        {
            var escaped = job.EscapedPath.StartsWith('/') ? job.EscapedPath : "/" + job.EscapedPath;
            // ToUriComponent keeps existing %XX escapes while encoding stray reserved characters.
            return new PathString(escaped).ToUriComponent();
        }

        var path = job.Path.StartsWith('/') ? job.Path : "/" + job.Path;
        // Without a captured raw target, job.Path is decoded text; escape literal '%' first so
        // ToUriComponent does not treat decoded %XX sequences as already percent-encoded.
        var escapedPercents = path.Contains('%', StringComparison.Ordinal)
            ? path.Replace("%", "%25", StringComparison.Ordinal)
            : path;
        return new PathString(escapedPercents).ToUriComponent();
    }

    private static async Task<(ReadOnlyMemory<byte> Body, bool TooLarge)> ReadCappedAsync(
        Stream stream, int limit, CancellationToken cancellationToken)
    {
        var buffer = new CappedBodyBuffer(limit);
        var chunk = new byte[CappedBodyBuffer.InitialBufferBytes];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (!buffer.TryAppend(chunk.AsSpan(0, read)))
            {
                return (ReadOnlyMemory<byte>.Empty, true);
            }
        }

        return (buffer.WrittenMemory, false);
    }

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning,
        Message = "Shadow response body could not be read for {Method} {Path}; the received status {StatusCode} is retained and the job is flagged BodyReadFailed.")]
    private static partial void LogBodyReadFailed(ILogger logger, string method, string path, int statusCode, Exception exception);
}
