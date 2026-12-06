namespace ShadowDiff.Core.Diffing;

/// <summary>
/// Thrown when a <see cref="System.Text.Json.Nodes.JsonNode"/> tree passed to the engine is nested deeper than
/// <see cref="DiffRules.MaxDepth"/>. The raw-payload overloads never throw this: they enforce the same limit
/// at parse time and report it as a parse error.
/// </summary>
public sealed class JsonDiffDepthExceededException : Exception
{
    public JsonDiffDepthExceededException()
    {
    }

    public JsonDiffDepthExceededException(string message)
        : base(message)
    {
    }

    public JsonDiffDepthExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal JsonDiffDepthExceededException(string path, int maxDepth)
        : base($"JSON nesting at '{path}' exceeds the maximum depth of {maxDepth}.")
    {
        Path = path;
        MaxDepth = maxDepth;
    }

    /// <summary>Path at which the limit was exceeded, when known.</summary>
    public string? Path { get; }

    /// <summary>The configured depth limit, when known.</summary>
    public int MaxDepth { get; }
}
