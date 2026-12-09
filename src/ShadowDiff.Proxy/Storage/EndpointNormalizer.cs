namespace ShadowDiff.Proxy.Storage;

/// <summary>
/// Collapses identifier segments of a request path so drift aggregates per endpoint rather than per
/// resource: <c>/orders/1</c> and <c>/orders/2</c> both become <c>/orders/{id}</c>. Integer and GUID
/// segments are treated as identifiers; everything else is kept as-is.
/// </summary>
public static class EndpointNormalizer
{
    public const string IdPlaceholder = "{id}";

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "/")
        {
            return "/";
        }

        var segments = path.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            if (IsIdentifier(segments[i]))
            {
                segments[i] = IdPlaceholder;
            }
        }

        var normalized = string.Join('/', segments);
        if (normalized.Length > 1 && normalized.EndsWith('/'))
        {
            normalized = normalized.TrimEnd('/');
        }

        return normalized.StartsWith('/') ? normalized : "/" + normalized;
    }

    /// <summary>Endpoint key used by the store and the dashboard, e.g. <c>GET /orders/{id}</c>.</summary>
    public static string EndpointKey(string method, string? path)
    {
        ArgumentNullException.ThrowIfNull(method);
        return method.ToUpperInvariant() + " " + NormalizePath(path);
    }

    private static bool IsIdentifier(string segment)
    {
        if (segment.Length == 0)
        {
            return false;
        }

        if (segment.All(char.IsAsciiDigit))
        {
            return true;
        }

        return segment.Length >= 32 && Guid.TryParse(segment, out _);
    }
}
