using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Shadowing;

namespace ShadowDiff.Proxy.Tests;

internal static class TestJobs
{
    public static readonly DateTimeOffset Epoch = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static ShadowJob Get(string path = "/orders/1", string body = """{"id":1}""", int status = 200) => new(
        "GET",
        path,
        string.Empty,
        [],
        ReadOnlyMemory<byte>.Empty,
        status,
        "application/json",
        Encoding.UTF8.GetBytes(body),
        Epoch);

    /// <summary>A job whose primary body was not captured for comparison (status-only job).</summary>
    public static ShadowJob StatusOnly(PrimaryBodyState state, int status = 200, string path = "/orders/1") => new(
        "GET",
        path,
        string.Empty,
        [],
        ReadOnlyMemory<byte>.Empty,
        status,
        state == PrimaryBodyState.NotJson ? "text/html" : "application/json",
        ReadOnlyMemory<byte>.Empty,
        Epoch,
        state);

    public static ShadowResponse Json(string body, int status = 200) =>
        new(status, "application/json; charset=utf-8", null, Encoding.UTF8.GetBytes(body));
}

/// <summary>Shadow client driven by a delegate; records every job it receives.</summary>
internal sealed class FakeShadowClient(Func<ShadowJob, ShadowResponse> respond) : IShadowClient
{
    public ConcurrentQueue<ShadowJob> Received { get; } = new();

    public Task<ShadowResponse> SendAsync(ShadowJob job, CancellationToken cancellationToken)
    {
        Received.Enqueue(job);
        return Task.FromResult(respond(job));
    }
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        Entries.Add((logLevel, exception, message));
        Messages.Add(message);
    }
}
