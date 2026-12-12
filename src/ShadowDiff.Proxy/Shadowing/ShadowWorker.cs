using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy.Shadowing;

/// <summary>
/// Single consumer of <see cref="ShadowQueue"/>: replays each job against the shadow service, compares the
/// responses and records the outcome. One job at a time keeps load on the shadow service bounded and
/// predictable; the bounded queue in front sheds the excess.
/// </summary>
/// <remarks>
/// Outcomes per job: <c>Completed</c> (compared, with zero or more diffs), <c>Truncated</c> (compared, but a
/// per-comparison budget stopped the walk; the stored diffs end in a <see cref="DiffKind.ComparisonTruncated"/>
/// marker), <c>SkippedOversize</c>, <c>SkippedNonJson</c> or <c>Failed</c>. Statuses are compared first: a status-code mismatch
/// is always recorded as a single <see cref="DiffKind.ValueMismatch"/> at <c>$</c> with values such as
/// <c>HTTP 200</c> / <c>HTTP 500</c> and counted <c>Completed</c>, regardless of either body's size, encoding or
/// comparability; the bodies are then not compared (an error body diffed against a success body is noise).
/// Only when statuses are equal do the skip outcomes apply, including those for a primary body the tee did not
/// capture (<see cref="PrimaryBodyState"/>).
/// Any exception from a job is caught and counted; the worker only stops on shutdown.
/// </remarks>
public sealed partial class ShadowWorker : BackgroundService
{
    private readonly ShadowQueue _queue;
    private readonly IShadowClient _client;
    private readonly IDiffStore _store;
    private readonly ShadowMetrics _metrics;
    private readonly DiffRules _rules;
    private readonly TimeProvider _time;
    private readonly ILogger<ShadowWorker> _logger;

    public ShadowWorker(
        ShadowQueue queue,
        IShadowClient client,
        IDiffStore store,
        ShadowMetrics metrics,
        DiffRules rules,
        TimeProvider time,
        ILogger<ShadowWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _queue = queue;
        _client = client;
        _store = store;
        _metrics = metrics;
        _rules = rules;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await ProcessAsync(job, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. Buffered jobs are discarded: shadow results are best-effort by design.
        }
    }

    /// <summary>Processes one job. Never throws except for cancellation of <paramref name="stoppingToken"/>.</summary>
    internal async Task ProcessAsync(ShadowJob job, CancellationToken stoppingToken)
    {
        ShadowResponse shadow;
        try
        {
            shadow = await _client.SendAsync(job, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failing shadow (down, timeout, bad response) must not kill the worker.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _metrics.Failed();
            LogShadowFailed(_logger, job.Method, job.Path, ex);
            return;
        }

        try
        {
            Compare(job, shadow);
        }
#pragma warning disable CA1031 // Same isolation for comparison/recording bugs: count, log, move on.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _metrics.Failed();
            LogCompareFailed(_logger, job.Method, job.Path, ex);
        }
    }

    private void Compare(ShadowJob job, ShadowResponse shadow)
    {
        IReadOnlyList<JsonDiff> diffs;
        var truncated = false;
        if (job.PrimaryStatusCode != shadow.StatusCode)
        {
            // Status first: a status regression is recorded whatever either body looks like.
            diffs = [new JsonDiff("$", DiffKind.ValueMismatch, $"HTTP {job.PrimaryStatusCode}", $"HTTP {shadow.StatusCode}")];
        }
        else if (shadow.BodyReadFailed)
        {
            // The shadow body never arrived, so no body outcome exists. For a status-only
            // job the skip outcome was already determined by the primary's body state;
            // otherwise the job failed — the bodies cannot be compared.
            if (job.PrimaryBodyState == PrimaryBodyState.NotJson)
            {
                _metrics.SkippedNonJson();
                return;
            }

            if (job.PrimaryBodyState == PrimaryBodyState.TooLarge)
            {
                _metrics.SkippedOversize();
                return;
            }

            _metrics.Failed();
            return;
        }
        else if (job.PrimaryBodyState == PrimaryBodyState.NotJson)
        {
            _metrics.SkippedNonJson();
            return;
        }
        else if (job.PrimaryBodyState == PrimaryBodyState.TooLarge || shadow.BodyTooLarge)
        {
            _metrics.SkippedOversize();
            return;
        }
        else if (job.PrimaryBody.IsEmpty && shadow.Body.IsEmpty)
        {
            diffs = [];
        }
        else if (!IsIdentityEncoded(shadow.ContentEncoding)
            || !ShadowTeeMiddleware.IsJsonContentType(shadow.ContentType))
        {
            _metrics.SkippedNonJson();
            return;
        }
        else
        {
            var result = JsonDiffEngine.CompareJson(job.PrimaryBody.Span, shadow.Body.Span, _rules);
            if (!result.Compared)
            {
                _metrics.SkippedNonJson();
                LogNotComparable(_logger, job.Method, job.Path, result.PrimaryParseError ?? result.ShadowParseError);
                return;
            }

            diffs = result.Diffs;
            truncated = result.IsTruncated;
        }

        // Record before counting, deliberately: if Record throws, ProcessAsync counts the
        // job Failed and nothing was stored — exactly one outcome. Counting first would
        // claim Completed/Truncated for diffs that were never stored and then count Failed
        // as well. The counter increments themselves are Interlocked operations, which do
        // not allocate or throw, so no ordinary exception can split the pair.
        _store.Record(job.Method, job.Path, diffs, _time.GetUtcNow());
        if (truncated)
        {
            _metrics.Truncated(diffs.Count - 1); // the marker is not a difference
        }
        else
        {
            _metrics.Completed(diffs.Count);
        }
    }

    private static bool IsIdentityEncoded(string? encoding) =>
        string.IsNullOrEmpty(encoding) || encoding.Equals("identity", StringComparison.OrdinalIgnoreCase);

    // Log templates bind the path only, never the query string: queries carry credentials
    // (api keys, signed tokens) and logs are not a credential store.
    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Shadow call failed for {Method} {Path}.")]
    private static partial void LogShadowFailed(ILogger logger, string method, string path, Exception exception);

    [LoggerMessage(EventId = 11, Level = LogLevel.Error, Message = "Comparing shadow response failed for {Method} {Path}.")]
    private static partial void LogCompareFailed(ILogger logger, string method, string path, Exception exception);

    [LoggerMessage(EventId = 12, Level = LogLevel.Debug, Message = "Responses for {Method} {Path} not comparable as JSON: {Reason}")]
    private static partial void LogNotComparable(ILogger logger, string method, string path, string? reason);
}
